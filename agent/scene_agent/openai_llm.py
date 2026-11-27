"""OpenAI tool calling through the existing planner interface and httpx."""
import json

import httpx


from .planner_adapter import PlannerProviderError, PlannerReply, ReplyText, ToolCall, to_chat_messages


class OpenAILlm:
    def __init__(self, api_key: str, model: str):
        self._api_key = api_key
        self._model = model

    async def create(self, *, system: str, tools: list, messages: list) -> PlannerReply:
        payload = {
            "model": self._model, "store": False, "max_completion_tokens": 4096,
            "messages": [{"role": "system", "content": system}] + to_chat_messages(messages),
            "tools": [{"type": "function", "function": {
                "name": tool["name"], "description": tool["description"],
                "parameters": tool["input_schema"], "strict": False,
            }} for tool in tools],
        }
        if self._model.startswith("gpt-5.4"):
            payload["reasoning_effort"] = "none"
        try:
            async with httpx.AsyncClient(timeout=httpx.Timeout(45, connect=10)) as client:
                response = await client.post("https://api.openai.com/v1/chat/completions",
                                             headers={"Authorization": "Bearer " + self._api_key}, json=payload)
        except httpx.TimeoutException:
            raise PlannerProviderError("OpenAI planning timed out. Try again or choose another planner in Settings.") from None
        except httpx.RequestError:
            raise PlannerProviderError("Cannot reach OpenAI. Check the agent computer's network.") from None
        if not response.is_success:
            messages = {401: "OpenAI rejected the API key. Check it on the agent computer.",
                        403: "OpenAI denied planner access. Check project permissions.",
                        404: "OpenAI planner model is unavailable. Choose another model in Settings.",
                        429: "OpenAI planner quota or rate limit reached. Check billing or try again later."}
            raise PlannerProviderError(messages.get(response.status_code,
                                     f"OpenAI planning failed (HTTP {response.status_code}). Try again later."))
        try:
            body = response.json()
            choice = body["choices"][0]
            if choice["finish_reason"] not in ("stop", "tool_calls"):
                raise PlannerProviderError("OpenAI could not finish the plan. Try a shorter request.")
            message = choice["message"]
            if message.get("refusal"):
                raise PlannerProviderError("OpenAI declined this planning request. Try a different description.")
            blocks = []
            if message.get("content"):
                blocks.append(ReplyText(message["content"]))
            for call in message.get("tool_calls") or []:
                args = json.loads(call["function"]["arguments"])
                if not isinstance(args, dict) or not call["id"] or not call["function"]["name"]:
                    raise ValueError("Invalid tool call")
                blocks.append(ToolCall(call["id"], call["function"]["name"], args))
            if not blocks:
                raise ValueError("Empty response")
            usage = body.get("usage")
            if usage:
                usage = {"input_tokens": usage.get("prompt_tokens"),
                         "cached_input_tokens": (usage.get("prompt_tokens_details") or {}).get("cached_tokens"),
                         "output_tokens": usage.get("completion_tokens")}
            return PlannerReply(blocks, usage)
        except (ValueError, KeyError, IndexError, TypeError):
            raise PlannerProviderError("OpenAI returned an invalid plan. No operations from that response were applied.") from None
