"""Skybox resolution (issue #9, decision D1).

The local skybox library is primary: the prompt is resolved against
agent/skybox_library.json through the same lexical score() as category
snapping, and a match returns a file://skybox/<id> reference that Unity maps to
a local material, deterministic and with no network call. Only when the library
has no match does the live Blockade Labs path run, and only when a key is
present. Without either, this returns None and Unity shows its procedural sky.
"""

import asyncio
import json
import logging
import os
from pathlib import Path

import httpx

from . import catalog

logger = logging.getLogger(__name__)

API_BASE = "https://backend.blockadelabs.com/api/v1"
POLL_INTERVAL_SECONDS = 3
MAX_POLLS = 40  # 2 minutes

# Entries look like {"id": "beach_sunset", "description": "sandy beach at sunset"}.
# Unity's SkyboxController maps each id to a material.
LIBRARY_PATH = Path(__file__).resolve().parent.parent / "skybox_library.json"

# Prompts are sentences, so a lower bar than category snapping: one or two
# matching content words out of a short prompt should already select an entry.
LIBRARY_THRESHOLD = 0.3


def _load_library() -> list[dict]:
    try:
        entries = json.loads(LIBRARY_PATH.read_text(encoding="utf-8"))
        return entries if isinstance(entries, list) else []
    except FileNotFoundError:
        return []
    except (json.JSONDecodeError, OSError):
        logger.warning("Could not read %s, skybox library disabled", LIBRARY_PATH)
        return []


async def resolve_skybox_url(prompt: str) -> str | None:
    """Library match first, then Blockade behind its key, else None.

    Entries marked "procedural" (ordinary day, night, cloud and storm skies) are
    drawn by Unity's procedural sky, which follows time of day and weather. A
    prompt matching one returns None without generation, so a static photo never
    contradicts the weather (stars over falling snow)."""
    best, best_score = None, 0.0
    for entry in _load_library():
        candidate = f"{entry.get('id', '')} {entry.get('description', '')}"
        s = catalog.score(prompt, candidate)
        if s > best_score:
            best, best_score = entry, s
    best_id = best.get("id") if best else None
    if best_id and best_score >= LIBRARY_THRESHOLD and best.get("procedural"):
        logger.info("Skybox %r is an ordinary sky (%s): procedural sky", prompt, best_id)
        return None
    if best_id and best_score >= LIBRARY_THRESHOLD:
        logger.info("Skybox library hit: %r -> %s (score %.2f)", prompt, best_id, best_score)
        return f"file://skybox/{best_id}"
    return await generate_skybox_url(prompt)


async def generate_skybox_url(prompt: str) -> str | None:
    """Returns an equirectangular image URL for the prompt, or None."""
    # SETUP: export BLOCKADE_LABS_API_KEY to enable generated skyboxes.
    api_key = os.environ.get("BLOCKADE_LABS_API_KEY")
    if not api_key:
        logger.info("BLOCKADE_LABS_API_KEY not set, skybox falls back to static")
        return None

    # SETUP: pick a style id from GET /api/v1/skybox/styles for your account.
    style_id = int(os.environ.get("BLOCKADE_SKYBOX_STYLE_ID", "67"))
    headers = {"x-api-key": api_key}

    try:
        async with httpx.AsyncClient(timeout=30) as client:
            response = await client.post(
                f"{API_BASE}/skybox",
                json={"prompt": prompt, "skybox_style_id": style_id},
                headers=headers,
            )
            response.raise_for_status()
            request_id = response.json()["id"]

            for _ in range(MAX_POLLS):
                await asyncio.sleep(POLL_INTERVAL_SECONDS)
                poll = await client.get(
                    f"{API_BASE}/imagine/requests/{request_id}", headers=headers
                )
                poll.raise_for_status()
                body = poll.json()
                data = body.get("request", body)
                status = data.get("status")
                if status == "complete":
                    return data.get("file_url") or None
                if status in ("error", "abort"):
                    logger.warning("Skybox generation ended with status %s", status)
                    return None
            logger.warning("Skybox generation timed out")
    except Exception:
        logger.exception("Skybox generation failed")
    return None
