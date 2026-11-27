import json
from unittest.mock import AsyncMock, patch

from fastapi.testclient import TestClient

from scene_agent.codex_session import CodexSessionError
from scene_agent.main import app


def test_codex_session_applies_validated_operations_and_uses_execution_result(monkeypatch):
    monkeypatch.delenv("OPENAI_API_KEY", raising=False)
    responses = [
        json.dumps({"reply": "", "calls": [
            {"name": "remove", "arguments_json": '{"id":"rock_1"}'},
        ]}),
        json.dumps({"reply": "Removed the rock.", "calls": []}),
    ]
    with patch("scene_agent.codex_llm.run_codex", new=AsyncMock(side_effect=responses)) as run:
        with TestClient(app) as client, client.websocket_connect(
            "/ws?backend=codex&model=gpt-6.2-astra&effort=high"
        ) as socket:
            socket.send_json({"type": "scene_snapshot", "scene": {"objects": [
                {"id": "rock_1", "category": "rock.boulder"},
            ]}})
            socket.send_json({"type": "user_utterance", "utterance_id": "u_codex", "text": "Remove rock_1."})
            assert socket.receive_json()["state"] == "processing"
            assert socket.receive_json()["state"] == "executing"
            batch = socket.receive_json()
            operation, = batch["operations"]
            assert operation["op"] == "remove" and operation["params"] == {"id": "rock_1"}
            socket.send_json({"type": "execution_result", "batch_id": batch["batch_id"], "results": [
                {"op_id": operation["op_id"], "status": "ok"},
            ], "scene": {"objects": []}})
            result = socket.receive_json()
            assert result["state"] == "done" and result["message"] == "Removed the rock."
        assert run.await_count == 2
        first, second = [call.kwargs for call in run.await_args_list]
        assert first["model"] == "gpt-6.2-astra" and first["effort"] == "high"
        history = json.loads(second["prompt"].rsplit("\n\nConversation history:\n", 1)[1])
        call, = next(message["tool_calls"] for message in history if "tool_calls" in message)
        result = next(message for message in history if message["role"] == "tool")
        assert result["tool_call_id"] == call["id"]
        assert json.loads(result["content"])["status"] == "ok"


def test_codex_sign_in_failure_is_reported_without_applying_operations():
    with patch("scene_agent.codex_llm.run_codex", new=AsyncMock(
        side_effect=CodexSessionError("Run codex login.", 503)
    )):
        with TestClient(app) as client, client.websocket_connect("/ws?backend=codex") as socket:
            socket.send_json({"type": "user_utterance", "utterance_id": "u_codex", "text": "Add a rock."})
            assert socket.receive_json()["state"] == "processing"
            error = socket.receive_json()
            assert error["state"] == "error" and error["message"] == "Run codex login."
