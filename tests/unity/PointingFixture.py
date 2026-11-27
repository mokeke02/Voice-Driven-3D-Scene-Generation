"""Loopback-only scripted planner for PointedPlacementSmoke. No model or GPU calls.

Every utterance becomes one library add with destination "point", as the real planner
emits for "put a tree there".
"""
from fastapi import FastAPI, WebSocket, WebSocketDisconnect

app = FastAPI()


@app.websocket("/ws")
async def scene(socket: WebSocket):
    await socket.accept()
    utterance = None
    counter = 0
    try:
        while True:
            message = await socket.receive_json()
            if message["type"] == "user_utterance":
                utterance = message["utterance_id"]
                counter += 1
                await socket.send_json(dict(type="operation_batch", batch_id=f"pointing_{counter}", utterance_id=utterance,
                    operations=[dict(op_id=f"pointing_{counter}_0", op="add",
                                     params=dict(id=f"pointing_fixture_{counter}", category="tree.pine", destination="point"))]))
            elif message["type"] == "execution_result":
                errors = [r.get("error") for r in message["results"] if r["status"] != "ok"]
                await socket.send_json(dict(type="status_update", state="error" if errors else "done", utterance_id=utterance,
                                            message=str(errors) if errors else "Placed at the confirmed ground position."))
    except WebSocketDisconnect:
        pass
