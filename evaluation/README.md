# Evaluation

Scripts and fixed inputs to run, and rerun, the submission evaluation. The protocol (what to compare, how to score, and why) is in the research repository's [evaluation runbook](https://github.com/JDeffner/scene-generation-research/blob/main/resources/app-docs/evaluation/README.md). This page tells you how to run it.

| File | Content |
|---|---|
| [run_evaluation.py](run_evaluation.py) | Runs each evaluation block and writes one `results.csv` row per attempt |
| [render_mesh_views.py](render_mesh_views.py) | Blender script for front, side and rear views of each mesh |
| [image-prompts.csv](image-prompts.csv) | The four image prompts and their feature checklists |
| [planner-cases.csv](planner-cases.csv) | The nine planner cases P01 to P09 |
| [inputs/](inputs/) | The three fixed PNGs for the mesh comparison, with hashes and features to inspect |

Run all commands from the repository root with the agent's Python (`agent\.venv\Scripts\python.exe`, written as `python` below).

## Before you start

1. Start Docker Desktop. Then start the GPU service and the agent. The `trellis2` image contains TRELLIS 1 and TRELLIS 2, so one container serves all mesh configurations on the same GPU:

   ```powershell
   python tools/setup_lab.py start --model trellis2
   ```

2. Make sure that all model weights are downloaded. In the output of `Invoke-RestMethod http://127.0.0.1:8766/health`, every entry in `model_downloads` must be `True`. If an entry is `False`, download that model in Unity under **Settings > AI models** and wait until it shows Ready.
3. Commit or stash your changes. Each session records the application commit, the GPU, the driver and the service health in `session.json`. If you have uncommitted changes, `app_uncommitted_changes` is `true`.
4. Do not run other GPU work during a measurement. The script sends requests one after another.

## Run the blocks

Each command writes to `Logs/evaluation/<block>-pass-NN/`. Use `--pass 2` for a complete repeat. If a run stops, enter the same command again: cells that passed are skipped and failed attempts stay as separate rows. Before the measured cases of each configuration, the script sends one warm-up request with the lantern. This request also loads the model and is recorded with `run_state` set to `warmup`.

| Block | Command | Requests | Notes |
|---|---|---|---|
| Mesh generation | `python evaluation/run_evaluation.py meshes` | 4 warm-ups and 12 measured | TRELLIS 1 and TRELLIS 2 at 512, 1024 and 1536. Use `--configs trellis1 trellis2-512` to run only some configurations. |
| Image generation | `python evaluation/run_evaluation.py images` | 3 warm-ups and 12 measured | SANA on the GPU service, Sunburst and Flare through the agent. The two OpenAI routes use the agent's API key and cost money. |
| Linked mesh | `python evaluation/run_evaluation.py linked` | 1 warm-up and 3 measured | Sends the three lantern images from the image pass through TRELLIS 1. Use `--config trellis2-512` for another configuration. Run this after the image block. |
| Mesh views | `python evaluation/run_evaluation.py views meshes-pass-01` | None | Renders `view-front.png`, `view-side.png` and `view-rear.png` next to every `object.glb`. Use `images-pass-01` for the linked meshes. Set `BLENDER` if Blender is not installed at `C:\Program Files\Blender Foundation\Blender 5.1`. |

Each attempt folder contains `timing.json` (request time, file size, triangle count and service health), `telemetry.jsonl` (GPU memory and load once per second) and the PNG or GLB. The time in `results.csv` is the HTTP request until the full response is received. It does not include Unity import.

## Planner cases

The planner block needs Unity, so you type the requests yourself. The agent logs each request in `agent/logs/session-<time>.jsonl`, and the script reads the times and token counts from this log.

1. Prepare the two saved worlds and the start pose as the protocol describes.
2. Select the planner configuration in Unity. For each case in [planner-cases.csv](planner-cases.csv), restore the start world, pose and selection, type the prompt exactly as written, and save captures before and after the request.
3. Import the log:

   ```powershell
   python evaluation/run_evaluation.py planner --config openai-default agent/logs/session-20261127-180000.jsonl
   ```

   Use one `--config` name for each planner configuration, for example `codex-sol-medium`. The script matches each request to its case by the prompt text and skips requests that do not match a case. If you import the same log again, it does not add rows twice.

The agent keeps no conversation history between requests, so each case starts with a fresh planner context. Record this as the reset method. The time is measured from when the agent receives the request until the turn is done. It does not include speech transcription or the time until the result is visible in Unity. If you also measure the time until the result is visible, write it in `notes`. OpenAI reports token counts. Codex does not, so these rows show `unavailable`.

## Score the results

Run `python evaluation/run_evaluation.py review images-pass-01` (and `meshes-pass-01`) after the views are rendered. This writes `review.html` in the session folder, with each case's source image and mesh views side by side. In the image session the providers are hidden behind letters. Each judge fills in a copy of `blind-scores.csv` and opens `blind-key.csv` only after scoring.

Open `results.csv` in the session folder and add the scores: `judge`, the feature and suitability checks, `usability`, `repairs` and `notes`. For the planner, enter `correct`, `partial` or `failed` in `outcome`. If both of you score the same attempt, copy its row and enter the other judge's scores. When you run the script again, it keeps the rows that you edited and adds only new attempts.
