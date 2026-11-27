import asyncio
from unittest.mock import AsyncMock, patch

import httpx
import pytest
from fastapi.testclient import TestClient
from scene_agent import transcribe
from scene_agent.main import app


def test_recorded_speech_uses_cheap_model_without_live(monkeypatch):
    monkeypatch.setenv("OPENAI_API_KEY", "test-key")
    monkeypatch.delenv("OPENAI_TRANSCRIBE_MODEL", raising=False)
    api = AsyncMock()
    api.post.return_value = httpx.Response(200, json={"text": "add a tree"})
    with patch.object(transcribe.httpx, "AsyncClient") as factory:
        factory.return_value.__aenter__.return_value = api
        assert asyncio.run(transcribe.transcribe_wav(b"wav fixture")) == "add a tree"
    assert api.post.call_args.args == (transcribe.API_URL,)
    assert api.post.call_args.kwargs["data"]["model"] == "gpt-4o-mini-transcribe"
    assert api.post.call_count == 1


@pytest.mark.parametrize("text", ["  add a tree  ", "Platziere hier einen Baum.", ""])
def test_transcription_response_and_wav_upload(monkeypatch, text):
    monkeypatch.setenv("OPENAI_API_KEY", "test-key")
    monkeypatch.setenv("OPENAI_TRANSCRIBE_MODEL", "test-transcribe-model")
    monkeypatch.setenv("OPENAI_TRANSCRIBE_LANGUAGE", "de")
    api = AsyncMock()
    api.post.return_value = httpx.Response(200, json={"text": text})
    with patch.object(transcribe.httpx, "AsyncClient") as factory:
        factory.return_value.__aenter__.return_value = api
        with TestClient(app) as client:
            response = client.post("/transcribe", content=b"wav fixture", headers={"Content-Type": "audio/wav"})
    assert response.status_code == 200
    assert response.json() == {"text": text.strip()}
    request = api.post.call_args.kwargs
    assert request["files"] == {"file": ("utterance.wav", b"wav fixture", "audio/wav")}
    assert request["data"] == {"model": "test-transcribe-model", "response_format": "json", "language": "de"}
    assert request["headers"] == {"Authorization": "Bearer test-key"}


@pytest.mark.parametrize("status", [400, 401, 403, 429, 500, 503])
def test_upstream_failure_reaches_client_without_a_transcript(monkeypatch, status):
    monkeypatch.setenv("OPENAI_API_KEY", "test-key")
    api = AsyncMock()
    api.post.return_value = httpx.Response(status, json={"error": {"message": "fixture provider failure"}})
    with patch.object(transcribe.httpx, "AsyncClient") as factory:
        factory.return_value.__aenter__.return_value = api
        with TestClient(app) as client:
            response = client.post("/transcribe", content=b"wav fixture")
    assert response.status_code == 200
    assert response.json()["text"] == ""
    assert f"OpenAI returned {status}" in response.json()["error"]
    assert "fixture provider failure" in response.json()["error"]
    assert api.post.call_count == 1


@pytest.mark.parametrize("error", [httpx.ConnectError("connection refused"), httpx.ReadTimeout("timed out")])
def test_upstream_transport_failure_completes_request(monkeypatch, error):
    monkeypatch.setenv("OPENAI_API_KEY", "test-key")
    api = AsyncMock()
    api.post.side_effect = error
    with patch.object(transcribe.httpx, "AsyncClient") as factory:
        factory.return_value.__aenter__.return_value = api
        with TestClient(app) as client:
            response = client.post("/transcribe", content=b"wav fixture")
    assert response.status_code == 200
    assert response.json()["text"] == ""
    assert "could not reach OpenAI" in response.json()["error"]


@pytest.mark.parametrize("missing_key", [True, False])
def test_missing_credentials_and_empty_audio_do_not_call_provider(monkeypatch, missing_key):
    if missing_key:
        monkeypatch.delenv("OPENAI_API_KEY", raising=False)
    else:
        monkeypatch.setenv("OPENAI_API_KEY", "test-key")
    with patch.object(transcribe.httpx, "AsyncClient") as factory:
        with TestClient(app) as client:
            response = client.post("/transcribe", content=b"wav fixture" if missing_key else b"")
    assert response.json()["text"] == ""
    assert ("OPENAI_API_KEY" if missing_key else "no audio received") in response.json()["error"]
    factory.assert_not_called()
