"""Exercise the module boundary without a model, GPU, or Unity process."""
import asyncio
from types import SimpleNamespace as NS

from scene_agent.planner import ScenePlanner


def tool(name, **params):
    return NS(type="tool_use", id=params.get("id", name) + name, name=name, input=params)


def add(id, generated=False):
    params = dict(id=id, category="rock.boulder", position=[5, 0, 5])
    if generated:
        params["asset_uri"] = "gen://brass telescope"
    return tool("add", **params)


class Harness:
    def __init__(self, *responses):
        self.planner = object.__new__(ScenePlanner)
        self.planner._backend_name = self.planner._model = "scripted"
        self.planner._effort = None
        self.planner._mode = "storytelling"
        self.planner._telemetry = NS(write=lambda record: None)
        self.responses = list(responses)
        self.planner._create_message = self.create
        self.session = NS(scene={"objects": []}, catalog=None, batch_counter=0, generation_offer=None)
        self.sent, self.batches = [], []

    async def create(self, messages):
        blocks = self.responses.pop(0) if self.responses else [NS(type="text", text="Done")]
        return NS(content=blocks)

    async def send(self, payload):
        self.sent.append(payload)

    async def execute(self, batch_id, utterance_id, ops):
        self.batches.append(ops)
        for op in ops:
            if op["op"] == "add":
                assert not any(o["id"] == op["params"]["id"] for o in self.session.scene["objects"])
                self.session.scene["objects"].append(dict(op["params"]))
        return {"results": [{"op_id": op["op_id"], "status": "ok"} for op in ops], "scene": self.session.scene}

    def run(self, id, **kwargs):
        return asyncio.run(self.planner.handle_utterance(self.session, id, "add a rock and telescope",
                                                       self.send, self.execute, **kwargs))


def test_highlighted_target_rejects_other_object_and_allows_new_object_edits():
    h = Harness([tool("remove", id="rock_2"), tool("scale", id="rock_1", scale=2),
                 add("rock_3"), tool("set_property", id="rock_3", key="color", value="#ff0000")])
    h.session.scene = {"selected_object_id": "rock_1", "objects": [{"id": "rock_1"}, {"id": "rock_2"}]}
    h.run("u_1")
    assert [(op["op"], op["params"]["id"]) for op in h.batches[0]] == [
        ("scale", "rock_1"), ("add", "rock_3"), ("set_property", "rock_3")]


def test_removed_highlight_does_not_fall_back_to_another_object():
    h = Harness([tool("remove", id="rock_2")])
    h.session.scene = {"selected_object_id": "rock_1", "objects": [{"id": "rock_2"}]}
    h.run("u_1")
    assert not h.batches
    assert h.sent[-1]["state"] == "error"


def test_generation_offer_keeps_original_highlight_after_pointer_moves():
    h = Harness([tool("replace", id="rock_1", category="rock.boulder", asset_uri="gen://brass telescope")])
    h.session.scene = {"selected_object_id": "rock_1", "objects": [{"id": "rock_1"}, {"id": "rock_2"}]}
    h.run("u_1")
    h.session.scene["selected_object_id"] = "rock_2"
    h.run("u_2", module="generate", generation_offer_id="u_1")
    assert h.batches[0][0]["params"]["id"] == "rock_1"


def test_mixed_request_waits_and_acceptance_does_not_duplicate_catalog():
    h = Harness([add("rock_1"), add("telescope_1", True),
                 tool("set_property", id="telescope_1", key="color", value="#ff0000")])
    h.run("u_1")
    assert [op["params"]["id"] for op in h.batches[0]] == ["rock_1"]
    assert h.sent[-1]["generation_offer"] == {"id": "u_1", "description": "brass telescope"}
    record = h.run("u_2", module="generate", generation_offer_id="u_1")
    assert record["llm_calls"] == 0
    assert [op["op"] for op in h.batches[1]] == ["add", "set_property"]
    assert len(h.session.scene["objects"]) == 2
    assert h.session.generation_offer is None
    h.run("u_3", module="generate", generation_offer_id="u_1")
    assert h.sent[-1]["state"] == "error"
    assert len(h.batches) == 2
    assert all("utterance_id" in status for status in h.sent)


def test_generation_only_catalog_request_sends_no_batch_until_approved():
    h = Harness([add("telescope_1", True)])
    h.run("u_1")
    assert not h.batches
    h.run("u_2", module="generate", generation_offer_id="u_1")
    assert len(h.batches) == 1


def test_approved_failure_uses_fresh_correction_context():
    h = Harness([add("rock_1"), add("telescope_1", True)])
    h.run("u_1")
    contexts = []
    async def correct(messages):
        contexts.append(list(messages))
        if len(contexts) == 1:
            return NS(content=[add("telescope_1", True)])
        return NS(content=[NS(type="text", text="Generation started")])
    h.planner._create_message = correct
    execute = h.execute
    attempts = 0
    async def reject_once(batch_id, utterance_id, ops):
        nonlocal attempts
        attempts += 1
        if attempts == 1:
            return {"results": [{"op_id": ops[0]["op_id"], "status": "error", "error": "collision"}], "scene": h.session.scene}
        return await execute(batch_id, utterance_id, ops)
    h.execute = reject_once
    h.run("u_2", module="generate", generation_offer_id="u_1")
    assert attempts == 2
    assert [m["role"] for m in contexts[0]] == ["user"]
    assert "Correct only these failed approved operations" in contexts[0][0]["content"]
    assert len(h.session.scene["objects"]) == 2
    assert h.sent[-1]["state"] == "done"


def test_new_request_invalidates_old_offer():
    h = Harness([add("telescope_1", True)], [add("rock_1")])
    h.run("u_1")
    h.run("u_2")
    h.run("u_3", module="generate", generation_offer_id="u_1")
    assert h.sent[-1]["state"] == "error"
    assert len(h.batches) == 1


def test_direct_generation_requires_generated_asset_and_corrects():
    h = Harness([add("telescope_1")], [add("telescope_1", True)])
    h.run("u_1", module="generate")
    assert len(h.batches) == 1
    assert h.batches[0][0]["params"]["asset_uri"].startswith("gen://")
    assert "generation_offer" not in h.sent[-1]


def test_mixed_request_corrects_catalog_failure_before_offering():
    h = Harness([add("rock_1"), add("telescope_1", True)], [add("rock_1")])
    execute = h.execute
    attempts = 0
    async def reject_once(batch_id, utterance_id, ops):
        nonlocal attempts
        attempts += 1
        if attempts == 1:
            return {"results": [{"op_id": ops[0]["op_id"], "status": "error", "error": "collision"}], "scene": h.session.scene}
        return await execute(batch_id, utterance_id, ops)
    h.execute = reject_once
    h.run("u_1")
    assert attempts == 2
    assert h.sent[-1]["generation_offer"]["description"] == "brass telescope"
    assert len(h.session.scene["objects"]) == 1
    h.run("u_2", module="generate", generation_offer_id="u_1")
    assert len(h.session.scene["objects"]) == 2


def test_disabled_generation_never_falls_back_silently(monkeypatch):
    monkeypatch.setenv("MODULE_2", "0")
    h = Harness([add("telescope_1", True)])
    h.run("u_1", module="generate")
    assert h.sent[-1]["state"] == "error"
    h.run("u_2")
    assert not h.batches
    assert "generation_offer" not in h.sent[-1]
    assert "disabled" in h.sent[-1]["message"]
