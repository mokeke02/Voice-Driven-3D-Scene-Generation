"""Per-turn telemetry (issue #5, A3).

One JSON line per utterance turn, written to agent/logs/session-<ts>.jsonl.
The record carries what the thesis results chapter needs: latency split by LLM
call, operation acceptance, error reasons, category snapping, and the turn
timestamps. agent/tests/summarize.py turns a session file into percentiles.
Joined to the Unity transcript JSONL by utterance_id.
"""

from __future__ import annotations

import json
import logging
import time
from datetime import datetime, timezone
from pathlib import Path

logger = logging.getLogger(__name__)

LOGS_DIR = Path(__file__).resolve().parent.parent / "logs"


def _now_iso() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="milliseconds")


class TurnTelemetry:
    """Collects one turn's record. Created when an utterance arrives."""

    def __init__(self, utterance_id: str, backend: str, model: str, mode: str):
        self._start = time.monotonic()
        self.record: dict = {
            "utterance_id": utterance_id,
            "backend": backend,
            "model": model,
            "mode": mode,
            "utterance_received_at": _now_iso(),
            "first_batch_sent_at": None,
            "execution_done_at": None,
            "turn_done_at": None,
            "turn_ms": None,
            "llm_calls": 0,
            "llm_call_ms": [],
            "ops_planned": 0,
            "ops_by_name": {},
            "ops_ok": 0,
            "ops_error": 0,
            "ops_dropped_invalid": 0,
            "error_reasons": [],
            "snaps": [],
            "gen_requests": 0,
            "outcome": None,
            "message": None,
        }

    def add_operations(self, operations: list) -> None:
        """Counts the operations a turn proposed, by name. Without this the logs can
        say how many operations failed but not which of the nine were ever used."""
        for operation in operations:
            name = operation.get("op") or "unknown"
            self.record["ops_by_name"][name] = self.record["ops_by_name"].get(name, 0) + 1

    def add_llm_call(self, elapsed_ms: float, usage: dict | None = None) -> None:
        self.record["llm_calls"] += 1
        self.record["llm_call_ms"].append(round(elapsed_ms, 1))
        # Token totals stay absent when the provider reports no usage, e.g. Codex.
        for key, value in (usage or {}).items():
            if value is not None:
                self.record[key] = self.record.get(key, 0) + value

    def mark_first_batch(self) -> None:
        if self.record["first_batch_sent_at"] is None:
            self.record["first_batch_sent_at"] = _now_iso()

    def mark_execution_done(self) -> None:
        self.record["execution_done_at"] = _now_iso()

    def add_results(self, results: list[dict]) -> None:
        for result in results:
            if result.get("status") == "ok":
                self.record["ops_ok"] += 1
            else:
                self.record["ops_error"] += 1
                reason = result.get("error")
                if reason:
                    self.record["error_reasons"].append(reason)

    def finish(self, outcome: str, message: str | None = None) -> dict:
        self.record["outcome"] = outcome
        self.record["message"] = message
        self.record["turn_done_at"] = _now_iso()
        self.record["turn_ms"] = round((time.monotonic() - self._start) * 1000, 1)
        return self.record


class SessionTelemetry:
    """Appends turn records to one JSONL file per connection. Never raises."""

    def __init__(self):
        self._path: Path | None = None

    def write(self, record: dict) -> None:
        try:
            if self._path is None:
                LOGS_DIR.mkdir(parents=True, exist_ok=True)
                stamp = datetime.now().strftime("%Y%m%d-%H%M%S")
                self._path = LOGS_DIR / f"session-{stamp}.jsonl"
                logger.info("Telemetry: writing to %s", self._path)
            with self._path.open("a", encoding="utf-8") as f:
                f.write(json.dumps(record) + "\n")
        except Exception:
            logger.exception("Telemetry write failed (turn continues)")
