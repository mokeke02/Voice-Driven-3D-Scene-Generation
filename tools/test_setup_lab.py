"""Lab startup failures must stop at their boundary, without paid generation."""
import importlib.util
import io
import json
from pathlib import Path
import struct
import tempfile
import unittest
from unittest.mock import MagicMock, Mock, patch

spec = importlib.util.spec_from_file_location("setup_lab", Path(__file__).with_name("setup_lab.py"))
lab = importlib.util.module_from_spec(spec)
spec.loader.exec_module(lab)
model_spec = importlib.util.spec_from_file_location("prepare_models", lab.ROOT / "gen_service/prepare_models.py")
models = importlib.util.module_from_spec(model_spec)
model_spec.loader.exec_module(models)
generation_spec = importlib.util.spec_from_file_location("check_generation", lab.ROOT / "gen_service/check_generation.py")
generation = importlib.util.module_from_spec(generation_spec)
generation_spec.loader.exec_module(generation)


class LabSetupTests(unittest.TestCase):
    def test_unconfigured_model_reuses_other_models_cache(self):
        with tempfile.TemporaryDirectory() as directory:
            settings = Path(directory) / "settings.json"
            for family in ("trellis1", "trellis2"):
                settings.write_text(json.dumps({family: directory}))
                with patch.object(lab, "SETTINGS", settings):
                    self.assertEqual(lab.cache_path(model="trellis1"), Path(directory).resolve())
                    self.assertEqual(lab.cache_path(model="trellis2"), Path(directory).resolve())
                    self.assertEqual(lab.cache_path(str(Path(directory) / "explicit")), (Path(directory) / "explicit").resolve())

    def test_configuration_preserves_keys_and_other_model_cache(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / "agent").mkdir()
            (root / "agent/.env").write_text("OPENAI_API_KEY=fixture-key\nSCENEGEN_IMAGE_PROVIDER=codex\n# retained\n")
            settings = root / "settings.json"
            settings.write_text(json.dumps({"trellis1": "existing-cache"}))
            with patch.object(lab, "ROOT", root), patch.object(lab, "SETTINGS", settings):
                lab.configure(root / "models")
                lab.configure(root / "models")
                text = (root / "agent/.env").read_text()
                self.assertIn("OPENAI_API_KEY=fixture-key", text)
                self.assertIn("# retained", text)
                self.assertIn("SCENEGEN_IMAGE_PROVIDER=codex", text)
                self.assertEqual(json.loads(settings.read_text())["trellis1"], "existing-cache")
                self.assertEqual(lab.cache_path(), (root / "models").resolve())
                lab.configure(root / "models-one", "trellis1")
                self.assertEqual(lab.cache_path(model="trellis1"), (root / "models-one").resolve())
                self.assertEqual(lab.cache_path(), (root / "models").resolve())

    def test_crash_reports_oom_and_does_not_wait_or_start_another_container(self):
        result = Mock(returncode=0, stdout=json.dumps({"Running": False, "OOMKilled": True}))
        with patch.object(lab.subprocess, "run", return_value=result) as run, patch.object(lab, "command"), patch.object(lab.time, "sleep") as sleep:
            with self.assertRaisesRegex(RuntimeError, "system RAM"):
                lab.wait_ready()
            self.assertEqual(run.call_count, 1)
            sleep.assert_not_called()

    def test_unsupported_model_is_not_ready(self):
        with patch.object(lab.subprocess, "run", return_value=Mock(returncode=0, stdout='{"Running":true}')), patch.object(lab, "get_json", return_value={"ready": True, "models": ["trellis1_image"]}):
            with self.assertRaisesRegex(RuntimeError, "does not support trellis2"):
                lab.wait_ready()

    def test_supported_model_can_load_on_next_request(self):
        health = {"ready": True, "loaded_model": "trellis2_image", "models": ["trellis1_image", "trellis2_image"]}
        with patch.object(lab.subprocess, "run", return_value=Mock(returncode=0, stdout='{"Running":true}')), patch.object(lab, "get_json", return_value=health):
            self.assertEqual(lab.wait_ready(model="trellis1"), health)

    def test_model_loading_waits_for_expected_model(self):
        from urllib.error import URLError
        from http.client import RemoteDisconnected
        ready = {"ready": True, "models": ["trellis2_image"], "loaded_model": "trellis2_image"}
        with patch.object(lab.subprocess, "run", return_value=Mock(returncode=0, stdout='{"Running":true}')), patch.object(lab, "get_json", side_effect=[URLError("loading"), RemoteDisconnected("loading"), ready]), patch.object(lab.time, "sleep"):
            self.assertEqual(lab.wait_ready(), ready)

    def test_smoke_test_requires_api_key_before_sending_paid_request(self):
        health = [{"ready": True, "models": ["trellis2_image"]}, {"installed": False}]
        with patch.object(lab, "get_json", side_effect=health), patch.object(lab, "urlopen") as request, patch.object(lab, "command") as command:
            with self.assertRaisesRegex(RuntimeError, "OpenAI API"):
                lab.test()
            request.assert_not_called()
            command.assert_not_called()

    def test_smoke_test_checks_source_then_runs_one_generation_check(self):
        for model in ("trellis1", "trellis2"):
            for source, image_model, local in (
                ("openai", "gpt-image-2.5-sunburst", False),
                ("codex", "codex", False),
                ("vendor-preview", "vendor-preview", False),
                ("sana", "sana", True),
                ("gpu-preview", "gpu-preview", True),
            ):
                with self.subTest(model=model, source=source):
                    mesh = {"ready": True, "models": [model + "_image"], "image_models": ["sana", "gpu-preview"]}
                    health = [mesh] if local else [mesh, {"installed": True, "models": [image_model]}]
                    with patch.object(lab, "get_json", side_effect=health) as probe, patch.object(lab, "urlopen") as request, patch.object(lab, "command") as command:
                        lab.test(model, source)
                    request.assert_not_called()
                    self.assertEqual(probe.call_count, len(health))
                    if not local:
                        self.assertTrue(probe.call_args.args[0].endswith("/images/health?image_model=" + image_model))
                    argv = command.call_args.args[0]
                    command.assert_called_once()
                    self.assertTrue(str(argv[1]).endswith("check_generation.py"))
                    self.assertEqual(argv[argv.index("--model") + 1], model + "_image")
                    self.assertEqual(argv[argv.index("--image-source") + 1], image_model)
                    self.assertNotIn("--input-image", argv)

    def test_generation_check_routes_gpu_listed_ids_to_gpu_and_other_ids_to_agent(self):
        document = json.dumps({"meshes": [{"primitives": [{"indices": 0}]}], "accessors": [{"count": 3}]}).encode()
        document += b" " * (-len(document) % 4)
        glb = struct.pack("<4sIIII", b"glTF", 2, 20 + len(document), len(document), 0x4E4F534A) + document
        health = {"ready": True, "models": ["trellis2_image"], "image_models": ["sana", "gpu-preview"], "image_preview": True}
        for flags, image_model, gpu_image in (
            ([], "sana", True),
            (["--image-source", "gpu-preview"], "gpu-preview", True),
            (["--image-source", "vendor-preview"], "vendor-preview", False),
            (["--image-source", "codex"], "codex", False),
            (["--image-source", "flare"], "gpt-image-2.5-flare", False),
            (["--image-only", "--image-source", "sunburst"], "gpt-image-2.5-sunburst", False),
        ):
            with self.subTest(flags=flags), tempfile.TemporaryDirectory() as directory:
                output = Path(directory) / "result"
                requests = []
                def respond(request, timeout):
                    url = getattr(request, "full_url", request)
                    requests.append(request)
                    body = json.dumps(health).encode() if url.endswith("/health") else glb if url.endswith(":8766/generate") else b"\x89PNG\r\n\x1a\nfixture"
                    response = MagicMock()
                    response.__enter__.return_value = Mock(status=200, read=Mock(return_value=body))
                    return response
                with patch.object(lab.sys, "argv", ["check_generation.py", "--output", str(output), *flags]), patch.object(generation, "urlopen", side_effect=respond), patch.object(generation, "monitor"):
                    self.assertEqual(generation.main(), 0)
                image_only = "--image-only" in flags
                self.assertEqual(len(requests), 1 if image_only else 3)
                image = requests[0 if image_only else 1]
                self.assertEqual(image.full_url, "http://127.0.0.1:8766/image" if gpu_image else "http://127.0.0.1:8765/images/generate")
                self.assertEqual(json.loads(image.data)["image_model"], image_model)
                if not image_only:
                    self.assertEqual(requests[2].full_url, "http://127.0.0.1:8766/generate")
                    self.assertIn("image_base64", json.loads(requests[2].data))
                record = json.loads((output / "timing.json").read_text())
                self.assertEqual((record["status"], record["image_source"]), ("passed", image_model))
                self.assertTrue((output / "source.png").is_file())
                self.assertEqual((output / "object.glb").is_file(), not image_only)

    def test_codex_planner_checks_only_selected_openai_image_model(self):
        env = {"AGENT_BACKEND": "codex", "OPENAI_API_KEY": "fixture-key"}
        with patch.object(lab.shutil, "which", return_value="codex") as which, patch.object(lab, "get_json") as access:
            lab.check_provider_setup(env, "gpt-image-2.5-flare")
            which.assert_called_once_with("codex", path=None)
            access.assert_called_once_with("https://api.openai.com/v1/models/gpt-image-2.5-flare",
                                           headers={"Authorization": "Bearer fixture-key"})

    def test_codex_planner_with_openai_transcription_requires_key_for_local_images(self):
        with patch.object(lab, "get_json") as access:
            with self.assertRaisesRegex(RuntimeError, "OPENAI_API_KEY"):
                lab.check_provider_setup({"AGENT_BACKEND": "codex"}, "sana")
            access.assert_not_called()

    def test_lab_source_setting_is_used_unless_overridden_on_cli(self):
        env = {"SCENEGEN_LAB_IMAGE_SOURCE": "gpt-image-2.5-flare"}
        for flags, expected in (([], "gpt-image-2.5-flare"), (["--image-source", "codex"], "codex")):
            with patch.object(lab.sys, "argv", ["setup_lab.py", "test", *flags]), patch.object(lab, "environment", return_value=env), patch.object(lab, "test") as smoke:
                self.assertEqual(lab.main(), 0)
                smoke.assert_called_once_with("trellis1", expected)

    def test_invalid_environment_is_reported_without_reloading_it(self):
        with patch.object(lab.sys, "argv", ["setup_lab.py", "doctor"]), patch.object(lab, "environment", side_effect=ValueError("Invalid settings")) as settings:
            self.assertEqual(lab.main(), 1)
            settings.assert_called_once()

    def test_cache_preparation_uses_selected_docker_image_without_gpu_access(self):
        for model in ("trellis1", "trellis2"):
            with self.subTest(model=model), patch.object(lab, "command") as command:
                lab.docker_script("prepare_models.py", Path("F:/fixture"), model=model, check_only=True)
                argv = command.call_args.args[0]
                self.assertIn("scenegen-" + model + ":latest", argv)
                self.assertEqual(argv[-3:], ["--model", model, "--check-only"])
                self.assertNotIn("--gpus", argv)

    def test_stop_does_not_require_credentials_or_preflight(self):
        with patch.object(lab.sys, "argv", ["setup_lab.py", "stop"]), patch.object(lab, "local") as local, patch.object(lab, "doctor") as doctor, patch.object(lab, "environment", return_value={}):
            self.assertEqual(lab.main(), 0)
            local.assert_called_once_with("stop", {}, model="trellis1")
            doctor.assert_not_called()

    def test_mesh_probe_rejects_unsupported_model_before_generating_source(self):
        with tempfile.TemporaryDirectory() as directory:
            output = Path(directory) / "result"
            response = MagicMock()
            response.__enter__.return_value = io.BytesIO(b'{"ready":true,"models":["trellis1_image"]}')
            with patch.object(lab.sys, "argv", ["check_generation.py", "--output", str(output)]), patch.object(generation, "urlopen", return_value=response) as request, patch.object(generation, "monitor"):
                self.assertEqual(generation.main(), 1)
                request.assert_called_once_with("http://127.0.0.1:8766/health", timeout=10)
            self.assertIn("does not support trellis2_image", json.loads((output / "timing.json").read_text())["error"])

    def test_missing_cache_makes_doctor_fail(self):
        with patch.object(lab.sys, "argv", ["setup_lab.py", "doctor"]), patch.object(lab, "doctor", return_value=True), patch.object(lab, "docker_script", return_value=Mock(returncode=1)), patch.object(lab, "environment", return_value={}):
            self.assertEqual(lab.main(), 1)

    def test_download_selection_excludes_sana_and_1024_flows(self):
        config = {"args": {"models": {"shape_512": "ckpts/shape", "shape_1024": "ckpts/large",
                                     "decoder": "microsoft/TRELLIS-image-large/ckpts/decoder"}}}
        files = list(models.checkpoint_files(config, "microsoft/TRELLIS.2-4B"))
        self.assertEqual(len(files), 4)
        self.assertIn(("microsoft/TRELLIS.2-4B", "ckpts/shape.safetensors"), files)
        self.assertFalse(any("large.safetensors" in name for _, name in files))

    def test_cache_check_is_read_only_and_preinstall_adds_shared_cascade_files(self):
        repository = models.MODEL_REPOS["trellis2"]
        config = {"args": {"models": {"shape_512": "ckpts/shape", "shape_1024": "ckpts/cascade"}}}
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / "pipeline.json").write_text(json.dumps(config), encoding="utf-8")
            fixture = root / "u2net.onnx"
            fixture.write_bytes(b"fixture")
            files = {(repository, "pipeline.json"): str(root / "pipeline.json")}
            for name in ("config.json", "model.safetensors"):
                files[models.DINO_V3, name] = str(fixture)
            for repo, name in models.checkpoint_files(config, repository):
                files[repo, name] = str(fixture)
            def download(repo, name):
                files[repo, name] = str(fixture)
                return str(fixture)
            hub = Mock(try_to_load_from_cache=Mock(side_effect=lambda repo, name: files.get((repo, name))),
                       hf_hub_download=Mock(side_effect=download))
            with patch.dict(models.sys.modules, {"huggingface_hub": hub}), patch.dict(models.os.environ, {"U2NET_HOME": directory}):
                self.assertTrue(models.model_downloaded("trellis2", 512))
                self.assertFalse(models.model_downloaded("trellis2", 1024))
                hub.hf_hub_download.assert_not_called()
                models.prepare("trellis2", check_only=False, all_resolutions=True)
                self.assertTrue(models.model_downloaded("trellis2", 1024))
                self.assertTrue(models.model_downloaded("trellis2", 1536))
                self.assertEqual([call.args[1] for call in hub.hf_hub_download.call_args_list],
                                 ["ckpts/cascade.json", "ckpts/cascade.safetensors"])

    def test_trellis1_encoder_check_never_downloads(self):
        with tempfile.TemporaryDirectory() as directory:
            torch = Mock()
            torch.hub.get_dir.return_value = directory
            with patch.dict(models.sys.modules, {"torch": torch}):
                with self.assertRaises(FileNotFoundError):
                    models.prepare_encoder({"args": {"image_cond_model": "dinov2_vitl14"}}, "trellis1", True, Mock())
                torch.hub.load.assert_not_called()

    def test_trellis1_register_encoder_is_recognized_without_loading(self):
        with tempfile.TemporaryDirectory() as directory:
            hub = Path(directory)
            (hub / "facebookresearch_dinov2_main").mkdir()
            (hub / "facebookresearch_dinov2_main/hubconf.py").write_text("fixture")
            (hub / "checkpoints").mkdir()
            (hub / "checkpoints/dinov2_vitl14_reg4_pretrain.pth").write_bytes(b"fixture")
            torch = Mock()
            torch.hub.get_dir.return_value = directory
            with patch.dict(models.sys.modules, {"torch": torch}):
                for check_only in (True, False):
                    models.prepare_encoder({"args": {"image_cond_model": "dinov2_vitl14_reg"}}, "trellis1", check_only, Mock())
                torch.hub.load.assert_not_called()

    def test_trellis1_encoder_preparation_uses_cpu_torch_hub_cache(self):
        with tempfile.TemporaryDirectory() as directory:
            torch = Mock()
            torch.hub.get_dir.return_value = directory
            with patch.dict(models.sys.modules, {"torch": torch}):
                download = Mock()
                models.prepare_encoder({"args": {"image_cond_model": "dinov2_vitl14"}}, "trellis1", False, download)
                torch.hub.load.assert_called_once_with("facebookresearch/dinov2", "dinov2_vitl14", pretrained=True, trust_repo=True)
                download.assert_not_called()
                torch.cuda.assert_not_called()


if __name__ == "__main__":
    unittest.main()
