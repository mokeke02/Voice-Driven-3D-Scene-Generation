import asyncio

import pytest

from scene_agent.protocol import MoveParams
from scene_agent.validate import validate_operations
from test_generation_handoff import Harness, tool


@pytest.mark.parametrize("params, valid", [
    ({"id": "rock_1", "destination": "point"}, True),
    ({"id": "rock_1", "position": [2, 0, 3]}, True),
    ({"id": "rock_1"}, False),
    ({"id": "rock_1", "position": [2, 0, 3], "destination": "point"}, False),
    ({"id": "rock_1", "destination": "somewhere"}, False),
    ({"id": "rock_1", "position": [float("nan"), 0, 3]}, False),
    ({"id": "rock_1", "position": [0, float("inf"), 3]}, False),
    ({"id": "rock_1", "position": [True, 0, 3]}, False),
    ({"id": "rock_1", "position": [0, 3]}, False),
])
def test_move_requires_exactly_one_valid_destination(params, valid):
    operations, errors, _ = validate_operations([{"op_id": "move_1", "op": "move", "params": params}], [])
    assert bool(operations) == valid
    assert bool(errors) != valid


def test_pointed_move_reaches_executor_without_invented_coordinates():
    h = Harness([tool("move", id="rock_1", destination="point")])
    h.session.scene = {"selected_object_id": "rock_1", "objects": [{"id": "rock_1"}]}
    h.run("point_1")
    assert h.batches[0][0]["params"] == {"id": "rock_1", "destination": "point"}
    assert h.sent[-1]["state"] == "done"


@pytest.mark.parametrize("reason", ["Move cancelled. Object unchanged.", "Destination timed out.", "collision with rock_2"])
def test_failed_pointed_move_ends_turn_without_retry_or_substitute(reason):
    h = Harness([tool("move", id="rock_1", destination="point")],
                [tool("move", id="rock_1", position=[1, 0, 1])])
    h.session.scene = {"selected_object_id": "rock_1", "objects": [{"id": "rock_1"}]}

    async def fail(batch_id, utterance_id, operations):
        h.batches.append(operations)
        return {"results": [{"op_id": operations[0]["op_id"], "status": "error", "error": reason}], "scene": h.session.scene}

    asyncio.run(h.planner.handle_utterance(h.session, "point_1", "move this there", h.send, fail))
    assert len(h.batches) == 1
    assert len(h.responses) == 1
    assert h.sent[-1]["state"] == "error"
    assert h.sent[-1]["message"] == reason


def test_pointed_move_cannot_change_another_selected_object():
    h = Harness([tool("move", id="rock_2", destination="point")])
    h.session.scene = {"selected_object_id": "rock_1", "objects": [{"id": "rock_1"}, {"id": "rock_2"}]}
    h.run("point_1")
    assert not h.batches


def test_python_move_fields_match_tool_contract():
    from scene_agent.tools import TOOLS
    schema = next(t["input_schema"] for t in TOOLS if t["name"] == "move")
    assert set(MoveParams.model_fields) == set(schema["properties"])
