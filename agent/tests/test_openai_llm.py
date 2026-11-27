import asyncio
import json
from types import SimpleNamespace as NS
from unittest.mock import patch

import httpx
import pytest
from fastapi.testclient import TestClient

from scene_agent.openai_llm import OpenAILlm
from scene_agent.planner_adapter import PlannerProviderError, to_chat_messages
from scene_agent.planner import ScenePlanner
from scene_agent.tools import TOOLS
from scene_agent.main import app


def call_response(arguments='{"id":"rock_1"}', finish="tool_calls"):
    return {"choices": [{"finish_reason": finish, "message": {"content": None, "tool_calls": [
        {"id": "call_a", "type": "function", "function": {"name": "remove", "arguments": arguments}}
    ]}}]}


def run_response(response, model="gpt-5.4-mini"):
    requests = []
    def handle(request):
        requests.append(json.loads(request.content))
        if isinstance(response, Exception):
            raise response
        return response
    client = httpx.AsyncClient(transport=httpx.MockTransport(handle))
    with patch("scene_agent.openai_llm.httpx.AsyncClient", return_value=client):
        result = asyncio.run(OpenAILlm("fixture-key", model).create(system="scene rules", tools=TOOLS,
                                                                  messages=[{"role": "user", "content": "remove the rock"}]))
    return result, requests


def test_native_tools_and_model_without_changing_optional_schema():
    result, requests = run_response(httpx.Response(200, json=call_response()))
    assert result.content[0].id == "call_a"
    assert result.content[0].input == {"id": "rock_1"}
    assert requests[0]["model"] == "gpt-5.4-mini"
    assert requests[0]["reasoning_effort"] == "none"
    assert requests[0]["store"] is False
    assert requests[0]["tools"][0]["function"]["parameters"] == TOOLS[0]["input_schema"]
    assert requests[0]["tools"][0]["function"]["strict"] is False


def test_multiple_tool_results_and_snapshot_keep_call_ids_and_order():
    history = [
        {"role": "assistant", "content": [NS(type="tool_use", id="a", name="remove", input={"id": "rock_1"}),
                                            NS(type="tool_use", id="b", name="scale", input={"id": "pine_1", "scale": 2})]},
        {"role": "user", "content": [{"type": "tool_result", "tool_use_id": "a", "content": '{"status":"error"}'},
                                      {"type": "tool_result", "tool_use_id": "b", "content": '{"status":"ok"}'},
                                      {"type": "text", "text": "scene after execution"}]},
    ]
    result = to_chat_messages(history)
    assert [m["role"] for m in result] == ["assistant", "tool", "tool", "user"]
    assert [c["id"] for c in result[0]["tool_calls"]] == ["a", "b"]
    assert result[1]["tool_call_id"] == "a" and 'error' in result[1]["content"]
    assert result[2]["tool_call_id"] == "b"
    assert result[3]["content"] == "scene after execution"


@pytest.mark.parametrize("status", [401, 403, 404, 429, 500])
def test_errors_do_not_echo_upstream_body(status):
    with pytest.raises(PlannerProviderError) as error:
        run_response(httpx.Response(status, text="private upstream detail"))
    assert "private" not in str(error.value)


@pytest.mark.parametrize("response", [call_response("[]"), call_response("{bad"), call_response(finish="length"),
                                     {"choices": []}, {"choices": [{"finish_reason": "stop", "message": {"content": None}}]}])
def test_invalid_or_incomplete_response_never_looks_done(response):
    with pytest.raises(PlannerProviderError):
        run_response(httpx.Response(200, json=response))


def test_timeout_has_actionable_message():
    with pytest.raises(PlannerProviderError, match="timed out"):
        run_response(httpx.ReadTimeout("private network detail"))


def test_default_openai_and_explicit_model_overrides_server_default(monkeypatch):
    monkeypatch.setenv("OPENAI_API_KEY", "fixture-key")
    monkeypatch.delenv("AGENT_BACKEND", raising=False)
    monkeypatch.delenv("AGENT_MODEL", raising=False)
    assert ScenePlanner()._model == "gpt-5.4-mini"
    monkeypatch.setenv("AGENT_MODEL", "openai-custom")
    assert ScenePlanner("openai", model="gpt-5.4-nano")._model == "gpt-5.4-nano"
    assert ScenePlanner()._model == "openai-custom"
    monkeypatch.delenv("OPENAI_API_KEY")
    assert ScenePlanner("fake")._model == "fake"


def test_query_model_passes_to_planner_and_invalid_options_close():
    with TestClient(app) as client:
        with patch("scene_agent.main.ScenePlanner") as planner:
            with client.websocket_connect("/ws?backend=openai&model=gpt-5.4-nano&mode=storytelling"):
                pass
            planner.assert_called_once_with("openai", "storytelling", "gpt-5.4-nano", effort=None)
        for query in ("backend=unknown", "backend=gemini", "backend=anthropic", "backend=openai&model=bad%20model"):
            with client.websocket_connect("/ws?" + query) as socket:
                assert socket.receive_json()["state"] == "error"


def test_correction_loop_uses_tool_result_then_completes(monkeypatch):
    monkeypatch.setenv("OPENAI_API_KEY", "fixture-key")
    requests = []
    def handle(request):
        payload = json.loads(request.content)
        requests.append(payload)
        if len(requests) < 3:
            return httpx.Response(200, json=call_response())
        return httpx.Response(200, json={"choices": [{"finish_reason": "stop", "message": {"content": "Removed."}}]})
    original_client = httpx.AsyncClient
    def client(**kwargs):
        return original_client(transport=httpx.MockTransport(handle), **kwargs)
    planner = ScenePlanner("openai", "storytelling")
    planner._telemetry = NS(write=lambda record: None)
    session = NS(scene={"objects": [{"id": "rock_1", "category": "rock.boulder"}]}, catalog=None, batch_counter=0, generation_offer=None)
    sent, batches = [], []
    async def send(message):
        sent.append(message)
    async def execute(batch_id, utterance_id, operations):
        batches.append(operations)
        if len(batches) == 2:
            session.scene["objects"] = []
        return {"scene": session.scene, "results": [{"op_id": operations[0]["op_id"],
                "status": "error" if len(batches) == 1 else "ok", "error": "temporary rejection" if len(batches) == 1 else None}]}
    with patch("scene_agent.openai_llm.httpx.AsyncClient", side_effect=client):
        record = asyncio.run(planner.handle_utterance(session, "u_1", "remove the rock", send, execute))
    assert record["outcome"] == "done" and len(batches) == 2
    assert session.scene["objects"] == []
    assert any(m["role"] == "tool" and "temporary rejection" in m["content"] for m in requests[1]["messages"])
    assert sent[-1]["message"] == "Removed."
