"""HTTP routing fixture, not a model quality test.

agent/.venv/Scripts/python -m uvicorn GenerationModelFixture:app --app-dir tests/unity --port 8770
"""
import json
import base64
import sys
from pathlib import Path
from fastapi import FastAPI, HTTPException
from fastapi.responses import Response

app = FastAPI()
installed = False
loaded_model = None
loaded_resolution = None
fail_next_load = True
ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))
from gen_service.fake_app import fixture_png


@app.get("/health")
def health():
    return {"ready": True, "model_selection": True, "loaded_model": loaded_model, "loaded_resolution": loaded_resolution,
            "model_downloads": {"trellis1_image": True, "trellis2_image_512": True,
                                "trellis2_image_1024": True, "trellis2_image_1536": True},
            "models": ["trellis1_image", "trellis1_text", "trellis2_image"],
            "mesh_resolutions": [512, 1024, 1536],
            "image_input": True, "image_output": True, "image_preview": True}


@app.post("/image")
def image(body: dict):
    return Response(fixture_png(body.get("seed", 1)), media_type="image/png")


@app.post("/models/select")
def select(body: dict):
    global loaded_model, loaded_resolution, fail_next_load
    if fail_next_load:
        fail_next_load = False
        raise HTTPException(503, "Model loading failed. Check GPU memory, then tap Retry.")
    loaded_model = body["model"]
    loaded_resolution = body.get("resolution", 512)
    fail_next_load = True
    return {"state": "ready", "model": loaded_model}


@app.get("/install/health")
def install_health():
    return {**health(), "model_downloads": {"trellis2_image_512": True,
                                          "trellis2_image_1024": installed,
                                          "trellis2_image_1536": installed}}


@app.post("/install/models/download")
def install(body: dict):
    global installed
    if body != {"model": "trellis2_image", "resolution": 1024}:
        raise HTTPException(400, "Expected explicit 1024 download")
    installed = True
    return {"state": "downloaded"}


@app.post("/generate")
def generate(body: dict):
    (ROOT / "Temp").mkdir(exist_ok=True)
    with (ROOT / "Temp/model-requests.jsonl").open("a") as f:
        f.write(json.dumps(body) + "\n")
    glb = (ROOT / "Assets/StreamingAssets/focus_test.glb").read_bytes()
    if body.get("return_image"):
        return {"glb_base64": base64.b64encode(glb).decode(),
                "image_base64": body.get("image_base64") or base64.b64encode(fixture_png()).decode()}
    return Response(glb, media_type="model/gltf-binary")
