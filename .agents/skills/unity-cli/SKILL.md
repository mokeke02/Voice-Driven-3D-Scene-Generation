---
name: unity-cli
description: Drive the running Unity Editor from the shell with the `unity` CLI (Unity CLI 1.0 + com.unity.pipeline). Use whenever a task needs to compile, inspect, change, play, test, screenshot or script the open Unity project without the Unity MCP server. Covers setup, discovery, the edit-recompile-test loop, play-mode experiments with C# eval, and the Windows/Git Bash gotchas found on this machine.
---

# Unity CLI (editor control from the shell)

`unity` (Unity CLI 1.0, installed with Unity Hub) talks to an HTTP server that the
`com.unity.pipeline` package runs inside the open editor (loopback only, port 7800+).
Every editor operation is `unity command <name> --arg value`. This replaces Unity MCP,
which needs manual re-approval in the editor and is often revoked.

Verified on 2026-08-23 with Unity 6000.3.16f1, CLI 1.0.0-beta.6, pipeline 0.5.0-exp.1,
from Git Bash on Windows.

## 0. Every shell call

```bash
export UNITY_NO_BANNER=1 MSYS_NO_PATHCONV=1
```

- `MSYS_NO_PATHCONV=1` is mandatory in Git Bash: without it a hierarchy path such as
  `/SceneGenSystem` is rewritten to `C:/Program Files/Git/SceneGenSystem` and the command
  fails with "No GameObject at hierarchy path". PowerShell does not have this problem.
- `--json` gives a stable envelope (`data.result`); default output is TSV when piped.
  Parse with `python -c` rather than grepping TSV.
- Exit codes: 0 ok, 2 usage error, 6 the operation failed, 7 service unreachable (retry).

## 1. Connect (once per editor session)

```bash
unity status --json            # count 1, state "ready" means connected
unity pipeline list            # project, PID, Pipeline installed?, server reachable?
```

If `status` reports no instances:

1. `unity pipeline install --project-path .` adds `com.unity.pipeline` to
   `Packages/manifest.json` (commit this once; it is already in this repo).
2. The editor resolves the package only when it refreshes. If it sits unfocused, it never
   does. Focus it and send Refresh (Ctrl+R), then poll `unity status` for about a minute:

   ```powershell
   $ws = New-Object -ComObject WScript.Shell; $ws.AppActivate(<unity pid>); Start-Sleep 1; $ws.SendKeys("^r")
   ```
3. `unity command set_autotick --enable true` so compiles and play mode keep running while
   the editor is not the foreground window. Do this first in every session.

## 2. Discover commands and their parameters

```bash
unity list                                              # all commands, one line each
unity command --query <name> --detail full --json       # parameter names, types, required
unity command --tag gameobjects --detail compact        # by area: assets, scenes, scripts, build ...
```

Parameter names are the ones in the schema, with `--` in front (`--type`, not
`--component_type`). A wrong name returns "has no parameter" immediately, so guessing is
cheap.

## 3. Edit, recompile, test

```bash
# edit .cs files on disk, then
unity command recompile                 # returns up_to_date if the editor already compiled
unity command recompile_status          # poll until completed or up_to_date; read errors[]
unity command console --tail 50 --json  # errors and warnings since the last clear
unity command list_tests --mode editor
unity command run_tests --mode editor --filter <Fixture.Test>
```

The editor compiles on its own when it refreshes, so `recompile` is often already
`up_to_date`. `recompile_status.errors` is the authoritative compile result; the
`dotnet build <Assembly>.csproj` fallback also works for a single assembly when no editor
is open.

## 4. Inspect the scene

```bash
unity command list_open_scenes
unity command get_scene_hierarchy --json              # instanceId + hierarchyPath per node
unity command find_gameobjects --type CachedFocusObjectGenerator
unity command find_gameobjects --name crystal_1
unity command get_serialized_fields --target "/SceneGenSystem" --component CachedFocusObjectGenerator
unity command get_serialized_fields --target "/SceneGenSystem" --component AgentConnection --field serverUrl
```

`--target` accepts a hierarchy path, an instanceId, an asset path, or a GUID.

## 5. Change things

```bash
unity command set_serialized_field --target "/SceneGenSystem" --component CachedFocusObjectGenerator \
    --field generatorUrl --value http://127.0.0.1:8766
unity command set_transform --target "/SceneRoot/crystal_1" --position "[0,0,3]"
```

- String values are taken raw. Passing `'"http://..."'` stores the quotes in the field
  (this broke a URL once). Numbers, arrays and objects are JSON.
- Any change marks the scene dirty. **Never call `save_scene` or `save_all` in this
  project** unless asked: `Assets/SceneGen/Scenes/Setup.unity` does not merge (see CLAUDE.md).
  Reset the field afterwards; the file on disk stays untouched.
- Destructive commands (`delete_asset`, `package_remove`, settings setters) need
  `--confirm true`; most accept `--dry_run true` first.

## 6. Play mode and C# eval

```bash
unity command clear_console
unity command editor_play            # editor_status shows playMode "playing"
unity command eval "return UnityEngine.Application.unityVersion;"
unity command editor_stop
```

`eval` runs Roslyn C# inside the editor with every project assembly loaded, in edit or
play mode. It is the way to poke runtime objects without a keyboard or headset:

```bash
unity command eval "UnityEngine.Object.FindFirstObjectByType<SceneGen.Transport.AgentConnection>().SendUserUtterance(\"u_1\", \"add a small glowing crystal\"); return 1;"
unity command eval "var t = UnityEngine.GameObject.Find(\"SceneRoot/crystal_1\"); return t.transform.position.ToString() + \" renderers=\" + t.GetComponentsInChildren<UnityEngine.Renderer>().Length;"
```

Fully qualify types (`UnityEngine.Object`, `SceneGen.Transport.AgentConnection`); the
snippet has no `using` lines. End with `return`.

Play mode in the editor without a headset logs MetaXR and OpenXR errors
(`ErrorFormFactorUnavailable`, "OpenXR is not available"). They are noise; filter them out
when reading the console.

## 7. Screenshots

```bash
unity command capture_game_view --save_path Temp/shot.png     # lands in Assets/Temp/shot.png
unity command capture_scene_view --save_path Temp/scene.png
```

`save_path` is resolved under the authoring root (`Assets/`) and rejects anything
outside the project. Read the PNG, then delete `Assets/Temp` and `Assets/Temp.meta` so
nothing leaks into the repo. Without `save_path` the PNG comes back inline as base64.

## 8. Headless (no editor open)

```bash
unity test . --mode EditMode --output test-results.xml
unity run . --command <registered command> -- --arg value
unity build . --target StandaloneWindows64 -o Builds/win
```

These spawn a batch-mode editor; they fail if the project is already open in an editor.

## 9. This project's smoke recipe

End-to-end check of the gen:// path without model, key, or headset:

```bash
cd agent && AGENT_BACKEND=fake .venv/Scripts/python.exe -m uvicorn scene_agent.main:app --port 8765 &
cd gen_service && ../agent/.venv/Scripts/python.exe -m uvicorn fake_app:app --port 8766 &
unity command set_serialized_field --target "/SceneGenSystem" --component CachedFocusObjectGenerator --field generatorUrl --value http://127.0.0.1:8766
unity command editor_play
# wait until console shows "[AgentConnection] Connected"
unity command eval "UnityEngine.Object.FindFirstObjectByType<SceneGen.Transport.AgentConnection>().SendUserUtterance(\"u_1\", \"add a small glowing crystal\"); return 1;"
# the fake LLM adds crystal_1 with gen://small glowing crystal at (0,0,3)
unity command find_gameobjects --name crystal_1
unity command editor_stop
unity command set_serialized_field --target "/SceneGenSystem" --component CachedFocusObjectGenerator --field generatorUrl --value ""
```

"small glowing crystal" is warm in `agent/generated/`, so the service is only called if
that entry is moved away first. Restore it afterwards.

## 10. The hz-unity and Meta skills

The `hz-unity-*` skills in `.agents/skills/` were converted to the CLI on 2026-08-23 (the
copies from the `unity-meta-xr` plugin still say Unity MCP; prefer the repo ones). Facts
those conversions established, useful beyond them:

- `eval` references every project and package assembly directly: `OVRProjectSetup`,
  `OVRManifestPreprocessor`, `OVRProjectConfig`, `Meta.XR.MRUtilityKit.*`,
  `Oculus.Interaction.*`, `TMPro.*` resolve by name. No reflection needed except for
  genuinely `internal` members (`OVRConfigurationTask`, the UPST registry).
- Building Blocks cannot be scripted: `Meta.XR.BuildingBlocks.Editor.Utils`,
  `BlockBaseData.Registry` and `AddToProject` are `internal`. Headless alternatives:
  `instantiate_prefab` on `Packages/com.meta.xr.sdk.core/Prefabs/OVRCameraRig.prefab`, and
  the Interaction SDK quick actions as menu items (`GameObject/Interaction SDK/Add Ray
  Interaction to Canvas`, `Add Poke Interaction to Canvas`, `Add OVR Comprehensive
  Interaction Rig`), which act on the current selection and open a wizard the user must
  confirm. Otherwise the `Meta/Tools/Building Blocks` window.
- Android manifest: `unity command eval "OVRManifestPreprocessor.GenerateOrUpdateAndroidManifest(true); return 1;"`
  (`silentMode: true`, or a dialog blocks the command). `GenerateManifestForSubmission()`
  raises a dialog; do not use it headless.
- Editor dialogs block `eval`; async editor work (`EditorApplication.update`, package
  installs, `FixAllAsync`) finishes after the command returns, so read results in a second
  command. Never busy-wait inside `eval` on the main thread; use `package_add --wait true`
  and the `*_status` commands instead.

## Gotchas collected

- `unity command console` in TSV form is hard to grep; use `--json`.
- A `--timeout` of 30 s applies per command; long ones (`build`, `audit`, tests) are
  async with a matching `*_status` command to poll.
- The first `eval` after a domain reload takes 2 to 3 s (Roslyn warm-up).
- The CLI package also ships its own generic skill at
  `Library/PackageCache/com.unity.pipeline@*/.claude/skills/unity-pipeline/SKILL.md`
  (hot reload, audit, runtime Player server). Read it for features not covered here.
