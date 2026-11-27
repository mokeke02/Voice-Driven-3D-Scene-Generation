"""Field-name parity between ProtocolMessages.cs and the Python protocol surface.

Parses every [JsonProperty("...")] name per C# class out of
Assets/SceneGen/Scripts/Transport/ProtocolMessages.cs and asserts it against the matching
pydantic model in scene_agent.protocol, the outgoing message builders, or the
tools.py input schemas. This is the CI guard for the C# side of the wire: a field
renamed on one side only turns CI red (plan.md, amendment A4).

Run directly (CI) or via pytest:
    python tests/test_field_parity.py
"""

import re
import sys
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
CSHARP_FILE = REPO_ROOT / "Assets" / "SceneGen" / "Scripts" / "Transport" / "ProtocolMessages.cs"

sys.path.insert(0, str(REPO_ROOT / "agent"))

from scene_agent import protocol  # noqa: E402
from scene_agent.tools import TOOLS  # noqa: E402

CLASS_RE = re.compile(r"^\s*public\s+(?:static\s+)?class\s+(\w+)")
PROPERTY_RE = re.compile(r'\[JsonProperty\("([^"]+)"[^\]]*\)\]')

# C# class -> pydantic model. Inherited fields count on both sides
# (SceneAgent : SceneObject matches SceneAgentEntry(SceneObject)).
MODEL_PAIRS = {
    "CatalogManifest": protocol.CatalogManifest,
    "CatalogAssetManifest": protocol.CatalogAssetManifest,
    "ServiceState": protocol.ServiceState,
    "VoiceStoppedMessage": protocol.VoiceStoppedMessage,
    "GenerationState": protocol.GenerationState,
    "VoiceGenerationMessage": protocol.VoiceGenerationMessage,
    "GenerationOffer": protocol.GenerationOffer,
    "SceneGraph": protocol.SceneGraph,
    "SkyboxState": protocol.Skybox,
    "LightingState": protocol.Lighting,
    "EnvironmentSettings": protocol.Environment,
    "SceneObject": protocol.SceneObject,
    "SceneAgent": protocol.SceneAgentEntry,
    "SceneSnapshotMessage": protocol.SceneSnapshotMessage,
    "UserUtteranceMessage": protocol.UserUtteranceMessage,
    "ExecutionResultMessage": protocol.ExecutionResultMessage,
    "OperationResult": protocol.OperationResult,
}

# C# message class -> keys of the dict the outgoing builder produces.
BUILDER_PAIRS = {
    "OperationBatchMessage": set(protocol.operation_batch("b0", "u_0", [])),
    "StatusUpdateMessage": set(protocol.status_update("done", "x", "u_1", {"id": "u_1", "description": "telescope"})),
}

# The wire shape of one operation inside operation_batch (built in planner.py).
OPERATION_KEYS = {"op_id", "op", "params"}

# C# params class -> tools.py schema name, plus C#-only fields that are
# deliberately absent from the LLM-facing schema.
PARAMS_PAIRS = {
    "AddParams": "add",
    "RemoveParams": "remove",
    "MoveParams": "move",
    "RotateParams": "rotate",
    "ScaleParams": "scale",
    "ReplaceParams": "replace",
    "CancelGenerationParams": "cancel_generation",
    "SetPropertyParams": "set_property",
    "SetSkyboxParams": "set_skybox",
    "SetLightingParams": "set_lighting",
    "SetEnvironmentParams": "set_environment",
    "PopulateParams": "populate",
    "TeleportParams": "teleport",
}
# set_skybox.url is added by the agent service before forwarding; the LLM
# schema exposes prompt only (the research repository's resources/app-docs/protocol.md section set_skybox).
PARAMS_CSHARP_ONLY = {"SetSkyboxParams": {"url"}}


def parse_csharp_classes() -> dict[str, set[str]]:
    classes: dict[str, set[str]] = {}
    current = None
    for line in CSHARP_FILE.read_text(encoding="utf-8").splitlines():
        match = CLASS_RE.match(line)
        if match:
            current = match.group(1)
            classes.setdefault(current, set())
            continue
        prop = PROPERTY_RE.search(line)
        if prop and current:
            classes[current].add(prop.group(1))
    return classes


def assert_parity(name: str, csharp: set[str], python: set[str],
                  csharp_only: set[str] = frozenset()) -> None:
    missing_in_python = csharp - csharp_only - python
    missing_in_csharp = python - csharp
    assert not missing_in_python, (
        f"{name}: in ProtocolMessages.cs but not on the Python side: {sorted(missing_in_python)}")
    assert not missing_in_csharp, (
        f"{name}: on the Python side but not in ProtocolMessages.cs: {sorted(missing_in_csharp)}")


def test_models_match():
    classes = parse_csharp_classes()
    for cs_name, model in MODEL_PAIRS.items():
        python_fields = set(model.model_fields)
        # C# message classes carry "type" via JsonProperty; SceneAgent inherits
        # SceneObject's properties, mirrored by pydantic inheritance.
        csharp_fields = set(classes[cs_name])
        if cs_name == "SceneAgent":
            csharp_fields |= classes["SceneObject"]
        if cs_name == "CatalogManifest":
            # The agent accepts these optional fields from older clients.
            legacy_fields = {"packs", "version"}
            assert all(not model.model_fields[field].is_required() for field in legacy_fields)
            python_fields -= legacy_fields
        assert_parity(cs_name, csharp_fields, python_fields)


def test_builders_match():
    classes = parse_csharp_classes()
    for cs_name, keys in BUILDER_PAIRS.items():
        assert_parity(cs_name, classes[cs_name], keys)
    assert_parity("Operation", classes["Operation"], OPERATION_KEYS)


def test_operation_params_match():
    classes = parse_csharp_classes()
    for cs_name, tool_name in PARAMS_PAIRS.items():
        tool = next(t for t in TOOLS if t["name"] == tool_name)
        schema_fields = set(tool["input_schema"]["properties"])
        assert_parity(f"{cs_name}/{tool_name}", classes[cs_name], schema_fields,
                      csharp_only=PARAMS_CSHARP_ONLY.get(cs_name, frozenset()))


def test_populate_item_matches():
    classes = parse_csharp_classes()
    tool = next(t for t in TOOLS if t["name"] == "populate")
    assert_parity("PopulateItem/populate.items", classes["PopulateItem"],
                  set(tool["input_schema"]["properties"]["items"]["items"]["properties"]))
    assert_parity("PopulateItem/protocol", classes["PopulateItem"], set(protocol.PopulateItem.model_fields))


def test_every_params_class_is_covered():
    classes = parse_csharp_classes()
    params_classes = {n for n in classes if n.endswith("Params")}
    uncovered = params_classes - set(PARAMS_PAIRS)
    assert not uncovered, f"params classes without a tools.py mapping: {sorted(uncovered)}"


if __name__ == "__main__":
    test_models_match()
    test_builders_match()
    test_operation_params_match()
    test_populate_item_matches()
    test_every_params_class_is_covered()
    print("field parity ok")
