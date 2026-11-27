"""Poly Pizza online model library: search and download through the official API.

The API key stays on the agent computer (POLY_PIZZA_API_KEY). The planner finds
models with search_online_library; Unity downloads a chosen model through
GET /online/polypizza/{id} and caches it locally, so saved worlds never depend
on the model staying online. Poly Pizza's terms forbid scraping and mirroring,
so only models a user actually requests are fetched.

Request and response names match the v1.1 API as observed on 2026-10-19 (the docs
page at https://poly.pizza/docs/api/v1.1 renders empty): GET /search/{query} returns
{total, results}, GET /model/{id} one model, both with ID, Title, Description,
Attribution, Download (GLB on static.poly.pizza), Tri Count, Creator.Username,
Category, Tags and Licence ("CC-BY 3.0", "CC0 1.0"). The free plan allows 3,000
requests a month. Everything specific to the remote API is in this file.
"""

import base64
import logging
import os
import re
from urllib.parse import quote

import httpx
from fastapi import APIRouter, HTTPException
from fastapi.responses import JSONResponse

logger = logging.getLogger(__name__)
router = APIRouter()

URI_PREFIX = "online://polypizza/"
MAX_TRIANGLES = 20_000
MAX_GLB_BYTES = 25 * 1024 * 1024
MAX_RESULTS = 8
MODEL_ID = re.compile(r"^[A-Za-z0-9_-]{1,64}$")
LICENSE_URLS = {
    "CC0": "https://creativecommons.org/publicdomain/zero/1.0/",
    "CC-BY": "https://creativecommons.org/licenses/by/3.0/",
}
# Tests replace this with an httpx.MockTransport.
transport: httpx.AsyncBaseTransport | None = None


class OnlineLibraryError(Exception):
    def __init__(self, status: int, message: str):
        super().__init__(message)
        self.status = status


def api_base() -> str:
    return os.environ.get("POLY_PIZZA_API_BASE", "https://api.poly.pizza/v1.1").rstrip("/")


def api_key() -> str | None:
    key = os.environ.get("POLY_PIZZA_API_KEY", "").strip()
    return key if key and not key.startswith("replace_") else None


def available() -> bool:
    """ONLINE_LIBRARY=0 disables the tier, like MODULE_2 for generation."""
    enabled = os.environ.get("ONLINE_LIBRARY", "1").strip().lower() not in ("0", "off", "false", "no")
    return enabled and api_key() is not None


def _client(timeout: float) -> httpx.AsyncClient:
    return httpx.AsyncClient(base_url=api_base(), headers={"x-auth-token": api_key() or ""},
                             timeout=timeout, follow_redirects=True, transport=transport)


def _first(raw: dict, *names):
    for name in names:
        value = raw.get(name)
        if value not in (None, ""):
            return value
    return None


def normalize_license(raw) -> str | None:
    """Only CC0 and CC-BY may enter the app; anything else (or unknown) is dropped."""
    text = str(raw or "").lower().replace("_", " ").replace("-", " ")
    if "cc0" in text or "public domain" in text:
        return "CC0"
    if ("attribution" in text or "cc by" in text) and "noncommercial" not in text and " nc" not in text \
            and "sharealike" not in text and " sa" not in text and "noderiv" not in text and " nd" not in text:
        return "CC-BY"
    return None


def parse_model(raw: dict) -> dict | None:
    """One API model as the app's record, or None when it may not be used."""
    if not isinstance(raw, dict):
        return None
    model_id = _first(raw, "ID", "Id", "id")
    creator = _first(raw, "Creator", "creator", "Author", "author")
    if isinstance(creator, dict):
        creator = _first(creator, "Username", "username", "Name", "name")
    license_name = normalize_license(_first(raw, "Licence", "License", "licence", "license"))
    triangles = _first(raw, "Tri Count", "TriCount", "triCount", "Triangles", "triangles")
    download = _first(raw, "Download", "download", "GLB", "glb", "Url", "url")
    if not model_id or not MODEL_ID.match(str(model_id)) or license_name is None or not download:
        return None
    try:
        triangles = int(triangles) if triangles is not None else None
    except (TypeError, ValueError):
        triangles = None
    if triangles is not None and triangles > MAX_TRIANGLES:
        return None
    tags = _first(raw, "Tags", "tags") or []
    attribution = str(_first(raw, "Attribution", "attribution") or "")[:400]
    licence_url = re.search(r"https://creativecommons\.org/\S+", attribution)
    return {
        "asset_uri": URI_PREFIX + str(model_id),
        "id": str(model_id),
        "name": str(_first(raw, "Title", "title", "Name", "name") or "Untitled model")[:120],
        "creator": str(creator or "unknown creator")[:120],
        "license": license_name,
        "license_url": licence_url.group(0).rstrip(".,") if licence_url else LICENSE_URLS[license_name],
        "attribution": attribution or f"\"{_first(raw, 'Title', 'title') or 'Untitled model'}\" by {creator or 'unknown creator'}, https://poly.pizza/m/{model_id}",
        "description": str(_first(raw, "Description", "description") or "")[:200],
        "source_url": f"https://poly.pizza/m/{model_id}",
        "category": str(_first(raw, "Category", "category") or "")[:60],
        "tags": [str(tag)[:40] for tag in tags][:8] if isinstance(tags, list) else [],
        "triangles": triangles,
        "download": str(download),
    }


def _api_error(response: httpx.Response) -> OnlineLibraryError:
    messages = {401: "Poly Pizza rejected the API key. Check POLY_PIZZA_API_KEY on the agent computer.",
                403: "Poly Pizza denied access. Check the API key's plan and credits.",
                404: "That Poly Pizza model no longer exists. Search again.",
                429: "Poly Pizza rate limit or API credits reached. Try again later."}
    return OnlineLibraryError(502 if response.status_code != 404 else 404,
                              messages.get(response.status_code, f"Poly Pizza request failed (HTTP {response.status_code})."))


async def search(query: str, limit: int = MAX_RESULTS) -> dict:
    """Planner tool result: usable models only, without download links."""
    if not isinstance(query, str) or not 1 <= len(query.strip()) <= 200:
        return {"error": "query must be 1 to 200 characters"}
    if not available():
        return {"available": False, "results": [],
                "message": "The online library is not configured on the agent computer. Offer generation instead."}
    try:
        async with _client(15) as client:
            response = await client.get("/search/" + quote(query.strip(), safe=""), params={"Limit": 32})
        if not response.is_success:
            raise _api_error(response)
        data = response.json()
    except httpx.TimeoutException:
        return {"available": False, "results": [], "message": "Poly Pizza did not answer in time. Offer generation or try later."}
    except httpx.RequestError:
        return {"available": False, "results": [], "message": "Cannot reach Poly Pizza. Check the agent computer's network."}
    except OnlineLibraryError as error:
        return {"available": False, "results": [], "message": str(error)}
    except ValueError:
        return {"available": False, "results": [], "message": "Poly Pizza returned an invalid search response."}
    raw = data if isinstance(data, list) else _first(data, "results", "Results", "models", "Models") or []
    models = [model for model in (parse_model(item) for item in raw) if model is not None][:limit]
    return {"available": True, "query": query.strip(),
            "results": [{key: value for key, value in model.items() if key != "download"} for model in models],
            "message": "" if models else "No usable model matched (CC0 or CC-BY, at most 20,000 triangles). Try a simpler noun, or offer generation."}


async def fetch(model_id: str) -> dict:
    """Metadata plus GLB bytes for Unity, after the same license and size checks as search."""
    if not MODEL_ID.match(model_id or ""):
        raise OnlineLibraryError(400, "Invalid Poly Pizza model id.")
    if not available():
        raise OnlineLibraryError(503, "The online library is not configured on the agent computer.")
    try:
        async with _client(30) as client:
            response = await client.get("/model/" + model_id)
        if not response.is_success:
            raise _api_error(response)
        model = parse_model(response.json())
        if model is None:
            raise OnlineLibraryError(422, "That model is not usable here (license, size or missing GLB).")
        # Files can live on another host; the API key is only sent to the API.
        if model["download"].startswith(("http://", "https://")):
            async with httpx.AsyncClient(timeout=60, follow_redirects=True, transport=transport) as files:
                download = await files.get(model["download"])
        else:
            async with _client(60) as client:
                download = await client.get(model["download"])
        if not download.is_success:
            raise _api_error(download)
        glb = download.content
    except httpx.TimeoutException:
        raise OnlineLibraryError(504, "Poly Pizza download timed out. Try again.") from None
    except httpx.RequestError:
        raise OnlineLibraryError(502, "Cannot reach Poly Pizza. Check the agent computer's network.") from None
    except ValueError:
        raise OnlineLibraryError(502, "Poly Pizza returned an invalid model response.") from None
    if len(glb) > MAX_GLB_BYTES:
        raise OnlineLibraryError(413, "That model file is too large for the headset.")
    if glb[:4] != b"glTF":
        raise OnlineLibraryError(502, "Poly Pizza did not return a binary glTF (GLB) file.")
    model["glb"] = glb
    return model


@router.get("/online/health")
def health():
    return {"installed": available(), "provider": "Poly Pizza", "max_triangles": MAX_TRIANGLES}


@router.get("/online/polypizza/{model_id}")
async def download(model_id: str):
    try:
        model = await fetch(model_id)
    except OnlineLibraryError as error:
        logger.warning("Online model %s failed: %s", model_id, error)
        raise HTTPException(error.status, str(error)) from None
    glb = model.pop("glb")
    model.pop("download", None)
    return JSONResponse(model | {"glb_base64": base64.b64encode(glb).decode("ascii")})
