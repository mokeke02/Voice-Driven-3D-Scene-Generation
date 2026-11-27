"""Loopback stand-in for the agent's /online/polypizza endpoint for OnlineLibrarySmoke. No network or key."""
import base64
from pathlib import Path

from fastapi import FastAPI, HTTPException

app = FastAPI()
GLB = (Path(__file__).resolve().parents[2] / "Assets" / "StreamingAssets" / "focus_test.glb").read_bytes()
calls = {"count": 0}


@app.get("/online/polypizza/{model_id}")
def online_model(model_id: str):
    calls["count"] += 1
    if model_id == "missing":
        raise HTTPException(404, "That Poly Pizza model no longer exists. Search again.")
    return {"id": model_id, "asset_uri": "online://polypizza/" + model_id, "name": "Fixture telescope",
            "creator": "Fixture Creator", "license": "CC-BY", "license_url": "https://creativecommons.org/licenses/by/3.0/",
            "source_url": "https://poly.pizza/m/" + model_id, "category": "Objects", "tags": ["fixture"],
            "triangles": 12,
            "attribution": '"Fixture telescope" by Fixture Creator, https://poly.pizza/m/' + model_id + '. Licence at https://creativecommons.org/licenses/by/3.0',
            "glb_base64": base64.b64encode(GLB).decode("ascii")}


@app.get("/stats")
def stats():
    return calls
