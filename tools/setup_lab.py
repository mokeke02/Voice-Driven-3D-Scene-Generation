"""Windows setup for the scene agent and local TRELLIS 1 or 2.

python tools/setup_lab.py setup --image-archive path/to/verified-image.tar
python tools/setup_lab.py doctor
python tools/setup_lab.py start
python tools/setup_lab.py test --model trellis2 --image-source openai

Only test generates an image. GPU image models download and load on their
first explicit test or application request, never during setup or doctor.
"""
import argparse
from datetime import datetime, timezone
import json
import hashlib
import os
from pathlib import Path
import shutil
import queue
import signal
import subprocess
import sys
import threading
import time
from urllib.error import HTTPError, URLError
from urllib.parse import quote, urlencode
from urllib.request import Request, urlopen
from service_environment import agent_python, dotenv_environment, environment

ROOT = Path(__file__).resolve().parents[1]
sys.path.append(str(ROOT / "gen_service"))
from check_generation import gpu_offers
LOGS = ROOT / "Logs/lab-setup"
SETTINGS = ROOT / "gen_service/local-settings.json"
CONTAINER = "scenegen-local-gpu"
SERVICE_SOURCES = ("app.py", "trellis2_loader.py", "prepare_models.py")
IMAGE_MODEL = "gpt-image-2.5-sunburst"


def scrub(text, env=None):
    values = env
    if values is None:
        try:
            values = {**dotenv_environment(ROOT / "agent/.env"), **os.environ}
        except (OSError, UnicodeError):
            values = os.environ
    for name, value in values.items():
        if any(word in name for word in ("KEY", "TOKEN", "PASSWORD")) and len(value) > 8:
            text = text.replace(value, "[redacted]")
    return text


def command(argv, label, *, env=None, required=True, timeout=120, stream=False):
    print(label, flush=True)
    LOGS.mkdir(parents=True, exist_ok=True)
    try:
        if stream:
            result = stream_command([str(a) for a in argv], label, env, timeout)
        else:
            result = subprocess.run([str(a) for a in argv], cwd=ROOT, env=env,
                                    capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=timeout)
    except (OSError, subprocess.TimeoutExpired) as error:
        raise RuntimeError(label + ": " + type(error).__name__ + ". See Logs/lab-setup/commands.log.") from None
    if not stream:
        with (LOGS / "commands.log").open("a", encoding="utf-8") as log:
            log.write("\n" + label + "\n" + scrub(result.stdout + result.stderr, env))
    if result.returncode and required:
        raise RuntimeError(label + " failed. See Logs/lab-setup/commands.log.\n" + scrub((result.stdout + result.stderr)[-1800:], env))
    return result


def stream_command(argv, label, env, timeout):
    process = subprocess.Popen(argv, cwd=ROOT, env=env, stdout=subprocess.PIPE,
                               stderr=subprocess.STDOUT, text=True, encoding="utf-8", errors="replace", start_new_session=os.name != "nt")
    lines = queue.Queue()
    def read():
        try:
            for line in process.stdout:
                lines.put(line)
        finally:
            lines.put(None)
    reader = threading.Thread(target=read, daemon=True)
    reader.start()
    output = []
    deadline = time.monotonic() + timeout
    try:
        with (LOGS / "commands.log").open("a", encoding="utf-8") as log:
            log.write("\n" + label + "\n"); log.flush()
            while True:
                if time.monotonic() >= deadline:
                    raise subprocess.TimeoutExpired(argv, timeout)
                try:
                    line = lines.get(timeout=.1)
                except queue.Empty:
                    continue
                if line is None:
                    break
                output.append(line)
                safe = scrub(line, env)
                print(safe, end="", flush=True)
                log.write(safe); log.flush()
        code = process.wait(timeout=max(.1, deadline - time.monotonic()))
        return subprocess.CompletedProcess(argv, code, "".join(output), "")
    finally:
        if process.poll() is None:
            if os.name == "nt":
                subprocess.run(["taskkill", "/PID", str(process.pid), "/T", "/F"], capture_output=True)
            else:
                os.killpg(process.pid, signal.SIGKILL)
            process.kill()
            process.wait()
        reader.join(timeout=2)
        process.stdout.close()


def install_agent():
    if sys.version_info < (3, 11):
        raise RuntimeError("Install Python 3.11 or newer, then rerun setup.")
    python = agent_python()
    if not python.exists():
        command([sys.executable, "-m", "venv", ROOT / "agent/.venv"], "Creating agent Python environment")
    command([python, "-m", "pip", "install", "--disable-pip-version-check", "-r", ROOT / "agent/requirements.txt"],
            "Installing agent dependencies", timeout=900, stream=True)


def get_json(url, *, headers=None, payload=None, timeout=15):
    data = json.dumps(payload).encode() if payload is not None else None
    request = Request(url, data=data, headers={"Content-Type": "application/json", **(headers or {})})
    with urlopen(request, timeout=timeout) as response:
        return json.load(response)


def cache_path(argument=None, model="trellis2"):
    settings = json.loads(SETTINGS.read_text(encoding="utf-8")) if SETTINGS.exists() else {}
    other = "trellis1" if model == "trellis2" else "trellis2"
    if argument or settings.get(model) or settings.get(other):
        return Path(argument or settings.get(model) or settings[other]).expanduser().resolve()
    root = Path("F:/AI Models") if Path("F:/").is_dir() else ROOT / "gen_service/model-cache"
    prefix = "scenegen-" if root == Path("F:/AI Models") else ""
    # Reuse an existing installation before creating a new shared cache.
    for family in ("trellis2", "trellis1"):
        legacy = root / (prefix + family)
        if legacy.is_dir():
            return legacy.resolve()
    return (root / "scenegen").resolve()


def local(action, env=None, cache=None, model="trellis2"):
    argv = ["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
            ROOT / "gen_service/run_local.ps1", action, "-Model", model]
    if cache is not None:
        argv += ["-ModelCache", cache]
    return command(argv,
                   "Local GPU: " + action, env=env, timeout=7200 if action == "build" else 180, stream=action in ("build", "logs"))


def docker_script(filename, cache, *, model="trellis2", check_only=False, env=None, all_resolutions=False):
    argv = ["docker", "run", "--rm", "--entrypoint", "python", "--mount",
            f"type=bind,source={cache},target=/models", "--mount",
            f"type=bind,source={ROOT / 'gen_service' / filename},target=/check.py,readonly",
            "-e", "HF_TOKEN", "-e", "HF_HOME=/models/huggingface", "-e", "TORCH_HOME=/models/torch",
            "-e", "U2NET_HOME=/models/u2net", "scenegen-" + model + ":latest", "/check.py", "--model", model]
    if check_only:
        argv.append("--check-only")
    if all_resolutions:
        argv.append("--all-resolutions")
    return command(argv, "Checking model cache" if check_only else "Downloading mesh model files (no local image model)",
                   env=env, required=not check_only, timeout=180 if check_only else 7200, stream=not check_only)


def image_model_for(source):
    return IMAGE_MODEL if source == "openai" else source


def check_provider_setup(env, image_model):
    planner = env.get("AGENT_BACKEND", "openai").lower()
    transcriber = env.get("TRANSCRIBER_PROVIDER", "openai").lower()
    openai_image = image_model.startswith("gpt-image-")
    if planner == "openai" or transcriber == "openai" or openai_image:
        key = env.get("OPENAI_API_KEY", "")
        if not key or key.startswith("replace_"):
            raise RuntimeError("Set OPENAI_API_KEY in agent/.env or on the agent computer for the selected OpenAI services.")
        headers = {"Authorization": "Bearer " + key}
        models = []
        if openai_image:
            models.append(image_model)
        if planner == "openai":
            models.append(env.get("AGENT_MODEL") or "gpt-5.4-mini")
        try:
            for model in models:
                get_json("https://api.openai.com/v1/models/" + quote(model, safe=""), headers=headers)
                print("OpenAI model-access check passed: " + model, flush=True)
        except HTTPError as error:
            raise RuntimeError(f"OpenAI model-access check failed (HTTP {error.code}). Check the API key and selected model permissions.") from None
        except (URLError, TimeoutError, ValueError):
            raise RuntimeError("Cannot reach OpenAI. Check lab network, proxy and certificates.") from None
    if planner == "codex" or image_model == "codex":
        if not shutil.which("codex", path=env.get("PATH")):
            raise RuntimeError("Install the Codex CLI on the agent computer and make it available on PATH.")
        print("Codex CLI found. Confirm ChatGPT sign-in on the agent computer with codex login status.", flush=True)


def doctor(cache, env, *, model="trellis2", image_source="openai", require_image=False, importing=False):
    if os.name != "nt" or sys.version_info < (3, 11):
        raise RuntimeError("Use Windows and Python 3.11 or newer. The CUDA Python environment is supplied by Docker.")
    if not shutil.which("docker"):
        raise RuntimeError("Install Docker Desktop and enable its WSL2 Linux engine. See SETUP.md.")
    info = command(["docker", "info", "--format", '{"OSType":{{json .OSType}},"MemTotal":{{.MemTotal}},"ServerVersion":{{json .ServerVersion}}}'], "Checking Docker Desktop")
    info = json.loads(info.stdout)
    if info["OSType"] != "linux":
        raise RuntimeError("Switch Docker Desktop to Linux containers and enable the WSL2 engine.")
    memory = info["MemTotal"] / 2**30
    print(f"Docker memory limit: {memory:.1f} GiB", flush=True)
    if memory < 14:
        raise RuntimeError("Docker has less than 14 GiB RAM. Give WSL at least 16 GB, leave RAM for Windows/Unity, then restart WSL and Docker. See SETUP.md.")
    gpu = command(["nvidia-smi", "--query-gpu=name,driver_version,memory.total", "--format=csv,noheader"], "Checking Windows GPU and driver")
    print(gpu.stdout.strip(), flush=True)
    if not Path(cache.anchor).exists():
        raise RuntimeError("The model-cache drive does not exist. Choose an existing SSD drive with --model-cache.")
    parent = cache
    while not parent.exists():
        parent = parent.parent
    free = shutil.disk_usage(parent).free / 2**30
    print(f"Model cache: {cache}\nFree space on cache drive: {free:.1f} GiB", flush=True)
    if not cache.exists() and free < 25:
        raise RuntimeError("Choose an SSD with at least 25 GiB free for the model cache. Docker and Unity need additional space.")
    check_provider_setup(env, image_model_for(image_source))
    image = command(["docker", "image", "inspect", "scenegen-" + model + ":latest", "--format", "{{.Id}}"], "Checking " + model + " image", required=False)
    if image.returncode:
        if require_image:
            raise RuntimeError(model + " image is missing. Run setup --model " + model +
                               " with --image <registry-reference> or --image-archive <verified-export.tar>, or explicitly run "
                               "python tools/setup_lab.py build --model " + model + ".")
    elif not importing:
        local("check", env, model=model)
        print("CUDA computation passed inside the service image.", flush=True)
    return image.returncode == 0


def configure(cache, model="trellis2"):
    cache.mkdir(parents=True, exist_ok=True)
    settings = json.loads(SETTINGS.read_text(encoding="utf-8")) if SETTINGS.exists() else {}
    settings[model] = str(cache)
    SETTINGS.write_text(json.dumps(settings, indent=2) + "\n", encoding="utf-8")


def wait_ready(timeout=900, model="trellis2"):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        result = subprocess.run(["docker", "inspect", CONTAINER, "--format", "{{json .State}}"],
                                capture_output=True, text=True, encoding="utf-8")
        state = json.loads(result.stdout) if result.returncode == 0 else {}
        if not state.get("Running"):
            command(["docker", "logs", "--tail", "100", CONTAINER], "Reading failed startup log", required=False)
            reason = "Docker killed the service for lack of system RAM." if state.get("OOMKilled") else "The service exited during startup."
            raise RuntimeError(reason + " Container and logs are retained. See Logs/lab-setup/commands.log.")
        message = "Waiting for the GPU HTTP service"
        try:
            health = get_json("http://127.0.0.1:8766/health", timeout=3)
            message = str(health.get("stage") or "Loading " + model)
            if health.get("stage_seconds") is not None:
                message += " (" + str(health["stage_seconds"]) + " seconds)"
            if health.get("startup_state") == "failed" or health.get("error"):
                raise RuntimeError(scrub(health.get("error") or "GPU startup failed") + ". Run python tools/setup_lab.py logs. Container and logs are retained.")
            if health.get("ready") and model + "_image" in health.get("models", []):
                return health
            if health.get("ready"):
                raise RuntimeError("The running service does not support " + model + ". Stop local GPU, then rerun start with --model " + model + ".")
        except (OSError, ValueError):
            pass
        print(message, flush=True)
        time.sleep(10)
    raise RuntimeError("Model loading exceeded 15 minutes. Container is retained; inspect run_local.ps1 logs before retrying.")


def check_image_service(image_model, mesh_health):
    if gpu_offers(image_model, mesh_health):
        return
    try:
        health = get_json("http://127.0.0.1:8765/images/health?" + urlencode({"image_model": image_model}))
    except HTTPError as error:
        raise RuntimeError(f"The GPU service does not offer {image_model} and the agent could not check it (HTTP {error.code}). Check the image source ID, GPU service and agent version.") from None
    if not health.get("installed") or ("models" in health and image_model not in health["models"]):
        provider = health.get("provider") or ("OpenAI API" if image_model.startswith("gpt-image-") else image_model)
        raise RuntimeError(f"{provider} source {image_model} is unavailable. Check the selected source and agent credentials.")


def start(env, cache, model="trellis2", image_source="openai"):
    result = subprocess.run(["docker", "inspect", CONTAINER, "--format", '{"running":{{.State.Running}},"mounts":{{json .Mounts}}}'], capture_output=True, text=True)
    if result.returncode == 0:
        state = json.loads(result.stdout)
        mounted = next((m["Source"] for m in state["mounts"] if m["Destination"] == "/models"), "")
        if state["running"] and Path(mounted).resolve() != cache:
            raise RuntimeError("The existing container uses a different cache. Stop local GPU, then rerun setup/start.")
    local("start", env, cache, model)
    mesh = wait_ready(model=model)
    command([sys.executable, ROOT / "tools/demo_services.py", "agent"], "Starting the Python agent", env=env)
    image_model = image_model_for(image_source)
    check_image_service(image_model, mesh)
    print(f"Ready: agent :8765 and local {model} :8766. Select {image_model} source images and {model} in Unity.", flush=True)


def test(model="trellis2", image_source="openai"):
    image_model = image_model_for(image_source)
    mesh = get_json("http://127.0.0.1:8766/health")
    if not mesh.get("ready") or model + "_image" not in mesh.get("models", []):
        raise RuntimeError("Start a local GPU service supporting " + model + " and wait for readiness first.")
    check_image_service(image_model, mesh)
    output = ROOT / "gen_service/test_outputs" / ("lab-" + datetime.now().strftime("%Y%m%d-%H%M%S"))
    # One run routes the image like the application and saves source.png, object.glb, timing.json and telemetry.
    command([sys.executable, ROOT / "gen_service/check_generation.py", "--model", model + "_image",
             "--image-source", image_model, "--gpu-telemetry", "--output", output],
            f"Generating one image with {image_model}, then one local {model} mesh. Hosted image requests may incur charges.",
            timeout=2500, stream=True)


def file_hash(path):
    with Path(path).open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def image_identity(model):
    result = command(["docker", "image", "inspect", "scenegen-" + model + ":latest", "--format", "{{.Id}}"], "Checking GPU image identity")
    return {"image_id": result.stdout.strip(), "model": model,
            "source": {name: file_hash(ROOT / "gen_service" / name) for name in SERVICE_SOURCES}}


def verify_image(model, input_image):
    if input_image is None or not input_image.is_file():
        raise RuntimeError("Use --input-image with an existing PNG. Verification runs meshes only.")
    identity = image_identity(model)
    state = command(["docker", "inspect", CONTAINER, "--format", "{{.Image}}"], "Checking running GPU image")
    if state.stdout.strip() != identity["image_id"]:
        raise RuntimeError("Start the selected image before verifying it.")
    # Require image contents and mounted development source to agree before export.
    code = "import hashlib,json,sys; print(json.dumps({n:hashlib.sha256(open('/service/'+n,'rb').read()).hexdigest() for n in sys.argv[1:]}))"
    baked = command(["docker", "run", "--rm", "--entrypoint", "python", "scenegen-" + model + ":latest", "-c", code,
                     *SERVICE_SOURCES], "Checking packaged application source")
    if json.loads(baked.stdout) != identity["source"]:
        raise RuntimeError("The image contains older application source. Rebuild it before verification and export.")
    wait_ready(model=model)
    sequence = ("trellis1", "trellis2", "trellis1") if model == "trellis2" else ("trellis1",)
    output = LOGS / ("verify-" + datetime.now().strftime("%Y%m%d-%H%M%S"))
    for index, selected in enumerate(sequence):
        command([sys.executable, ROOT / "gen_service/check_generation.py", "--model", selected + "_image",
                 "--input-image", input_image.resolve(), "--output", output / (str(index) + "-" + selected)],
                "Verifying " + selected + " image-to-mesh generation", timeout=1300, stream=True)
    record = {**identity, "verified_utc": datetime.now(timezone.utc).isoformat(), "sequence": list(sequence),
              "input_sha256": file_hash(input_image), "evidence": str(output)}
    (LOGS / ("verified-" + model + ".json")).write_text(json.dumps(record, indent=2) + "\n", encoding="utf-8")
    print("Image verified. GPU remains running; use stop when finished.")


def export_image(model, output):
    if output is None or output.exists() or output.with_suffix(output.suffix + ".json").exists():
        raise RuntimeError("Choose a new archive path with --output. Existing files are not overwritten.")
    evidence = LOGS / ("verified-" + model + ".json")
    identity = image_identity(model)
    record = json.loads(evidence.read_text(encoding="utf-8")) if evidence.exists() else {}
    if not isinstance(record, dict) or any(record.get(key) != value for key, value in identity.items()):
        raise RuntimeError("Verify this image and source first: verify-image --model " + model + " --input-image <PNG>.")
    output.parent.mkdir(parents=True, exist_ok=True)
    command(["docker", "save", "--output", output, "scenegen-" + model + ":latest"], "Exporting verified GPU image", timeout=7200)
    record["archive_sha256"] = file_hash(output)
    output.with_suffix(output.suffix + ".json").write_text(json.dumps(record, indent=2) + "\n", encoding="utf-8")
    print("Copy the archive, its .json verification record, the project checkout and the model cache. Credentials are separate.")


def import_image(archive, model):
    manifest = archive.with_suffix(archive.suffix + ".json")
    if not manifest.is_file():
        raise RuntimeError("The archive needs its verification .json file. Export it with export-image on the tested PC.")
    record = json.loads(manifest.read_text(encoding="utf-8"))
    print(f"Checking archive checksum ({archive.stat().st_size / 2**30:.1f} GiB). This can take several minutes.", flush=True)
    if not isinstance(record, dict) or record.get("model") != model or record.get("archive_sha256") != file_hash(archive):
        raise RuntimeError("The archive does not match its model or checksum. Copy the matching export again.")
    source = {name: file_hash(ROOT / "gen_service" / name) for name in SERVICE_SOURCES}
    if record.get("source") != source:
        raise RuntimeError("Use the project checkout that matches this verified export before importing it.")
    command(["docker", "load", "--input", archive.resolve()], "Importing verified CUDA image (large archives can be silent for several minutes)", timeout=7200, stream=True)
    identity = image_identity(model)
    if any(record.get(key) != value for key, value in identity.items()):
        raise RuntimeError("Imported image or application source differs from the verified export. Use the matching project checkout.")


def pull_image(reference, model):
    command(["docker", "pull", reference], "Pulling prebuilt GPU image " + reference, timeout=7200, stream=True)
    command(["docker", "tag", reference, "scenegen-" + model + ":latest"], "Selecting prebuilt " + model + " image")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("doctor", "setup", "build", "start", "stop", "logs", "test", "verify-image", "export-image"))
    parser.add_argument("--model", choices=("trellis1", "trellis2"), default="trellis1", help="Mesh model for the local GPU (default: trellis1)")
    parser.add_argument("--image-source", help="Image source ID for local checks, from the agent or GPU health, e.g. gpt-image-2.5-flare, codex or sana. The openai alias selects Sunburst.")
    parser.add_argument("--model-cache")
    parser.add_argument("--all-resolutions", action="store_true", help="During local TRELLIS 2 setup, download 512, 1024 and 1536 weights")
    images = parser.add_mutually_exclusive_group()
    images.add_argument("--image", help="Pull a prebuilt GPU image from this registry reference during setup")
    images.add_argument("--image-archive", type=Path, help="Import a verified Docker save archive during setup")
    parser.add_argument("--input-image", type=Path, help="Existing PNG for verify-image; no image generation")
    parser.add_argument("--output", type=Path, help="Destination .tar for export-image")
    args = parser.parse_args()
    if args.all_resolutions and (args.action != "setup" or args.model != "trellis2"):
        parser.error("--all-resolutions requires setup --model trellis2")
    if (args.image or args.image_archive) and args.action != "setup":
        parser.error("--image and --image-archive require setup")
    env = None
    try:
        if args.action == "setup" and not (ROOT / "agent/.env").exists():
            shutil.copy2(ROOT / "agent/.example.env", ROOT / "agent/.env")
        env = environment()
        image_source = args.image_source or env.get("SCENEGEN_LAB_IMAGE_SOURCE") or "openai"
        cache = cache_path(args.model_cache, args.model)
        if args.action in ("stop", "logs", "build"):
            local(args.action, env, model=args.model)
            return 0
        if args.action == "export-image":
            export_image(args.model, args.output)
            return 0
        if args.action == "verify-image":
            verify_image(args.model, args.input_image)
            return 0
        if args.action == "test":
            test(args.model, image_source)
            return 0
        doctor(cache, env, model=args.model, image_source=image_source,
               require_image=args.action != "setup" or not (args.image or args.image_archive),
               importing=bool(args.image or args.image_archive))
        if args.action == "doctor":
            if docker_script("prepare_models.py", cache, model=args.model, check_only=True, env=env).returncode:
                raise RuntimeError("Model cache is incomplete. Run setup to prepare it before starting Unity.")
            print("Doctor passed: setup checks and mesh checkpoints are ready. Run test to verify image and mesh generation.", flush=True)
            return 0
        if args.action == "setup":
            if args.image or args.image_archive:
                running = command(["docker", "ps", "--filter", "name=^/" + CONTAINER + "$",
                                   "--filter", "status=running", "--format", "{{.Names}}"],
                                  "Checking for a running local GPU before image replacement")
                if running.stdout.strip():
                    raise RuntimeError("Stop local GPU before replacing its image: python tools/setup_lab.py stop.")
            install_agent()
            if args.image_archive:
                import_image(args.image_archive, args.model)
            elif args.image:
                pull_image(args.image, args.model)
            configure(cache, args.model)
            if args.image or args.image_archive:
                local("check", env, model=args.model)
            resolution_options = {"all_resolutions": True} if args.all_resolutions else {}
            if docker_script("prepare_models.py", cache, model=args.model, check_only=True, env=env, **resolution_options).returncode:
                docker_script("prepare_models.py", cache, model=args.model, env=env, **resolution_options)
        start(env, cache, args.model, image_source)
        return 0
    except (RuntimeError, OSError, ValueError) as error:
        print("SETUP STOPPED: " + scrub(str(error), env), file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
