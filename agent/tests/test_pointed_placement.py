import asyncio

import pytest

from scene_agent.protocol import SceneGraph
from scene_agent.validate import validate_operations
from test_generation_handoff import Harness, tool


@pytest.mark.parametrize("op, params, valid", [
    ("add", {"id": "pine_1", "category": "tree.pine", "destination": "point"}, True),
    ("add", {"id": "pine_1", "category": "tree.pine", "position": [3, 0, 7]}, True),
    ("add", {"id": "pine_1", "category": "tree.pine"}, False),
    ("add", {"id": "pine_1", "category": "tree.pine", "position": [3, 0, 7], "destination": "point"}, False),
    ("teleport", {"destination": "point"}, True),
    ("teleport", {"position": [4, 0, 2]}, True),
    ("teleport", {}, False),
    ("teleport", {"position": [float("nan"), 0, 2]}, False),
    ("teleport", {"destination": "elsewhere"}, False),
])
def test_pointed_operations_need_exactly_one_destination(op, params, valid):
    operations, errors, _ = validate_operations([{"op_id": op + "_1", "op": op, "params": params}], [])
    assert bool(operations) == valid and bool(errors) != valid


def test_pointed_add_reaches_unity_without_invented_coordinates():
    h = Harness([tool("add", id="pine_1", category="tree.pine", destination="point")])
    h.session.scene = {"objects": []}
    asyncio.run(h.planner.handle_utterance(h.session, "place_1", "put a tree there", h.send, h.execute))
    assert h.batches[0][0]["params"] == {"id": "pine_1", "category": "tree.pine", "destination": "point"}


def test_failed_pointed_add_ends_turn_without_a_guessed_position():
    h = Harness([tool("add", id="pine_1", category="tree.pine", destination="point")],
                [tool("add", id="pine_1", category="tree.pine", position=[1, 0, 1])])
    h.session.scene = {"objects": []}

    async def fail(batch_id, utterance_id, operations):
        h.batches.append(operations)
        return {"results": [{"op_id": operations[0]["op_id"], "status": "error", "error": "Destination timed out."}],
                "scene": h.session.scene}

    asyncio.run(h.planner.handle_utterance(h.session, "place_1", "put a tree there", h.send, fail))
    assert len(h.batches) == 1
    assert h.sent[-1]["state"] == "error"


def test_snapshot_no_longer_carries_a_recorded_point():
    assert "pointed_position" not in SceneGraph.model_fields
    # Older clients that still send the field are accepted and the value is ignored.
    assert "pointed_position" not in SceneGraph(pointed_position=[3, 0, 7]).model_dump()
