"""LLM planning loop.

One utterance is handled by an agentic tool-use loop: the model receives the scene
snapshot and the utterance, emits tool calls, the resulting operation batch is
executed by Unity, and the per-operation results are fed back as tool results so
the model can correct rejected operations. The turn ends when the model answers
with plain text.
"""

import json
import logging
import math
import time
from pathlib import Path

from . import catalog, online_library
from .skybox import resolve_skybox_url
from .telemetry import SessionTelemetry, TurnTelemetry
from .tools import TOOLS, INTERNAL_TOOLS
from .protocol import status_update
from .planner_adapter import PlannerProviderError, PlannerReply
from .planner_providers import select_planner
from .validate import validate_operations, module_2_enabled

logger = logging.getLogger(__name__)

# Five rounds leave room for one online-library search before a generation offer.
MAX_TURNS = 5
EXECUTION_TIMEOUT_SECONDS = 120

AGENT_DIR = Path(__file__).resolve().parent.parent
SYSTEM_PROMPT_PATH = AGENT_DIR / "system_prompt.md"
# Scene composition guidance applies to every use case.
SCENE_RECIPES_PATH = AGENT_DIR / "scene_recipes.md"
# Group members this close to the user stay individually visible to the planner.
NEARBY_MEMBER_METERS = 4.0

# Use case, chosen in the start menu and sent as the `mode` query parameter.
# Each one appends a file to the base prompt, so behavior stays editable without
# code changes. Interior design is the default because it is the older behavior.
MODE_PROMPTS = {
    "interior_design": "mode_interior_design.md",
    "storytelling": "mode_storytelling.md",
}
DEFAULT_MODE = "interior_design"


def load_system_prompt(mode: str | None = None) -> str:
    prompt = SYSTEM_PROMPT_PATH.read_text(encoding="utf-8")
    mode = (mode or DEFAULT_MODE).lower()
    if mode not in MODE_PROMPTS:
        raise RuntimeError(
            f"mode='{mode}' is not a known use case. "
            f"Valid values: {', '.join(sorted(MODE_PROMPTS))}."
        )
    mode_text = (AGENT_DIR / MODE_PROMPTS[mode]).read_text(encoding="utf-8")
    recipes = SCENE_RECIPES_PATH.read_text(encoding="utf-8")
    text = f"{prompt.rstrip()}\n\n{recipes.strip()}\n\n{mode_text.strip()}\n"
    if not module_2_enabled():
        text += "\nObject generation is disabled in this session: never use gen://. Existing lib:// variants remain available without generation.\n"
    return text


class ScenePlanner:
    def __init__(self, backend: str | None = None, mode: str | None = None, model: str | None = None,
                 *, effort: str | None = None):
        """`backend` and `mode` come from the query string (see the research repository's resources/app-docs/protocol.md).

        Both are chosen per connection, so one running service can serve sessions
        with different settings without a restart. `backend` falls back to the env
        var, which keeps CI and command-line runs unchanged.

        Each adapter returns text or tool-use blocks to the same operation loop.
        """
        self._system_prompt = load_system_prompt(mode)
        self._mode = (mode or DEFAULT_MODE).lower()
        logger.warning("Module 2 (gen://): %s", "on" if module_2_enabled() else "off (MODULE_2 is set)")
        self._telemetry = SessionTelemetry()
        self._backend_name, self._model, self._effort, self._llm = select_planner(backend, model, effort)
        logger.info("Planner: %s / %s", self._backend_name, self._model)

    async def _create_message(self, messages: list) -> PlannerReply:
        internal = [t for t in INTERNAL_TOOLS if t["name"] != "search_online_library" or online_library.available()]
        return await self._llm.create(system=self._system_prompt, tools=TOOLS + internal, messages=messages)

    async def handle_utterance(
        self, session, utterance_id: str, text: str, send_json, execute_batch,
        module: str = "catalog", generation_offer_id: str | None = None,
    ) -> dict:
        """Runs the full turn for one utterance and returns its telemetry record.

        send_json(dict) sends a message to Unity; execute_batch(batch_id, ops)
        sends an operation_batch and returns the execution_result dict (or None
        on timeout). Proposed operations pass through validate_operations first:
        invalid ones never reach Unity and come back to the model as synthetic
        error results, category near misses are snapped (D2).
        """
        turn = TurnTelemetry(utterance_id, self._backend_name, self._model, self._mode)
        if self._effort is not None:
            turn.record["effort"] = self._effort
        turn.record["utterance"] = text  # Lets evaluation/run_evaluation.py match turns to planner cases.
        # Correlate all progress with its input. Offers are scoped to one connection
        # and consumed once; accepting them never repeats the catalog part of a turn.
        send = send_json
        async def send_json(payload):
            payload["utterance_id"] = utterance_id
            await send(payload)

        offer = getattr(session, "generation_offer", None)
        target = (session.scene or {}).get("selected_object_id")
        session.generation_offer = None
        approved_response = None
        if generation_offer_id is not None:
            if module != "generate" or offer is None or offer["id"] != generation_offer_id:
                await send_json(_status("error", "That generation offer has expired. Describe the object again."))
                return self._finish_turn(turn, "error", "expired generation offer")
            text = offer["text"]
            target = offer.get("target")
            approved_response = PlannerReply(offer["tool_uses"])
        if target and target not in {o["id"] for o in (session.scene or {}).get("objects", []) + (session.scene or {}).get("agents", [])}:
            await send_json(_status("error", "The highlighted object no longer exists. Point at an object and try again."))
            return self._finish_turn(turn, "error", "selected object removed")
        if module == "generate" and not module_2_enabled():
            await send_json(_status("error", "Object generation is disabled for this session."))
            return self._finish_turn(turn, "error", "generation disabled")

        await send_json(_status("processing", "Planning scene changes"))
        categories = catalog.categories_from_manifest(session.catalog)
        lookup_context = catalog.planner_context(session.catalog)
        turn.record["catalog_available"] = session.catalog is not None
        turn.record["catalog_category_count"] = len(categories)
        turn.record["catalog_searches"] = []
        if module == "auto" and offer:
            lookup_context += "\nCurrent generation offer: " + json.dumps({"id": offer["id"], "description": offer["text"]})
        messages = [
            {"role": "user", "content": _initial_prompt(
                {**session.scene, "selected_object_id": target} if session.scene is not None else None,
                text, lookup_context, module)}
        ]
        pending_generation = []
        failures = []
        # Object ids whose generation proposal already waited for one online search.
        online_checked: set[str] = set()

        async def publish_offer(reply: str = ""):
            descriptions = [b.input["asset_uri"][6:] for b in pending_generation
                            if str(b.input.get("asset_uri") or "").startswith("gen://")]
            description = ", ".join(descriptions)
            library_status = ("Library unavailable; I could not check for an existing object. " if session.catalog is None else "")
            # The model's own sentence names library gaps, e.g. a village without houses.
            message = (reply.rstrip() + " " if reply else "") + ("Some catalog edits failed. " if failures else "") + library_status + "Proposed generation: " + description + ". "
            if module_2_enabled():
                session.generation_offer = {"id": utterance_id, "text": text, "tool_uses": pending_generation, "target": target}
                message += "Would you like me to generate it?" if module == "auto" else "Press B (or G) to generate. A new request cancels this offer."
                await send_json(status_update("done", message, generation_offer={"id": utterance_id, "description": description}))
            else:
                message += "Object generation is disabled for this session."
                await send_json(_status("done", message))
            return self._finish_turn(turn, "done", message)

        try:
            for _ in range(MAX_TURNS):
                started = time.monotonic()
                accepting_offer = approved_response is not None
                if approved_response is not None:
                    response, approved_response = approved_response, None
                else:
                    response = await self._create_message(messages)
                    turn.add_llm_call((time.monotonic() - started) * 1000, getattr(response, "usage", None))
                tool_uses = [b for b in response.content if b.type == "tool_use"]
                reply_text = " ".join(
                    b.text for b in response.content if b.type == "text"
                ).strip()

                if not tool_uses:
                    if pending_generation:
                        return await publish_offer(reply_text)
                    await send_json(_status("done", reply_text or "Done"))
                    return self._finish_turn(turn, "done", reply_text or "Done")

                internal_names = {t["name"] for t in INTERNAL_TOOLS}
                if any(t.name in internal_names for t in tool_uses):
                    results = []
                    mixed = any(t.name not in internal_names for t in tool_uses) or (len(tool_uses) > 1 and any(t.name == "enable_generation" for t in tool_uses))
                    for tool in tool_uses:
                        result = {"error": "Run lookups or generation approval separately before scene operations."}
                        if not mixed and tool.name == "search_catalog":
                            result = catalog.search(session.catalog, tool.input.get("query"))
                            turn.record["catalog_searches"].append({
                                "query": tool.input.get("query"), "available": result.get("available"),
                                "matches": [match["category"] for match in result.get("matches", [])],
                                "error": result.get("error"),
                            })
                        elif not mixed and tool.name == "search_online_library":
                            result = await online_library.search(tool.input.get("query"))
                            online_ids = getattr(session, "online_ids", None)
                            if online_ids is None:
                                online_ids = session.online_ids = set()
                            online_ids.update(model["id"] for model in result.get("results", []))
                            turn.record.setdefault("online_searches", []).append({
                                "query": tool.input.get("query"), "available": result.get("available"),
                                "matches": [model["name"] for model in result.get("results", [])]})
                        elif not mixed and tool.name == "get_generation_status":
                            generation = (session.scene or {}).get("generation")
                            result = {"status": "available", "generation": generation} if generation is not None else {
                                "status": "unavailable", "generation": None,
                                "message": "Unity has not reported generation status. The client may not support it, or no generation has been requested.",
                            }
                            services = (session.scene or {}).get("services")
                            if services is not None:
                                result["services"] = services
                        elif not mixed and tool.name == "enable_generation":
                            identity = tool.input.get("offer_id")
                            if not module_2_enabled():
                                result = {"error": "Object generation is disabled for this session."}
                            elif module == "generate":
                                result = {"status": "ok", "message": "Generation is already enabled. Add or replace with gen:// and a complete object description."}
                            elif module != "auto":
                                result = {"error": "Use Generate input to authorize generation, or accept a generation offer in auto mode."}
                            elif identity is not None and (not offer or identity != offer["id"]):
                                result = {"error": "That generation offer has expired. Ask for the object again."}
                            else:
                                module = "generate"
                                if identity is not None:
                                    target = offer.get("target")
                                    if target and target not in {o["id"] for o in (session.scene or {}).get("objects", [])}:
                                        await send_json(_status("error", "The offered target no longer exists. Describe the edit again."))
                                        return self._finish_turn(turn, "error", "offer target removed")
                                    approved_response = PlannerReply(offer["tool_uses"])
                                result = {"status": "ok", "message": "Generate mode enabled. New and replaced objects must use gen:// with complete descriptions."}
                        results.append({"type": "tool_result", "tool_use_id": tool.id, "is_error": "error" in result, "content": json.dumps(result)})
                    messages.extend([{"role": "assistant", "content": response.content}, {"role": "user", "content": results}])
                    continue

                session.batch_counter += 1
                batch_id = f"b{session.batch_counter}"
                operations = [
                    {"op_id": f"{batch_id}_{index}", "op": tool_use.name,
                     "params": dict(tool_use.input)}
                    for index, tool_use in enumerate(tool_uses)
                ]

                held = []
                online_first = []
                if module in ("catalog", "auto"):
                    # Hold dependent edits too, e.g. add a telescope then color it.
                    held_ids = {op["params"]["id"] for op in operations
                                if op["op"] in ("add", "replace") and op["params"].get("id")
                                and (not target or op["op"] == "add" or op["params"].get("id") == target)
                                and str(op["params"].get("asset_uri") or "").startswith("gen://")}
                    held = [i for i, op in enumerate(operations)
                            if op["params"].get("id") in held_ids]
                    # A generation offer costs the user minutes; each object first gets
                    # one online-library search, even when the model skips it.
                    unchecked = held_ids - online_checked if online_library.available() else set()
                    online_checked |= unchecked
                    online_first = [operations[i]["op_id"] for i in held if operations[i]["params"].get("id") in unchecked]
                    pending_generation.extend(b for i, b in enumerate(tool_uses)
                                              if i in held and operations[i]["params"].get("id") not in unchecked)
                    operations = [op for i, op in enumerate(operations) if i not in held]

                valid_ops, synthetic, snaps = validate_operations(operations, categories, session.catalog,
                                                                  getattr(session, "online_ids", None))
                synthetic.extend({"op_id": op_id, "status": "error",
                                  "error": "Not offered yet: call search_online_library with a short noun for this object and add a "
                                           "fitting result with its online:// asset_uri and height. Propose gen:// again only if no result fits."}
                                 for op_id in online_first)
                if target:
                    new_ids = {op["params"].get("id") for op in valid_ops if op["op"] == "add"}
                    wrong_target = [op for op in valid_ops if op["op"] in ("remove", "move", "rotate", "scale", "replace", "set_property")
                                    and op["params"].get("id") not in new_ids | {target}]
                    valid_ops = [op for op in valid_ops if op not in wrong_target]
                    synthetic.extend({"op_id": op["op_id"], "status": "error", "error": f"The user highlighted {target}. Only edit that existing object."}
                                     for op in wrong_target)
                if module == "generate":
                    catalog_ops = [op for op in valid_ops if op["op"] in ("add", "replace")
                                   and not str(op["params"].get("asset_uri") or "").startswith("gen://")]
                    valid_ops = [op for op in valid_ops if op not in catalog_ops]
                    synthetic.extend({"op_id": op["op_id"], "status": "error",
                                      "error": "Generate mode requires gen:// with the complete object description."}
                                     for op in catalog_ops)
                turn.record["ops_planned"] += len(operations)
                turn.add_operations(operations)
                turn.record["ops_dropped_invalid"] += len(synthetic)
                turn.record["snaps"].extend(snaps)

                for operation in valid_ops:
                    params = operation["params"]
                    if operation["op"] == "set_skybox":
                        params["url"] = await resolve_skybox_url(params.get("prompt", ""))
                    if str(params.get("asset_uri") or "").startswith("gen://"):
                        turn.record["gen_requests"] += 1

                if valid_ops:
                    plural = "s" if len(valid_ops) != 1 else ""
                    await send_json(
                        _status("executing", f"Applying {len(valid_ops)} change{plural}")
                    )
                    turn.mark_first_batch()
                    execution = await execute_batch(batch_id, utterance_id, valid_ops)
                    if execution is None:
                        await send_json(
                            _status("error", "Unity did not report an execution result")
                        )
                        return self._finish_turn(turn, "error", "execution timeout")
                    turn.mark_execution_done()
                    session.scene = execution["scene"]
                else:
                    # Nothing survived validation: skip the Unity round trip and
                    # feed the synthetic errors straight back for correction.
                    execution = {"results": [], "scene": session.scene or {}}

                merged_results = list(execution["results"]) + synthetic
                turn.add_results(merged_results)
                # A cancelled or timed-out pointed destination must not become invented
                # coordinates or another unsolicited wait in the correction loop.
                pointed_ids = {op["op_id"] for op in valid_ops if op["params"].get("destination") == "point"}
                pointed_failure = next((r for r in merged_results
                                        if r["op_id"] in pointed_ids and r["status"] != "ok"), None)
                if pointed_failure is not None:
                    message = pointed_failure.get("error") or "The pointed destination was not confirmed. Ask again to retry."
                    await send_json(_status("error", message))
                    return self._finish_turn(turn, "error", message)
                if accepting_offer:
                    failed_ids = {r["op_id"] for r in merged_results if r["status"] != "ok"}
                    if not failed_ids:
                        message = "Generation started. You can keep building while it loads."
                        await send_json(_status("done", message))
                        return self._finish_turn(turn, "done", message)
                    # Start a fresh correction containing only failed approved
                    # operations. Successful operations must not run a second time.
                    failed_ops = [op for op in operations if op["op_id"] in failed_ids]
                    correction = ("Correct only these failed approved operations: " + json.dumps(failed_ops)
                                  + ". Results: " + json.dumps(merged_results)
                                  + ". Successful operations are already present; do not repeat them.")
                    messages = [{"role": "user", "content": _initial_prompt(session.scene, correction, lookup_context, module)}]
                    continue
                if pending_generation:
                    failures = [r for r in merged_results if r["status"] != "ok"]
                    if failures:
                        failed_ids = {r["op_id"] for r in failures}
                        failed_ops = [op for op in operations if op["op_id"] in failed_ids]
                        correction = ("Correct only these failed catalog edits: " + json.dumps(failed_ops)
                                      + ". Results: " + json.dumps(failures)
                                      + ". Other edits are already completed or waiting for generation approval. Do not repeat them.")
                        messages = [{"role": "user", "content": _initial_prompt(session.scene, correction, lookup_context, module)}]
                        continue
                    closing = reply_text
                    if valid_ops and not closing:
                        closing = await self._closing_sentence(messages, response, batch_id, tool_uses,
                                                               merged_results, held, execution["scene"], turn)
                    return await publish_offer(closing)
                messages.append({"role": "assistant", "content": response.content})
                messages.append({
                    "role": "user",
                    "content": _tool_results(
                        batch_id, tool_uses,
                        {"results": merged_results, "scene": execution["scene"]},
                    ),
                })

            if pending_generation:
                return await publish_offer()
            await send_json(_status("done", "Stopped after reaching the planning turn limit"))
            return self._finish_turn(turn, "turn_limit")
        except Exception as error:
            logger.exception("Planning failed for utterance %s", utterance_id)
            await send_json(_status("error", str(error) if isinstance(error, PlannerProviderError) else "Planning failed. Please try your request again."))
            return self._finish_turn(turn, "error", str(error))

    async def _closing_sentence(self, messages: list, response, batch_id: str, tool_uses: list,
                                results: list, held: list[int], scene: dict, turn: TurnTelemetry) -> str:
        """One extra model turn before a generation offer, so the user still hears
        what was built and which requested kinds the library lacks. Tool calls in
        the reply are ignored; a failed call falls back to the plain offer."""
        held_results = [{"op_id": f"{batch_id}_{index}", "status": "ok",
                         "message": "Held for the user's generation approval. Do not propose it again."} for index in held]
        content = _tool_results(batch_id, tool_uses, {"results": list(results) + held_results, "scene": scene})
        content.append({"type": "text", "text": "Reply with one short closing sentence for the user. Name only the "
                        "kinds of objects actually placed above, then every kind the user asked for that was not placed, "
                        "such as houses missing from the library. Do not call the result complete if something is missing. "
                        "Do not call tools."})
        started = time.monotonic()
        try:
            reply = await self._create_message(messages + [{"role": "assistant", "content": response.content},
                                                           {"role": "user", "content": content}])
        except Exception:
            logger.exception("Closing sentence before a generation offer failed")
            return ""
        turn.add_llm_call((time.monotonic() - started) * 1000, getattr(reply, "usage", None))
        return " ".join(b.text for b in reply.content if b.type == "text").strip()

    def _finish_turn(self, turn: TurnTelemetry, outcome: str, message: str | None = None) -> dict:
        record = turn.finish(outcome, message)
        self._telemetry.write(record)
        return record


_status = status_update


def planner_scene(scene: dict | None) -> dict | None:
    """Lossy planner view: populated groups become one summary each.

    A village is hundreds of objects; listing every member would make each later
    turn slow and expensive. Members near the user and the selected object stay
    listed so "this tree" and nearby edits still resolve to real ids.
    """
    if scene is None:
        return None
    user = (scene.get("user") or {}).get("position") or [0.0, 0.0, 0.0]
    selected = scene.get("selected_object_id")
    summaries: dict[str, dict] = {}
    view = dict(scene)
    for key in ("objects", "agents"):
        if key not in scene:
            continue
        kept = []
        for entry in scene.get(key) or []:
            group = entry.get("group_id")
            position = entry.get("position") or [0.0, 0.0, 0.0]
            near = math.hypot(position[0] - user[0], position[2] - user[2]) <= NEARBY_MEMBER_METERS
            if group:
                summary = summaries.setdefault(group, {"group_id": group, "count": 0, "categories": {}, "_points": []})
                summary["count"] += 1
                summary["categories"][entry.get("category")] = summary["categories"].get(entry.get("category"), 0) + 1
                summary["_points"].append(position)
            if not group or near or entry.get("id") == selected:
                kept.append(entry)
        view[key] = kept
    groups = []
    for summary in summaries.values():
        points = summary.pop("_points")
        cx = sum(p[0] for p in points) / len(points)
        cz = sum(p[2] for p in points) / len(points)
        summary["center"] = [round(cx, 1), 0.0, round(cz, 1)]
        summary["radius"] = round(max(math.hypot(p[0] - cx, p[2] - cz) for p in points), 1)
        groups.append(summary)
    if groups:
        view["groups"] = groups
        view["note"] = ("Populated group members are summarized in groups; only members within "
                        f"{NEARBY_MEMBER_METERS:g} m of the user or the selected object are listed in objects.")
    return view


def _initial_prompt(scene: dict | None, utterance: str, lookup_context: str = "", module: str = "catalog") -> str:
    scene_json = (
        json.dumps(planner_scene(scene)) if scene is not None
        else "(no snapshot received yet, assume an empty scene)"
    )
    block = f"{lookup_context}\n\n" if lookup_context else ""
    online_step = ("first call search_online_library and add a fitting result with its online:// asset_uri and a realistic "
                   "height, without asking; a descriptive detail such as a colour or age is not a reason to skip it. Only if "
                   "no result fits, " if online_library.available() else "")
    return (
        f"Current scene snapshot:\n{scene_json}\n\n"
        "If selected_object_id is set, it is the highlighted object captured when speech began. "
        "Use it for all edits to existing objects, including 'this' and 'it'. Do not choose another object. "
        "New objects and environment changes remain allowed.\n\n"
        f"{block}"
        f"Input module: {module}. "
        + ("Generation is already authorized; do not call enable_generation again. "
           "For each new or replaced object use gen:// with a complete object description. "
           "Move, rotate, scale and property edits still use their normal tools. "
           if module == "generate" else
           "An explicit request to generate a new object, such as 'generate a tree', already authorizes generation. "
           "Call enable_generation alone first, without offer_id, then add or replace with gen:// and a complete "
           "object description. Do not ask for another confirmation or use a library object for that request. "
           "For acceptance of the current offer, call enable_generation alone with its exact offer_id. "
           "For other requests, use catalog objects when they represent the requested thing. If the catalog "
           f"lacks it, {online_step}propose add or replace with gen://; only these unapproved proposals wait for confirmation. "
           if module == "auto" else
           "Use catalog objects when they represent the requested thing. If the catalog lacks it, "
           f"{online_step}propose add or replace with gen:// and its complete description. Do not substitute an unrelated "
           "object such as a rock for a telescope. The service will hold those proposals for explicit approval. ")
        + "A gen:// execution result confirms a placeholder only. Never claim the finished object is ready; "
        "Unity reports the actual generation outcome later.\n\n"
        f'The user said: "{utterance}"\n\n'
        "For a generation status question, use get_generation_status and explain the result. "
        "If the user asks to cancel, stop, or abort the active generation, use cancel_generation with scene.generation.object_id. "
        "This applies regardless of selection. If there is no active generation, say so. If cancellation fails, explain the result and stop. "
        "For requested scene changes, use the scene operation tools."
    )


def _tool_results(batch_id: str, tool_uses: list, execution: dict) -> list:
    results_by_op = {r["op_id"]: r for r in execution.get("results", [])}
    content = []
    for index, tool_use in enumerate(tool_uses):
        result = results_by_op.get(
            f"{batch_id}_{index}", {"status": "error", "error": "no result reported"}
        )
        content.append(
            {
                "type": "tool_result",
                "tool_use_id": tool_use.id,
                "is_error": result.get("status") != "ok",
                "content": json.dumps(
                    {"status": result.get("status"), "error": result.get("error")}
                    | ({"message": result["message"]} if result.get("message") else {})
                ),
            }
        )
    content.append(
        {
            "type": "text",
            "text": "Scene after execution:\n" + json.dumps(planner_scene(execution.get("scene"))),
        }
    )
    return content
