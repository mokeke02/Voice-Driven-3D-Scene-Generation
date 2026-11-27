"""Stand-in for app.py on a machine without the GPU stack: same endpoints, returns
the bundled test GLB after a delay. Lets the Unity and warm_cache paths be tested
end to end.

    uvicorn fake_app:app --port 8766
"""

import time
import base64
import struct
import zlib
from pathlib import Path
from typing import Literal

from fastapi import FastAPI, HTTPException
from fastapi.responses import Response
from fastapi.responses import JSONResponse
from pydantic import BaseModel

GLB = Path(__file__).resolve().parents[1] / "Assets" / "StreamingAssets" / "focus_test.glb"
DELAY_SECONDS = 5

app = FastAPI(title="gen-service-fake")
loaded_model = "trellis1_image"


class GenerateRequest(BaseModel):
    prompt: str
    seed: int = 1
    model: str = "trellis1_image"
    image_base64: str | None = None
    return_image: bool = False
    image_model: str = "sana"
    resolution: Literal[512, 1024, 1536] | None = None


@app.get("/health")
def health() -> dict:
    return {"ready": True, "models": ["trellis1_image", "trellis1_text", "trellis2_image"],
            "mesh_resolutions": [512, 1024, 1536],
            "model_selection": True, "loaded_model": loaded_model,
            "image_input": True, "image_output": True, "image_preview": True,
            "image_models": ["z-image-turbo", "sana"],
            "image_labels": {"z-image-turbo": "Z-Image Turbo", "sana": "SANA Sprint"}}


class ModelSelection(BaseModel):
    model: str


@app.post("/models/select")
def select_model(request: ModelSelection):
    global loaded_model
    loaded_model = request.model
    return {"state": "ready", "model": loaded_model}


def fixture_png(seed: int = 1) -> bytes:
    # A colored test swatch, never presented as model-generated art.
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))
    rgb = bytes((40, 100, 220) if seed % 2 else (220, 100, 40))
    data = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">2I5B", 64, 64, 8, 2, 0, 0, 0))
    data += chunk(b"IDAT", zlib.compress((b"\0" + rgb * 64) * 64)) + chunk(b"IEND", b"")
    return data


@app.post("/image")
def image(request: GenerateRequest) -> Response:
    return Response(fixture_png(request.seed), media_type="image/png")


@app.post("/generate")
def generate(request: GenerateRequest) -> Response:
    if request.resolution is not None and request.model != "trellis2_image":
        raise HTTPException(400, "Mesh resolution requires TRELLIS 2.")
    time.sleep(DELAY_SECONDS)
    data = GLB.read_bytes()
    if request.return_image:
        return JSONResponse({"glb_base64": base64.b64encode(data).decode(),
                             "image_base64": request.image_base64 or base64.b64encode(fixture_png(request.seed)).decode()})
    return Response(content=data, media_type="model/gltf-binary")
