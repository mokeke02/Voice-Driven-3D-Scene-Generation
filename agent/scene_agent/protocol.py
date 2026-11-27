"""Python side of the research repository's resources/app-docs/protocol.md.

Field names must stay in sync with that file and with
Assets/SceneGen/Scripts/Transport/ProtocolMessages.cs. Incoming messages are validated here
(the system boundary); internally the service passes plain dicts around.
"""

from typing import Annotated, Literal, Optional

# GPU /models/select is HTTP-only and does not add a planner scene operation.

from pydantic import BaseModel, Field, ConfigDict, model_validator, model_serializer


class CancelGenerationParams(BaseModel):
    model_config = ConfigDict(strict=True, extra="forbid")
    id: str = Field(min_length=1)


class Destination(BaseModel):
    """A spoken position, or destination='point' for a position Unity takes from a steady aim.

    Shared by add, move and teleport. Other operation fields are ignored here.
    """
    model_config = ConfigDict(strict=True, allow_inf_nan=False)
    position: list[float] | None = Field(default=None, min_length=3, max_length=3)
    destination: Literal["point"] | None = None

    @model_validator(mode="after")
    def one_destination(self):
        if (self.position is None) == (self.destination is None):
            raise ValueError("supply exactly one of position or destination='point'")
        return self


class MoveParams(Destination):
    id: str = Field(min_length=1)


GROUNDS = ("grass", "meadow", "forest_floor", "sand", "snow", "dirt", "stone", "pavement", "wood")
TERRAINS = ("flat", "hills", "dunes", "mountains")
WATERS = ("none", "sea", "lake", "river")
FOGS = ("none", "light", "dense")
WEATHERS = ("clear", "cloudy", "overcast", "rain", "snow", "storm")
ARRANGEMENTS = ("scatter", "cluster", "row", "ring", "grid", "street")
FACINGS = ("random", "center", "outward", "user", "fixed")
POPULATE_MAX_TOTAL = 120

_Finite = Annotated[float, Field(strict=False, allow_inf_nan=False)]


class PopulateItem(BaseModel):
    model_config = ConfigDict(allow_inf_nan=False)
    category: str = Field(min_length=1)
    count: int = Field(ge=1, le=60)
    asset_uri: str | None = None
    height: _Finite | None = Field(default=None, ge=0.05, le=40)
    scale_min: _Finite | None = Field(default=None, gt=0)
    scale_max: _Finite | None = Field(default=None, gt=0)

    @model_validator(mode="after")
    def scale_order(self):
        if self.scale_min is not None and self.scale_max is not None and self.scale_min > self.scale_max:
            raise ValueError("scale_min must not exceed scale_max")
        if self.asset_uri is not None and not self.asset_uri.startswith(("lib://", "online://polypizza/")):
            raise ValueError("populate items use saved or Poly Pizza assets")
        return self


class PopulateParams(BaseModel):
    """Fill one area with library objects; Unity chooses exact placement."""
    model_config = ConfigDict(allow_inf_nan=False)
    group_id: str = Field(min_length=1, max_length=64, pattern=r"^[a-z0-9_]+$")
    items: list[PopulateItem] = Field(min_length=1, max_length=8)
    center: list[_Finite] = Field(min_length=3, max_length=3)
    radius: _Finite | None = Field(default=None, ge=0.5, le=60)
    size: list[Annotated[float, Field(ge=1, le=120, allow_inf_nan=False)]] | None = Field(default=None, min_length=2, max_length=2)
    rotation_y: _Finite | None = None
    arrangement: Literal[ARRANGEMENTS] | None = None
    facing: Literal[FACINGS] | None = None
    spacing: _Finite | None = Field(default=None, ge=0, le=20)

    @model_validator(mode="after")
    def one_area(self):
        if (self.radius is None) == (self.size is None):
            raise ValueError("populate requires exactly one of radius or size")
        if sum(item.count for item in self.items) > POPULATE_MAX_TOTAL:
            raise ValueError(f"populate places at most {POPULATE_MAX_TOTAL} objects per operation")
        return self


class SetEnvironmentParams(BaseModel):
    ground: Literal[GROUNDS] | None = None
    terrain: Literal[TERRAINS] | None = None
    water: Literal[WATERS] | None = None
    fog: Literal[FOGS] | None = None
    weather: Literal[WEATHERS] | None = None

    @model_validator(mode="after")
    def any_field(self):
        if all(value is None for value in (self.ground, self.terrain, self.water, self.fog, self.weather)):
            raise ValueError("set_environment needs ground, terrain, water, fog or weather")
        return self


class RemoveParams(BaseModel):
    id: str | None = Field(default=None, min_length=1)
    group_id: str | None = Field(default=None, min_length=1)
    category: str | None = Field(default=None, min_length=1)

    @model_validator(mode="after")
    def one_target(self):
        if (self.id is None) == (self.group_id is None):
            raise ValueError("remove requires exactly one of id or group_id")
        if self.category is not None and self.group_id is None:
            raise ValueError("category filters a group removal only")
        return self


class SessionOptions(BaseModel):
    """Optional WebSocket query parameters, not JSON message fields."""
    backend: Optional[str] = Field(default=None, max_length=64, pattern=r"^[a-z][a-z0-9_-]*$")
    mode: Optional[Literal["storytelling", "interior_design"]] = None
    model: Optional[str] = Field(default=None, min_length=1, max_length=128,
                                pattern=r"^[A-Za-z0-9][A-Za-z0-9._:/-]*$")
    effort: Optional[str] = Field(default=None, max_length=64, pattern=r"^[a-z][a-z0-9_-]*$")


class SceneObject(BaseModel):
    id: str
    category: str
    asset_uri: Optional[str] = None
    source_asset_uri: Optional[str] = None
    # Other image sources use image_ or gpu_ followed by a stable hash. Unprefixed image IDs use SANA.
    generation_model: Optional[str] = None
    generation_key: Optional[str] = None
    group_id: Optional[str] = None
    position: list[float] = Field(default_factory=lambda: [0.0, 0.0, 0.0])
    rotation_y: float = 0.0
    scale: float = 1.0
    properties: dict[str, str] = Field(default_factory=dict)


class SceneAgentEntry(SceneObject):
    behavior: Optional[str] = None


class Skybox(BaseModel):
    prompt: Optional[str] = None


class Lighting(BaseModel):
    time_of_day: str = "day"
    intensity: float = 1.0


class Environment(BaseModel):
    """Ground, landscape and weather; water_yaw and seed make the terrain reproducible.
    ground "original" means the scene's own ground with only fog or weather applied."""
    ground: str = "grass"
    terrain: str = "flat"
    water: str = "none"
    fog: str = "none"
    weather: str = "clear"
    water_yaw: float = 0.0
    seed: int = 0


class UserPose(BaseModel):
    """Head pose, so direction words resolve against where the user faces."""

    position: list[float] = Field(default_factory=lambda: [0.0, 0.0, 0.0])
    forward: list[float] = Field(default_factory=lambda: [0.0, 0.0, 1.0])
    right: list[float] = Field(default_factory=lambda: [1.0, 0.0, 0.0])
    yaw: float = 0.0


class GenerationState(BaseModel):
    """Latest runtime generation, retained after its placeholder disappears."""
    object_id: str = Field(min_length=1, max_length=200)
    prompt: str = Field(max_length=4096)
    stage: str = Field(max_length=4096)
    finished: bool
    cancelled: bool
    object_present: bool


class VoiceStoppedMessage(BaseModel):
    type: Literal["voice_stopped"] = "voice_stopped"
    reason: Literal["idle", "session_ended"]
    message: str = Field(min_length=1, max_length=1000)


class ServiceState(BaseModel):
    location: str = Field(max_length=200)
    selected_model: str = Field(max_length=100)
    gpu_status: str = Field(max_length=4096)
    image_status: str = Field(max_length=4096)
    checked_at: str | None = Field(default=None, max_length=100)
    process_status: str | None = Field(default=None, max_length=1000)


class VoiceGenerationMessage(BaseModel):
    type: Literal["voice_generation"] = "voice_generation"
    generation: GenerationState | None = None
    services: ServiceState | None = None


class SceneGraph(BaseModel):
    services: ServiceState | None = None
    generation: Optional[GenerationState] = None
    scene_id: str = ""
    selected_object_id: Optional[str] = None
    skybox: Skybox = Field(default_factory=Skybox)
    lighting: Lighting = Field(default_factory=Lighting)
    # Optional: older clients omit it and keep the scene's original ground.
    environment: Optional[Environment] = None
    objects: list[SceneObject] = Field(default_factory=list)
    agents: list[SceneAgentEntry] = Field(default_factory=list)
    # Optional (protocol v1.1): absent from older clients, which then get the
    # origin-facing-+z fallback described in system_prompt.md.
    user: Optional[UserPose] = None


class CatalogPack(BaseModel):
    """Category group sent by older Unity clients."""

    id: str
    description: str = ""
    categories: list[str] = Field(default_factory=list)


class CatalogAssetManifest(BaseModel):
    """An exact library variant, independent of other assets in its category."""

    asset_uri: str = Field(min_length=1)
    category: str = Field(min_length=1)
    name: str = ""
    description: str = ""
    size: list[Annotated[float, Field(strict=True, allow_inf_nan=False, ge=0)]] | None = Field(default=None, min_length=2, max_length=2)
    parent_asset_uri: Optional[str] = None


class CatalogManifest(BaseModel):
    """What the Unity build contains, queried by the search_catalog tool."""

    # Older clients sent pack metadata instead of an exact asset inventory.
    version: str = ""
    packs: list[CatalogPack] = Field(default_factory=list)
    # Category to [width, height] in meters, so the planner can space objects
    # apart. Optional: without it search results carry names only.
    sizes: dict[str, list[float]] = Field(default_factory=dict)
    assets: list[CatalogAssetManifest] = Field(default_factory=list)

    @model_serializer(mode="wrap")
    def serialize_manifest(self, handler):
        data = handler(self)
        # Preserve legacy manifests through main.py's model_dump. An explicitly
        # empty asset inventory still promises exact URI validation.
        if "assets" not in self.model_fields_set:
            data.pop("assets", None)
        return data


class SceneSnapshotMessage(BaseModel):
    type: Literal["scene_snapshot"]
    scene: SceneGraph
    # Optional (protocol v1.1): clients that do not send it keep working, the
    # Catalog search then reports that the library is unavailable.
    catalog: Optional[CatalogManifest] = None


class UserUtteranceMessage(BaseModel):
    type: Literal["user_utterance"]
    utterance_id: str
    text: str
    module: Literal["catalog", "generate", "auto"] = "catalog"
    generation_offer_id: Optional[str] = None


class GenerationOffer(BaseModel):
    id: str
    description: str


class OperationResult(BaseModel):
    op_id: str
    status: Literal["ok", "error"]
    error: Optional[str] = None
    # Optional note on a successful operation, e.g. a populate that placed fewer objects.
    message: Optional[str] = None


class ExecutionResultMessage(BaseModel):
    type: Literal["execution_result"]
    batch_id: str
    results: list[OperationResult]
    scene: SceneGraph


# ---- outgoing message builders ----

def operation_batch(batch_id: str, utterance_id: str, operations: list[dict]) -> dict:
    return {
        "type": "operation_batch",
        "batch_id": batch_id,
        "utterance_id": utterance_id,
        "operations": operations,
    }


def status_update(state: str, message: str, utterance_id: str | None = None,
                  generation_offer: dict | None = None) -> dict:
    result = {"type": "status_update", "state": state, "message": message}
    if utterance_id is not None:
        result["utterance_id"] = utterance_id
    if generation_offer is not None:
        result["generation_offer"] = GenerationOffer.model_validate(generation_offer).model_dump()
    return result
