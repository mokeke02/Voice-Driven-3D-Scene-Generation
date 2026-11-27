"""Host Python paths and server environment shared by setup and service launchers."""
import os
from pathlib import Path
import sys
import tomllib

ROOT = Path(__file__).resolve().parents[1]

SETTINGS = {
    "planner": {
        "provider": ("AGENT_BACKEND", str),
        "model": ("AGENT_MODEL", str),
        "effort": ("AGENT_EFFORT", str),
    },
    "transcription": {
        "provider": ("TRANSCRIBER_PROVIDER", str),
        "model": ("TRANSCRIBER_MODEL", str),
        "language": ("TRANSCRIBER_LANGUAGE", str),
    },
    "live_voice": {
        "model": ("OPENAI_LIVE_MODEL", str),
        "voice": ("OPENAI_LIVE_VOICE", str),
        "idle_minutes": ("OPENAI_LIVE_IDLE_MINUTES", (int, float)),
    },
    "generation": {"enabled": ("MODULE_2", bool)},
    "online_library": {
        "enabled": ("ONLINE_LIBRARY", bool),
        "api_base": ("POLY_PIZZA_API_BASE", str),
    },
    "skybox": {"style_id": ("BLOCKADE_SKYBOX_STYLE_ID", int)},
    "lab": {"image_source": ("SCENEGEN_LAB_IMAGE_SOURCE", str)},
}


def agent_python():
    return ROOT / "agent/.venv" / ("Scripts/python.exe" if sys.platform == "win32" else "bin/python")


def settings_environment(path):
    if not path.exists():
        return {}
    try:
        with path.open("rb") as file:
            config = tomllib.load(file)
    except (UnicodeError, tomllib.TOMLDecodeError):
        raise ValueError(f"Invalid TOML in {path}. Check the syntax in that file.") from None

    values = {}
    for section, options in config.items():
        if section not in SETTINGS or not isinstance(options, dict):
            raise ValueError(f"Unknown settings section in {path.name}: {section}")
        for name, value in options.items():
            if name not in SETTINGS[section]:
                raise ValueError(f"Unknown setting in {path.name}: {section}.{name}")
            variable, expected_type = SETTINGS[section][name]
            valid_types = expected_type if isinstance(expected_type, tuple) else (expected_type,)
            if type(value) not in valid_types:
                raise ValueError(f"Wrong value type for {section}.{name} in {path.name}")
            values[variable] = str(value)
    return values


def dotenv_environment(path):
    values = {}
    if path.exists():
        for line in path.read_text(encoding="utf-8-sig").splitlines():
            line = line.split(" #", 1)[0].strip()
            if not line or line.startswith("#") or "=" not in line:
                continue
            key, value = line.split("=", 1)
            values.setdefault(key.strip(), value.strip().strip("'\""))
    return values


def environment():
    agent = ROOT / "agent"
    return {**dotenv_environment(agent / ".env"), **settings_environment(agent / "settings.toml"), **os.environ}
