from unittest.mock import AsyncMock, Mock

from fastapi.testclient import TestClient

from scene_agent import images, transcribe
from scene_agent.main import app
from scene_agent.planner_adapter import PlannerReply, ReplyText
from scene_agent.planner_providers import PLANNERS, PlannerProvider


def test_provider_discovery_uses_default_without_constructing_an_adapter(monkeypatch):
    monkeypatch.delenv("OPENAI_API_KEY", raising=False)
    monkeypatch.setenv("AGENT_BACKEND", "codex")
    monkeypatch.setenv("AGENT_MODEL", "gpt-6.2-astra")
    monkeypatch.setenv("AGENT_EFFORT", "high")

    with TestClient(app) as client:
        choices = client.get("/providers").json()
        assert choices["planner_default"] == {"provider": "codex", "model": "gpt-6.2-astra", "effort": "high"}
        assert [entry["id"] for entry in choices["planners"]] == ["openai", "codex"]
        assert [entry["id"] for entry in choices["image_sources"]] == ["gpt-image-2.5-sunburst", "gpt-image-2.5-flare", "codex"]
        monkeypatch.setenv("AGENT_BACKEND", "openai")
        monkeypatch.setenv("AGENT_MODEL", "custom-model")
        choices = client.get("/providers").json()
        assert choices["planner_default"]["model"] == "custom-model"
        assert choices["planners"][0]["models"][-1] == {"id": "custom-model", "label": "custom-model"}
        monkeypatch.setenv("AGENT_BACKEND", "fake")
        assert client.get("/providers").json()["planner_default"] is None


def test_registrations_are_enough_to_add_named_options(monkeypatch):
    model = Mock(create=AsyncMock(return_value=PlannerReply([ReplyText("Ready.")])))
    create_planner = Mock(return_value=model)
    monkeypatch.setenv("AGENT_BACKEND", "test-planner")
    monkeypatch.delenv("AGENT_MODEL", raising=False)
    monkeypatch.setenv("AGENT_EFFORT", "fast")
    monkeypatch.setitem(PLANNERS, "test-planner", PlannerProvider("Test planner", {"model": "Model"},
                                                                create_planner, {"fast": "Fast"}))
    generate = AsyncMock(return_value=images.PNG + b"fixture")
    monkeypatch.setitem(images.IMAGE_SOURCES, "test-image", images.ImageSource(
        "Test image", "Test provider", generate, lambda: (True, "Ready"), supports_reference_edit=False,
    ))
    capture = AsyncMock(return_value="add a tree")
    monkeypatch.setenv("TRANSCRIBER_PROVIDER", "test-speech")
    monkeypatch.setenv("TRANSCRIBER_MODEL", "test-model")
    monkeypatch.setenv("TRANSCRIBER_LANGUAGE", "de")
    monkeypatch.setitem(transcribe.TRANSCRIBERS, "test-speech", capture)

    with TestClient(app) as client:
        choices = client.get("/providers").json()
        assert choices["planners"][-1]["id"] == "test-planner"
        assert choices["image_sources"][-1] == {"id": "test-image", "label": "Test image", "supports_reference_edit": False}
        create_planner.assert_not_called()

        with client.websocket_connect("/ws?backend=test-planner&model=model&effort=fast") as socket:
            socket.send_json({"type": "user_utterance", "utterance_id": "u1", "text": "add a tree"})
            assert socket.receive_json()["state"] == "processing"
            assert socket.receive_json()["message"] == "Ready."
        create_planner.assert_called_once_with("model", "fast")

        response = client.get("/images/health", params={"image_model": "test-image"})
        assert response.json()["models"] == ["test-image"]
        image_request = {"image_model": "test-image", "prompt": "tree"}
        assert client.post("/images/generate", json={**image_request, "image_base64": "reference"}).status_code == 400
        generate.assert_not_called()
        assert client.post("/images/generate", json=image_request).content == images.PNG + b"fixture"

        assert client.post("/transcribe", content=b"wav fixture").json() == {"text": "add a tree"}
        capture.assert_awaited_once_with(b"wav fixture", "test-model", "de")
