"""Start the agent with its project settings and credentials."""

from pathlib import Path
import subprocess
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
from tools.service_environment import agent_python, environment


def main():
    python = agent_python()
    if not python.exists():
        sys.exit("Create agent/.venv and install agent/requirements.txt. See agent/README.md.")
    try:
        env = environment()
    except (ValueError, OSError) as error:
        sys.exit(str(error))
    if len(sys.argv) > 1:
        env["AGENT_BACKEND"] = sys.argv[1]
    return subprocess.call(
        [str(python), "-m", "uvicorn", "scene_agent.main:app", "--host", "0.0.0.0", "--port", "8765"],
        cwd=HERE, env=env,
    )


if __name__ == "__main__":
    sys.exit(main())
