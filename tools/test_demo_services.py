"""Local service lifecycle checks without hardware or credentials."""
import importlib.util
from pathlib import Path
import io
import json
from contextlib import redirect_stdout
import unittest
from unittest.mock import patch, Mock

spec = importlib.util.spec_from_file_location("demo_services", Path(__file__).with_name("demo_services.py"))
demo = importlib.util.module_from_spec(spec)
spec.loader.exec_module(demo)


class DemoServicesTests(unittest.TestCase):
    def test_local_status_reports_loading_and_failed_startup(self):
        for health, expected in [({"ready": False, "stage": "Loading trellis2_image"}, "Loading trellis2_image"),
                                 ({"ready": False, "error": "Model loading failed"}, "Model loading failed"),
                                 ({"ready": True}, "ready")]:
            with self.subTest(health=health), patch.object(demo.sys, "platform", "win32"), patch.object(demo.subprocess, "run", return_value=Mock(returncode=0, stdout="running\n")), patch.object(demo, "get_json", return_value=health):
                output = io.StringIO()
                with redirect_stdout(output): demo.service_status()
                self.assertEqual(json.loads(output.getvalue())["local"], "Local GPU: " + expected)

    @unittest.skipUnless(demo.os.name == "nt", "Windows local launcher")
    def test_start_on_loading_container_does_not_restart_or_claim_ready(self):
        with patch.object(demo.subprocess, "run", return_value=Mock(returncode=0, stdout="true\n")) as run, patch.object(demo, "get_json", return_value={"ready": False, "stage": "Loading trellis2_image"}):
            with self.assertRaisesRegex(RuntimeError, "Loading trellis2_image"):
                demo.local_service("start")
            self.assertEqual(run.call_count, 1)

    def test_running_container_without_http_is_not_ready(self):
        with patch.object(demo.sys, "platform", "win32"), patch.object(demo.subprocess, "run", return_value=Mock(returncode=0, stdout="running\n")), patch.object(demo, "get_json", side_effect=OSError("offline")):
            output = io.StringIO()
            with redirect_stdout(output):
                demo.service_status()
            self.assertIn("running, HTTP not responding", json.loads(output.getvalue())["local"])

    def test_mac_status_skips_docker(self):
        with patch.object(demo.sys, "platform", "darwin"), patch.object(demo.subprocess, "run") as run:
            output = io.StringIO()
            with redirect_stdout(output):
                demo.service_status()
            run.assert_not_called()
            self.assertEqual(json.loads(output.getvalue()), {"local": "Local GPU: Windows Docker host required"})

    @unittest.skipUnless(demo.os.name == "nt", "Windows local launcher")
    def test_local_start_reuses_running_container(self):
        with patch.object(demo.subprocess, "run", return_value=Mock(returncode=0, stdout="true\n")) as run, patch.object(demo, "get_json", return_value={"ready": True, "models": ["trellis1_image", "trellis2_image"], "loaded_model": "trellis2_image"}):
            demo.local_service("start", "trellis1_image")
            demo.local_service("start")
            self.assertEqual(run.call_count, 2)
            self.assertEqual(run.call_args.args[0][:2], ["docker", "inspect"])

    @unittest.skipUnless(demo.os.name == "nt", "Windows local launcher")
    def test_local_start_rejects_unavailable_model_without_restart(self):
        with patch.object(demo.subprocess, "run", return_value=Mock(returncode=0, stdout="true\n")) as run, patch.object(demo, "get_json", return_value={"ready": True, "models": ["trellis1_image"]}):
            with self.assertRaisesRegex(RuntimeError, "does not support trellis2_image"):
                demo.local_service("start", "trellis2_image")
            self.assertEqual(run.call_count, 1)


if __name__ == "__main__":
    unittest.main()
