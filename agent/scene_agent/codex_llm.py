"""Adapt structured Codex replies to the scene planner's tool-call interface."""

import json

from .codex_session import CodexSessionError, run_codex
from .planner_adapter import PlannerProviderError, PlannerReply, ReplyText, ToolCall, to_chat_messages

CODEX_MODELS = {"gpt-6.2-sol": "GPT-6.2 Sol", "gpt-6.2-astra": "GPT-6.2 Astra", "gpt-6.1-sol": "GPT-6.1 Sol"}
CODEX_EFFORTS = {"low": "Low", "medium": "Medium", "high": "High", "xhigh": "Extra high"}


class CodexLlm:
    def __init__(self, model: str, effort: str | None):
        self.model = model
        self.effort = effort

    async def create(self, *, system: str, tools: list, messages: list) -> PlannerReply:
        tool_names = [tool["name"] for tool in tools]
        schema = {
            "type": "object",
            "properties": {
                "reply": {"type": "string"},
                "calls": {"type": "array", "items": {
                    "type": "object",
                    "properties": {
                        "name": {"type": "string", "enum": tool_names},
                        "arguments_json": {"type": "string", "description": "JSON object encoded as a string."},
                    },
                    "required": ["name", "arguments_json"],
                    "additionalProperties": False,
                }},
            },
            "required": ["reply", "calls"],
            "additionalProperties": False,
        }
        prompt = (
            system + "\n\n"
            "Propose only the next planner response. Encode any operations or lookups as calls in the JSON response. "
            "The scene agent executes and validates those calls. Use an empty reply when no user-facing message is "
            "needed, and an empty calls array for a final reply. Earlier calls and their results are in the history. "
            "Use the declared field types and include all required arguments.\n\nAvailable tools:\n"
            + json.dumps(tools, ensure_ascii=False) + "\n\nConversation history:\n"
            + json.dumps(to_chat_messages(messages), ensure_ascii=False)
        )
        try:
            raw = await run_codex(prompt=prompt, timeout=180, model=self.model, effort=self.effort, output_schema=schema)
            result = json.loads(raw)
            text, calls = result["reply"], result["calls"]
            if not isinstance(text, str) or not isinstance(calls, list):
                raise ValueError("Invalid plan")
            blocks = [ReplyText(text)] if text.strip() else []
            for index, call in enumerate(calls):
                name = call["name"]
                args = json.loads(call["arguments_json"])
                if name not in tool_names or not isinstance(args, dict):
                    raise ValueError("Invalid tool call")
                blocks.append(ToolCall(f"codex_{len(messages)}_{index}", name, args))
            if not blocks:
                raise ValueError("Empty plan")
            return PlannerReply(blocks)
        except CodexSessionError as error:
            raise PlannerProviderError(str(error)) from error
        except (ValueError, KeyError, TypeError):
            raise PlannerProviderError("Codex returned an invalid scene plan. Try rephrasing your request.") from None
