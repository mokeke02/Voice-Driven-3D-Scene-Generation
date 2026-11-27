"""Local setup uses existing or supplied images and builds only on explicit request."""
import json
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import Mock

import pytest

import setup_lab as lab


@pytest.fixture
def setup(tmp_path, monkeypatch):
    (tmp_path / "agent").mkdir()
    (tmp_path / "agent/.env").write_text("# preserved\n", encoding="utf-8")
    settings = tmp_path / "settings.json"
    settings.write_text(json.dumps({"trellis2": "existing-trellis2-cache"}), encoding="utf-8")
    monkeypatch.setattr(lab, "ROOT", tmp_path)
    monkeypatch.setattr(lab, "SETTINGS", settings)
    monkeypatch.setattr(lab, "environment", lambda: {"OPENAI_API_KEY": "fixture-key"})
    mocks = SimpleNamespace(real_doctor=lab.doctor)
    for name in ("doctor", "install_agent", "local", "start", "command", "get_json"):
        mock = Mock()
        setattr(mocks, name, mock)
        monkeypatch.setattr(lab, name, mock)
    mocks.docker_script = Mock(return_value=Mock(returncode=0))
    monkeypatch.setattr(lab, "docker_script", mocks.docker_script)
    mocks.command.return_value = Mock(stdout="")
    mocks.cache = tmp_path / "models"
    mocks.settings = settings

    def run(*arguments):
        monkeypatch.setattr(lab.sys, "argv", ["setup_lab.py", *arguments, "--model-cache", str(mocks.cache)])
        return lab.main()

    mocks.run = run
    return mocks


def test_local_default_uses_trellis1_and_preserves_other_model_settings(setup):
    assert setup.run("setup") == 0
    assert setup.doctor.call_args.kwargs["model"] == "trellis1"
    assert setup.doctor.call_args.kwargs["require_image"] is True
    setup.local.assert_not_called()
    setup.command.assert_not_called()
    assert setup.start.call_args.args[2] == "trellis1"
    assert setup.docker_script.call_args.kwargs["model"] == "trellis1"
    assert json.loads(setup.settings.read_text())["trellis2"] == "existing-trellis2-cache"


def test_setup_installs_all_trellis2_resolutions_when_requested(setup):
    setup.docker_script.side_effect = [Mock(returncode=1), Mock(returncode=0)]
    assert setup.run("setup", "--model", "trellis2", "--all-resolutions") == 0
    check, download = setup.docker_script.call_args_list
    assert check.kwargs["check_only"] and check.kwargs["all_resolutions"]
    assert download.kwargs["all_resolutions"] and download.kwargs["model"] == "trellis2"
    assert setup.start.call_args.args[2] == "trellis2"


@pytest.mark.parametrize("model", ["trellis1", "trellis2"])
def test_registry_image_is_pulled_tagged_and_checked_for_selected_model(setup, model):
    reference = "registry.example/scene-gpu:tested"
    assert setup.run("setup", "--model", model, "--image", reference) == 0
    commands = [call.args[0] for call in setup.command.call_args_list]
    assert commands[0][:2] == ["docker", "ps"]
    assert commands[1:] == [["docker", "pull", reference], ["docker", "tag", reference, "scenegen-" + model + ":latest"]]
    assert setup.doctor.call_args.kwargs["importing"] is True
    assert setup.doctor.call_args.kwargs["require_image"] is False
    setup.local.assert_called_once_with("check", {"OPENAI_API_KEY": "fixture-key"}, model=model)
    assert setup.start.call_args.args[2] == model


def test_pull_failure_stops_without_build_or_start(setup, capsys):
    setup.command.side_effect = [Mock(stdout=""), RuntimeError("Pulling prebuilt GPU image failed: registry access denied")]
    assert setup.run("setup", "--image", "registry.example/private:missing") == 1
    assert setup.command.call_count == 2
    setup.local.assert_not_called()
    setup.start.assert_not_called()
    setup.docker_script.assert_not_called()
    assert "registry access denied" in capsys.readouterr().err


@pytest.mark.parametrize("model", ["trellis1", "trellis2"])
def test_archive_setup_uses_verified_import_then_cuda_check(setup, monkeypatch, model):
    importer = Mock()
    monkeypatch.setattr(lab, "import_image", importer)
    assert setup.run("setup", "--model", model, "--image-archive", "verified.tar") == 0
    importer.assert_called_once_with(Path("verified.tar"), model)
    setup.command.assert_called_once()
    assert setup.command.call_args.args[0][:2] == ["docker", "ps"]
    setup.local.assert_called_once_with("check", {"OPENAI_API_KEY": "fixture-key"}, model=model)
    assert setup.start.call_args.args[2] == model


@pytest.mark.parametrize("source", [("--image", "registry.example/gpu:tested"), ("--image-archive", "verified.tar")])
def test_image_replacement_requires_running_container_to_stop(setup, monkeypatch, capsys, source):
    importer = Mock()
    monkeypatch.setattr(lab, "import_image", importer)
    setup.command.return_value.stdout = lab.CONTAINER + "\n"
    assert setup.run("setup", *source) == 1
    setup.command.assert_called_once()
    argv = setup.command.call_args.args[0]
    assert "name=^/" + lab.CONTAINER + "$" in argv
    assert "status=running" in argv
    importer.assert_not_called()
    setup.install_agent.assert_not_called()
    setup.local.assert_not_called()
    setup.start.assert_not_called()
    assert "python tools/setup_lab.py stop" in capsys.readouterr().err


def test_missing_local_image_requires_explicit_image_source_or_build(setup, monkeypatch, capsys):
    # Keep the real preflight so this checks the CLI's missing-image boundary.
    monkeypatch.setattr(lab, "doctor", setup.real_doctor)
    monkeypatch.setattr(lab, "os", SimpleNamespace(name="nt"))
    monkeypatch.setattr(lab.shutil, "which", lambda name: name)
    monkeypatch.setattr(lab.shutil, "disk_usage", lambda path: SimpleNamespace(free=100 * 2**30))
    setup.command.side_effect = [
        Mock(stdout=json.dumps({"OSType": "linux", "MemTotal": 16 * 2**30})),
        Mock(stdout="fixture GPU"), Mock(returncode=1),
    ]
    assert setup.run("setup") == 1
    setup.local.assert_not_called()
    setup.install_agent.assert_not_called()
    error = capsys.readouterr().err
    assert "--image <registry-reference>" in error
    assert "--image-archive" in error
    assert "build --model trellis1" in error


def test_build_remains_an_explicit_action(setup):
    assert setup.run("build", "--model", "trellis2") == 0
    setup.local.assert_called_once_with("build", {"OPENAI_API_KEY": "fixture-key"}, model="trellis2")
    setup.doctor.assert_not_called()
    setup.start.assert_not_called()


def test_image_sources_are_mutually_exclusive(setup):
    with pytest.raises(SystemExit):
        setup.run("setup", "--image", "registry.example/gpu:tested", "--image-archive", "verified.tar")
    setup.doctor.assert_not_called()


@pytest.mark.parametrize("model", ["trellis1", "trellis2"])
def test_start_finds_latest_image_when_bare_inspect_reference_fails(setup, monkeypatch, model):
    monkeypatch.setattr(lab, "doctor", setup.real_doctor)
    monkeypatch.setattr(lab, "os", SimpleNamespace(name="nt"))
    monkeypatch.setattr(lab.shutil, "which", lambda name: name)
    monkeypatch.setattr(lab.shutil, "disk_usage", lambda path: SimpleNamespace(free=100 * 2**30))

    def command(argv, *args, **kwargs):
        if argv[:2] == ["docker", "info"]:
            return Mock(stdout=json.dumps({"OSType": "linux", "MemTotal": 16 * 2**30}))
        if argv[0] == "nvidia-smi":
            return Mock(stdout="fixture GPU")
        assert argv[:3] == ["docker", "image", "inspect"]
        found = argv[3] == "scenegen-" + model + ":latest"
        return Mock(returncode=0 if found else 1, stdout="sha256:fixture" if found else "",
                    stderr="" if found else "No such image")

    setup.command.side_effect = command
    assert setup.run("start", "--model", model) == 0
    setup.local.assert_called_once_with("check", {"OPENAI_API_KEY": "fixture-key"}, model=model)
    assert setup.start.call_args.args[2] == model
