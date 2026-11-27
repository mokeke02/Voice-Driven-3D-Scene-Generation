# Application working guide

Unity 6000.3.16f1 and Meta Quest 3 scene generation, plus a Python agent and GPU service. Read plan.md in the research repository's resources/app-docs for current scope. Research and historical plans live in the sibling scene-generation-research repository.

## Code boundaries

| Boundary | Responsibility |
|---|---|
| Assets/SceneGen/Scripts/SceneState | Scene authority, saved worlds and lossy snapshots |
| Assets/SceneGen/Scripts/Execution | Operation validation, image/mesh cache, asynchronous generation and status |
| Assets/SceneGen/Scripts/App, Interaction, Speech, UI | Menu, pointing, recorded/Live audio and wrist feedback |
| Assets/SceneGen/Scripts/Transport | Scene WebSocket, protocol DTOs and planner selection |
| agent/scene_agent | OpenAI planning, library tools, transcription, Live relay and API images |
| gen_service | SANA and TRELLIS 1/2 inside Docker |
| tools, tests/unity | Setup/service/check commands and reusable Unity tests |

OpenAI is the planner provider; fake is for tests. Image source and mesh model are independent. Preserve old generation IDs and cache keys for saved worlds. Live, transcription and text share the planner. Keys stay server-side.

## Work and checks

Inspect implementation, callers and tests before editing. Keep one clear implementation and remove obsolete consumers when replacing a path. No speculative abstractions. Preserve existing uncommitted work. English and no em dash in authored files. Do not hard-wrap prose paragraphs.

Run `python tools/check.py` for no-key checks and replay. Use `python tools/setup_lab.py --help` for Windows setup/start/doctor/test commands. `python agent/run.py` finds the venv and loads agent/.env. See the research repository's resources/app-docs/development.md for Unity checks and fixtures.

### Unity and Meta development tools

| Tool | Responsibility | Project use |
|---|---|---|
| Unity CLI (`unity`) with `com.unity.pipeline` | Unity Editor control | Compile, inspect scenes, enter Play and run Unity checks. Use [.agents/skills/unity-cli/SKILL.md](.agents/skills/unity-cli/SKILL.md). |
| Meta VR CLI (`metavr`, formerly `hzdb`) | Quest device and development tools | Discover devices, install and launch builds, read logs, capture screenshots, inspect performance traces and search Meta documentation. |
| Meta XR Operator | Spatial interaction inside a running XR app | Query head and controller poses, aim controllers, press triggers, inspect XR state and capture compositor images. Use [.agents/skills/meta-xr-operator/SKILL.md](.agents/skills/meta-xr-operator/SKILL.md). |

Use Unity CLI for Editor operations, not Unity MCP. Meta VR CLI and Operator serve different parts of testing; keep both available. Meta VR CLI's command line and MCP server expose the same capabilities, so use the CLI directly when its MCP tools are unavailable. `hzdb` remains a compatibility alias, not a separate tool to install. Check current command help before using an old HZDB recipe.

On the development PC, Meta VR CLI is installed at `%USERPROFILE%/.metavr/bin/metavr.exe`. If this session cannot resolve `metavr`, call that executable by its full path; a newly opened terminal can pick up installer PATH changes. Use `metavr --version` and `metavr device list --json` to check the binary and device connection. `metavr doctor` checks installed development software, not device connectivity or Operator availability.

Operator needs its API layer enabled and an active XR runtime in the Editor, Simulator or a Quest development build. Installing Meta VR CLI alone does not start Operator. These are development and test tools, not dependencies of the application's planner or Live voice service. Fake services test application flow, not model quality or physical headset behavior. See the [Meta VR CLI overview](https://developers.meta.com/horizon/essentials/metavr-overview/) and [Meta XR Operator overview](https://developers.meta.com/horizon/documentation/unity/meta-xr-operator/) for current capabilities and setup.

### Runtime verification

For changes to the menu, input, preview, generation feedback or Live delegation, run both Unity CLI checks and a fresh Meta XR Operator interaction check. Read the relevant Meta skill, query the current head/scene state, operate the affected controls through controller input, and inspect the result with runtime state plus a compositor image. Release controller/head overrides afterward. An SDK VirtualSelector test alone is not an Operator test. If the XR runtime is unavailable, report that check as blocked rather than claiming it passed. Keep physical headset audio and real model inference separate from fixture results.

For each interaction check, define the expected result, execute it and compare runtime state with the image. Stop repeating a failed interaction once its cause is clear; change the approach before another attempt. Report the observed result and any remaining blocker.

Test the failure path as well as successful generation: an unreachable service must identify the failed stage and recovery action, Create must retain the last result after a preview disappears, and Live/planner status must come from current Unity generation state. A batch accepted by the planner is not a completed mesh. Use get_generation_status for diagnosis; do not retry or offer another object just to answer a progress question.

A protocol change updates the research repository's resources/app-docs/protocol.md, Assets/SceneGen/Scripts/Transport/ProtocolMessages.cs and agent/scene_agent/protocol.py together, plus tools.py for operations. Run field parity and replay. Keep new fields optional where possible. Do not recreate removed Gemini compatibility.

## Protected state

- Unity crash recovery: whenever starting Unity shows **Recovering Scene Backups** and asks to copy backups into `Assets/_Recovery/`, briefly take control of the screen and click **No**, then continue startup. Joel explicitly authorized this on 2026-09-16. Do not ask him to confirm or click this specific prompt. This permission applies only to this recovery dialog, not other unsaved-change prompts.
- Announce before editing Assets/SceneGen/Scenes/Setup.unity. Never save it during tests. Prefer runtime wiring or the SceneGenSystem prefab.
- Do not edit vendored NativeWebSocket, Meta/Oculus packages or generated .csproj files.
- Preserve generated asset caches, model weights and saved worlds. Research migration does not include these assets.
- Secrets stay in the server environment or ignored agent/.env. Never print, commit or send them to Unity.
- No local image generation or paid Live sessions during no-key checks.
- Commit and push only when Joel asks. Preserve sole human authorship.

Shared project skills live in .agents/skills. Load the needed SKILL.md from there, including when using an agent that does not automatically discover that directory. Do not install duplicate project copies under .claude/skills or .codex/skills. Keep specific Unity SDK and XR interaction guidance; generic workflow and project documentation rules belong here. CLAUDE.md points here; do not maintain a second instruction copy.
