"""Run no-key tests from any directory, without Unity, Docker, a GPU, or paid APIs.

Install requirements-dev.txt first. The temporary fake agent uses a free loopback
port and is stopped on exit. Existing agent services are not changed.
"""
import asyncio
import importlib.util
import os
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
import time

ROOT = Path(__file__).resolve().parents[1]


def check_environment():
    env = os.environ.copy()
    for name in list(env):
        if name.endswith(("API_KEY", "_TOKEN", "_SECRET")) or name.startswith(("AGENT_", "SCENEGEN_", "TRANSCRIBER_")):
            env.pop(name)
    env.update(AGENT_BACKEND="fake", MODULE_2="1", PYTHONUTF8="1",
               PYTHONPATH=os.pathsep.join((str(ROOT / "agent"), str(ROOT / "tools"))))
    return env


def replay(env):
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        port = listener.getsockname()[1]
    with tempfile.TemporaryFile(mode="w+b") as log:
        server = subprocess.Popen(
            [sys.executable, "-m", "uvicorn", "scene_agent.main:app", "--host", "127.0.0.1",
             "--port", str(port)], cwd=ROOT / "agent", env=env, stdout=log, stderr=log)
        try:
            deadline = time.monotonic() + 20
            while True:
                if server.poll() is not None:
                    raise RuntimeError("The temporary agent exited before it was ready.")
                try:
                    with socket.create_connection(("127.0.0.1", port), timeout=.2):
                        break
                except OSError:
                    if time.monotonic() >= deadline:
                        raise TimeoutError("The temporary agent did not start within 20 seconds.")
                    time.sleep(.1)
            spec = importlib.util.spec_from_file_location("replay_client", ROOT / "agent/tests/replay_client.py")
            client = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(client)
            client.URL = f"ws://127.0.0.1:{port}/ws?backend=fake"
            asyncio.run(asyncio.wait_for(client.run(), timeout=60))
        except BaseException:
            log.seek(0)
            print(log.read().decode("utf-8", errors="replace"), file=sys.stderr)
            raise
        finally:
            server.terminate()
            try:
                server.wait(timeout=5)
            except subprocess.TimeoutExpired:
                server.kill()
                server.wait()


def main():
    env = check_environment()
    # Field-name parity is collected with the agent tests.
    subprocess.run([sys.executable, "-m", "pytest", "-q", "agent/tests", "tools", "tests/unity"],
                   cwd=ROOT, env=env, check=True)
    replay(env)
    print("Checks passed: Python tests, protocol field parity, and fake WebSocket replay.")


if __name__ == "__main__":
    main()
