import base64
from pathlib import Path
import sys
from unittest.mock import patch, Mock
import httpx

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from fastapi import FastAPI
from fastapi.testclient import TestClient
from scene_agent import images

app = FastAPI()
app.include_router(images.router)
client = TestClient(app)


def test_edit_payload_and_response():
    png = images.PNG + b"fixture"
    with patch.object(images, "run_openai", return_value=png) as worker:
        response = client.post("/images/generate", json={"prompt": "remove the handle", "image_base64": base64.b64encode(png).decode()})
    assert response.status_code == 200
    assert response.content == png
    assert worker.call_args.args[0].image_base64 == base64.b64encode(png).decode()


def test_busy_and_empty_requests_do_not_launch_worker():
    with patch.object(images, "run_openai") as worker:
        assert client.post("/images/generate", json={"prompt": " "}).status_code == 400
        images.lock.acquire()
        try:
            assert client.post("/images/generate", json={"prompt": "teapot"}).status_code == 409
        finally:
            images.lock.release()
        worker.assert_not_called()


def test_missing_key_is_actionable_without_network_and_unlocks(monkeypatch):
    monkeypatch.delenv("OPENAI_API_KEY", raising=False)
    with patch.object(images.httpx, "Client") as factory:
        assert client.get("/images/health").json()["installed"] is False
        response = client.post("/images/generate", json={"prompt": "teapot"})
        factory.assert_not_called()
    assert response.status_code == 503
    assert "OPENAI_API_KEY" in response.json()["detail"]
    assert not images.lock.locked()


def test_api_generation_and_edit_use_the_configured_model():
    png = images.PNG + b"api fixture"
    api = Mock()
    api.post.return_value = httpx.Response(200, json={"data": [{"b64_json": base64.b64encode(png).decode()}]})
    with patch.dict(images.os.environ, {"OPENAI_API_KEY": "test-key"}), patch.object(images.httpx, "Client") as factory:
        factory.return_value.__enter__.return_value = api
        assert client.get("/images/health").json()["provider"].startswith("OpenAI API")
        assert client.post("/images/generate", json={"prompt": "lantern"}).content == png
        assert api.post.call_args.args[0].endswith("/generations")
        assert api.post.call_args.kwargs["json"]["model"] == "gpt-image-2.5-sunburst"
        assert api.post.call_args.kwargs["headers"]["Authorization"] == "Bearer test-key"
        assert client.post("/images/generate", json={"prompt": "blue", "image_base64": base64.b64encode(png).decode()}).content == png
        assert api.post.call_args.args[0].endswith("/edits")
        assert api.post.call_args.kwargs["files"]["image"][1] == png


def test_api_failures_are_actionable_do_not_retry_and_release_lock():
    api = Mock()
    with patch.dict(images.os.environ, {"OPENAI_API_KEY": "test-key"}), patch.object(images.httpx, "Client") as factory:
        factory.return_value.__enter__.return_value = api
        for status, expected in [(401, "API key"), (403, "access"), (429, "quota")]:
            api.post.reset_mock()
            api.post.return_value = httpx.Response(status, json={"error": "must not echo upstream secret"})
            response = client.post("/images/generate", json={"prompt": "lantern"})
            assert response.status_code == 502 and expected in response.json()["detail"]
            assert "secret" not in response.text
            assert api.post.call_count == 1
            assert not images.lock.locked()
        api.post.side_effect = httpx.ReadTimeout("private network details")
        assert client.post("/images/generate", json={"prompt": "lantern"}).status_code == 504
        assert not images.lock.locked()


def test_api_rejects_invalid_source_before_network_and_invalid_response():
    with patch.dict(images.os.environ, {"OPENAI_API_KEY": "test-key"}), patch.object(images.httpx, "Client") as factory:
        assert client.post("/images/generate", json={"prompt": "lantern", "image_base64": "invalid"}).status_code == 400
        factory.assert_not_called()
        factory.return_value.__enter__.return_value.post.return_value = httpx.Response(200, json={"data": []})
        assert client.post("/images/generate", json={"prompt": "lantern"}).status_code == 502
        assert not images.lock.locked()


def test_flare_routes_generation_and_edits_and_rejects_unknown_models():
    png = images.PNG + b"fixture"
    api = Mock()
    api.post.return_value = httpx.Response(200, json={"data": [{"b64_json": base64.b64encode(png).decode()}]})
    with patch.dict(images.os.environ, {"OPENAI_API_KEY": "test-key"}), patch.object(images.httpx, "Client") as factory:
        factory.return_value.__enter__.return_value = api
        for source in (None, base64.b64encode(png).decode()):
            response = client.post("/images/generate", json={"prompt": "lantern", "image_model": "gpt-image-2.5-flare", "image_base64": source})
            assert response.content == png
            payload = api.post.call_args.kwargs["data" if source else "json"]
            assert payload["model"] == "gpt-image-2.5-flare"
        api.post.reset_mock()
        assert client.post("/images/generate", json={"prompt": "lantern", "image_model": "unknown"}).status_code == 422
        api.post.assert_not_called()


def test_codex_image_provider_works_without_api_key_and_attaches_reference(monkeypatch):
    monkeypatch.delenv("OPENAI_API_KEY", raising=False)
    source = images.PNG + b"reference fixture"
    generated = images.PNG + b"result fixture"
    with patch.object(images, "codex_login_status") as login, patch.object(images, "run_openai") as api, \
         patch.object(images, "run_codex", return_value=generated) as codex:
        health = client.get("/images/health?image_model=codex").json()
        assert health["installed"] is True and health["models"] == ["codex"]
        login.assert_called_once_with()
        for reference in (None, source):
            request = {"prompt": "blue lantern", "image_model": "codex"}
            if reference:
                request["image_base64"] = base64.b64encode(reference).decode()
            response = client.post("/images/generate", json=request)
            assert response.status_code == 200 and response.content == generated
            assert response.headers["content-type"] == "image/png"
            call = codex.await_args.kwargs
            assert call["source_image"] == reference and call["image"] is True
            assert "blue lantern" in call["prompt"]
            assert ("edit the attached source image" in call["prompt"]) == bool(reference)
        api.assert_not_called()


def test_codex_image_sign_in_failure_and_invalid_reference_release_lock():
    sign_in = images.CodexSessionError("Sign in with codex login on the agent computer.", status_code=503)
    with patch.object(images, "codex_login_status", side_effect=sign_in), \
         patch.object(images, "run_codex", side_effect=sign_in) as codex:
        health = client.get("/images/health?image_model=codex").json()
        assert health["installed"] is False and "codex login" in health["authentication"]
        request = {"prompt": "lantern", "image_model": "codex"}
        assert client.post("/images/generate", json={**request, "image_base64": "invalid"}).status_code == 400
        codex.assert_not_awaited()
        response = client.post("/images/generate", json=request)
        assert response.status_code == 503 and "codex login" in response.json()["detail"]
        assert not images.lock.locked()


def test_codex_image_rejects_non_png_output():
    with patch.object(images, "run_codex", return_value=b"bad output"):
        response = client.post("/images/generate", json={"prompt": "lantern", "image_model": "codex"})
    assert response.status_code == 502 and "invalid PNG" in response.json()["detail"]
    assert not images.lock.locked()
