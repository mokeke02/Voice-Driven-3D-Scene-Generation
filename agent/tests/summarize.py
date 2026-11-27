"""Summarizes a telemetry session JSONL into the numbers the thesis needs.

Usage:
    python tests/summarize.py [path/to/session-*.jsonl] [--transcript path.jsonl]

Without a path, the newest file in agent/logs/ is used. With --transcript, the
Unity transcript JSONL is joined by utterance id and ASR latency (asr_ms field,
button release to final transcript) gets its own percentile row.
"""

from __future__ import annotations

import argparse
import json
import sys
from collections import Counter
from pathlib import Path

LOGS_DIR = Path(__file__).resolve().parent.parent / "logs"


def _percentile(values: list[float], q: float) -> float:
    if not values:
        return 0.0
    ordered = sorted(values)
    index = min(len(ordered) - 1, max(0, round(q * (len(ordered) - 1))))
    return ordered[index]


def _load_jsonl(path: Path) -> list[dict]:
    records = []
    for line in path.read_text(encoding="utf-8").splitlines():
        line = line.strip()
        if not line:
            continue
        try:
            records.append(json.loads(line))
        except json.JSONDecodeError:
            print(f"warning: skipping malformed line in {path.name}", file=sys.stderr)
    return records


def _latency_row(label: str, values: list[float]) -> str:
    return (f"  {label:<34} n={len(values):<4} p50={_percentile(values, 0.5):>8.1f} ms  "
            f"p90={_percentile(values, 0.9):>8.1f} ms  max={max(values, default=0):>8.1f} ms")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("path", nargs="?", help="telemetry session JSONL")
    parser.add_argument("--transcript", help="Unity transcript JSONL to join by utterance id")
    args = parser.parse_args()

    if args.path:
        path = Path(args.path)
    else:
        candidates = sorted(LOGS_DIR.glob("session-*.jsonl"))
        if not candidates:
            print(f"no session files in {LOGS_DIR}", file=sys.stderr)
            sys.exit(1)
        path = candidates[-1]

    turns = _load_jsonl(path)
    if not turns:
        print(f"{path}: no records", file=sys.stderr)
        sys.exit(1)

    llm_call_ms = [ms for t in turns for ms in t.get("llm_call_ms", [])]
    turn_ms = [t["turn_ms"] for t in turns if t.get("turn_ms") is not None]
    ops_planned = sum(t.get("ops_planned", 0) for t in turns)
    ops_ok = sum(t.get("ops_ok", 0) for t in turns)
    ops_error = sum(t.get("ops_error", 0) for t in turns)
    dropped = sum(t.get("ops_dropped_invalid", 0) for t in turns)
    snaps = [s for t in turns for s in t.get("snaps", [])]
    gen_requests = sum(t.get("gen_requests", 0) for t in turns)
    outcomes = Counter(t.get("outcome") for t in turns)
    reasons = Counter(r for t in turns for r in t.get("error_reasons", []))
    unknown_category = sum(n for r, n in reasons.items() if r and "unknown category" in r)

    print(f"session: {path.name}")
    print(f"backend: {turns[0].get('backend')}  model: {turns[0].get('model')}  "
          f"mode: {turns[0].get('mode')}")
    print(f"turns: {len(turns)}  outcomes: {dict(outcomes)}")
    print()
    print("latency:")
    print(_latency_row("planning call (LLM)", llm_call_ms))
    print(_latency_row("full turn (utterance to done)", turn_ms))
    print()
    print("operations:")
    # ops_error counts the merged results, which include the synthetic errors
    # for dropped operations, so subtract those to isolate Unity rejections.
    unity_rejected = max(0, ops_error - dropped)
    print(f"  planned {ops_planned}, ok {ops_ok}, rejected by Unity {unity_rejected}, "
          f"dropped by validate.py {dropped}")
    if ops_planned:
        print(f"  rejection rate {ops_error / ops_planned:.1%}, "
              f"unknown-category rate {unknown_category / ops_planned:.1%}")
    print(f"  category snaps {len(snaps)}, gen requests {gen_requests}")
    for snap in snaps[:10]:
        print(f"    snapped {snap['category_requested']!r} -> {snap['category_resolved']!r} "
              f"(score {snap['score']})")
    if reasons:
        print("  top error reasons:")
        for reason, count in reasons.most_common(5):
            print(f"    {count}x {reason}")

    if args.transcript:
        entries = _load_jsonl(Path(args.transcript))
        asr_ms = [e["asr_ms"] for e in entries
                  if isinstance(e.get("asr_ms"), (int, float)) and e["asr_ms"] >= 0]
        print()
        print("speech (from Unity transcript):")
        print(_latency_row("ASR (release to final transcript)", asr_ms))


if __name__ == "__main__":
    main()
