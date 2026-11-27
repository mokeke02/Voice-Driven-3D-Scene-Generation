"""Replays one scripted conversation against a running agent service and checks
every message against the research repository's resources/app-docs/protocol.md.

Usage: start the service (AGENT_BACKEND=fake for a keyless run), then
    python tests/replay_client.py
Exit code 0 means the contract holds.
"""

import asyncio
import json
import sys

import websockets

URL = "ws://127.0.0.1:8765/ws"

OPERATION_NAMES = {
    "add", "remove", "move", "rotate", "scale", "replace",
    "set_property", "set_skybox", "set_lighting", "set_environment", "populate", "cancel_generation", "teleport",
}

SNAPSHOT = {
    "scene_id": "test",
    "skybox": {"prompt": None},
    "lighting": {"time_of_day": "day", "intensity": 1.0},
    "objects": [
        {
            "id": "rock_1",
            "category": "rock.boulder",
            "asset_uri": "lib://nature/rock_01",
            "position": [1.0, 0.0, -2.0],
            "rotation_y": 0,
            "scale": 1.0,
            "properties": {},
        }
    ],
    "agents": [],
}


def check(condition: bool, description: str) -> None:
    if condition:
        print(f"  ok: {description}")
    else:
        print(f"  FAIL: {description}")
        raise AssertionError(description)


def apply_batch_to_scene(scene: dict, operations: list) -> dict:
    """Crude scene mirror: enough to send back a plausible post-execution snapshot."""
    scene = json.loads(json.dumps(scene))
    for op in operations:
        params = op["params"]
        if op["op"] == "add":
            entry = {
                "id": params["id"],
                "category": params["category"],
                "asset_uri": params.get("asset_uri"),
                "position": params["position"],
                "rotation_y": params.get("rotation_y", 0),
                "scale": params.get("scale", 1.0),
                "properties": {},
            }
            if params.get("behavior"):
                entry["behavior"] = params["behavior"]
                scene["agents"].append(entry)
            else:
                scene["objects"].append(entry)
        elif op["op"] == "remove":
            scene["objects"] = [o for o in scene["objects"] if o["id"] != params["id"]]
            scene["agents"] = [a for a in scene["agents"] if a["id"] != params["id"]]
    return scene


async def run() -> None:
    scene = SNAPSHOT
    async with websockets.connect(URL) as ws:
        print("connected, sending scene_snapshot and user_utterance")
        await ws.send(json.dumps({"type": "scene_snapshot", "scene": scene}))
        await ws.send(json.dumps({
            "type": "user_utterance",
            "utterance_id": "u_1",
            "text": "add a pine tree next to the rock",
        }))

        states_seen = []
        batches_received = 0

        while True:
            raw = await asyncio.wait_for(ws.recv(), timeout=30)
            message = json.loads(raw)
            message_type = message.get("type")
            print(f"received {message_type}: {json.dumps(message)[:120]}")

            if message_type == "status_update":
                check(message.get("state") in {"processing", "executing", "done", "error"},
                      f"status_update state '{message.get('state')}' is valid")
                check(isinstance(message.get("message"), str), "status_update has message text")
                states_seen.append(message["state"])
                if message["state"] in {"done", "error"}:
                    break

            elif message_type == "operation_batch":
                batches_received += 1
                check(isinstance(message.get("batch_id"), str) and message["batch_id"],
                      "operation_batch has batch_id")
                check(message.get("utterance_id") == "u_1",
                      "operation_batch echoes utterance_id u_1")
                operations = message.get("operations")
                check(isinstance(operations, list) and len(operations) > 0,
                      "operation_batch has operations")
                for index, op in enumerate(operations):
                    check(op.get("op_id") == f"{message['batch_id']}_{index}",
                          f"op_id follows <batch_id>_<index> ({op.get('op_id')})")
                    check(op.get("op") in OPERATION_NAMES, f"op '{op.get('op')}' is in the vocabulary")
                    check(isinstance(op.get("params"), dict), "op has params object")
                    if op["op"] == "add":
                        params = op["params"]
                        check(isinstance(params.get("id"), str), "add has id")
                        check(isinstance(params.get("category"), str), "add has category")
                        position = params.get("position")
                        check((isinstance(position, list) and len(position) == 3) != (params.get("destination") == "point"),
                              "add has an [x,y,z] position or destination 'point'")

                scene = apply_batch_to_scene(scene, operations)
                results = [{"op_id": op["op_id"], "status": "ok", "error": None}
                           for op in operations]
                await ws.send(json.dumps({
                    "type": "execution_result",
                    "batch_id": message["batch_id"],
                    "results": results,
                    "scene": scene,
                }))
                print(f"sent execution_result for {message['batch_id']}")

            else:
                check(False, f"unexpected message type '{message_type}'")

        check("processing" in states_seen, "saw a processing status")
        check(batches_received >= 1, "received at least one operation_batch")
        check(states_seen[-1] == "done", "conversation ended with state done")
        check(any(o["category"] == "tree.pine" for o in scene["objects"]),
              "final mirror scene contains the added pine")

    print("\nreplay ok: WebSocket contract holds")


if __name__ == "__main__":
    try:
        asyncio.run(run())
    except Exception as error:
        print(f"\nreplay FAILED: {error}")
        sys.exit(1)
