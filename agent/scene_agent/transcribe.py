"""Transcribe a recorded WAV clip on the agent host."""

import logging
import os
from collections.abc import Awaitable, Callable

import httpx

logger = logging.getLogger(__name__)

API_URL = "https://api.openai.com/v1/audio/transcriptions"
REQUEST_TIMEOUT_SECONDS = 60.0

# Recorded speech uses one transcription request, without a Live session.
DEFAULT_MODEL = "gpt-4o-mini-transcribe"


class TranscriptionError(RuntimeError):
    """Raised with a message suitable for showing on the wrist UI."""


async def transcribe_openai(audio: bytes, model: str | None, language: str | None) -> str:
    api_key = os.environ.get("OPENAI_API_KEY")
    if not api_key:
        raise TranscriptionError("OPENAI_API_KEY is not set on the agent service")
    model = model or os.environ.get("OPENAI_TRANSCRIBE_MODEL", DEFAULT_MODEL)
    data = {"model": model, "response_format": "json"}
    # Leaving language unset lets the model detect it, which matters if the study
    # is run in German. Set OPENAI_TRANSCRIBE_LANGUAGE to pin it.
    language = language or os.environ.get("OPENAI_TRANSCRIBE_LANGUAGE")
    if language:
        data["language"] = language

    try:
        async with httpx.AsyncClient(timeout=REQUEST_TIMEOUT_SECONDS) as client:
            response = await client.post(
                API_URL,
                headers={"Authorization": f"Bearer {api_key}"},
                files={"file": ("utterance.wav", audio, "audio/wav")},
                data=data,
            )
    except httpx.HTTPError as error:
        raise TranscriptionError(f"could not reach OpenAI: {error}") from error

    if response.status_code != 200:
        detail = response.text[:200].replace("\n", " ")
        raise TranscriptionError(f"OpenAI returned {response.status_code}: {detail}")

    try:
        text = response.json()["text"]
        if not isinstance(text, str):
            raise ValueError("Invalid transcript")
        text = text.strip()
    except (ValueError, KeyError, TypeError):
        raise TranscriptionError("OpenAI returned an invalid transcript. Try recording again.") from None
    logger.info(
        "Transcribed %d KB with %s: %r", len(audio) // 1024, model,
        text[:80] + ("..." if len(text) > 80 else ""),
    )
    return text


TRANSCRIBERS: dict[str, Callable[[bytes, str | None, str | None], Awaitable[str]]] = {
    "openai": transcribe_openai,
}


async def transcribe_wav(audio: bytes, language: str | None = None) -> str:
    """Return the selected provider's transcript or raise TranscriptionError."""
    provider_id = os.environ.get("TRANSCRIBER_PROVIDER", "openai").lower()
    provider = TRANSCRIBERS.get(provider_id)
    if provider is None:
        choices = ", ".join(TRANSCRIBERS)
        raise TranscriptionError(f"Unknown transcription provider. Choose {choices} in the agent configuration.")
    if not audio:
        raise TranscriptionError("no audio received")
    model = os.environ.get("TRANSCRIBER_MODEL")
    language = language or os.environ.get("TRANSCRIBER_LANGUAGE")
    return await provider(audio, model, language)
