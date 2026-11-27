# Scene agent

The agent transcribes recordings, asks a planner for scene operations, and generates hosted source images. Unity applies operations and owns the resulting scene. Local image models and TRELLIS run in the GPU service.

## Start

Use the project [setup guide](../SETUP.md), or prepare only the agent:

```powershell
python -m venv agent/.venv
agent/.venv/Scripts/python.exe -m pip install -r agent/requirements.txt
```

On macOS use `python3` to create the environment and `agent/.venv/bin/python` to install the dependencies.

Copy [`.example.env`](.example.env) to `agent/.env` and fill in the keys for the services you use. From the project root, `python agent/run.py` starts the service on port 8765. Editor Play starts or reuses the same service. Restart the Python process after changes to code, prompts, settings, or credentials.

OpenAI API is the default planner. For Codex, install the current [Codex CLI](https://learn.chatgpt.com/docs/cli) on the computer running the agent. Run `codex login` there under the same OS account and choose **Sign in with ChatGPT**. Make sure the agent can find `codex` on PATH. In **Settings > AI models**, select **Codex subscription** for the image, the planner, or both. **Planner settings** picks the provider, model and reasoning effort. The Codex options use that account's Codex allowance. Use a local agent for each user's subscription and keep port 8765 on your trusted PC or headset network.

## Configuration

Edit [`settings.toml`](settings.toml) for default providers, models, language, voice, and generation settings. Put API keys and tokens in `agent/.env`. Existing process environment values take precedence, followed by `settings.toml`, then any old overrides still in `.env`. Move old settings into the matching TOML section before removing them from `.env`.

Unity follows the configured planner default until you choose a planner in **Settings > AI models**. Select **Use agent default** in Planner settings to clear the override. Pick the source image and TRELLIS resolution in AI models. The `[lab]` image source controls the Windows setup and test command defaults. Per-turn records in `agent/logs/` include the planner model, reasoning effort when applicable, and call latency.

## Add a provider

| Stage | Entry point | Adapter contract |
|---|---|---|
| Recorded transcription | `TRANSCRIBERS` in [`transcribe.py`](scene_agent/transcribe.py) | Async function receives WAV bytes, optional model, and optional language. Return transcript text or raise `TranscriptionError` with a user-facing message. Set `[transcription].provider` to the entry's ID. |
| Scene planning | `PLANNERS` in [`planner_providers.py`](scene_agent/planner_providers.py) | Implement `create(system, tools, messages)` and return a `PlannerReply` with text and tool calls. Preserve call IDs when reporting results to the model. The shared loop handles approvals, validation, and execution results. |
| Hosted source images | `IMAGE_SOURCES` in [`images.py`](scene_agent/images.py) | Supply a readiness check and an async function that returns PNG bytes. Declare whether the source accepts a reference PNG. Keep the option ID stable for a given model. OpenAI entries use the API model name as their ID. |

Restart the agent and reconnect Unity to load the planner and image options from `/providers`. The transcriber is selected on the agent host. Run `python tools/check.py` to exercise adapter contracts and the scene protocol without API keys. The GPU service receives the source PNG and the chosen TRELLIS model and resolution. [Development guide](https://github.com/JDeffner/scene-generation-research/blob/main/resources/app-docs/development.md)

## Inputs and tools

- Live streams PCM audio through /voice, speaks replies and delegates scene tasks to the selected planner. Start and stop controls are in the menu header. Mute keeps the paid session active.
- Recorded speech uses /transcribe, then sends text to /ws. It never starts Live.
- Create's optional text test sends text directly to /ws and uses no audio API.

The planner receives category IDs, available sizes and a bounded inventory of exact assets with names and descriptions. A named variant uses its advertised asset_uri; same-category variants remain distinct. Saved lib://generated/ assets load without generation or approval. Any/random library object means choose an existing category. Optional search_catalog searches the full manifest and returns the inventory on a miss, so wording differences do not establish absence. Missing objects produce a held generation offer. enable_generation accepts an explicit request or current offer; a library miss alone does not authorize generation. Internal tools do not add scene operation names. Unity validates all proposals and returns results for bounded correction. See the [library workflow](https://github.com/JDeffner/scene-generation-research/blob/main/resources/app-docs/generated-library.html) for saving, refining and sharing variants.

For Change description during Live, Unity marks a new description capture. The relay returns only user transcript fragments after that marker for the next revision, not the whole conversation. See [protocol.md](https://github.com/JDeffner/scene-generation-research/blob/main/resources/app-docs/protocol.md) for all fields.

## Development

Run `python tools/check.py` from the project root after installing requirements-dev.txt. The same command runs in CI. [development.md](https://github.com/JDeffner/scene-generation-research/blob/main/resources/app-docs/development.md) covers test fixtures and code boundaries. Edit system_prompt.md for planner behavior and live_prompt.md for spoken help; keep it consistent with in-app Help.

The optional planner benchmark is `python agent/tests/bench.py --backend openai --model gpt-5.4-mini`. It calls the real model with a simulated Unity executor, so it costs API tokens and does not prove Unity behavior. Store dated measurements in the research repository, not another runtime guide.
