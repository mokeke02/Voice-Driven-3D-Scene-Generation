r"""Generate GLB meshes with TRELLIS 1 or 2 in the GPU service.

Inputs are supplied source images or prompts for an IMAGE_MODELS entry. API source
images come from the agent service. Model loading and generation are serialized
to limit GPU memory use; hardware requirements depend on the selected model.
See README.md for Docker setup.

    POST /generate {"prompt": "wooden lantern"}  ->  model/gltf-binary
    GET  /health                                ->  readiness and model state
"""

import gc
import ctypes
import base64
import io
import importlib.util
import logging
import os
import sys
import threading
import tempfile
import json
import time
from pathlib import Path
from typing import Literal

from fastapi import FastAPI, HTTPException
from fastapi.responses import Response
from fastapi.responses import JSONResponse
from pydantic import BaseModel
from PIL import Image, UnidentifiedImageError
from huggingface_hub.errors import HfHubHTTPError
from prepare_models import MODEL_REPOS, cached_checkpoint, cached_hub_file, model_downloaded, prepare

BLUEPRINT_DIR = Path(os.environ.get("BLUEPRINT_DIR", Path(__file__).resolve().parent / "3d-object-generation"))
sys.path.insert(0, str(BLUEPRINT_DIR / "trellis"))
sys.path.insert(0, os.environ.get("TRELLIS2_DIR", "/content/TRELLIS.2"))
os.environ.setdefault("SPCONV_ALGO", "native")
os.environ.setdefault("ATTN_BACKEND", "sdpa")  # flash-attn has no Windows wheel

import torch  # noqa: E402

# The GPU's image choices in menu order. /health advertises them; Unity and setup_lab discover them there.
# Keep existing IDs: Unity maps sana and z-image-turbo to saved generation IDs.
IMAGE_MODELS = {
    "z-image-turbo": {"label": "Z-Image Turbo", "repo": "Tongyi-MAI/Z-Image-Turbo", "pipeline": "ZImagePipeline",
                      "options": {"num_inference_steps": 9, "guidance_scale": 0.0, "height": 1024, "width": 1024}},
    "sana": {"label": "SANA Sprint", "repo": "Efficient-Large-Model/Sana_Sprint_0.6B_1024px_diffusers",
             "pipeline": "SanaSprintPipeline", "options": {"num_inference_steps": 2}},
}
# TRELLIS wants one object on a plain background; the prompt suffix steers SANA there.
PROMPT_SUFFIX = ", low-poly game asset, flat shaded polygon facets, simple geometry, solid colors, no photorealism, no fine surface texture, single complete object, centered, plain white background, three-quarter view, soft even lighting, no text"
SIMPLIFY = 0.95  # fraction of triangles removed on export
TEXTURE_SIZE = 1024

logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(message)s")
log = logging.getLogger("gen_service")

app = FastAPI(title="gen-service")
lock = threading.Lock()
image_pipeline = None
loaded_image_model = None
trellis = None
loaded_model = None
loaded_resolution = None
stage = "Idle"
stage_started = time.monotonic()
startup_state = "ready"
startup_error = None
loading_model = None
model_load_error = None
download_key = None
download_error = None
GenerationModel = Literal["trellis1_image", "trellis1_text", "trellis2_image"]
TRELLIS2_PIPELINES = {512: "512", 1024: "1024_cascade", 1536: "1536_cascade"}


def set_stage(value):
    global stage, stage_started
    stage, stage_started = value, time.monotonic()


@app.on_event("startup")
def load_models() -> None:
    global startup_state, startup_error
    warm = os.environ.get("WARM_MODEL")
    if warm:
        startup_state, startup_error = "loading", None
        set_stage("Loading " + warm)
        threading.Thread(target=warm_model, args=(warm,), daemon=True).start()
        return
    log.info("Ready. Model weights load on first request.")


def warm_model(warm: str) -> None:
    global startup_state, startup_error
    with lock:
        # Fail at the actual boundary, before upstream loaders mask CUDA errors
        # with misleading fallback checkpoint download errors.
        try:
            torch.ones(1, device="cuda")
            torch.cuda.synchronize()
        except Exception:
            startup_error = "CUDA check failed. Run run_local.ps1 check; check the NVIDIA driver and WSL."
        if startup_error is None:
            try:
                if warm == "trellis1_text" or model_downloaded(family(warm)):
                    select_model(warm)
            except Exception:
                log.exception("Startup model loading failed")
                startup_error = "Model loading failed. Check model access and the local GPU log, then stop and start Local GPU."
        startup_state = "failed" if startup_error else "ready"
        set_stage("Startup failed" if startup_error else "Idle")
        if not startup_error and loaded_model == warm:
            log.info("Selected mesh model is warm: %s", warm)


def require_startup_ready():
    if startup_state != "ready":
        raise HTTPException(503, startup_error or (stage + ". Wait for startup to finish, then retry."))


def free_gpu() -> None:
    gc.collect()
    torch.cuda.empty_cache()
    if sys.platform.startswith("linux"):
        ctypes.CDLL(None).malloc_trim(0)


def available_models() -> list[str]:
    models = ["trellis1_image", "trellis1_text"] if importlib.util.find_spec("trellis") else []
    if importlib.util.find_spec("trellis2") and importlib.util.find_spec("o_voxel"):
        models.append("trellis2_image")
    return models


def select_model(model: str) -> None:
    global trellis, loaded_model, loaded_resolution, image_pipeline, loaded_image_model
    if model == loaded_model:
        return
    trellis = None
    loaded_model = None
    loaded_resolution = None
    image_pipeline = None
    loaded_image_model = None
    set_stage("Releasing the previous model")
    free_gpu()
    set_stage("Loading " + model.replace("_image", "").replace("trellis", "TRELLIS ") + " weights")
    if model == "trellis2_image":
        from trellis2_loader import load_trellis2
        trellis = load_trellis2()
    elif model == "trellis1_text":
        from trellis.pipelines import TrellisTextTo3DPipeline
        trellis = TrellisTextTo3DPipeline.from_pretrained("microsoft/TRELLIS-text-xlarge")
    else:
        from trellis.pipelines import TrellisImageTo3DPipeline
        repo = MODEL_REPOS["trellis1"]
        config = json.loads(Path(cached_hub_file(repo, "pipeline.json")).read_text())
        config["args"]["models"] = {name: cached_checkpoint(repo, path)
                                    for name, path in config["args"]["models"].items()}
        with tempfile.TemporaryDirectory(prefix="trellis1-config-") as directory:
            Path(directory, "pipeline.json").write_text(json.dumps(config))
            trellis = TrellisImageTo3DPipeline.from_pretrained(directory)
    set_stage("Preparing the model on the GPU")
    trellis.cuda()
    loaded_model = model
    loaded_resolution = 512 if model == "trellis2_image" else None


class ModelSelection(BaseModel):
    model: Literal["trellis1_image", "trellis2_image"]
    resolution: Literal[512, 1024, 1536] | None = None


def family(model):
    return model.removesuffix("_image")


def cache_key(model, resolution):
    return model if model == "trellis1_image" else f"{model}_{resolution}"


def require_download(model, resolution):
    if model != "trellis1_text" and not model_downloaded(family(model), resolution):
        raise HTTPException(409, "Model files are missing. Open AI models and tap Download model.")


def finish_download(model, resolution):
    global download_key, download_error
    try:
        prepare(family(model), check_only=False, all_resolutions=resolution > 512)
    except Exception:
        log.exception("Model download failed")
        download_error = {"key": download_key, "message": "Download failed. Check the GPU log and retry."}
    finally:
        set_stage("Idle")
        download_key = None
        lock.release()


@app.post("/models/download")
def download_endpoint(request: ModelSelection):
    global download_key, download_error
    resolution = request.resolution or 512
    if request.model not in available_models() or (request.resolution is not None and request.model != "trellis2_image"):
        raise HTTPException(400, "This service does not support that model or resolution.")
    if not lock.acquire(blocking=False):
        raise HTTPException(409, "The service is busy. Wait for its current task, then retry.")
    download_error = None
    if model_downloaded(family(request.model), resolution):
        lock.release()
        return {"state": "downloaded"}
    download_key = cache_key(request.model, resolution)
    set_stage("Downloading model files")
    threading.Thread(target=finish_download, args=(request.model, resolution), daemon=True).start()
    return JSONResponse({"state": "downloading"}, status_code=202)


def prepare_active_resolution(resolution):
    from trellis2_loader import prepare_trellis2_resolution

    global loaded_resolution
    if loaded_resolution != resolution:
        set_stage(f"Preparing TRELLIS 2 at {resolution}")
        loaded_resolution = None
        prepare_trellis2_resolution(trellis, resolution)
        loaded_resolution = resolution


def finish_model_switch(model, resolution=None):
    global loading_model, model_load_error
    try:
        select_model(model)
        if resolution is not None:
            prepare_active_resolution(resolution)
        set_stage("Idle")
    except Exception:
        log.exception("Model switch failed")
        model_load_error = "Could not load the model. Check GPU memory and model access, then tap Retry."
        set_stage("Model loading failed")
    finally:
        loading_model = None
        lock.release()


@app.post("/models/select")
def select_endpoint(request: ModelSelection):
    global loading_model, model_load_error
    require_startup_ready()
    if request.model not in available_models():
        raise HTTPException(400, "This service does not support that model. Check its installation.")
    if request.resolution is not None and request.model != "trellis2_image":
        raise HTTPException(400, "Resolution selection requires TRELLIS 2.")
    require_download(request.model, request.resolution or 512)
    if not lock.acquire(blocking=False):
        raise HTTPException(409, "The GPU is busy. Wait for its current task, then tap Retry.")
    model_load_error = None
    if loaded_model == request.model and (request.resolution is None or loaded_resolution == request.resolution):
        lock.release()
        return {"state": "ready", "model": request.model}
    loading_model = request.model
    set_stage("Loading " + request.model)
    threading.Thread(target=finish_model_switch, args=(request.model, request.resolution), daemon=True).start()
    return JSONResponse({"state": "loading", "model": request.model}, status_code=202)


def generate_image(prompt: str, seed: int, image_model: str = "sana"):
    global image_pipeline, loaded_image_model, trellis, loaded_model
    set_stage("Loading " + image_model)
    try:
        # Keep only one pipeline resident so Unity has room in system RAM too.
        trellis = None
        loaded_model = None
        free_gpu()
        if image_pipeline is None or loaded_image_model != image_model:
            image_pipeline = None
            loaded_image_model = None
            free_gpu()
            import diffusers
            spec = IMAGE_MODELS[image_model]
            pipeline = getattr(diffusers, spec["pipeline"], None)
            if pipeline is None:
                raise ImportError("diffusers does not provide " + spec["pipeline"])
            image_pipeline = pipeline.from_pretrained(spec["repo"], torch_dtype=torch.bfloat16)
            image_pipeline.enable_model_cpu_offload()
            loaded_image_model = image_model
        free_gpu()
        set_stage("Creating image with " + image_model)
        try:
            with torch.no_grad():
                image = image_pipeline(prompt=prompt + PROMPT_SUFFIX, **IMAGE_MODELS[image_model]["options"],
                    generator=torch.Generator("cuda").manual_seed(seed)).images[0]
        finally:
            image_pipeline.maybe_free_model_hooks()
            free_gpu()
        return image
    finally:
        set_stage("Idle")


def export_trellis1(outputs):
    """Use TRELLIS's mesh and texture stages with a smaller set of baking views."""
    import numpy as np
    import trimesh
    from trellis.utils import postprocessing_utils as post
    from trellis.utils.render_utils import render_multiview
    raw = outputs["mesh"][0]
    set_stage("Simplifying mesh")
    vertices, faces = post.postprocess_mesh(raw.vertices.cpu().numpy(), raw.faces.cpu().numpy(),
        simplify_ratio=SIMPLIFY, fill_holes_max_hole_nbe=int(250 * np.sqrt(1 - SIMPLIFY)))
    vertices, faces, uv = post.parametrize_mesh(vertices, faces)
    set_stage("Baking textures")
    # Upstream to_glb holds 100 full-resolution views. That exhausts 16 GB host RAM
    # when SANA is also resident. Keep the 1k texture, with 24 views at 512 pixels.
    views, cameras, lenses = render_multiview(outputs["gaussian"][0], resolution=512, nviews=24)
    texture = post.bake_texture(vertices, faces, uv, views,
        [np.any(view > 0, axis=-1) for view in views],
        [camera.cpu().numpy() for camera in cameras], [lens.cpu().numpy() for lens in lenses],
        texture_size=TEXTURE_SIZE, mode="opt", lambda_tv=0.01)
    # Convert the model's Z-up coordinates to Unity/glTF Y-up.
    vertices = vertices[:, [0, 2, 1]] * np.array([1, 1, -1])
    material = trimesh.visual.material.PBRMaterial(baseColorTexture=Image.fromarray(texture),
        roughnessFactor=1.0, metallicFactor=0.0)
    return trimesh.Trimesh(vertices, faces, visual=trimesh.visual.TextureVisuals(uv=uv, material=material))


def generate(prompt: str, seed: int, model: str = "trellis1_image", image=None, return_image=False, image_model="sana", resolution=512):
    global image_pipeline, loaded_image_model
    t0 = time.time()
    if model != "trellis1_text" and image is None:
        image = generate_image(prompt, seed, image_model)
    t1 = time.time()
    set_stage("Loading 3D model")
    image_pipeline = None
    loaded_image_model = None
    free_gpu()
    select_model(model)
    trellis.cuda()
    free_gpu()
    set_stage("Building 3D shape")
    if model == "trellis2_image":
        import o_voxel
        prepare_active_resolution(resolution)
        set_stage(f"Building 3D shape at {resolution}")
        mesh = trellis.run(image, seed=seed, pipeline_type=TRELLIS2_PIPELINES[resolution])[0]
        set_stage("Exporting mesh and textures")
        glb = o_voxel.postprocess.to_glb(vertices=mesh.vertices, faces=mesh.faces,
            attr_volume=mesh.attrs, coords=mesh.coords, attr_layout=mesh.layout,
            voxel_size=mesh.voxel_size, aabb=[[-.5,-.5,-.5],[.5,.5,.5]],
            decimation_target=50000, texture_size=TEXTURE_SIZE, remesh=True,
            remesh_band=1, remesh_project=0, verbose=True)
    else:
        try:
            outputs = trellis.run(prompt + PROMPT_SUFFIX if model == "trellis1_text" else image, seed=seed, formats=["mesh", "gaussian"])
        finally:
            # Export uses the outputs, not the inference weights. Leave GPU room
            # for rasterization and the Unity editor, including after failed runs.
            trellis.cpu()
            free_gpu()
        set_stage("Exporting mesh and textures")
        glb = export_trellis1(outputs)
    set_stage("Writing GLB")
    buffer = io.BytesIO()
    glb.export(buffer, file_type="glb")
    free_gpu()
    log.info(
        "'%s': image %.1fs, mesh %.1fs, %d faces, %d KB, peak VRAM %.1f GB",
        prompt, t1 - t0, time.time() - t1, len(glb.faces), buffer.tell() // 1024,
        torch.cuda.max_memory_reserved() / 2**30,
    )
    data = buffer.getvalue()
    if return_image:
        source = io.BytesIO()
        if image is not None:
            image.save(source, format="PNG")
        return {"glb_base64": base64.b64encode(data).decode(),
                "image_base64": base64.b64encode(source.getvalue()).decode() if image is not None else None}
    return data


class GenerateRequest(BaseModel):
    prompt: str
    seed: int = 1
    model: GenerationModel = "trellis1_image"
    image_base64: str | None = None
    return_image: bool = False
    image_model: Literal[tuple(IMAGE_MODELS)] = "sana"
    resolution: Literal[512, 1024, 1536] | None = None


@app.get("/health")
def health() -> dict:
    models = available_models()
    downloads = {}
    if "trellis1_image" in models:
        downloads["trellis1_image"] = model_downloaded("trellis1")
    if "trellis2_image" in models:
        downloads["trellis2_image_512"] = model_downloaded("trellis2", 512)
        downloads["trellis2_image_1024"] = downloads["trellis2_image_1536"] = model_downloaded("trellis2", 1024)
    return {"ready": startup_state == "ready" and torch.cuda.is_available(),
            "startup_state": startup_state, "error": startup_error,
            "models": models, "loaded_model": loaded_model, "loaded_resolution": loaded_resolution,
            "mesh_resolutions": list(TRELLIS2_PIPELINES) if "trellis2_image" in models else [],
            "model_downloads": downloads, "download_key": download_key, "model_download_error": download_error,
            "model_selection": True, "loading_model": loading_model, "model_load_error": model_load_error,
            "image_input": True, "image_output": True, "image_preview": True,
            "image_models": list(IMAGE_MODELS), "image_labels": {key: value["label"] for key, value in IMAGE_MODELS.items()},
            "loaded_image_model": loaded_image_model,
            "busy": lock.locked(), "stage": stage, "stage_seconds": round(time.monotonic() - stage_started, 1)}


@app.post("/image")
def image_endpoint(request: GenerateRequest) -> Response:
    require_startup_ready()
    prompt = " ".join(request.prompt.split())
    if not prompt or request.model == "trellis1_text":
        raise HTTPException(400, "Image preview needs an object description and an image model.")
    with lock:
        try:
            image = generate_image(prompt, request.seed, request.image_model)
            output = io.BytesIO()
            image.save(output, format="PNG")
            return Response(output.getvalue(), media_type="image/png")
        except torch.cuda.OutOfMemoryError:
            free_gpu()
            raise HTTPException(503, "GPU out of memory while creating the image")
        except (OSError, ImportError):
            log.exception("Could not load image model %s", request.image_model)
            raise HTTPException(503, "Could not load the selected image model. Update the GPU service and check model downloads in its log.")
        finally:
            set_stage("Idle")


@app.post("/generate")
def generate_endpoint(request: GenerateRequest) -> Response:
    global trellis, loaded_model, loaded_resolution
    require_startup_ready()
    prompt = " ".join(request.prompt.split())
    if not prompt:
        raise HTTPException(400, "empty prompt")
    if request.resolution is not None and request.model != "trellis2_image":
        raise HTTPException(400, "Mesh resolution requires TRELLIS 2.")
    resolution = request.resolution or 512
    image = None
    if request.image_base64 is not None:
        if request.model == "trellis1_text":
            raise HTTPException(400, "TRELLIS 1 text mode does not accept an image")
        if len(request.image_base64) > 16_000_000:
            raise HTTPException(413, "Image is too large")
        try:
            image = Image.open(io.BytesIO(base64.b64decode(request.image_base64, validate=True)))
            if image.width * image.height > 16_000_000:
                raise ValueError("Image dimensions are too large")
            image = image.convert("RGBA" if image.mode == "RGBA" else "RGB")
        except (ValueError, OSError, UnidentifiedImageError):
            raise HTTPException(400, "Invalid source image")
    if request.model not in available_models():
        raise HTTPException(503, "Selected model is unavailable. Start a GPU service that supports it.")
    require_download(request.model, resolution)
    with lock:
        try:
            data = generate(prompt, request.seed, request.model, image, request.return_image, request.image_model, resolution)
        except torch.cuda.OutOfMemoryError:
            if request.model == "trellis2_image":
                # A failed upstream run can leave its active weights on CUDA.
                trellis = loaded_model = loaded_resolution = None
            free_gpu()
            detail = f"GPU out of memory at {resolution}. Select a lower 3D resolution and retry." if resolution > 512 else "GPU out of memory"
            raise HTTPException(503, f"{stage}: {detail}")
        except (OSError, ImportError, HfHubHTTPError):
            log.exception("Generation failed during %s for %s", stage, request.model)
            raise HTTPException(503, f"{stage} failed. Check the GPU service log.")
        except HTTPException:
            raise
        except Exception:
            log.exception("Generation failed during %s for %s", stage, request.model)
            raise HTTPException(500, f"{stage} failed. Check the GPU service log.")
        finally:
            set_stage("Idle")
    return JSONResponse(data) if request.return_image else Response(content=data, media_type="model/gltf-binary")
