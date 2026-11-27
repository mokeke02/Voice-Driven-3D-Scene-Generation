import asyncio
import base64
import json
from unittest.mock import patch

import pytest
from scene_agent.live_voice import Conversation, session_config, voice_endpoint, wait_for_silence
from scene_agent import live_voice


def delegation(identity="task_1"):
    return {"type": "session.delegation.created", "delegation": {"id": identity, "target": "client"}}


def test_service_status_reaches_live_before_first_generation_and_updates_tasks():
    state = Conversation()
    services = {"location": "Local GPU", "selected_model": "gpt_trellis1_image",
                "gpu_status": "Not ready: Loading trellis2_image", "image_status": "OpenAI key configured",
                "checked_at": "2026-09-15T11:00:00Z", "process_status": "Local GPU: running"}
    message = {"type": "voice_generation", "services": services}
    result = state.generation_update(message)
    assert result["type"] == "session.thinking.append"
    assert "Loading trellis2_image" in result["content"]
    assert "does not prove GPU readiness" in result["content"]
    assert state.generation_update(message) is None
    transcript(state, "What is happening?")
    assert "Current Unity services" in state.task(delegation())["text"]
    services["gpu_status"] = "Ready | Loaded: TRELLIS 2"
    assert "Ready | Loaded" in state.generation_update(message)["content"]
    assert state.pending == "task_1"


def transcript(state, text, end=100):
    state.transcript({"type": "session.input_transcript.delta", "delta": text, "end_ms": end})


def test_silence_timer_resets_only_for_user_speech(monkeypatch):
    now = [0.0]
    monkeypatch.setattr(live_voice, "monotonic", lambda: now[0])
    state = Conversation()
    now[0] = 20
    state.transcript({"type": "session.output_transcript.delta", "delta": "Hello"})
    transcript(state, "  ")
    assert state.last_user_speech == 0
    transcript(state, "Build a tree")
    assert state.last_user_speech == 20
    sleeps = []

    async def sleep(seconds):
        sleeps.append(seconds)
        if len(sleeps) == 1:
            now[0] = 190
            transcript(state, "Still here")
            now[0] = 200
        else:
            now[0] += seconds

    monkeypatch.setattr(live_voice.asyncio, "sleep", sleep)
    asyncio.run(wait_for_silence(state, 180))
    assert sleeps == [180, 170] and now[0] == 370


def test_idle_stop_notifies_and_closes_paid_connection(monkeypatch):
    monkeypatch.setenv("OPENAI_API_KEY", "fixture-key")
    monkeypatch.delenv("OPENAI_LIVE_IDLE_MINUTES", raising=False)
    monkeypatch.setenv("OPENAI_LIVE_MAX_MINUTES", "1")  # Obsolete setting cannot cap conversations.
    sent, notifications = [], []

    class Upstream:
        def __init__(self): self.events = asyncio.Queue()
        async def __aenter__(self): return self
        async def __aexit__(self, *args): pass
        def __aiter__(self): return self
        async def __anext__(self): return await self.events.get()
        async def send(self, raw):
            event = json.loads(raw)
            sent.append(event)
            if event["type"] == "session.start":
                await self.events.put(json.dumps({"type": "session.started", "session": {"model": "fixture"}}))
            elif event["type"] == "session.close":
                await self.events.put(json.dumps({"type": "session.closed"}))

    class Client:
        closed = False
        async def accept(self): pass
        async def receive(self): await asyncio.Event().wait()
        async def send_json(self, event): notifications.append(event)
        async def close(self): self.closed = True

    async def silence(state, seconds):
        assert seconds == 180

    monkeypatch.setattr(live_voice, "wait_for_silence", silence)

    async def run():
        client = Client()
        with patch.object(live_voice, "connect", return_value=Upstream()):
            await voice_endpoint(client)
        assert client.closed

    asyncio.run(run())
    assert [event["type"] for event in sent] == ["session.start", "session.close"]
    notice = next(event for event in notifications if event["type"] == "voice_stopped")
    assert notice["reason"] == "idle" and "3 minutes" in notice["message"]
    assert not any(event["type"] == "voice_error" for event in notifications)


def test_only_delegation_requests_work_and_duplicate_is_ignored():
    state = Conversation()
    transcript(state, "Add a tree.")
    assert state.pending is None
    assert "Add a tree" in state.task(delegation())["text"]
    assert state.task(delegation()) is None
    assert state.task(delegation("task_2"))["type"] == "session.commentary.append"


def test_result_matches_pending_task_and_short_followup_keeps_context():
    state = Conversation()
    transcript(state, "Add a telescope.")
    state.task(delegation())
    with pytest.raises(ValueError): state.result({"delegation_id": "wrong", "content": "done"})
    state.result({"delegation_id": "task_1", "content": "No library match. Generate it?"})
    transcript(state, "Yes", 200)
    task = state.task(delegation("task_2"))
    assert "telescope" in task["text"] and "Yes" in task["text"] and "Generate it?" in task["text"]


def test_no_new_user_text_cannot_repeat_completed_work():
    state = Conversation()
    transcript(state, "Add a tree")
    state.task(delegation())
    state.result({"delegation_id": "task_1", "content": "Added."})
    assert state.task(delegation("task_2"))["type"] == "session.commentary.append"


def test_description_marker_collects_only_user_deltas_and_consumes_once():
    state = Conversation()
    transcript(state, "Earlier general conversation.")
    state.begin_description()
    transcript(state, "a wooden ", 200)
    state.transcript({"type": "session.output_transcript.delta", "delta": "Okay,", "end_ms": 210})
    transcript(state, "chair", 300)
    state.transcript({"type": "session.output_transcript.delta", "delta": " I will change it.", "end_ms": 350})
    task = state.task(delegation())
    assert task["latest_user_text"] == "a wooden chair"
    assert "Earlier general conversation." in task["text"]
    state.result({"delegation_id": "task_1", "content": "Description changed."})
    transcript(state, "Add a tree.", 400)
    assert "latest_user_text" not in state.task(delegation("task_2"))


def test_restarting_description_capture_discards_the_previous_attempt():
    state = Conversation()
    state.begin_description()
    transcript(state, "a chair")
    state.begin_description()
    transcript(state, "a blue table", 200)
    assert state.task(delegation())["latest_user_text"] == "a blue table"


def test_config_keeps_key_out_and_uses_client_delegation(monkeypatch):
    monkeypatch.setenv("OPENAI_LIVE_VOICE", "marin")
    config = session_config()
    assert config["model"] == "gpt-live-1"
    assert config["delegation"] == {"type": "client"}
    assert config["audio"]["format"]["rate"] == 24000 and config["store"] is False
    assert "api_key" not in config


def test_generation_failure_reaches_live_after_the_planner_already_finished():
    state = Conversation()
    transcript(state, "Generate a red gem")
    state.task(delegation())
    state.result({"delegation_id": "task_1", "content": "Generation started"})
    generation = {"object_id": "gem_1", "prompt": "a red gem", "stage": "Creating SANA image",
                  "finished": False, "cancelled": False, "object_present": True}
    update = {"type": "voice_generation", "generation": generation}
    assert state.generation_update(update)["type"] == "session.thinking.append"
    generation.update(stage="Cannot reach the GPU service. Open Services and start Local GPU.",
                      finished=True, object_present=False)
    result = state.generation_update(update)
    assert result["type"] == "session.thinking.append" and result["delegation_id"] is None
    assert "Do not announce this update" in result["content"]
    assert "Cannot reach the GPU" in result["content"]
    assert state.generation_update(update) is None
    transcript(state, "Why did it disappear?", 200)
    task = state.task(delegation("task_2"))
    assert "Current Unity generation (overrides older progress statements)" in task["text"]
    assert "Cannot reach the GPU service" in task["text"]


def test_generation_update_does_not_complete_or_replace_another_pending_task():
    state = Conversation()
    transcript(state, "Move the tree")
    state.task(delegation())
    state.generation_update({"type": "voice_generation", "generation": {
        "object_id": "gem_1", "prompt": "gem", "stage": "Cancelled", "finished": True,
        "cancelled": True, "object_present": False}})
    assert state.pending == "task_1"
    state.result({"delegation_id": "task_1", "content": "Tree moved"})
    assert state.generation.cancelled and state.last_result == "Tree moved"


def test_relay_audio_and_stop_close_upstream(monkeypatch):
    monkeypatch.setenv("OPENAI_API_KEY", "fixture-key")
    class Upstream:
        def __init__(self): self.events = asyncio.Queue(); self.sent = []
        async def __aenter__(self): return self
        async def __aexit__(self, *args): pass
        def __aiter__(self): return self
        async def __anext__(self): return await self.events.get()
        async def send(self, raw):
            event = json.loads(raw); self.sent.append(event)
            if event["type"] == "session.start":
                await self.events.put(json.dumps({"type": "session.started", "session": {"model": "gpt-live-1"}}))
                await self.events.put(json.dumps({"type": "session.output_audio.delta", "delta": base64.b64encode(b"\0\0").decode()}))
            if event["type"] == "session.close":
                await self.events.put(json.dumps({"type": "session.closed", "usage": {}}))
    class Client:
        def __init__(self): self.ready = asyncio.Event(); self.sent = []; self.count = 0; self.closed = False
        async def accept(self): pass
        async def close(self): self.closed = True
        async def send_json(self, event): self.sent.append(event); self.ready.set()
        async def send_bytes(self, data): self.sent.append(data)
        async def receive(self):
            await self.ready.wait(); self.count += 1
            if self.count == 1:
                return {"type": "websocket.receive", "text": '{"type":"voice_description_start"}'}
            if self.count in (3, 4):
                return {"type": "websocket.receive", "text": json.dumps({"type": "voice_generation", "generation": {
                    "object_id": "gem_1", "prompt": "gem", "stage": "Working" if self.count == 3 else "Failed: GPU offline",
                    "finished": self.count == 4, "cancelled": False, "object_present": self.count == 3}})}
            return {"type": "websocket.receive", "bytes": b"\0\0"} if self.count == 2 else {"type": "websocket.receive", "text": '{"type":"voice_stop"}'}
    async def run():
        upstream, client = Upstream(), Client()
        with patch("scene_agent.live_voice.connect", return_value=upstream):
            await voice_endpoint(client)
        assert client.closed and b"\x01\0\0" in client.sent
        assert [e["type"] for e in upstream.sent] == ["session.start", "session.input_audio.append",
                                                    "session.thinking.append", "session.thinking.append", "session.close"]
        assert "Failed: GPU offline" in upstream.sent[-2]["content"] and upstream.sent[-2]["delegation_id"] is None
    asyncio.run(run())
