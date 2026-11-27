"""Check fixture contracts without model packages, credentials or private assets."""
from concurrent.futures import ThreadPoolExecutor
from time import monotonic, sleep

from fastapi.testclient import TestClient

import GenerationModelFixture as model
import ImageEditFixture as image


def test_image_fixture(tmp_path, monkeypatch):
    monkeypatch.setattr(image, "OUT", tmp_path)
    client = TestClient(image.app)
    assert client.post("/images/generate", json={"prompt": "blue"}).content.startswith(bytes.fromhex("89504e47"))
    assert client.post("/image", json={"prompt": "fail image"}).status_code == 503
    assert client.post("/generate", json={"prompt": "fail mesh"}).status_code == 503
    with ThreadPoolExecutor() as workers:
        body = {"prompt": "gated fixture"}
        mesh = workers.submit(client.post, "/generate", json=body)
        deadline = monotonic() + 5
        while not client.get("/mesh/waiting", params=body).json():
            assert monotonic() < deadline, "Mesh did not reach the gate"
            sleep(.02)
        assert not mesh.done()
        assert client.post("/mesh/release", params=body).status_code == 200
        assert mesh.result(timeout=5).content.startswith(b"glTF")


def test_model_fixture_load_retry():
    client = TestClient(model.app)
    assert client.get("/health").json()["model_downloads"]["trellis2_image_1024"]
    body = {"model": "trellis2_image", "resolution": 1024}
    assert client.post("/models/select", json=body).status_code == 503
    assert client.post("/models/select", json=body).status_code == 200
    assert client.get("/health").json()["loaded_resolution"] == 1024


def test_scene_fixture_offers_generation_after_catalog_add():
    with TestClient(image.app).websocket_connect("/ws") as socket:
        socket.send_json(dict(type="user_utterance", utterance_id="catalog", text="gated teapot"))
        assert socket.receive_json()["operations"][0]["params"]["id"] == "fixture_library"
        socket.send_json(dict(type="execution_result"))
        offer = socket.receive_json()["generation_offer"]
        socket.send_json(dict(type="user_utterance", utterance_id="approved", text=offer["description"],
                              generation_offer_id=offer["id"]))
        assert socket.receive_json()["operations"][0]["params"]["asset_uri"] == "gen://gated teapot"
