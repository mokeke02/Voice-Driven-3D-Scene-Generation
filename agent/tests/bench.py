"""Backend bench (issue #26, N4): 20 fixed utterances against a fixed snapshot.

Runs the planner in-process (no WebSocket, no Unity) with a scripted executor
that mirrors Unity's category resolution, and reports per-backend: tool-call
rate, operations planned, schema-invalid rate, unknown-category rate, snap
count, and planning latency (mean and p90).

Usage:
    python tests/bench.py --backend openai|fake [--mode storytelling]

Ten utterances are explicit commands, ten are in the storytelling register per
A6, drawn from the study task scripts. Run from agent/ with the venv active and
the backend's key or server available (fake needs nothing, this is what CI can
smoke).
"""

from __future__ import annotations

import argparse
import asyncio
import json
import statistics
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))

from scene_agent.planner import ScenePlanner  # noqa: E402

# Mirrors the nature pack authored from the Stylized Nature MegaKit. Keep in
# sync with Assets/NaturePack.asset when categories change.
CATEGORIES = [
    "tree.pine", "tree.leafy", "tree.twisted", "tree.dead",
    "plant.bush", "plant.bush.flowering", "plant.clover", "plant.fern",
    "plant.small", "plant.big",
    "grass.patch", "grass.tall", "grass.wispy",
    "flower.group", "flower.single", "flower.petal",
    "mushroom.common", "mushroom.laetiporus",
    "rock.boulder", "rock.pebble.round", "rock.pebble.square",
    "rock.path.round", "rock.path.square",
]

CATALOG = {
    "version": "bench",
    "packs": [{
        "id": "nature",
        "description": "outdoor natural environments",
        "categories": CATEGORIES,
    }],
}

SNAPSHOT = {
    "scene_id": "bench",
    "skybox": {"prompt": None},
    "lighting": {"time_of_day": "day", "intensity": 1.0},
    "objects": [
        {"id": "rock_1", "category": "rock.boulder", "asset_uri": "lib://nature/boulder_01",
         "position": [2.0, 0.0, 3.0], "rotation_y": 0, "scale": 1.0, "properties": {}},
        {"id": "pine_1", "category": "tree.pine", "asset_uri": "lib://nature/pine_01",
         "position": [-3.0, 0.0, 4.0], "rotation_y": 0, "scale": 1.0, "properties": {}},
    ],
    "agents": [],
    "user": {"position": [0.0, 0.0, 0.0], "forward": [0.0, 0.0, 1.0],
             "right": [1.0, 0.0, 0.0], "yaw": 0.0},
}

EXPLICIT_UTTERANCES = [
    "Add a pine tree in front of me",
    "Put three small rocks to my left",
    "Add a bush next to the rock",
    "Make the pine tree bigger",
    "Move the rock behind me",
    "Remove the rock",
    "Add a campfire between the trees",
    "Turn the lighting to dusk and dim it a little",
    "Make the sky a clear night full of stars",
    "Replace the rock with a mushroom",
]

STORY_UTTERANCES = [
    "In front of me there was a tall pine",
    "On my left there was a small mushroom",
    "Behind me the grass grew tall",
    "There were two twisted trees to my right",
    "A dead tree stood far away in front of me",
    "The clearing was scattered with pebbles",
    "Flowers bloomed all around me",
    "It was dusk and the light was fading",
    "A fern hid between the rocks",
    "The sky turned into a starry night",
]


class BenchSession:
    """Stands in for main.py's Session: scene mirror plus catalog."""

    def __init__(self):
        self.scene = json.loads(json.dumps(SNAPSHOT))
        self.catalog = CATALOG
        self.batch_counter = 0


def _unity_resolves(category: str) -> bool:
    """Mirror of AssetCatalog.Resolve: exact, parent walk, then child fallback."""
    current = category
    while current:
        if current in CATEGORIES:
            return True
        dot = current.rfind(".")
        current = current[:dot] if dot > 0 else ""
    return any(c.startswith(category + ".") for c in CATEGORIES)


def _make_execute_batch(session: BenchSession):
    async def execute_batch(batch_id: str, utterance_id: str, operations: list) -> dict:
        results = []
        for op in operations:
            params = op["params"]
            error = None
            if op["op"] in ("add", "replace"):
                uri = str(params.get("asset_uri") or "")
                if not uri.startswith("gen://") and not _unity_resolves(params["category"]):
                    error = f"unknown category '{params['category']}'"
            if op["op"] in ("remove", "move", "rotate", "scale", "replace", "set_property"):
                known = {o["id"] for o in session.scene["objects"]}
                if error is None and params.get("id") not in known and op["op"] != "add":
                    error = f"unknown id '{params.get('id')}'"
            if error is None and op["op"] == "add":
                entry = {"id": params["id"], "category": params["category"],
                         "asset_uri": params.get("asset_uri"),
                         "position": params["position"],
                         "rotation_y": params.get("rotation_y", 0),
                         "scale": params.get("scale", 1.0), "properties": {}}
                session.scene["objects"].append(entry)
            if error is None and op["op"] == "remove":
                session.scene["objects"] = [
                    o for o in session.scene["objects"] if o["id"] != params["id"]]
            results.append({"op_id": op["op_id"], "status": "error" if error else "ok",
                            "error": error})
        return {"results": results, "scene": session.scene}
    return execute_batch


async def _silent_send(_payload: dict) -> None:
    pass


def _percentile(values: list[float], q: float) -> float:
    if not values:
        return 0.0
    ordered = sorted(values)
    return ordered[min(len(ordered) - 1, max(0, round(q * (len(ordered) - 1))))]


async def run_bench(backend: str, mode: str, pause: float, model: str | None = None) -> None:
    utterances = EXPLICIT_UTTERANCES + STORY_UTTERANCES
    records = []
    started = time.monotonic()

    for index, text in enumerate(utterances, start=1):
        if pause > 0 and index > 1:
            await asyncio.sleep(pause)
        # Fresh planner and scene per utterance: no cross-utterance contamination.
        planner = ScenePlanner(backend, mode, model)
        session = BenchSession()
        record = await planner.handle_utterance(
            session, f"u_{index}", text, _silent_send, _make_execute_batch(session))
        records.append(record)
        print(f"  [{index:>2}/20] {record['outcome']:<10} calls={record['llm_calls']} "
              f"ops={record['ops_planned']} err={record['ops_error']} "
              f"dropped={record['ops_dropped_invalid']}  {text!r}")

    call_ms = [ms for r in records for ms in r["llm_call_ms"]]
    ops_planned = sum(r["ops_planned"] for r in records)
    ops_error = sum(r["ops_error"] for r in records)
    dropped = sum(r["ops_dropped_invalid"] for r in records)
    unknown = sum(1 for r in records for e in r["error_reasons"] if "unknown category" in e)
    snaps = sum(len(r["snaps"]) for r in records)
    tool_call_turns = sum(1 for r in records if r["ops_planned"] > 0)

    print()
    print(f"backend={backend} mode={mode} model={records[0]['model']} "
          f"wall={time.monotonic() - started:.1f}s")
    print(f"| metric | value |")
    print(f"|---|---|")
    print(f"| turns with tool calls | {tool_call_turns}/20 |")
    print(f"| turns ended done | {sum(1 for r in records if r['outcome'] == 'done')}/20 |")
    print(f"| operations planned | {ops_planned} |")
    print(f"| schema-invalid (dropped) | {dropped} "
          f"({dropped / max(1, ops_planned):.1%}) |")
    # ops_error counts the merged results, which include the synthetic errors
    # for dropped operations, so subtract those to isolate executor rejections.
    print(f"| rejected by executor | {max(0, ops_error - dropped)} |")
    print(f"| unknown-category errors | {unknown} "
          f"({unknown / max(1, ops_planned):.1%}) |")
    print(f"| category snaps applied | {snaps} |")
    print(f"| planning call mean | {statistics.mean(call_ms):.0f} ms |" if call_ms else "")
    print(f"| planning call p90 | {_percentile(call_ms, 0.9):.0f} ms |" if call_ms else "")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--backend", default="openai", choices=["openai", "fake"])
    parser.add_argument("--model", help="Planner model ID; overrides the backend default")
    parser.add_argument("--mode", default="storytelling",
                        choices=["interior_design", "storytelling"])
    parser.add_argument("--pause", type=float, default=0.0,
                        help="seconds between utterances, if needed for API rate limits")
    args = parser.parse_args()
    asyncio.run(run_bench(args.backend, args.mode, args.pause, args.model))


if __name__ == "__main__":
    main()
