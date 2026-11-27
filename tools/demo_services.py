"""Local development startup, used by Unity's Services menu.

python tools/demo_services.py agent
python tools/demo_services.py start-local
python tools/demo_services.py stop-local
The agent stays up across Play sessions.
"""
import argparse
import json
import os
from pathlib import Path
import socket
import subprocess
import sys
import time
import urllib.request
from service_environment import environment

ROOT = Path(__file__).resolve().parents[1]
LOGS = ROOT / "Logs/demo-services"
NO_WINDOW = subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0


def get_json(url):
    with urllib.request.urlopen(url, timeout=3) as response:
        return json.load(response)


def listening(port):
    with socket.socket() as connection:
        connection.settimeout(.5)
        return connection.connect_ex(("127.0.0.1", port)) == 0


def start_agent():
    # A second click must not create a second service or overwrite its log.
    if listening(8765):
        if get_json("http://127.0.0.1:8765/openapi.json").get("info", {}).get("title") != "scene-agent":
            raise RuntimeError("Port 8765 belongs to another application.")
        print("Agent already running", flush=True)
        return
    LOGS.mkdir(parents=True, exist_ok=True)
    with (LOGS / "agent.log").open("a", encoding="utf-8") as log:
        process = subprocess.Popen([sys.executable, str(ROOT / "agent/run.py")], cwd=ROOT,
                                   stdout=log, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL,
                                   creationflags=NO_WINDOW)
    for _ in range(40):
        if process.poll() is not None:
            raise RuntimeError("Agent failed to start. See Logs/demo-services/agent.log.")
        try:
            if get_json("http://127.0.0.1:8765/openapi.json")["info"]["title"] == "scene-agent":
                print("Agent ready", flush=True)
                return
        except (OSError, ValueError, KeyError):
            pass
        time.sleep(.5)
    raise RuntimeError("Agent startup timed out. See Logs/demo-services/agent.log.")


def service_status():
    local = local_status() if sys.platform == "win32" else "Local GPU: Windows Docker host required"
    print(json.dumps({"local": local}), flush=True)


def local_status():
    local = "Local GPU: Docker unavailable"
    try:
        result = subprocess.run(["docker", "inspect", "--format", "{{.State.Status}}", "scenegen-local-gpu"],
                                capture_output=True, text=True, timeout=8, creationflags=NO_WINDOW)
        if result.returncode == 0:
            local = "Local GPU: " + result.stdout.strip()
            if result.stdout.strip() == "running":
                try:
                    health = get_json("http://127.0.0.1:8766/health")
                    if health.get("ready"):
                        local = "Local GPU: ready" + (" (busy)" if health.get("busy") else "")
                    else:
                        local = "Local GPU: " + (health.get("error") or health.get("stage") or "not ready")
                except (OSError, ValueError):
                    local = "Local GPU: running, HTTP not responding. Loading or stalled; check local GPU logs."
        else:
            engine = subprocess.run(["docker", "info", "--format", "{{.OSType}}"],
                                    capture_output=True, text=True, timeout=8, creationflags=NO_WINDOW)
            local = "Local GPU: stopped" if engine.returncode == 0 else "Local GPU: start Docker Desktop"
    except (OSError, subprocess.TimeoutExpired):
        pass
    return local


def local_service(action, model="trellis2_image"):
    """Start/stop only the named local container, on an explicit menu action."""
    if os.name != "nt":
        raise RuntimeError("The local launcher requires Windows Docker Desktop.")
    if action == "start":
        result = subprocess.run(["docker", "inspect", "--format", "{{.State.Running}}", "scenegen-local-gpu"],
                                capture_output=True, text=True, timeout=8, creationflags=NO_WINDOW)
        if result.returncode == 0 and result.stdout.strip() == "true":
            try:
                health = get_json("http://127.0.0.1:8766/health")
            except (OSError, ValueError):
                raise RuntimeError("Local GPU container is running, but HTTP is not responding. It may be loading or stalled. Check docker logs --tail 80 scenegen-local-gpu.") from None
            if not health.get("ready"):
                raise RuntimeError(health.get("error") or (health.get("stage", "Local GPU is not ready") + ". Wait for startup, then refresh status."))
            if model not in health.get("models", []):
                raise RuntimeError("The running GPU service does not support " + model + ". Stop local GPU, then start the selected model.")
            print("Local GPU already supports " + model + ". It loads the selected model on the next generation request.", flush=True)
            return
    family = "trellis2" if model == "trellis2_image" else "trellis1"
    result = subprocess.run(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                             str(ROOT / "gen_service/run_local.ps1"), action, "-Model", family],
                            env=environment() if action == "start" else None,
                            capture_output=True, text=True, timeout=60, creationflags=NO_WINDOW)
    if result.returncode:
        raise RuntimeError("Local GPU could not " + action + ". Check Docker and run python tools/setup_lab.py setup --model " + family + ". " + result.stderr[-600:])
    print("Local GPU starting; waiting for model loading." if action == "start" else "Local GPU stopped.", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("agent", "service-status", "start-local", "stop-local"))
    parser.add_argument("--model", choices=("trellis1_image", "trellis2_image"), default="trellis2_image")
    args = parser.parse_args()
    try:
        {"agent": start_agent, "service-status": service_status, "start-local": lambda: local_service("start", args.model),
         "stop-local": lambda: local_service("stop", args.model)}[args.action]()
    except (OSError, RuntimeError, ValueError, subprocess.TimeoutExpired) as error:
        print(str(error), file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
