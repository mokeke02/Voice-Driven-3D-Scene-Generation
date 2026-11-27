"""Select the model adapter that supplies the shared scene planning loop."""

import os
from collections.abc import Callable
from dataclasses import dataclass, field

from .codex_llm import CODEX_EFFORTS, CODEX_MODELS, CodexLlm
from .openai_llm import OpenAILlm
from .planner_adapter import PlannerAdapter, PlannerProviderError, PlannerReply, ReplyText, ToolCall


class FakeLlm:
    """Exercise catalog lookup and a scene edit without a network model."""

    def __init__(self):
        self._calls = 0

    async def create(self, **_kwargs) -> PlannerReply:
        self._calls += 1
        if self._calls % 3 == 1:
            return PlannerReply([ToolCall(f"lookup_{self._calls}", "search_catalog", {"query": "pine tree"})])
        if self._calls % 3 == 2:
            return PlannerReply([ToolCall(f"fake_tool_{self._calls}", "add", {
                "id": "crystal_1",
                "category": "tree.pine",
                "position": [0.0, 0.0, 3.0],
                "rotation_y": 0,
                "scale": 1.0,
            })])
        return PlannerReply([ReplyText("Added a pine tree.")])


def openai_planner(model: str, _effort: str | None) -> OpenAILlm:
    key = os.environ.get("OPENAI_API_KEY", "")
    if not key or key.startswith("replace_"):
        raise PlannerProviderError("OpenAI planning requires OPENAI_API_KEY on the agent computer.")
    return OpenAILlm(api_key=key, model=model)


@dataclass(frozen=True)
class PlannerProvider:
    label: str
    models: dict[str, str]
    create: Callable[[str, str | None], PlannerAdapter]
    efforts: dict[str, str] = field(default_factory=dict)
    allow_custom_model: bool = False


PLANNERS = {
    "openai": PlannerProvider(
        "OpenAI API",
        {"gpt-5.4-mini": "GPT-5.4 mini", "gpt-5.4-nano": "GPT-5.4 nano"},
        openai_planner,
        allow_custom_model=True,
    ),
    "codex": PlannerProvider("Codex subscription", CODEX_MODELS, CodexLlm, CODEX_EFFORTS),
}


def planner_selection(backend: str | None, model: str | None, effort: str | None) -> tuple[str, str, str | None]:
    default_backend = os.environ.get("AGENT_BACKEND", "openai").lower()
    backend = backend or default_backend
    if backend == "fake":
        return backend, "fake", None

    provider = PLANNERS.get(backend)
    if provider is None:
        choices = ", ".join(PLANNERS)
        raise PlannerProviderError(f"Unknown planner provider. Choose {choices} in Settings or check the agent configuration.")

    if backend == default_backend:
        model = model or os.environ.get("AGENT_MODEL")
        effort = effort or os.environ.get("AGENT_EFFORT")
    model = model or next(iter(provider.models))
    if model not in provider.models and not provider.allow_custom_model:
        raise PlannerProviderError(f"Unknown model for {provider.label}. Check Settings or the agent configuration.")
    if provider.efforts:
        effort = effort or next(iter(provider.efforts))
        if effort not in provider.efforts:
            raise PlannerProviderError(f"Unknown reasoning effort for {provider.label}. Check Settings.")
    else:
        effort = None
    return backend, model, effort


def select_planner(backend: str | None, model: str | None, effort: str | None) -> tuple[str, str, str | None, PlannerAdapter]:
    backend, model, effort = planner_selection(backend, model, effort)
    adapter = FakeLlm() if backend == "fake" else PLANNERS[backend].create(model, effort)
    return backend, model, effort, adapter


def planner_default() -> dict | None:
    try:
        backend, model, effort = planner_selection(None, None, None)
    except PlannerProviderError:
        return None
    if backend == "fake":
        return None
    return {"provider": backend, "model": model, "effort": effort}


def planner_choices(default: dict | None) -> list[dict]:
    choices = []
    for provider_id, provider in PLANNERS.items():
        models = provider.models
        if default and provider_id == default["provider"] and default["model"] not in models:
            custom_model = default["model"]
            models = {**models, custom_model: custom_model}
        choices.append({
            "id": provider_id,
            "label": provider.label,
            "models": [{"id": model, "label": label} for model, label in models.items()],
            "efforts": [{"id": effort, "label": label} for effort, label in provider.efforts.items()],
        })
    return choices
