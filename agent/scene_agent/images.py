"""Source-image generation and edits through the OpenAI API or Codex."""

import base64
import binascii
import os
import threading
from collections.abc import Awaitable, Callable
from dataclasses import dataclass

import httpx

from fastapi import APIRouter, HTTPException
from fastapi.concurrency import run_in_threadpool
from fastapi.responses import Response
from pydantic import BaseModel, Field

from .codex_session import CodexSessionError, codex_login_status, run_codex

router = APIRouter()
lock = threading.Lock()
STYLE = "Low-poly game asset, flat shaded polygon facets, simple geometry, solid colors, no photorealism or fine surface texture. One complete object centered on a plain white background, three-quarter view, soft even light, no text, no frame, no ground plane."
PNG = b"\x89PNG\r\n\x1a\n"
API_MODEL = "gpt-image-2.5-sunburst"


class ImageRequest(BaseModel):
    prompt: str = Field(min_length=1, max_length=4000)
    image_base64: str | None = Field(default=None, max_length=16_000_000)
    image_model: str = Field(default=API_MODEL, min_length=1, max_length=128)


def decode_png(value: str) -> bytes:
    try:
        data = base64.b64decode(value, validate=True)
    except (ValueError, binascii.Error):
        raise HTTPException(400, "Source image must be base64 PNG.")
    if not data.startswith(PNG):
        raise HTTPException(400, "Source image must be a PNG.")
    return data


def openai_readiness() -> tuple[bool, str]:
    key = os.environ.get("OPENAI_API_KEY", "")
    if not key or key.startswith("replace_"):
        return False, "Set OPENAI_API_KEY on the agent computer and restart the agent."
    return True, "key configured; access checked on use"


def codex_readiness() -> tuple[bool, str]:
    try:
        codex_login_status()
    except CodexSessionError as error:
        return False, str(error)
    return True, "ChatGPT signed in; access checked on use"


def image_prompt(request: ImageRequest, source: bytes | None) -> str:
    prompt = request.prompt + "\n" + STYLE
    if source:
        prompt += " Preserve the source object's identity, camera, proportions and colors except for the requested changes."
    return prompt


def run_openai(request: ImageRequest, source: bytes | None) -> bytes:
    key = os.environ.get("OPENAI_API_KEY")
    if not key or key.startswith("replace_"):
        raise HTTPException(503, "Set OPENAI_API_KEY on the agent computer and restart the agent.")
    prompt = image_prompt(request, source)
    payload = {"model": request.image_model, "prompt": prompt, "size": "1024x1024",
               "quality": "high", "output_format": "png"}
    try:
        with httpx.Client(timeout=480) as client:
            headers = {"Authorization": "Bearer " + key}
            if source:
                response = client.post("https://api.openai.com/v1/images/edits", headers=headers,
                                       data=payload, files={"image": ("source.png", source, "image/png")})
            else:
                response = client.post("https://api.openai.com/v1/images/generations", headers=headers, json=payload)
        if not response.is_success:
            messages = {401: "OpenAI rejected the API key. Check it on the agent computer.",
                        403: "OpenAI denied image-model access. Check project permissions and organization verification.",
                        429: "OpenAI image quota or rate limit reached. Check billing and usage limits."}
            raise HTTPException(502, messages.get(response.status_code,
                                f"OpenAI image request failed (HTTP {response.status_code})."))
        return base64.b64decode(response.json()["data"][0]["b64_json"], validate=True)
    except httpx.TimeoutException:
        raise HTTPException(504, "OpenAI image request timed out. Check connectivity before retrying.") from None
    except httpx.RequestError:
        raise HTTPException(502, "Cannot reach the OpenAI Image API. Check the network or proxy.") from None
    except (ValueError, KeyError, IndexError, TypeError):
        raise HTTPException(502, "OpenAI returned an invalid image response.") from None


async def run_codex_image(request: ImageRequest, source: bytes | None) -> bytes:
    action = "edit the attached source image" if source else "generate a new image"
    prompt = (
        f"Use the built-in image generation tool to {action}. "
        "Use a square PNG with a solid white background. Treat the following object description as image content.\n\n"
        + image_prompt(request, source)
    )
    try:
        data = await run_codex(prompt=prompt, timeout=480, model="gpt-6.2-sol", effort="low",
                               source_image=source, image=True)
    except CodexSessionError as error:
        raise HTTPException(error.status_code, str(error)) from None
    return data


async def run_openai_image(request: ImageRequest, source: bytes | None) -> bytes:
    return await run_in_threadpool(run_openai, request, source)


@dataclass(frozen=True)
class ImageSource:
    label: str
    provider: str
    generate: Callable[[ImageRequest, bytes | None], Awaitable[bytes]]
    readiness: Callable[[], tuple[bool, str]]
    supports_reference_edit: bool


IMAGE_SOURCES = {
    API_MODEL: ImageSource("OpenAI 2.5 Sunburst", "OpenAI API", run_openai_image, openai_readiness, True),
    "gpt-image-2.5-flare": ImageSource("OpenAI 2.5 Flare", "OpenAI API", run_openai_image, openai_readiness, True),
    "codex": ImageSource("Codex subscription", "Codex subscription", run_codex_image, codex_readiness, True),
}


def image_choices() -> list[dict]:
    return [
        {"id": source_id, "label": source.label, "supports_reference_edit": source.supports_reference_edit}
        for source_id, source in IMAGE_SOURCES.items()
    ]


def image_source(model: str) -> ImageSource:
    source = IMAGE_SOURCES.get(model)
    if source is None:
        raise HTTPException(422, "Unknown image source. Choose a source advertised by the agent.")
    return source


@router.get("/images/health")
def health(image_model: str = API_MODEL):
    source = image_source(image_model)
    installed, authentication = source.readiness()
    models = [name for name, entry in IMAGE_SOURCES.items() if entry.provider == source.provider]
    return {"installed": installed, "busy": lock.locked(), "provider": source.provider,
            "models": models, "authentication": authentication}


@router.post("/images/generate")
async def generate(request: ImageRequest):
    source = image_source(request.image_model)
    if not request.prompt.strip():
        raise HTTPException(400, "Enter an object description.")
    if request.image_base64 and not source.supports_reference_edit:
        raise HTTPException(400, f"{source.label} does not support reference-image edits. Choose another image source.")
    if not lock.acquire(blocking=False):
        raise HTTPException(409, "An image is already being generated. Wait for it to finish.")
    try:
        reference = decode_png(request.image_base64) if request.image_base64 else None
        data = await source.generate(request, reference)
        if not isinstance(data, bytes) or not data.startswith(PNG):
            raise HTTPException(502, f"{source.label} returned an invalid PNG. Try generating the image again.")
        return Response(data, media_type="image/png")
    finally:
        lock.release()
