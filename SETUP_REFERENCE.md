# Setup reference

Use this reference to check Windows requirements, manage the local GPU service or transfer an installation. [Install and start](SETUP.md)

## Windows requirements

| Requirement | What to install or reserve |
|---|---|
| Windows and Docker | A supported 64-bit Windows installation with hardware virtualization enabled. Use Docker Desktop with the WSL 2 Linux engine. [Docker Desktop installation](https://docs.docker.com/desktop/setup/install/windows-install/) |
| GPU | The Docker images target NVIDIA Ada (CUDA architecture 8.9). Another architecture needs a compatible image. Allow at least 16 GB VRAM for TRELLIS 1. The TRELLIS 2 upstream requirement is 24 GB VRAM. [TRELLIS 1 requirements](https://github.com/microsoft/TRELLIS#-installation) · [TRELLIS 2 requirements](https://github.com/microsoft/TRELLIS.2#-installation) |
| NVIDIA driver | For the CUDA 12.4 image, use Windows driver 551.78 or newer as the project baseline. The container supplies the CUDA libraries and compiled extensions. [NVIDIA drivers](https://www.nvidia.com/Download/index.aspx) · [CUDA 12.4.1 release notes](https://docs.nvidia.com/cuda/archive/12.4.1/cuda-toolkit-release-notes/index.html) |
| System memory | Plan for 32 GB RAM. Give WSL at least 16 GB while leaving room for Windows and Unity. Setup rejects a Docker memory limit below 14 GiB. |
| Storage | Use an SSD. Reserve about 50 GB for Docker builds or imports and at least 25 GB for a new mesh cache. Allow extra room for Unity, generated assets and any local image weights. |
| Network | Setup needs access to Unity packages, GitHub, Hugging Face, the public DINOv2 checkpoint host and OpenAI. The local agent and GPU service use loopback ports 8765 and 8766. |
| Quest | Use Meta Quest Link and enable microphone access in Windows to test through the Editor. Add Unity Android Build Support to build for the headset. |

### Check WSL and Docker

Install WSL with `wsl --install` in an administrator PowerShell window if it is missing. Restart if requested, then run `wsl --update` and `wsl --version`. Open Docker Desktop and enable **Use the WSL 2 based engine**. Use Linux containers. [Docker GPU support](https://docs.docker.com/desktop/features/gpu/)

```powershell
python --version
git --version
nvidia-smi --query-gpu=name,driver_version,memory.total --format=csv,noheader
docker version
docker info --format '{{.OSType}} {{.MemTotal}}'
```

The last command should report `linux` and the Docker memory limit in bytes. Setup checks CUDA computation separately inside the service image.

To change the WSL memory limit on a 32 GB PC, merge these settings into `%UserProfile%/.wslconfig`.

```ini
[wsl2]
memory=16GB
```

Save work in all WSL distributions, quit Docker Desktop, run `wsl --shutdown`, then reopen Docker Desktop.

## Credentials

Keep your service keys in **`agent/.env`**, a file named `.env` inside the project's `agent` folder. If it is missing, copy `agent/.example.env` and name the copy `.env`. Open it in any text editor. On Mac, press **Cmd+Shift+.** in Finder to show hidden files.

Paste your OpenAI API key after `OPENAI_API_KEY=`. It covers the default planner, speech and OpenAI images. The key needs model access and API billing. To use a ChatGPT subscription for planning or images, see the [agent's Codex setup](agent/README.md#start).

Set `POLY_PIZZA_API_KEY` to search and download library models. A fresh install starts with an empty catalog. Once downloaded, models can be reused from the local cache.

For new TRELLIS 2 downloads:

1. Sign in to Hugging Face and request access on the [DINOv3 page](https://huggingface.co/facebook/dinov3-vitl16-pretrain-lvd1689m). Wait until access is granted.
2. In [Access Tokens](https://huggingface.co/settings/tokens), create a token with the **Read** role using the same account.
3. Paste it after `HF_TOKEN=` in `agent/.env`. Add that line if it is missing. If using a fine-grained token, grant read access to the gated repository.

The service launcher reads this file automatically and passes `HF_TOKEN` to Docker for the gated DINOv3 weights used by TRELLIS 2.

Keep credentials in the private `agent/.env` file. Change provider and model defaults in [agent/settings.toml](agent/settings.toml). Restart the affected Python service after either file changes. Unity can reuse a process after Play stops.

## Model cache

Both mesh models share a host cache by default. Setup and Unity reuse a configured or existing cache. For a new installation, setup uses `F:/AI Models/scenegen` if F: exists, otherwise `gen_service/model-cache/scenegen`. Add `--model-cache "D:/AI Models/scenegen"` to setup to choose another SSD directory. Setup records the path in ignored `gen_service/local-settings.json` and preserves explicitly configured per-model paths.

Stop the container before changing its cache or replacing its image. The cache stays on disk after a stop or image replacement. In **Settings > AI models**, press **Download model** for missing files, then **Load selected 3D model** to prepare them for inference. Local Z-Image Turbo and SANA fetch their weights on the first request that uses them.

## Start, check and stop

```powershell
python tools/setup_lab.py start
python tools/setup_lab.py doctor
python tools/setup_lab.py logs
python tools/setup_lab.py stop
```

`start` reuses a compatible running service with the requested cache. `doctor` checks Docker, CUDA computation, model access and checkpoint files. `logs` reads the retained container log. `stop` stops the GPU container and retains the cache. The agent runs as a separate process. Use `--model trellis2` to start or check the TRELLIS 2 installation.

Select the service in **Settings > Connections**, then use its start and stop controls. Choose the image source, mesh model and planner in **Settings > AI models**. Unity stores these choices independently of the setup CLI. Restart the affected Python service after changing its code. The GPU launcher mounts the service source from the checkout. Rebuild the Docker image when its dependencies change.

## Test the selected route

This example generates one API image with Flare and one local TRELLIS 2 mesh at the service's default resolution of 512.

```powershell
python tools/setup_lab.py test --model trellis2 --image-source gpt-image-2.5-flare
```

Replace `trellis2` with `trellis1` to test that mesh model. To explicitly test local image generation, use:

```powershell
python tools/setup_lab.py test --model trellis1 --image-source sana
```

The CLI accepts a hosted image ID from the agent or an image ID advertised by the GPU service. The `openai` alias selects Sunburst. `--image-source` takes precedence over `[lab].image_source` in `agent/settings.toml`. Hosted calls can use credits or subscription allowance. The printed directory under `gen_service/test_outputs` contains `source.png`, `object.glb`, `timing.json`, and `telemetry.jsonl` after a successful run.

To test mesh generation with an existing PNG, run the following command with a new output folder. This checks that the GLB contains indexed triangles and saves the mesh, image, timing and GPU telemetry.

```powershell
python gen_service/check_generation.py --model trellis1_image --input-image "D:/test-object.png" --gpu-telemetry --output "Logs/setup-mesh-test"
```

Check physical headset audio, menu clicks, targeting, stereo rendering and generation feedback separately. The right wrist shows the generation stage. [Development checks](https://github.com/JDeffner/scene-generation-research/blob/main/resources/app-docs/development.md#unity-checks)

## Transfer an installation

For a dependency change or an image with older application source, rebuild explicitly on the Windows PC. Normal restarts do not rebuild:

```powershell
python tools/setup_lab.py build --model trellis2
```

Verify the running image with an existing PNG before export. This runs mesh inference only. A TRELLIS 2 image must pass TRELLIS 1, TRELLIS 2, then TRELLIS 1 again:

```powershell
python tools/setup_lab.py verify-image --model trellis2 --input-image "path/to/source.png"
```

Export the verified Docker image on the working PC:

```powershell
python tools/setup_lab.py export-image --model trellis2 --output "F:/LabTransfer/scenegen-trellis2.tar"
```

Copy the archive, its `.tar.json` verification record, the matching project checkout and the complete model-cache directory. Import checks the archive checksum and image/source identities. An old archive without a verification record must be verified and exported again on the source PC. Local setup defaults to TRELLIS 1; the TRELLIS 2 examples below describe the optional full installation. Set credentials locally on the destination. Do not copy `.env`, authentication stores, Windows virtual environments or Unity's `Library` directory. Import with:

```powershell
python tools/setup_lab.py setup --model trellis2 --model-cache "F:/AI Models/scenegen-trellis2" --image-archive "F:/LabTransfer/scenegen-trellis2.tar"
```

The image archive supplies CUDA dependencies. Direct Python dependencies and native source revisions are pinned in the Docker recipes; transitive packages can still change on a new build, so a rebuild must pass verification again. The shared CUDA build stage excludes application files, so an application update does not invalidate TRELLIS 2 extension compilation. The launcher mounts `app.py` and `trellis2_loader.py` from the checkout, so those code changes do not require a dependency rebuild. Copy required generated assets from `agent/generated` separately when transferring saved worlds. Git does not transfer model caches or Docker images.

To import a verified TRELLIS 1 archive, omit `--model trellis2` and use the matching archive and cache. Setup also accepts `--image` with an image registry reference. Use the setup command to configure the GPU, ports and mounts.

## Resolve failures

| State or error | Action |
|---|---|
| `python` opens Microsoft Store | Install Python with its PATH option, then open a new terminal. |
| Docker unavailable or stopped | Open Docker Desktop and wait for its WSL2 Linux engine. |
| Unity cannot reach the GPU service on port 8766 | Use **Settings > Connections > Start local GPU**, wait for **Ready**, then retry the failed request. |
| Docker image missing | Build the requested mesh image, then rerun setup. [Windows setup](SETUP.md#windows-local-gpu) |
| GPU is visible, but CUDA computation fails | Check the Windows NVIDIA driver, WSL and image compatibility. Restart after required updates, then rerun doctor. Model credentials cannot fix CUDA initialization. |
| DINOv3 download denied | Check that `HF_TOKEN` in `agent/.env` belongs to the account with approved DINOv3 access, then restart the GPU service or rerun setup. |
| Container exits or reports `OOMKilled` | Read `logs` and `Logs/lab-setup/commands.log`. `OOMKilled` indicates system RAM pressure; a CUDA out-of-memory response indicates GPU memory pressure. |
| Service runs but the selected model is unavailable | Select the installed model in Unity or switch to a compatible image. Stop the container before replacing its image. |
| Model files are missing | Choose the model and resolution, then press **Download model** in **Settings > AI models**. |
| Port 8765 or 8766 is occupied | Identify the process using the port before deciding whether to stop it. |
| OpenAI access or billing error | Check the key, project permissions and billing on the agent PC. Restart the agent if its environment changed. |
| Generation appears unchanged | Check the object preview and the right-wrist activity panel. Loading, image creation, shape building and texture export report separate stages and elapsed times. |

Setup streams build and download output to the terminal and `Logs/lab-setup/commands.log`. A reported startup failure stops the wait immediately. CUDA checks also import the installed native extensions; image verification separately tests actual mesh output. Stopped containers remain available for inspection. When replacing one, the launcher saves its log and state under `Logs/demo-services` before removal. Do not rebuild dependencies for a normal restart.

## Recorded verification

On 29 October 2026, runtime tests produced valid textured meshes with TRELLIS 1 and TRELLIS 2 on an RTX 4070 Ti SUPER with 16 GB VRAM and driver 591.59. TRELLIS 1 downloaded its weights into an empty cache. TRELLIS 2 used an existing approved cache. The PC had 32 GB RAM, Windows 10 Home build 19045, Docker Desktop 4.88.1 and Unity 6000.3.16f1. The results cover this environment and the tested generation requests. [Research implementation history](https://github.com/JDeffner/scene-generation-research/tree/main/resources/implementation-history)
