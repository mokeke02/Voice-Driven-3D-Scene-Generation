"""Exercise the real HTTP startup boundary with model loading replaced by a fixture."""
import importlib.util
from pathlib import Path
import sys
import threading
from unittest.mock import MagicMock, Mock, patch

from fastapi.testclient import TestClient
import pytest


@pytest.fixture
def service(monkeypatch):
    torch = Mock()
    torch.cuda.OutOfMemoryError = type("CudaOutOfMemory", (RuntimeError,), {})
    torch.cuda.is_available.return_value = True
    spec = importlib.util.spec_from_file_location("gpu_startup_fixture", Path(__file__).resolve().parents[1] / "gen_service/app.py")
    module = importlib.util.module_from_spec(spec)
    # Importing the service must not import CUDA or use Hugging Face credentials.
    with patch.dict(sys.modules, {"torch": torch, "huggingface_hub": Mock(), "PIL": Mock(),
                                 "huggingface_hub.errors": Mock(HfHubHTTPError=type("HubError", (OSError,), {}))}), patch.object(sys, "path", [str(Path(spec.origin).parent), *sys.path]), patch.dict("os.environ"):
        spec.loader.exec_module(module)
    monkeypatch.setattr(module, "available_models", lambda: ["trellis1_image", "trellis2_image"])
    monkeypatch.setattr(module, "model_downloaded", lambda *args: True)
    return module


@pytest.mark.parametrize(("resolution", "pipeline_type"), [(None, "512"), (512, "512"), (1024, "1024_cascade"), (1536, "1536_cascade")])
def test_trellis2_resolution_reaches_inference(service, monkeypatch, resolution, pipeline_type):
    from fastapi.testclient import TestClient

    source = object()
    pipeline = Mock()
    pipeline.run.return_value = [Mock()]
    glb = Mock(faces=[0])
    glb.export.side_effect = lambda stream, **kwargs: stream.write(b"glTF fixture")
    o_voxel = Mock()
    o_voxel.postprocess.to_glb.return_value = glb
    loader = Mock()
    monkeypatch.setitem(sys.modules, "o_voxel", o_voxel)
    monkeypatch.setitem(sys.modules, "trellis2_loader", loader)
    monkeypatch.setattr(service, "trellis", pipeline)
    monkeypatch.setattr(service, "loaded_model", "trellis2_image")
    monkeypatch.setattr(service, "generate_image", Mock(return_value=source))
    monkeypatch.setattr(service, "free_gpu", Mock())
    service.torch.cuda.max_memory_reserved.return_value = 0

    request = {"prompt": "lantern", "model": "trellis2_image"}
    if resolution is not None:
        request["resolution"] = resolution
    client = TestClient(service.app)
    assert client.get("/health").json()["mesh_resolutions"] == [512, 1024, 1536]
    response = client.post("/generate", json=request)
    assert response.status_code == 200 and response.content == b"glTF fixture"
    loader.prepare_trellis2_resolution.assert_called_once_with(pipeline, resolution or 512)
    pipeline.run.assert_called_once_with(source, seed=1, pipeline_type=pipeline_type)
    assert o_voxel.postprocess.to_glb.call_args.kwargs["texture_size"] == 1024


def test_export_error_reports_failed_stage_without_internal_details(service, monkeypatch):
    pipeline = Mock()
    pipeline.run.return_value = object()
    monkeypatch.setattr(service, "trellis", pipeline)
    monkeypatch.setattr(service, "loaded_model", "trellis1_image")
    monkeypatch.setattr(service, "generate_image", Mock(return_value=object()))
    monkeypatch.setattr(service, "free_gpu", Mock())
    monkeypatch.setattr(service, "export_trellis1", Mock(side_effect=OSError("internal filesystem detail")))

    client = TestClient(service.app)
    response = client.post("/generate", json={"prompt": "lantern", "model": "trellis1_image"})
    assert response.status_code == 503
    assert response.json()["detail"] == "Exporting mesh and textures failed. Check the GPU service log."
    assert client.get("/health").json()["stage"] == "Idle"


def test_invalid_resolution_fails_before_generation(service, monkeypatch):
    from fastapi.testclient import TestClient

    generate = Mock()
    monkeypatch.setattr(service, "generate", generate)
    client = TestClient(service.app)
    request = {"prompt": "lantern", "model": "trellis2_image", "resolution": 2048}
    assert client.post("/generate", json=request).status_code == 422
    assert client.post("/generate", json={**request, "model": "trellis1_image", "resolution": 1024}).status_code == 400
    generate.assert_not_called()


def test_trellis2_swaps_only_resolution_specific_flows(monkeypatch):
    spec = importlib.util.spec_from_file_location("trellis2_loader_fixture",
                                                  Path(__file__).resolve().parents[1] / "gen_service/trellis2_loader.py")
    loader = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(loader)
    monkeypatch.setattr(loader, "release_cpu_memory", Mock())
    low = "tex_slat_flow_model_512"
    high = ("shape_slat_flow_model_1024", "tex_slat_flow_model_1024")
    shared_shape = object()
    pipeline = Mock(resolution_checkpoints={name: name for name in (low, *high)},
                    models={"shape_slat_flow_model_512": shared_shape, low: Mock()})
    upstream = Mock()
    paths = Mock(MODEL_REPOS={"trellis2": "fixture"})
    paths.cached_checkpoint.side_effect = lambda repository, path: path
    monkeypatch.setitem(sys.modules, "prepare_models", paths)
    monkeypatch.setitem(sys.modules, "trellis2", upstream)

    loader.prepare_trellis2_resolution(pipeline, 512)
    upstream.models.from_pretrained.assert_not_called()
    loader.prepare_trellis2_resolution(pipeline, 1024)
    loader.prepare_trellis2_resolution(pipeline, 1536)
    assert [call.args[0] for call in upstream.models.from_pretrained.call_args_list] == list(high)
    assert set(pipeline.models) == {"shape_slat_flow_model_512", *high}

    loader.prepare_trellis2_resolution(pipeline, 512)
    assert upstream.models.from_pretrained.call_args.args == (low,)
    assert set(pipeline.models) == {"shape_slat_flow_model_512", low}
    assert pipeline.models["shape_slat_flow_model_512"] is shared_shape


def test_missing_files_require_explicit_download_and_high_modes_share_cache(service, monkeypatch):
    entered, release = threading.Event(), threading.Event()
    downloaded = set()

    def download(model, *, check_only, all_resolutions):
        assert not check_only and all_resolutions
        entered.set()
        assert release.wait(3)
        downloaded.update({512, 1024, 1536})

    monkeypatch.setattr(service, "model_downloaded", lambda model, resolution=512: model == "trellis2" and resolution in downloaded)
    monkeypatch.setattr(service, "prepare", download)
    monkeypatch.setattr(service, "generate", Mock())
    request = {"model": "trellis2_image", "resolution": 1536}
    with TestClient(service.app) as client:
        assert not client.get("/health").json()["model_downloads"]["trellis2_image_1536"]
        assert client.post("/models/select", json=request).status_code == 409
        assert client.post("/generate", json={**request, "prompt": "lantern"}).status_code == 409
        service.generate.assert_not_called()
        assert not entered.is_set()
        try:
            assert client.post("/models/download", json=request).status_code == 202
            assert entered.wait(3)
            assert client.get("/health").json()["download_key"] == "trellis2_image_1536"
        finally:
            release.set()
        with service.lock:
            status = client.get("/health").json()
        assert status["download_key"] is None and status["loaded_model"] is None
        assert status["model_downloads"]["trellis2_image_1024"]
        assert status["model_downloads"]["trellis2_image_1536"]


def test_health_responds_while_model_loading_and_requests_fail_fast(service, monkeypatch):
    monkeypatch.setenv("WARM_MODEL", "trellis2_image")
    entered, release, finished = threading.Event(), threading.Event(), threading.Event()
    original = service.warm_model

    def select(model):
        entered.set()
        assert release.wait(5)
        service.loaded_model = model

    def warm(model):
        try:
            original(model)
        finally:
            finished.set()

    monkeypatch.setattr(service, "select_model", select)
    monkeypatch.setattr(service, "warm_model", warm)
    with TestClient(service.app) as client:
        try:
            assert entered.wait(2)
            status = client.get("/health").json()
            assert not status["ready"] and status["startup_state"] == "loading"
            assert status["stage"] == "Loading trellis2_image"
            for route in ("/image", "/generate"):
                response = client.post(route, json={"prompt": "a tree"})
                assert response.status_code == 503
                assert "Wait for startup" in response.json()["detail"]
        finally:
            release.set()
            assert finished.wait(3)
        status = client.get("/health").json()
        assert status["ready"] and not status["busy"]
        assert status["loaded_model"] == "trellis2_image"


@pytest.mark.parametrize("cuda_failure", [False, True])
def test_startup_failure_remains_diagnosable_without_exposing_exception(service, monkeypatch, cuda_failure):
    monkeypatch.delenv("WARM_MODEL", raising=False)
    select = Mock(side_effect=RuntimeError("private credential must not be sent"))
    monkeypatch.setattr(service, "select_model", select)
    if cuda_failure:
        service.torch.ones.side_effect = RuntimeError("private driver detail")
    service.warm_model("trellis2_image")
    with TestClient(service.app) as client:
        status = client.get("/health").json()
        assert not status["ready"] and status["startup_state"] == "failed"
        assert ("CUDA check failed" if cuda_failure else "Model loading failed") in status["error"]
        assert "private" not in str(status)
        assert client.post("/generate", json={"prompt": "tree"}).status_code == 503
    if cuda_failure:
        select.assert_not_called()


def test_image_model_selection_is_validated_and_forwarded(service, monkeypatch):
    monkeypatch.delenv("WARM_MODEL", raising=False)
    image = Mock()
    image.save.side_effect = lambda stream, **kwargs: stream.write(b"png fixture")
    worker = Mock(return_value=image)
    monkeypatch.setattr(service, "generate_image", worker)
    with TestClient(service.app) as client:
        health = client.get("/health").json()
        # Saved Unity worlds reference these IDs.
        assert {"sana", "z-image-turbo"} <= set(health["image_models"])
        assert set(health["image_labels"]) == set(health["image_models"])
        for model in health["image_models"]:
            assert client.post("/image", json={"prompt": "teapot", "seed": 7, "image_model": model}).content == b"png fixture"
            worker.assert_called_with("teapot", 7, model)
        worker.reset_mock()
        assert client.post("/image", json={"prompt": "teapot", "image_model": "unknown"}).status_code == 422
        worker.assert_not_called()
        worker.side_effect = ImportError("private path")
        response = client.post("/image", json={"prompt": "teapot", "image_model": "z-image-turbo"})
        assert response.status_code == 503
        assert "Update the GPU service" in response.json()["detail"]
        assert "private" not in response.text
        assert not service.lock.locked()


def test_image_model_table_drives_health_and_loading(service, monkeypatch):
    monkeypatch.setitem(service.IMAGE_MODELS, "fixture-image", {"label": "Fixture image", "repo": "fixture/repo",
                                                                "pipeline": "FixturePipeline", "options": {"num_inference_steps": 3}})
    pipeline = Mock()
    pipeline.from_pretrained.return_value.return_value.images = ["image fixture"]
    monkeypatch.setitem(sys.modules, "diffusers", Mock(FixturePipeline=pipeline))
    monkeypatch.setattr(service, "free_gpu", Mock())
    service.torch.no_grad = MagicMock()
    health = TestClient(service.app).get("/health").json()
    assert health["image_models"][-1] == "fixture-image" and health["image_labels"]["fixture-image"] == "Fixture image"
    assert service.generate_image("teapot", 3, "fixture-image") == "image fixture"
    pipeline.from_pretrained.assert_called_once_with("fixture/repo", torch_dtype=service.torch.bfloat16)
    assert pipeline.from_pretrained.return_value.call_args.kwargs["num_inference_steps"] == 3


@pytest.mark.parametrize("inference_fails", [False, True])
def test_trellis1_releases_gpu_weights_before_export_or_inference_error(service, monkeypatch, inference_fails):
    pipeline = Mock()
    state = {"device": "cpu"}
    pipeline.cuda.side_effect = lambda: state.update(device="cuda")
    pipeline.cpu.side_effect = lambda: state.update(device="cpu")
    outputs = {"mesh": [object()], "gaussian": [object()]}

    def run(*args, **kwargs):
        assert state["device"] == "cuda"
        if inference_fails:
            raise service.torch.cuda.OutOfMemoryError("inference fixture")
        return outputs

    pipeline.run.side_effect = run
    monkeypatch.setattr(service, "trellis", pipeline)
    monkeypatch.setattr(service, "select_model", Mock())
    monkeypatch.setattr(service, "free_gpu", Mock())
    service.torch.cuda.max_memory_reserved.return_value = 0
    glb = Mock()
    glb.faces = [0]
    glb.export.side_effect = lambda stream, **kwargs: stream.write(b"glTF fixture")

    def export(actual):
        assert actual is outputs
        assert state["device"] == "cpu", "Unused inference weights must not compete with export for VRAM"
        return glb

    worker = Mock(side_effect=export)
    monkeypatch.setattr(service, "export_trellis1", worker)
    if inference_fails:
        with pytest.raises(service.torch.cuda.OutOfMemoryError):
            service.generate("lantern", 1, image=object())
        assert state["device"] == "cpu"
        worker.assert_not_called()
    else:
        assert service.generate("lantern", 1, image=object()) == b"glTF fixture"


def test_model_switch_is_nonblocking_reports_progress_and_reuses_loaded_model(service, monkeypatch):
    monkeypatch.delenv("WARM_MODEL", raising=False)
    entered, release, finished = threading.Event(), threading.Event(), threading.Event()
    calls = []
    def select(model):
        calls.append(model)
        entered.set()
        assert release.wait(3)
        service.loaded_model = model
    original = service.finish_model_switch
    def finish(model, resolution):
        try: original(model, resolution)
        finally: finished.set()
    monkeypatch.setattr(service, "select_model", select)
    monkeypatch.setattr(service, "finish_model_switch", finish)
    with TestClient(service.app) as client:
        try:
            assert client.post("/models/select", json={"model": "trellis2_image"}).status_code == 202
            assert entered.wait(2)
            status = client.get("/health").json()
            assert status["busy"] and status["loading_model"] == "trellis2_image"
            assert status["stage"].startswith("Loading")
            assert client.post("/models/select", json={"model": "trellis1_image"}).status_code == 409
        finally:
            release.set()
            assert finished.wait(3)
        status = client.get("/health").json()
        assert not status["busy"] and status["loading_model"] is None
        assert status["loaded_model"] == "trellis2_image"
        assert client.post("/models/select", json={"model": "trellis2_image"}).json()["state"] == "ready"
        assert calls == ["trellis2_image"]
        assert client.post("/models/select", json={"model": "unknown"}).status_code == 422


def test_model_switch_failure_releases_gpu_and_allows_retry(service, monkeypatch):
    monkeypatch.delenv("WARM_MODEL", raising=False)
    monkeypatch.setattr(service, "select_model", Mock(side_effect=RuntimeError("private path")))
    service.lock.acquire()
    service.loading_model = "trellis2_image"
    service.finish_model_switch("trellis2_image")
    assert not service.lock.locked() and service.loading_model is None
    with TestClient(service.app) as client:
        status = client.get("/health").json()
        assert "Retry" in status["model_load_error"] and "private" not in str(status)
        service.loaded_model = "trellis1_image"
        assert client.post("/models/select", json={"model": "trellis1_image"}).status_code == 200
        assert client.get("/health").json()["model_load_error"] is None
