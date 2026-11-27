"""Local Codex app-server turns using its managed ChatGPT login."""

import asyncio
import base64
import json
import os
import shutil
import subprocess
from pathlib import Path
from tempfile import TemporaryDirectory

LOGIN_HELP = "On the agent computer, run codex login and choose Sign in with ChatGPT."
PNG = b"\x89PNG\r\n\x1a\n"
_ENV_KEYS = {
    "PATH", "PATHEXT", "SYSTEMROOT", "SYSTEMDRIVE", "WINDIR", "COMSPEC",
    "HOME", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "PROGRAMDATA",
    "TMP", "TEMP", "TMPDIR", "CODEX_HOME", "LANG", "LC_ALL", "XDG_RUNTIME_DIR",
    "DBUS_SESSION_BUS_ADDRESS", "SSL_CERT_FILE", "SSL_CERT_DIR",
}


class CodexSessionError(RuntimeError):
    def __init__(self, message: str, status_code: int = 502):
        super().__init__(message)
        self.status_code = status_code


def _executable() -> str:
    executable = shutil.which("codex")
    if not executable:
        raise CodexSessionError("Install the Codex CLI on the agent computer. " + LOGIN_HELP, 503)
    return executable


def _environment() -> dict[str, str]:
    return {key: value for key, value in os.environ.items() if key.upper() in _ENV_KEYS}


def codex_login_status() -> None:
    try:
        result = subprocess.run([_executable(), "login", "status"], env=_environment(),
                                capture_output=True, timeout=5, check=False)
    except (OSError, subprocess.TimeoutExpired):
        raise CodexSessionError("Could not check Codex sign-in. " + LOGIN_HELP, 503) from None
    if result.returncode or b"Logged in using ChatGPT" not in result.stdout + result.stderr:
        raise CodexSessionError(LOGIN_HELP, 503)


def _turn_error(error: dict) -> CodexSessionError:
    detail = str(error.get("message", "")).lower()
    if any(word in detail for word in ("usage limit", "rate limit", "quota", "429")):
        return CodexSessionError("Codex usage limit reached. Check your ChatGPT plan or try again later.", 429)
    if any(word in detail for word in ("401", "unauthorized", "refresh token", "sign in")):
        return CodexSessionError(LOGIN_HELP, 503)
    if any(word in detail for word in ("model", "effort")):
        return CodexSessionError("Codex rejected the selected model or effort. Choose another in Settings.")
    return CodexSessionError("Codex could not complete the request. Try again or check Codex on the agent computer.")


class _AppServer:
    """One isolated stdio connection for one ephemeral turn."""

    def __init__(self, process: asyncio.subprocess.Process):
        self.process = process
        self.request_id = 0

    async def send(self, message: dict) -> None:
        self.process.stdin.write((json.dumps(message) + "\n").encode())
        await self.process.stdin.drain()

    async def receive(self) -> dict:
        while line := await self.process.stdout.readline():
            message = json.loads(line)
            if "method" in message and "id" in message:
                await self.send({"id": message["id"], "error": {"code": -32601, "message": "Tool unavailable"}})
            else:
                return message
        raise CodexSessionError("Codex stopped before sending a result. Check the Codex installation.")

    async def request(self, method: str, params: dict) -> dict:
        self.request_id += 1
        request_id = self.request_id
        await self.send({"id": request_id, "method": method, "params": params})
        while True:
            message = await self.receive()
            if message.get("id") == request_id:
                if "error" in message:
                    raise _turn_error(message["error"])
                return message["result"]

    async def turn(self, params: dict, image: bool) -> str | bytes:
        # A server may emit notifications before its turn/start reply.
        self.request_id += 1
        await self.send({"id": self.request_id, "method": "turn/start", "params": params})
        text = ""
        image_result = None
        while True:
            message = await self.receive()
            if message.get("id") == self.request_id and "error" in message:
                raise _turn_error(message["error"])
            payload = message.get("params", {})
            if message.get("method") == "item/completed":
                item = payload["item"]
                if item["type"] == "agentMessage":
                    text = item["text"]
                elif image and item["type"] == "imageGeneration" and not item.get("failure"):
                    image_result = item
            elif message.get("method") == "turn/completed":
                turn = payload["turn"]
                if turn["status"] != "completed":
                    raise _turn_error(turn.get("error") or {})
                if image and image_result:
                    return _image_bytes(image_result)
                if not image and text:
                    return text
                raise CodexSessionError("Codex did not produce a PNG." if image else "Codex returned no scene plan.")


def _image_bytes(item: dict) -> bytes:
    if item.get("result"):
        try:
            data = base64.b64decode(item["result"], validate=True)
            if data.startswith(PNG):
                return data
        except ValueError:
            pass
    if item.get("savedPath"):
        path = Path(item["savedPath"]).resolve()
        codex_home = Path(os.environ.get("CODEX_HOME") or Path.home() / ".codex")
        if path.is_relative_to((codex_home / "generated_images").resolve()):
            data = path.read_bytes()
            if data.startswith(PNG):
                return data
    raise CodexSessionError("Codex returned an unreadable PNG.")


async def run_codex(*, prompt: str, timeout: float, model: str, effort: str,
                    output_schema: dict | None = None, source_image: bytes | None = None,
                    image: bool = False) -> str | bytes:
    with TemporaryDirectory(prefix="scenegen-codex-") as directory:
        try:
            async with asyncio.timeout(timeout):
                process = await asyncio.create_subprocess_exec(
                    _executable(), "app-server",
                    "-c", 'forced_login_method="chatgpt"',
                    "-c", "mcp_servers={}", "-c", "plugins={}",
                    "-c", "features.hooks=false", "-c", "features.apps=false",
                    "-c", "features.memory_tool=false",
                    "-c", "features.image_generation=" + str(image).lower(),
                    cwd=directory, env=_environment(), limit=24 * 1024 * 1024,
                    stdin=asyncio.subprocess.PIPE, stdout=asyncio.subprocess.PIPE,
                    stderr=asyncio.subprocess.DEVNULL,
                )
                try:
                    server = _AppServer(process)
                    await server.request("initialize", {
                        "clientInfo": {"name": "scene_gen", "version": "1"},
                        "capabilities": {"experimentalApi": True},
                    })
                    await server.send({"method": "initialized"})
                    account = (await server.request("account/read", {})).get("account")
                    if not account or account.get("type") != "chatgpt":
                        raise CodexSessionError(LOGIN_HELP, 503)
                    thread = await server.request("thread/start", {
                        "modelProvider": "openai", "model": model,
                        "allowProviderModelFallback": False, "serviceTier": "default",
                        "cwd": directory, "approvalPolicy": "never", "sandbox": "read-only",
                        "environments": [], "ephemeral": True,
                        "baseInstructions": "You are part of a 3D scene authoring application. Follow the task supplied for this turn.",
                    })
                    inputs = [{"type": "text", "text": prompt, "text_elements": []}]
                    if source_image is not None:
                        reference = Path(directory) / "reference.png"
                        reference.write_bytes(source_image)
                        inputs.append({"type": "localImage", "path": str(reference)})
                    response = await server.turn({
                        "threadId": thread["thread"]["id"], "input": inputs,
                        "effort": effort, "outputSchema": output_schema,
                    }, image)
                    return response
                finally:
                    if process.returncode is None:
                        try:
                            process.kill()
                        except ProcessLookupError:
                            pass
                    await process.wait()
        except TimeoutError:
            raise CodexSessionError("Codex timed out. Try again or select a lower planning effort.", 504) from None
        except (OSError, ValueError, KeyError, TypeError):
            raise CodexSessionError("Could not run Codex. Update the Codex CLI on the agent computer and try again.") from None
