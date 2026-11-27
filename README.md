# 3D scene generation

Build and edit persistent VR scenes through speech and pointing on Meta Quest 3. Unity runs the scene, the Python agent plans edits, and TRELLIS generates 3D objects when the libraries have no suitable match. The project explores reenacting personal memories in VR.

## Install and run

Step-by-step instructions are in the [setup guide](SETUP.md). In short: install Unity **6000.3.16f1** and Python **3.11 or newer**, then choose a setup path.

- **Windows with a compatible NVIDIA GPU.** Build the Docker image and run the local setup command. TRELLIS 1 is the default. [Windows installation](SETUP.md#windows-local-gpu)
- **macOS or a computer without a local GPU service.** Run Unity and the agent to author scenes with library assets. New mesh generation requires a reachable GPU service. [Agent and saved objects](SETUP.md#agent-and-saved-objects)

Open the repository root as a Unity project. Open [Assets/SceneGen/Scenes/Setup.unity](Assets/SceneGen/Scenes/Setup.unity) and press **Play**. Use **Settings > Connections** to select a GPU service or **Saved only**. The [setup reference](SETUP_REFERENCE.md) covers service commands, cache locations and common failures.

## Repository layout

| Folder | What to find there |
|---|---|
| [`Assets/SceneGen/`](Assets/SceneGen/) | All Unity content of this project: scenes, C# code, prefabs, shaders, materials and render settings. [`Scripts/`](Assets/SceneGen/Scripts/) is organized by responsibility. |
| [`Assets/ThirdParty/`](Assets/ThirdParty/) | Imported models, skyboxes and the Inter font. Credits are in the [third-party notices](THIRD_PARTY_NOTICES.md). |
| Other `Assets/` folders | Created by Unity, TextMesh Pro and the Meta XR SDK. Unity and the SDK expect them at these paths, so do not move them. |
| [`Packages/`](Packages/) and [`ProjectSettings/`](ProjectSettings/) | Unity package versions and project settings. |
| [`agent/`](agent/) | Python agent for planning, transcription, Live voice and hosted source images. [Agent configuration and prompts](agent/README.md) |
| [`gen_service/`](gen_service/) | GPU service for TRELLIS meshes and optional local image models. [GPU service API](gen_service/README.md) |
| [`evaluation/`](evaluation/) | Scripts and fixed inputs to run and rerun the model and planner evaluation. [How to run it](evaluation/README.md) |
| [`tools/`](tools/) and [`tests/unity/`](tests/unity/) | Setup scripts, service launchers, no-key checks and Unity fixtures. [Development guide](https://github.com/JDeffner/scene-generation-research/blob/main/resources/app-docs/development.md) |
| [Application docs](https://github.com/JDeffner/scene-generation-research/tree/main/resources/app-docs) | Installation, controls, architecture and reference material, kept in the research repository. |

## Find a guide

| Task | Guide |
|---|---|
| Install and start the project | [Setup guide](SETUP.md) and [setup reference](SETUP_REFERENCE.md) |
| Use hands, Quest controllers or a keyboard | [Controls quick reference](https://github.com/JDeffner/scene-generation-research/blob/main/resources/app-docs/controls.md) |
| Create, edit or save a world | [User guide](https://github.com/JDeffner/scene-generation-research/blob/main/resources/app-docs/user-guide.html), also available in the app under **Help** |
| Refine, reuse or share a generated object | [Generated object library](https://github.com/JDeffner/scene-generation-research/blob/main/resources/app-docs/generated-library.html) |
| Change the app or run its checks | [Development guide and code map](https://github.com/JDeffner/scene-generation-research/blob/main/resources/app-docs/development.md) |
| Understand the current application and its boundaries | [Architecture and scope](https://github.com/JDeffner/scene-generation-research/blob/main/resources/app-docs/plan.md) |
| Change messages between Unity and the agent | [Protocol reference](https://github.com/JDeffner/scene-generation-research/blob/main/resources/app-docs/protocol.md) |
| Find and reuse scene models | [Asset catalog](https://github.com/JDeffner/scene-generation-research/blob/main/resources/app-docs/asset-catalog.md) |
| Review past work | [Feature history and demo checklist](https://github.com/JDeffner/scene-generation-research/blob/main/resources/app-docs/feature-history.html) and [research repository](https://github.com/JDeffner/scene-generation-research) |

Repository working rules are in [AGENTS.md](AGENTS.md). Asset and dependency credits are in [Third-party notices](THIRD_PARTY_NOTICES.md).
