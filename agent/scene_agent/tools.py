"""Tool schemas: one tool per scene operation, plus planner-only lookups.

Schemas mirror the operation vocabulary in the research repository's resources/app-docs/protocol.md. Note that set_skybox
only exposes `prompt` to the model; the service adds `url` before forwarding.
"""

from .protocol import ARRANGEMENTS, FACINGS, FOGS, GROUNDS, TERRAINS, WATERS, WEATHERS

_ID = {"type": "string", "description": "Existing object id from the scene snapshot"}
_POSITION = {
    "type": "array",
    "items": {"type": "number"},
    "minItems": 3,
    "maxItems": 3,
    "description": "[x, y, z] in meters, y-up. Unity snaps y to the ground.",
}
_POINT = {
    "type": "string",
    "enum": ["point"],
    "description": "Instead of position: Unity waits until the user holds a steady aim at the ground, then uses that spot",
}

SEARCH_CATALOG = {
    "name": "search_catalog",
    "description": "Look up saved variants by name or description. Verify what the model depicts, then use its exact asset_uri. Choose directly from the inventory if it already shows a fitting asset. For a random library object, choose any listed asset. A keyword miss is not proof of absence.",
    "input_schema": {"type": "object", "properties": {"query": {"type": "string", "minLength": 1, "maxLength": 200}}, "required": ["query"]},
}
ENABLE_GENERATION = {
    "name": "enable_generation",
    "description": "In auto mode: call this tool first when the user explicitly requests generation, such as 'generate a tree', even if the library contains a tree. That request already authorizes generation; omit offer_id and do not ask again. In generate mode, generation is already authorized; add or replace with gen:// directly. Supply offer_id only to accept the current generation offer after the user says yes. Never call just because the library has no match; offer generation and wait for the user first. Call this tool alone, separately from scene operations.",
    "input_schema": {"type": "object", "properties": {"offer_id": {"type": "string"}}, "required": []},
}
GET_GENERATION_STATUS = {
    "name": "get_generation_status",
    "description": "Read Unity's current or last generation and service status: stage, cancellation, object presence, selected model, GPU and image provider, process state and health check time. Use for progress, service readiness, failure or a missing preview. Does not start or retry anything. Generation can be unavailable before the first request while services are reported. A running container is not proof of readiness; use checked_at to judge freshness.",
    "input_schema": {"type": "object", "properties": {}, "required": []},
}
SEARCH_ONLINE_LIBRARY = {
    "name": "search_online_library",
    "description": "Search Poly Pizza for a suitable low-poly model missing from the supplied inventory. Use short English nouns such as 'telescope' or 'pine tree'. Results carry asset_uri online://polypizza/<id>, name, creator, license and triangle count. Use a fitting result in add, replace or a populate item with its asset URI and a realistic height in metres. Unity downloads, scales and keeps it. No approval is needed.",
    "input_schema": {"type": "object", "properties": {"query": {"type": "string", "minLength": 1, "maxLength": 200}}, "required": ["query"]},
}
INTERNAL_TOOLS = [SEARCH_CATALOG, SEARCH_ONLINE_LIBRARY, ENABLE_GENERATION, GET_GENERATION_STATUS]
_HEIGHT = {"type": "number", "minimum": 0.05, "maximum": 40,
           "description": "Realistic height in metres for an online://polypizza model; Unity scales the download to it. Ignored for library objects."}

TOOLS = [
    {
        "name": "cancel_generation",
        "description": "Cancel the active generation on explicit request. Use the object_id from scene.generation, not the current selection. Cancelling an addition removes its preview. Cancelling a replacement keeps the original. Do not call remove or retry.",
        "input_schema": {
            "type": "object",
            "properties": {"id": {"type": "string", "minLength": 1}},
            "required": ["id"],
            "additionalProperties": False,
        },
    },
    {
        "name": "add",
        "description": (
            "Add a new object to the scene. Use a fresh snake_case id ending in a "
            "number, e.g. pine_2. For 'here', 'there' or 'where I point', supply destination='point' without position; "
            "Unity shows a marker and places the object after the user holds a steady aim. Never guess coordinates for 'here'. "
            "For library objects, use an exact asset_uri whose name or description matches the request. "
            "Use category alone only when the client supplies a category-only inventory. "
            "Reusing lib://generated variants loads the saved mesh without generation or approval. "
            "For a random library object, choose any listed asset. "
            "Use gen://<text prompt> for explicit generation, or when the requested kind is actually "
            "missing from the library and search_online_library (when offered) has no fitting model. "
            "For an unapproved catalog/auto request, add with gen:// registers an offer and waits for approval. "
            "After enable_generation succeeds, or in generate mode, gen:// starts generation."
        ),
        "input_schema": {
            "type": "object",
            "properties": {
                "id": {"type": "string", "description": "New unique object id, e.g. pine_2"},
                "category": {
                    "type": "string",
                    "description": "Dot-separated category of the actual object, e.g. tree.pine or prop.teapot",
                },
                "asset_uri": {
                    "type": "string",
                    "description": "Optional: exact advertised lib:// URI to reuse a library variant, including lib://generated/<model>/<key> and lib://online/polypizza/<id>; online://polypizza/<id> from search_online_library; or gen://<prompt> to request new generation",
                },
                "height": _HEIGHT,
                "position": _POSITION,
                "destination": _POINT,
                "rotation_y": {"type": "number", "description": "Yaw in degrees, default 0"},
                "scale": {"type": "number", "description": "Uniform scale, default 1.0"},
                "behavior": {
                    "type": "string",
                    "description": "Optional behavior making this an agent, e.g. wander",
                },
            },
            "required": ["id", "category"],
        },
    },
    {
        "name": "remove",
        "description": "Remove one object by id, or a populated group by group_id. With group_id, an optional category removes only that kind from the group, e.g. the rocks of forest_1.",
        "input_schema": {
            "type": "object",
            "properties": {
                "id": _ID,
                "group_id": {"type": "string", "description": "Existing group id from scene.groups, instead of id"},
                "category": {"type": "string", "description": "Optional with group_id: remove only members of this category"},
            },
            "required": [],
        },
    },
    {
        "name": "populate",
        "description": (
            "Fill an area with many library objects in one operation, for settings such as a forest, "
            "a beach, a village or a meadow. Unity chooses exact positions, spacing, variants, yaw and "
            "size variation, keeps water and the user's standing area clear, and reveals the group at once. "
            "Use one populate per layer (trees, rocks, flowers). Use saved assets or Poly Pizza search results. Never use gen://. "
            "Reusing an existing group_id adds more members to that group."
        ),
        "input_schema": {
            "type": "object",
            "properties": {
                "group_id": {"type": "string", "description": "New or existing snake_case group id, e.g. forest_1"},
                "items": {
                    "type": "array", "minItems": 1, "maxItems": 8,
                    "items": {
                        "type": "object",
                        "properties": {
                            "category": {"type": "string", "description": "Library category; a parent such as tree mixes its subtypes"},
                            "count": {"type": "integer", "minimum": 1, "maximum": 60},
                            "asset_uri": {"type": "string", "description": "Exact saved lib:// URI or an online://polypizza URI returned by search_online_library"},
                            "height": _HEIGHT,
                            "scale_min": {"type": "number", "exclusiveMinimum": 0, "description": "Default 0.85"},
                            "scale_max": {"type": "number", "exclusiveMinimum": 0, "description": "Default 1.15"},
                        },
                        "required": ["category", "count"],
                    },
                },
                "center": _POSITION,
                "radius": {"type": "number", "minimum": 0.5, "maximum": 60, "description": "Circular area radius in meters"},
                "size": {"type": "array", "items": {"type": "number", "minimum": 1, "maximum": 120},
                         "minItems": 2, "maxItems": 2, "description": "Rectangle [width, depth] instead of radius"},
                "rotation_y": {"type": "number", "description": "Yaw of the rectangle, row or grid, and the yaw for facing='fixed'"},
                "arrangement": {"type": "string", "enum": list(ARRANGEMENTS),
                                "description": "scatter (default) spreads evenly, cluster forms clumps, row lines up along rotation_y, ring circles the center, grid makes rows and columns, street lines both sides of a road through center along rotation_y (size [length, road width]) facing the road"},
                "facing": {"type": "string", "enum": list(FACINGS),
                           "description": "Object yaw: random (default for scatter and cluster), center (default for ring; for street, toward the road), user (default for row), fixed uses rotation_y (default for grid)"},
                "spacing": {"type": "number", "minimum": 0, "maximum": 20, "description": "Optional minimum gap in meters; default follows object sizes"},
            },
            "required": ["group_id", "items", "center"],
        },
    },
    {
        "name": "move",
        "description": "Move an object. Supply position for a spoken location. For 'move this there', supply destination='point' without position so Unity can wait for a steady aim at the ground. Never invent coordinates for a pointed destination.",
        "input_schema": {
            "type": "object",
            "properties": {"id": _ID, "position": _POSITION, "destination": _POINT},
            "required": ["id"],
        },
    },
    {
        "name": "teleport",
        "description": (
            "Move the user. For 'teleport me there' or 'take me where I point', supply destination='point'; Unity waits "
            "for a steady aim at dry ground. For a named place, such as 'take me to the campfire', supply a "
            "position about 1.5 m from that object, toward the user. Objects never block a teleport; Unity rejects "
            "only spots under water or outside the world, and the user always stands on the landscape."
        ),
        "input_schema": {
            "type": "object",
            "properties": {"position": _POSITION, "destination": _POINT},
            "required": [],
        },
    },
    {
        "name": "rotate",
        "description": "Set an object's absolute yaw rotation.",
        "input_schema": {
            "type": "object",
            "properties": {
                "id": _ID,
                "rotation_y": {"type": "number", "description": "Absolute yaw in degrees"},
            },
            "required": ["id", "rotation_y"],
        },
    },
    {
        "name": "scale",
        "description": "Set an object's absolute uniform scale (1.0 is the default size).",
        "input_schema": {
            "type": "object",
            "properties": {
                "id": _ID,
                "scale": {"type": "number", "exclusiveMinimum": 0},
            },
            "required": ["id", "scale"],
        },
    },
    {
        "name": "replace",
        "description": "Swap an object for a different asset while keeping its id and transform. Reuse an exact advertised lib:// variant without generation. For a revised appearance, use gen:// with the complete revised description. Unapproved catalog/auto requests wait for approval; after enable_generation succeeds, or in generate mode, generation starts. Unity retains the original until success.",
        "input_schema": {
            "type": "object",
            "properties": {
                "id": _ID,
                "category": {"type": "string", "description": "Category of the replacement"},
                "asset_uri": {"type": "string", "description": "Optional exact advertised lib:// URI for reuse, online://polypizza/<id> from search_online_library, or gen://<complete revised description> for new generation"},
                "height": _HEIGHT,
            },
            "required": ["id", "category"],
        },
    },
    {
        "name": "set_property",
        "description": (
            "Set an editable property on an object. Only keys listed in the object's "
            "'properties' map in the snapshot are editable. 'color' accepts HTML "
            "colors like #ff0000 or red."
        ),
        "input_schema": {
            "type": "object",
            "properties": {
                "id": _ID,
                "key": {"type": "string"},
                "value": {"type": "string"},
            },
            "required": ["id", "key", "value"],
        },
    },
    {
        "name": "set_skybox",
        "description": (
            "Replace the sky with a special 360 degree image: space, nebula, underwater, an alien or painted sky. "
            "Ordinary skies need no skybox: the procedural sky follows set_lighting (sun, moon, stars) and "
            "set_environment weather (clouds, rain, snow, storm). Describe the environment, not single objects."
        ),
        "input_schema": {
            "type": "object",
            "properties": {
                "prompt": {"type": "string", "description": "Environment description"},
            },
            "required": ["prompt"],
        },
    },
    {
        "name": "set_environment",
        "description": (
            "Change the ground, landscape and weather around the user: ground material, terrain shape, water, fog and "
            "weather (clouds, rain, snow, storm with lightning). Supply only the fields that change; weather or fog alone "
            "keeps the current ground. The area around the user stays flat. "
            "Water appears in front of the user, seen from where they face now. Combine with set_skybox and "
            "set_lighting for a whole setting, e.g. sand, dunes and sea for a beach."
        ),
        "input_schema": {
            "type": "object",
            "properties": {
                "ground": {"type": "string", "enum": list(GROUNDS)},
                "terrain": {"type": "string", "enum": list(TERRAINS)},
                "water": {"type": "string", "enum": list(WATERS)},
                "fog": {"type": "string", "enum": list(FOGS)},
                "weather": {"type": "string", "enum": list(WEATHERS),
                            "description": "Sky and precipitation: clear (few clouds), cloudy, overcast, rain, snow, storm"},
            },
        },
    },
    {
        "name": "set_lighting",
        "description": "Change scene lighting. Provide time_of_day, intensity, or both.",
        "input_schema": {
            "type": "object",
            "properties": {
                "time_of_day": {
                    "type": "string",
                    "enum": ["dawn", "day", "dusk", "night"],
                },
                "intensity": {
                    "type": "number",
                    "minimum": 0,
                    "maximum": 1.5,
                    "description": "Scales the preset sun intensity",
                },
            },
        },
    },
]

OPERATION_NAMES = {tool["name"] for tool in TOOLS}
