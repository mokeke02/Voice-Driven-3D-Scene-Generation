"""Run the submission evaluation and collect each attempt into the session's results.csv.

Commands (from the repository root, with the agent venv Python):
  images  --pass N                Image prompts through SANA, Sunburst and Flare
  linked  --pass N [--config C]   The pass's lantern images through one mesh configuration
  meshes  --pass N [--configs C]  Fixed input PNGs through TRELLIS 1 and TRELLIS 2 at 512, 1024 and 1536
  planner --pass N --config C LOG Planner turns from an agent telemetry log
  views   SESSION                 Front, side and rear renders of every GLB in a session (Blender)
  review  SESSION                 review.html for scoring; image sources are blind, with blind-scores.csv

Sessions are stored in Logs/evaluation/<stage>-pass-NN. A rerun of the same command skips cells that
already passed, so an interrupted pass can be resumed. Failed attempts stay as separate rows.
"""
import argparse
import csv
import datetime
import html
import json
import os
import platform
import random
import re
import subprocess
import sys
from pathlib import Path
from urllib.request import urlopen

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
CHECKER = ROOT / "gen_service" / "check_generation.py"
SESSIONS = ROOT / "Logs" / "evaluation"
GPU_URL = "http://127.0.0.1:8766"
IMAGE_SOURCES = ["sana", "sunburst", "flare"]
MESH_CASES = ["lantern", "telescope", "teapot"]
MESH_CONFIGS = {
    "trellis1": ["--model", "trellis1_image"],
    "trellis2-512": ["--model", "trellis2_image", "--resolution", "512"],
    "trellis2-1024": ["--model", "trellis2_image", "--resolution", "1024"],
    "trellis2-1536": ["--model", "trellis2_image", "--resolution", "1536"],
}
BLENDER = Path(os.environ.get("BLENDER", r"C:\Program Files\Blender Foundation\Blender 5.1\blender.exe"))
COLUMNS = ["session_id", "attempt_id", "stage", "case_id", "configuration_id", "run_state", "repeat", "outcome",
           "failed_stage", "elapsed_seconds", "timing_boundary", "asset_bytes", "triangles", "input_tokens",
           "cached_input_tokens", "output_tokens", "judge", "feature_checks_passed", "feature_checks_total",
           "suitability_checks_passed", "suitability_checks_total", "usability", "repairs", "artifact_path", "notes"]


def read_csv(path):
    with path.open(encoding="utf-8", newline="") as stream:
        return list(csv.DictReader(stream))


def fetch_json(url):
    try:
        with urlopen(url, timeout=5) as response:
            return json.load(response)
    except Exception as error:
        return {"unreachable": type(error).__name__}


def command_output(*args):
    try:
        return subprocess.run(args, capture_output=True, text=True, encoding="utf-8", timeout=10, cwd=ROOT).stdout.strip()
    except (OSError, subprocess.TimeoutExpired):
        return None


class Session:
    def __init__(self, name, repeat):
        self.path = SESSIONS / name
        self.repeat = repeat
        self.path.mkdir(parents=True, exist_ok=True)
        self.manifest = self.path / "attempts.jsonl"
        record = self.path / "session.json"
        if not record.exists():
            # One configuration record per session, as the protocol requires.
            record.write_text(json.dumps({
                "created_utc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
                "app_commit": command_output("git", "rev-parse", "HEAD"),
                "app_uncommitted_changes": bool(command_output("git", "status", "--porcelain")),
                "host": platform.node(),
                "gpu": command_output("nvidia-smi", "--query-gpu=name,driver_version,memory.total", "--format=csv,noheader"),
                "gpu_service_health": fetch_json(GPU_URL + "/health"),
                "agent_providers": fetch_json("http://127.0.0.1:8765/providers"),
            }, indent=2), encoding="utf-8")

    def attempts(self):
        if not self.manifest.exists():
            return []
        return [json.loads(line) for line in self.manifest.read_text(encoding="utf-8").splitlines() if line.strip()]

    def passed(self, stage, case, config):
        return any(a["stage"] == stage and a["case_id"] == case and a["configuration_id"] == config
                   and a["run_state"] == "measured" and a["outcome"] == "passed" for a in self.attempts())

    def add(self, attempt):
        with self.manifest.open("a", encoding="utf-8") as stream:
            stream.write(json.dumps(attempt) + "\n")

    def next_id(self, prefix):
        used = {a["attempt_id"] for a in self.attempts()}
        number = 1
        while f"{prefix}-a{number}" in used or (self.path / f"{prefix}-a{number}").exists():
            number += 1
        return f"{prefix}-a{number}"

    def check(self, stage, case, config, run_state, arguments):
        """Run one check_generation.py request and record it as an attempt."""
        prefix = "-".join(part for part in ("warmup" if run_state == "warmup" else "", stage if stage == "linked" else "", case, config) if part)
        attempt_id = self.next_id(prefix)
        output = self.path / attempt_id
        print(f"\n== {attempt_id}", flush=True)
        subprocess.run([sys.executable, str(CHECKER), *arguments, "--output", str(output)], cwd=ROOT)
        timing = output / "timing.json"
        record = json.loads(timing.read_text(encoding="utf-8")) if timing.exists() else {}
        requests = record.get("requests", [])
        last = requests[-1] if requests else {}
        passed = record.get("status") == "passed"
        self.add({
            "attempt_id": attempt_id, "stage": stage, "case_id": case, "configuration_id": config,
            "run_state": run_state, "outcome": "passed" if passed else "failed",
            "failed_stage": "" if passed else last.get("endpoint", "preflight"),
            "elapsed_seconds": round(last["seconds"], 2) if "seconds" in last else "",
            "timing_boundary": f"HTTP /{last['endpoint']} request through full response" if last else "",
            "asset_bytes": last.get("bytes", ""), "triangles": record.get("glb", {}).get("indexed_triangles", ""),
            "artifact_path": output.relative_to(ROOT).as_posix(),
            "notes": "" if passed else record.get("error", "no timing.json"),
        })
        return passed

    def write_results(self):
        """Add new attempts to results.csv and keep rows that judges already edited."""
        results = self.path / "results.csv"
        rows = read_csv(results) if results.exists() else []
        known = {row["attempt_id"] for row in rows}
        for attempt in self.attempts():
            if attempt["attempt_id"] not in known:
                rows.append({**{column: "" for column in COLUMNS}, **attempt,
                             "session_id": self.path.name, "repeat": self.repeat})
        with results.open("w", encoding="utf-8", newline="") as stream:
            writer = csv.DictWriter(stream, fieldnames=COLUMNS, extrasaction="ignore")
            writer.writeheader()
            writer.writerows(rows)
        failed = sum(1 for a in self.attempts() if a["outcome"] == "failed")
        print(f"\n{len(rows)} rows in {results.relative_to(ROOT)} ({failed} failed attempts)")


def run_block(session, stage, config, cells, warmup):
    """Warm up one configuration, then run its pending measured cells in order."""
    pending = [(case, arguments) for case, arguments in cells if not session.passed(stage, case, config)]
    if not pending:
        print(f"{stage} {config}: all cases passed already")
        return
    if not session.check(stage, warmup[0], config, "warmup", warmup[1]):
        print(f"{stage} {config}: warm-up failed, skipping this configuration. Check the service and rerun.")
        return
    for case, arguments in pending:
        session.check(stage, case, config, "measured", arguments)


def images(args):
    session = Session(f"images-pass-{args.pass_number:02d}", args.pass_number)
    prompts = read_csv(HERE / "image-prompts.csv")
    for source in IMAGE_SOURCES:
        cells = [(p["case_id"], ["--image-only", "--image-source", source, "--prompt", p["prompt"]]) for p in prompts]
        run_block(session, "image", source, cells, cells[0])
    session.write_results()


def linked(args):
    session = Session(f"images-pass-{args.pass_number:02d}", args.pass_number)
    cells = []
    for source in IMAGE_SOURCES:
        image = next((ROOT / a["artifact_path"] / "source.png" for a in session.attempts() if a["stage"] == "image"
                      and a["case_id"] == "lantern" and a["configuration_id"] == source
                      and a["run_state"] == "measured" and a["outcome"] == "passed"), None)
        if image is None:
            print(f"No passed lantern image from {source} in this pass. Run the images command first.")
            continue
        cells.append((f"lantern-{source}", [*MESH_CONFIGS[args.config], "--input-image", str(image), "--gpu-telemetry"]))
    warmup = ("lantern", [*MESH_CONFIGS[args.config], "--input-image", str(HERE / "inputs" / "lantern.png"), "--gpu-telemetry"])
    run_block(session, "linked", args.config, cells, warmup)
    session.write_results()


def meshes(args):
    session = Session(f"meshes-pass-{args.pass_number:02d}", args.pass_number)
    for config in args.configs:
        cells = [(case, [*MESH_CONFIGS[config], "--input-image", str(HERE / "inputs" / f"{case}.png"), "--gpu-telemetry"])
                 for case in MESH_CASES]
        run_block(session, "mesh", config, cells, cells[0])
    session.write_results()


def normalize(text):
    return re.sub(r"[^a-z0-9]+", " ", text.lower()).strip()


def planner(args):
    session = Session(f"planner-pass-{args.pass_number:02d}", args.pass_number)
    cases = {normalize(c["prompt"]): c["case_id"] for c in read_csv(HERE / "planner-cases.csv")}
    imported = {a.get("source") for a in session.attempts()}
    for log in args.logs:
        for line in Path(log).read_text(encoding="utf-8").splitlines():
            if not line.strip():
                continue
            turn = json.loads(line)
            source = f"{Path(log).name}#{turn['utterance_id']}"
            case = cases.get(normalize(turn.get("utterance", "")))
            if source in imported:
                continue
            if case is None:
                print(f"Skipped {source}: request does not match a planner case: {turn.get('utterance', '(no text logged)')!r}")
                continue
            calls = turn.get("llm_call_ms", [])
            session.add({
                "attempt_id": session.next_id(f"{case}-{args.config}"), "source": source, "stage": "planner",
                "case_id": case, "configuration_id": args.config, "run_state": "measured",
                "outcome": "", "elapsed_seconds": round(turn["turn_ms"] / 1000, 2) if turn.get("turn_ms") is not None else "",
                "timing_boundary": "Agent: request received to turn done; excludes transcription and Unity import",
                "input_tokens": turn.get("input_tokens", "unavailable"),
                "cached_input_tokens": turn.get("cached_input_tokens", "unavailable"),
                "output_tokens": turn.get("output_tokens", "unavailable"),
                "notes": f"agent outcome {turn.get('outcome')}; model {turn.get('model')}; {len(calls)} LLM calls "
                         f"({', '.join(f'{ms / 1000:.1f}' for ms in calls)} s); reply: {turn.get('message') or ''}",
            })
            imported.add(source)
    session.write_results()


def review(args):
    """Write review.html for scoring. Image sources are hidden behind letters, with the key in blind-key.csv."""
    session = SESSIONS / args.session
    rows = [r for r in read_csv(session / "results.csv") if r["run_state"] == "measured" and r["outcome"] == "passed"]
    blind = {}
    for case in sorted({r["case_id"] for r in rows if r["stage"] == "image"}):
        attempts = [r for r in rows if r["stage"] == "image" and r["case_id"] == case]
        random.Random(f"{session.name}/{case}").shuffle(attempts)
        blind.update({r["configuration_id"] + "/" + case: "ABCDEFGH"[i] for i, r in enumerate(attempts)})
    def label(r):
        if r["stage"] == "image":
            return "Image " + blind[r["configuration_id"] + "/" + r["case_id"]]
        if r["stage"] == "linked":
            source = r["case_id"].split("-", 1)[1]
            return f"Mesh from image {blind.get(source + '/lantern', '?')}"
        return f"{r['configuration_id']} ({r['elapsed_seconds']} s)"
    def cell(path):
        return f'<td><img src="{html.escape(path.relative_to(session).as_posix())}"></td>' if path.exists() else "<td></td>"
    order = {config: index for index, config in enumerate(MESH_CONFIGS)}
    features = {p["case_id"]: len(p["features"].split(";")) for p in read_csv(HERE / "image-prompts.csv")}
    sections = []
    for case in dict.fromkeys(r["case_id"].split("-")[0] for r in rows):
        lines = []
        for r in sorted((r for r in rows if r["case_id"].split("-")[0] == case), key=lambda r: (r["stage"], order.get(r["configuration_id"], 0), label(r))):
            folder = ROOT / r["artifact_path"]
            images = [folder / "source.png"] + [folder / f"view-{v}.png" for v in ("front", "side", "rear")]
            lines.append(f"<tr><th>{html.escape(label(r))}</th>{''.join(cell(p) for p in images)}</tr>")
        sections.append(f"<h2>{case}</h2><table><tr><th></th><th>Source image</th><th>Front</th><th>Side</th><th>Rear</th></tr>{''.join(lines)}</table>")
    (session / "review.html").write_text(
        "<!doctype html><meta charset='utf-8'><title>Review " + session.name + "</title><style>body{font-family:sans-serif;margin:16px}"
        "img{width:220px;background:#bbb}td,th{padding:4px;text-align:left;vertical-align:top}</style>"
        f"<h1>{session.name}</h1>" + "".join(sections), encoding="utf-8")
    if blind:
        with (session / "blind-key.csv").open("w", encoding="utf-8", newline="") as stream:
            stream.write("case_id,letter,configuration_id\n")
            for key, letter in sorted(blind.items(), key=lambda item: (item[0].split("/")[1], item[1])):
                config, case = key.split("/")
                stream.write(f"{case},{letter},{config}\n")
        with (session / "blind-scores.csv").open("w", encoding="utf-8", newline="") as stream:
            stream.write("case_id,letter,judge,feature_checks_passed,feature_checks_total,suitability_checks_passed,suitability_checks_total,notes\n")
            for key, letter in sorted(blind.items(), key=lambda item: (item[0].split("/")[1], item[1])):
                case = key.split("/")[1]
                stream.write(f"{case},{letter},,,{features[case]},,4,\n")
    print(f"Wrote {(session / 'review.html').relative_to(ROOT)}" + (" with blind-scores.csv. Do not open blind-key.csv before scoring." if blind else ""))


def views(args):
    if not BLENDER.exists():
        sys.exit(f"Blender not found at {BLENDER}. Set the BLENDER environment variable to blender.exe.")
    target = Path(args.session)
    if not target.exists():
        target = SESSIONS / args.session
    subprocess.run([str(BLENDER), "--background", "--factory-startup", "--python", str(HERE / "render_mesh_views.py"),
                    "--", str(target)], check=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    for name, function in [("images", images), ("linked", linked), ("meshes", meshes), ("planner", planner)]:
        command = commands.add_parser(name)
        command.add_argument("--pass", dest="pass_number", type=int, default=1, help="Pass number for repeats (default 1)")
        command.set_defaults(function=function)
        if name == "linked":
            command.add_argument("--config", choices=MESH_CONFIGS, default="trellis1", help="Mesh configuration (default: app default TRELLIS 1)")
        if name == "meshes":
            command.add_argument("--configs", nargs="+", choices=MESH_CONFIGS, default=list(MESH_CONFIGS))
        if name == "planner":
            command.add_argument("--config", required=True, help="Configuration ID, e.g. openai-default or codex-sol-medium")
            command.add_argument("logs", nargs="+", help="Agent telemetry logs, agent/logs/session-*.jsonl")
    command = commands.add_parser("views")
    command.add_argument("session", help="Session name such as meshes-pass-01, or any folder with GLB files")
    command.set_defaults(function=views)
    command = commands.add_parser("review")
    command.add_argument("session", help="Session name such as images-pass-01")
    command.set_defaults(function=review)
    args = parser.parse_args()
    args.function(args)


if __name__ == "__main__":
    main()
