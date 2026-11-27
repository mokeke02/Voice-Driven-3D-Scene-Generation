"""FastAPI WebSocket endpoint for the scene agent service.

Run with:  uvicorn scene_agent.main:app --host 0.0.0.0 --port 8765
"""

import asyncio
import json
import logging

from fastapi import FastAPI, Request, Response, WebSocket, WebSocketDisconnect
from fastapi.responses import JSONResponse
from pydantic import ValidationError

from .planner import EXECUTION_TIMEOUT_SECONDS, ScenePlanner
from .planner_providers import planner_choices, planner_default
from .images import image_choices, router as image_router
from .live_voice import router as voice_router
from .online_library import router as online_router
from .transcribe import TranscriptionError, transcribe_wav
from .protocol import (
    ExecutionResultMessage,
    SceneSnapshotMessage,
    UserUtteranceMessage,
    SessionOptions,
    operation_batch,
)

logging.basicConfig(level=logging.INFO, format="%(asctime)s %(name)s %(levelname)s %(message)s")
logger = logging.getLogger(__name__)

app = FastAPI(title="scene-agent")
app.include_router(image_router)
app.include_router(voice_router)
app.include_router(online_router)


@app.get("/providers")
def providers() -> dict:
    default = planner_default()
    return {"planners": planner_choices(default), "planner_default": default,
            "image_sources": image_choices()}


@app.post("/transcribe")
async def transcribe(request: Request) -> Response:
    """Speech to text for the Unity client.

    Unity posts a WAV body here and gets back {"text": ...}. It is a plain HTTP
    endpoint rather than a WebSocket message because audio is binary and would
    otherwise need base64, and because keeping it off the wire means the scene
    protocol in the research repository's resources/app-docs/protocol.md does not change at all.

    Provider credentials stay on the agent computer.
    """
    audio = await request.body()
    try:
        text = await transcribe_wav(audio)
    except TranscriptionError as error:
        logger.warning("Transcription failed: %s", error)
        # 200 with an error field: Unity shows the reason on the wrist instead of
        # a bare HTTP failure, and the turn ends cleanly.
        return JSONResponse({"text": "", "error": str(error)})
    return JSONResponse({"text": text})


class Session:
    """Per-connection state."""

    def __init__(self):
        self.scene: dict | None = None
        self.catalog: dict | None = None
        self.batch_counter = 0
        self.pending_results: dict[str, asyncio.Future] = {}
        self.tasks: set[asyncio.Task] = set()
        self.generation_offer = None
        # Online model ids the planner has seen in search results this connection.
        self.online_ids: set[str] = set()
        # One turn at a time. Speaking again while a turn is still planning used
        # to start a second turn against the pre-execution scene, which proposed
        # ids that already existed ("duplicate id 'tree_1'") and burned turns on
        # a stale snapshot. A queued utterance waits, then plans against the
        # scene the previous turn actually produced.
        self.turn_lock = asyncio.Lock()


@app.websocket("/ws")
async def websocket_endpoint(
    websocket: WebSocket, backend: str | None = None, mode: str | None = None, model: str | None = None,
    effort: str | None = None,
):
    await websocket.accept()
    logger.info(
        "Unity client connected (backend=%s, mode=%s)",
        backend or "from AGENT_BACKEND",
        mode or "default",
    )
    session = Session()
    try:
        options = SessionOptions(backend=backend, mode=mode, model=model, effort=effort)
        planner = ScenePlanner(options.backend, options.mode, options.model, effort=options.effort)
    except (RuntimeError, ValidationError) as error:
        # Unknown backend or mode requested in the query string. Report it on the
        # wire so the client can show it, then close.
        message = "Invalid planner provider, model, effort or use case. Check Settings." if isinstance(error, ValidationError) else str(error)
        logger.error("Rejecting connection: %s", message)
        await websocket.send_text(
            json.dumps({"type": "status_update", "state": "error", "message": message})
        )
        await websocket.close()
        return

    send_lock = asyncio.Lock()

    async def send_json(payload: dict) -> None:
        async with send_lock:
            await websocket.send_text(json.dumps(payload))

    async def execute_batch(batch_id: str, utterance_id: str, operations: list) -> dict | None:
        future: asyncio.Future = asyncio.get_running_loop().create_future()
        session.pending_results[batch_id] = future
        await send_json(operation_batch(batch_id, utterance_id, operations))
        try:
            return await asyncio.wait_for(future, timeout=EXECUTION_TIMEOUT_SECONDS)
        except asyncio.TimeoutError:
            logger.warning("Timed out waiting for execution_result of %s", batch_id)
            return None
        finally:
            session.pending_results.pop(batch_id, None)

    try:
        while True:
            raw = await websocket.receive_text()
            try:
                data = json.loads(raw)
            except json.JSONDecodeError:
                logger.warning("Ignoring malformed JSON")
                continue

            message_type = data.get("type")
            try:
                if message_type == "scene_snapshot":
                    parsed = SceneSnapshotMessage.model_validate(data)
                    session.scene = parsed.scene.model_dump()
                    if parsed.catalog is not None:
                        session.catalog = parsed.catalog.model_dump()
                        logger.info(
                            "Catalog: %d categories in %d packs",
                            sum(len(p.categories) for p in parsed.catalog.packs),
                            len(parsed.catalog.packs),
                        )
                    logger.info(
                        "Snapshot: %d objects, %d agents",
                        len(parsed.scene.objects),
                        len(parsed.scene.agents),
                    )
                elif message_type == "user_utterance":
                    parsed = UserUtteranceMessage.model_validate(data)
                    logger.info("Utterance %s: %s", parsed.utterance_id, parsed.text)

                    async def run_turn(utterance: UserUtteranceMessage) -> None:
                        async with session.turn_lock:
                            await planner.handle_utterance(
                                session, utterance.utterance_id, utterance.text, send_json, execute_batch,
                                module=utterance.module, generation_offer_id=utterance.generation_offer_id,
                            )

                    task = asyncio.create_task(run_turn(parsed))
                    session.tasks.add(task)
                    task.add_done_callback(session.tasks.discard)
                elif message_type == "execution_result":
                    parsed = ExecutionResultMessage.model_validate(data)
                    future = session.pending_results.get(parsed.batch_id)
                    if future is not None and not future.done():
                        future.set_result(parsed.model_dump())
                    else:
                        logger.warning("Unexpected execution_result for %s", parsed.batch_id)
                else:
                    logger.warning("Ignoring unknown message type %r", message_type)
            except ValidationError as error:
                logger.warning("Ignoring invalid %s message: %s", message_type, error)
    except WebSocketDisconnect:
        logger.info("Unity client disconnected")
    finally:
        for task in session.tasks:
            task.cancel()


def main() -> None:
    import uvicorn

    uvicorn.run(app, host="0.0.0.0", port=8765)


if __name__ == "__main__":
    main()
