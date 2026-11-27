"""Model replies and tool-call history shared by planner adapters."""

import json
from dataclasses import dataclass
from typing import ClassVar, Protocol


class PlannerProviderError(RuntimeError):
    """A provider failure with a message suitable for Unity."""


@dataclass(frozen=True)
class ReplyText:
    text: str
    type: ClassVar[str] = "text"


@dataclass(frozen=True)
class ToolCall:
    id: str
    name: str
    input: dict
    type: ClassVar[str] = "tool_use"


@dataclass(frozen=True)
class PlannerReply:
    content: list[ReplyText | ToolCall]
    usage: dict | None = None  # input_tokens, cached_input_tokens, output_tokens when the provider reports them


class PlannerAdapter(Protocol):
    async def create(self, *, system: str, tools: list, messages: list) -> PlannerReply: ...


def to_chat_messages(messages: list) -> list:
    result = []
    for entry in messages:
        role, content = entry["role"], entry["content"]
        if isinstance(content, str):
            result.append({"role": role, "content": content})
        elif role == "assistant":
            message = {"role": "assistant", "content": "\n".join(b.text for b in content if b.type == "text") or None}
            calls = [{"id": b.id, "type": "function", "function": {
                "name": b.name, "arguments": json.dumps(b.input),
            }} for b in content if b.type == "tool_use"]
            if calls:
                message["tool_calls"] = calls
            result.append(message)
        else:
            for block in content:
                if block["type"] == "tool_result":
                    result.append({"role": "tool", "tool_call_id": block["tool_use_id"], "content": block["content"]})
                elif block["type"] == "text":
                    result.append({"role": "user", "content": block["text"]})
    return result
