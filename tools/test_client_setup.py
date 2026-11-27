"""Agent configuration and GPU setup checks."""
import json
from pathlib import Path
import sys
import threading
from unittest.mock import Mock

import pytest
import setup_lab as lab
import service_environment as host

def test_project_settings_and_credentials_have_clear_precedence(tmp_path, monkeypatch):
    agent = tmp_path / "agent"
    agent.mkdir()
    (agent / ".env").write_text("OPENAI_API_KEY=fixture-key\nAGENT_BACKEND=openai\n", encoding="utf-8")
    settings = agent / "settings.toml"
    settings.write_text('[planner]\nprovider = "codex"\n[transcription]\nlanguage = "de"\n[generation]\nenabled = false\n', encoding="utf-8")
    monkeypatch.setattr(host, "ROOT", tmp_path)
    for name in ("OPENAI_API_KEY", "AGENT_BACKEND", "TRANSCRIBER_LANGUAGE", "MODULE_2"):
        monkeypatch.delenv(name, raising=False)

    values = host.environment()
    assert values["OPENAI_API_KEY"] == "fixture-key"
    assert values["AGENT_BACKEND"] == "codex"
    assert values["TRANSCRIBER_LANGUAGE"] == "de"
    assert values["MODULE_2"].lower() == "false"
    monkeypatch.setenv("AGENT_BACKEND", "fake")
    assert host.environment()["AGENT_BACKEND"] == "fake"

    settings.write_text('[planner]\nprovider = 2\n', encoding="utf-8")
    with pytest.raises(ValueError, match=r"planner\.provider"):
        host.environment()


def test_failed_startup_stops_without_waiting(monkeypatch):
    monkeypatch.setattr(lab.subprocess, "run", Mock(return_value=Mock(returncode=0, stdout='{"Running":true}')))
    monkeypatch.setattr(lab, "get_json", Mock(return_value={"ready": False, "startup_state": "failed", "error": "CUDA check failed"}))
    sleep = Mock(side_effect=AssertionError("Do not wait after failure"))
    monkeypatch.setattr(lab.time, "sleep", sleep)
    with pytest.raises(RuntimeError, match="CUDA check failed"):
        lab.wait_ready()
    sleep.assert_not_called()


def test_live_log_is_flushed_before_process_exits_and_redacts_secrets(tmp_path, monkeypatch):
    monkeypatch.setattr(lab, "LOGS", tmp_path)
    monkeypatch.setattr(lab, "environment", lambda: {})
    token = "fixture_sensitive_token"
    done = tmp_path / "continue"
    code = "import pathlib,time; print('stage ' + %r,flush=True); p=pathlib.Path(%r)\nwhile not p.exists(): time.sleep(.02)" % (token, str(done))
    errors = []
    def run():
        try:
            lab.command([sys.executable, "-c", code], "build fixture", env={**lab.os.environ, "HF_TOKEN": token}, stream=True, timeout=8)
        except Exception as error:
            errors.append(error)
    worker = threading.Thread(target=run)
    worker.start()
    try:
        import time
        deadline = time.monotonic() + 5
        while time.monotonic() < deadline:
            log = tmp_path / "commands.log"
            if log.exists() and "stage [redacted]" in log.read_text():
                break
            time.sleep(.02)
        else:
            pytest.fail("Build progress was not flushed while the process was running")
        assert worker.is_alive()
        assert token not in log.read_text()
    finally:
        done.touch()
        worker.join(10)
    assert not worker.is_alive()
    assert not errors


def test_unverified_image_cannot_be_exported(tmp_path, monkeypatch):
    monkeypatch.setattr(lab, "LOGS", tmp_path)
    monkeypatch.setattr(lab, "image_identity", lambda model: {"image_id": "sha256:new", "model": model, "source": {}})
    run = Mock()
    monkeypatch.setattr(lab, "command", run)
    with pytest.raises(RuntimeError, match="Verify this image"):
        lab.export_image("trellis2", tmp_path / "image.tar")
    run.assert_not_called()


def test_corrupt_archive_is_rejected_before_docker_load(tmp_path, monkeypatch):
    archive = tmp_path / "image.tar"
    archive.write_bytes(b"incomplete")
    archive.with_suffix(".tar.json").write_text(json.dumps({"model": "trellis2", "archive_sha256": "wrong"}))
    run = Mock()
    monkeypatch.setattr(lab, "command", run)
    with pytest.raises(RuntimeError, match="checksum"):
        lab.import_image(archive, "trellis2")
    run.assert_not_called()


def test_verified_export_round_trip_and_changed_source_rejection(tmp_path, monkeypatch):
    monkeypatch.setattr(lab, "ROOT", tmp_path)
    monkeypatch.setattr(lab, "LOGS", tmp_path)
    (tmp_path / "gen_service").mkdir()
    for name in lab.SERVICE_SOURCES:
        (tmp_path / "gen_service" / name).write_text("# fixture\n")
    identity = {"image_id": "sha256:fixture", "model": "trellis2", "source": {
        name: lab.file_hash(tmp_path / "gen_service" / name) for name in lab.SERVICE_SOURCES}}
    monkeypatch.setattr(lab, "image_identity", lambda model: identity)
    (tmp_path / "verified-trellis2.json").write_text(json.dumps(identity))
    calls = []
    def command(argv, *args, **kwargs):
        calls.append(argv)
        if argv[1] == "save":
            Path(argv[3]).write_bytes(b"fixture archive")
    monkeypatch.setattr(lab, "command", command)
    archive = tmp_path / "gpu.tar"
    lab.export_image("trellis2", archive)
    lab.import_image(archive, "trellis2")
    assert [args[1] for args in calls] == ["save", "load"]
    assert calls[0][-1] == "scenegen-trellis2:latest"
    (tmp_path / "gen_service/app.py").write_text("# changed\n")
    with pytest.raises(RuntimeError, match="matching|matches"):
        lab.import_image(archive, "trellis2")
    assert len(calls) == 2


@pytest.mark.parametrize("model", ["trellis1", "trellis2"])
def test_verification_inspects_and_probes_explicit_latest_image(tmp_path, monkeypatch, model):
    monkeypatch.setattr(lab, "ROOT", tmp_path)
    monkeypatch.setattr(lab, "LOGS", tmp_path)
    (tmp_path / "gen_service").mkdir()
    for name in lab.SERVICE_SOURCES:
        (tmp_path / "gen_service" / name).write_text("# fixture\n")
    source = {name: lab.file_hash(tmp_path / "gen_service" / name) for name in lab.SERVICE_SOURCES}
    image = tmp_path / "input.png"
    image.write_bytes(b"fixture")
    command = Mock(side_effect=[Mock(stdout="sha256:fixture"), Mock(stdout="sha256:fixture"),
                                Mock(stdout=json.dumps(source)), *[Mock() for _ in range(3 if model == "trellis2" else 1)]])
    monkeypatch.setattr(lab, "command", command)
    monkeypatch.setattr(lab, "wait_ready", Mock())
    lab.verify_image(model, image)
    commands = [call.args[0] for call in command.call_args_list]
    assert commands[0][3] == "scenegen-" + model + ":latest"
    assert commands[2][5] == "scenegen-" + model + ":latest"
