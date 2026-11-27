# Install and start

Install Unity Hub, **Unity 6000.3.16f1**, Python **3.11 or newer** and Git. Use the Unity Editor archive if Hub does not list the pinned version. [Unity Hub](https://unity.com/download) · [Unity Editor archive](https://unity.com/releases/editor/archive) · [Python](https://www.python.org/downloads/) · [Git](https://git-scm.com/downloads)

Clone the project and run setup commands from its root. If you already have a complete checkout, open a terminal in that folder.

```sh
git clone https://github.com/mokeke02/3d-scene-generation.git
cd 3d-scene-generation
```

## Windows local GPU

1. Install Docker Desktop with its WSL 2 Linux engine and a compatible Windows NVIDIA driver. The project images target NVIDIA Ada (CUDA architecture 8.9). Plan for at least **16 GB VRAM** for TRELLIS 1. See the [Windows requirements](SETUP_REFERENCE.md#windows-requirements) for RAM, disk space, drivers and Docker checks.
2. Open Docker Desktop. If `agent/.env` is missing, copy `agent/.example.env` to `agent/.env`. Set `OPENAI_API_KEY` for the default planner and image source, and `POLY_PIZZA_API_KEY` to search for library objects on a fresh install. [Credentials](SETUP_REFERENCE.md#credentials)
3. In PowerShell, build the service image and run setup.

   ```powershell
   python tools/setup_lab.py build --model trellis1
   python tools/setup_lab.py setup
   ```

   Wait for **Ready**. The first build compiles CUDA dependencies, and setup downloads the mesh weights and starts the services. Later setup runs reuse the built image and cached weights. If you have a verified Docker archive, you can [import the installation](SETUP_REFERENCE.md#transfer-an-installation).
4. Open the repository root in Unity, open `Assets/SceneGen/Scenes/Setup.unity`, and press **Play**. In **Settings > Connections**, select **Local GPU**. Press **Start local GPU** if stopped and wait for **Ready**.
5. In **Settings > AI models**, choose **TRELLIS 1** and an **OpenAI** image source. Press **Load selected 3D model** if needed and wait for **Ready**.

On later visits, open Docker Desktop before entering Play. In Unity, start Local GPU if stopped. Use **Stop local GPU** when you finish and want to release GPU memory.

### Optional TRELLIS 2

Get DINOv3 approval and set `HF_TOKEN` in `agent/.env` before downloading. TRELLIS 2's upstream requirement is **24 GB VRAM**. The project uses memory reductions and has run on a 16 GB card in the development environment. [Credentials](SETUP_REFERENCE.md#credentials) · [Hardware notes](SETUP_REFERENCE.md#windows-requirements)

```powershell
python tools/setup_lab.py stop
python tools/setup_lab.py build --model trellis2
python tools/setup_lab.py setup --model trellis2
```

Skip the build if the TRELLIS 2 image is already installed. Setup downloads the 512 mode by default. To install all three modes, use `python tools/setup_lab.py setup --model trellis2 --all-resolutions`. In Unity, choose TRELLIS 2 and a resolution in **Settings > AI models**. Press **Download model** if files are missing, then **Load selected 3D model**. A compatible TRELLIS 2 service can also run TRELLIS 1.

## Agent and saved objects

1. Follow the [agent setup](agent/README.md#start) to create `agent/.venv` and install its dependencies. Copy `agent/.example.env` to `agent/.env`. Set `OPENAI_API_KEY` for the default planner and `POLY_PIZZA_API_KEY` to search for new library objects. [Credentials](SETUP_REFERENCE.md#credentials)
2. Open `Assets/SceneGen/Scenes/Setup.unity` and press **Play**. The Editor starts the agent on the same computer. Select **Saved only** in **Settings > Connections** to use library assets without a mesh service. This is the default on macOS when no GPU URL is configured.

For new meshes, start the GPU service on a host the Unity client can reach. Set `SCENEGEN_GENERATOR_URL` in the Unity process environment, or set `generatorUrl` on the scene's generator component. Choose **Custom GPU** in **Settings > Connections**. The Windows launcher binds to loopback by default. [GPU service](gen_service/README.md)

## Quest 3

- **Quest Link on Windows.** Connect the headset before pressing **Play**. Unity and the services run on the PC. For recorded speech, enable microphone access in Windows and select the headset microphone in the app.
- **Standalone Android build.** Install Android Build Support for the pinned Unity version. In the `Setup` scene, set the **Server Url** field on **Agent Connection** to `ws://<agent-PC-LAN-IP>:8765/ws` before building. Run `python agent/run.py` on the PC, connect the headset to the same trusted network, and allow inbound TCP port 8765 from the headset. For mesh generation, set a headset-reachable GPU URL on the scene's generator component before building and choose **Custom GPU** in the app. [GPU service](gen_service/README.md)

On Apple Silicon, use Meta XR Simulator for Editor testing or install an Android build on the Quest. [Meta hardware comparison](https://developers.meta.com/horizon/design/prototype-setup-hardware/)

## First request

Wait for **Agent connected** in the menu. With a Poly Pizza key configured, send “Add a pine tree in front of me” from **Create**. A pine should appear in front of you. On a fresh install the agent searches Poly Pizza and Unity downloads the model before placing it. This check works in **Saved only** mode.

In the headset, choose **Record request**, speak the same request, and press **Stop and send**. **Record new object** starts a request for a custom model. Recorded speech uses the OpenAI API. **Start GPT Live** starts a separate paid voice session. [Controls](https://github.com/JDeffner/scene-generation-research/blob/main/resources/app-docs/controls.md) · [User guide](https://github.com/JDeffner/scene-generation-research/blob/main/resources/app-docs/user-guide.html)

If the agent stays offline in the Editor, run `python agent/run.py` from the project root to see the startup error. If the agent connects but a request fails, check **Settings > Connections** and the right-wrist activity panel. [Troubleshooting](SETUP_REFERENCE.md#resolve-failures)
