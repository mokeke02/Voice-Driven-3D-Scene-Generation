"""Scene composition: set_environment, populate, group removal and the planner's group view."""

import json

import pytest

from scene_agent.planner import load_system_prompt, planner_scene, _tool_results
from scene_agent.protocol import SceneGraph
from scene_agent.validate import validate_operations
from test_generation_handoff import Harness, tool

CATEGORIES = ["tree.pine", "tree.leafy", "rock.boulder", "flower.petal"]


def populate(**params):
    base = {"group_id": "forest_1", "items": [{"category": "tree", "count": 30}], "center": [0, 0, 0], "radius": 20}
    return {"op_id": "b1_0", "op": "populate", "params": base | params}


def check(operation, categories=CATEGORIES, manifest=None):
    valid, synthetic, snaps = validate_operations([operation], categories, manifest)
    return valid, (synthetic[0]["error"] if synthetic else None), snaps


def test_populate_accepts_parent_category_and_snaps_near_misses():
    valid, error, snaps = check(populate(group_id="Forest_1", items=[
        {"category": "tree", "count": 30}, {"category": "rocks.boulder", "count": 5}]))
    assert error is None
    assert valid[0]["params"]["group_id"] == "forest_1"
    assert valid[0]["params"]["items"][1]["category"] == "rock.boulder"
    assert snaps[0]["category_resolved"] == "rock.boulder"


@pytest.mark.parametrize("params, message", [
    ({"items": [{"category": "tree.pine", "count": 61}]}, "count"),
    ({"items": [{"category": "tree.pine", "count": 60}, {"category": "tree.leafy", "count": 61}]}, "count"),
    ({"items": [{"category": "tree.pine", "count": 60}, {"category": "tree.leafy", "count": 60}, {"category": "rock.boulder", "count": 1}]}, "at most 120"),
    ({"radius": None}, "exactly one of radius or size"),
    ({"size": [10, 10]}, "exactly one of radius or size"),
    ({"arrangement": "spiral"}, "arrangement"),
    ({"items": [{"category": "tree.pine", "count": 3, "asset_uri": "gen://a palm tree"}]}, "use saved or Poly Pizza assets"),
    ({"items": [{"category": "vehicle.car", "count": 3}]}, "unknown category"),
    ({"center": [0, 0]}, "center"),
])
def test_populate_rejects_invalid_layers(params, message):
    operation = populate(**params)
    operation["params"] = {k: v for k, v in operation["params"].items() if v is not None}
    valid, error, _ = check(operation)
    assert not valid and message in error


def test_street_arrangement_is_accepted():
    operation = populate(arrangement="street", size=[50, 10], rotation_y=0, items=[{"category": "tree.pine", "count": 8}])
    del operation["params"]["radius"]
    valid, error, _ = check(operation)
    assert error is None and valid[0]["params"]["arrangement"] == "street"


def test_populate_requires_advertised_exact_assets():
    manifest = {"packs": [], "assets": [{"asset_uri": "lib://nature/pine_2", "category": "tree.pine"}]}
    valid, error, _ = check(populate(items=[{"category": "tree", "count": 4, "asset_uri": "lib://nature/pine_2"}]), manifest=manifest)
    assert error is None and valid[0]["params"]["items"][0]["category"] == "tree.pine"
    _, error, _ = check(populate(items=[{"category": "tree", "count": 4, "asset_uri": "lib://nature/missing"}]), manifest=manifest)
    assert "unknown library asset" in error


def test_populate_only_accepts_online_models_seen_in_search():
    operation = populate(items=[{"category": "tree.pine", "count": 30,
                                 "asset_uri": "online://polypizza/fixture", "height": 5}])
    valid, errors, _ = validate_operations([operation], [], online_ids=set())
    assert not valid and "search_online_library" in errors[0]["error"]
    valid, errors, _ = validate_operations([operation], [], online_ids={"fixture"})
    assert not errors and valid[0]["params"]["items"][0]["height"] == 5


@pytest.mark.parametrize("params, ok", [
    ({"ground": "sand", "water": "sea"}, True),
    ({"fog": "dense"}, True),
    ({}, False),
    ({"ground": "lava"}, False),
    ({"terrain": "canyon"}, False),
])
def test_set_environment_validation(params, ok):
    valid, error, _ = check({"op_id": "b1_0", "op": "set_environment", "params": params})
    assert bool(valid) == ok and (error is None) == ok


@pytest.mark.parametrize("params, ok", [
    ({"id": "pine_1"}, True),
    ({"group_id": "forest_1"}, True),
    ({"group_id": "forest_1", "category": "rock.boulder"}, True),
    ({"id": "pine_1", "group_id": "forest_1"}, False),
    ({}, False),
    ({"id": "pine_1", "category": "tree"}, False),
])
def test_remove_accepts_one_object_or_one_group(params, ok):
    valid, error, _ = check({"op_id": "b1_0", "op": "remove", "params": params})
    assert bool(valid) == ok


def member(id, x, z, group="forest_1", category="tree.pine"):
    return {"id": id, "category": category, "group_id": group, "position": [x, 0, z]}


def test_planner_scene_summarizes_groups_but_keeps_nearby_and_selected_members():
    scene = {
        "user": {"position": [0, 1.6, 0]},
        "selected_object_id": "forest_1_9",
        "objects": [member(f"forest_1_{i}", 10 + i, 10, category="tree.pine" if i % 2 else "tree.leafy") for i in range(10)]
                   + [member("forest_1_near", 2, 1), {"id": "well_1", "category": "prop.well", "position": [3, 0, 3]}],
    }
    view = planner_scene(scene)
    ids = [o["id"] for o in view["objects"]]
    assert ids == ["forest_1_9", "forest_1_near", "well_1"]
    group = view["groups"][0]
    assert group["group_id"] == "forest_1" and group["count"] == 11
    assert group["categories"] == {"tree.leafy": 5, "tree.pine": 6}
    assert len(json.dumps(view)) < len(json.dumps(scene))
    assert scene["objects"][0]["id"] == "forest_1_0", "the session snapshot itself is not modified"


def test_planner_scene_without_groups_is_unchanged():
    scene = {"objects": [{"id": "rock_1", "category": "rock.boulder", "position": [3, 0, 3]}]}
    assert planner_scene(scene) == scene
    assert planner_scene(None) is None


def test_environment_and_group_fields_are_optional_on_the_wire():
    graph = SceneGraph.model_validate({"objects": [{"id": "a_1", "category": "tree.pine", "group_id": "forest_1"}],
                                       "environment": {"ground": "sand", "terrain": "dunes", "water": "sea", "fog": "none",
                                                       "water_yaw": 12.5, "seed": 77}})
    assert graph.environment.water == "sea" and graph.objects[0].group_id == "forest_1"
    assert SceneGraph().environment is None


@pytest.mark.parametrize("mode", ["storytelling", "interior_design"])
def test_every_mode_receives_scene_composition_guidance(mode):
    prompt = load_system_prompt(mode)
    assert "## Building whole settings" in prompt and "populate" in prompt
    assert prompt.index("Building whole settings") < prompt.index("## Mode:")


def test_populate_result_message_reaches_the_model():
    uses = [tool("populate", group_id="forest_1", items=[{"category": "tree", "count": 40}], center=[0, 0, 0], radius=25)]
    content = _tool_results("b1", uses, {"results": [{"op_id": "b1_0", "status": "ok", "message": "Placed 31 of 40 objects."}],
                                         "scene": {"objects": []}})
    assert json.loads(content[0]["content"]) == {"status": "ok", "error": None, "message": "Placed 31 of 40 objects."}


def test_planner_forwards_a_composed_setting_in_one_batch():
    h = Harness([
        tool("set_skybox", prompt="clear sky over the sea"),
        tool("set_environment", ground="sand", terrain="dunes", water="sea"),
        tool("populate", group_id="palms_1", items=[{"category": "tree", "count": 8}], center=[0, 0, 4],
             size=[30, 4], rotation_y=90, arrangement="row"),
        tool("populate", group_id="rocks_1", items=[{"category": "rocks.boulder", "count": 6}], center=[0, 0, 0], radius=15),
    ])
    h.session.catalog = {"packs": [{"id": "nature", "categories": CATEGORIES}]}
    h.run("u_1")
    ops = [op["op"] for op in h.batches[0]]
    assert ops == ["set_skybox", "set_environment", "populate", "populate"]
    assert h.batches[0][3]["params"]["items"][0]["category"] == "rock.boulder"
    assert h.sent[-1]["state"] == "done"


def test_highlighted_object_blocks_group_removal():
    h = Harness([tool("remove", group_id="forest_1")])
    h.session.scene = {"selected_object_id": "rock_1", "objects": [{"id": "rock_1"}, member("forest_1_1", 9, 9)]}
    h.run("u_1")
    assert h.batches == []


def test_generation_offer_keeps_the_planner_note_about_library_gaps():
    from types import SimpleNamespace as NS
    batch = [NS(type="text", text="Built the trees. The library has no houses yet."),
             tool("populate", group_id="trees_1", items=[{"category": "tree", "count": 10}], center=[0, 0, 0], radius=20),
             tool("add", id="well_1", category="prop.well", position=[0, 0, 4], asset_uri="gen://low-poly stone well")]
    h = Harness(batch)
    h.session.catalog = {"packs": [{"id": "nature", "categories": CATEGORIES}]}
    h.run("u_1", module="auto")
    final = h.sent[-1]
    assert final["generation_offer"]["description"] == "low-poly stone well"
    assert final["message"].startswith("Built the trees. The library has no houses yet. Proposed generation:")
    assert [op["op"] for op in h.batches[0]] == ["populate"]


def _village_batch():
    return [tool("populate", group_id="trees_1", items=[{"category": "tree", "count": 10}], center=[0, 0, 0], radius=20),
            tool("add", id="well_1", category="prop.well", position=[0, 0, 4], asset_uri="gen://low-poly stone well")]


def test_offer_after_scene_changes_gets_one_closing_sentence():
    from types import SimpleNamespace as NS
    closing = [NS(type="text", text="Built the trees; the library has no houses yet."),
               tool("add", id="house_1", category="rock.boulder", position=[3, 0, 3])]
    h = Harness(_village_batch(), closing)
    h.session.catalog = {"packs": [{"id": "nature", "categories": CATEGORIES}]}
    requests = []
    create = h.create

    async def capture(messages):
        requests.append(json.dumps(messages, default=lambda o: o.__dict__))
        return await create(messages)

    h.planner._create_message = capture
    h.run("u_1", module="auto")
    assert len(requests) == 2
    assert "Held for the user's generation approval" in requests[1] and "Do not call tools" in requests[1]
    assert len(h.batches) == 1, "tool calls in the closing reply are ignored"
    final = h.sent[-1]
    assert final["message"].startswith("Built the trees; the library has no houses yet. Proposed generation: low-poly stone well.")
    assert final["generation_offer"]["description"] == "low-poly stone well"


def test_pure_generation_offer_needs_no_closing_turn():
    h = Harness([tool("add", id="well_1", category="prop.well", position=[0, 0, 4], asset_uri="gen://low-poly stone well")],
                [NS_text("must not be requested")])
    h.session.catalog = {"packs": [{"id": "nature", "categories": CATEGORIES}]}
    h.run("u_1", module="auto")
    assert h.batches == [] and len(h.responses) == 1
    assert h.sent[-1]["message"].startswith("Proposed generation: low-poly stone well.")


def test_failed_closing_turn_still_publishes_the_offer():
    h = Harness(_village_batch())
    h.session.catalog = {"packs": [{"id": "nature", "categories": CATEGORIES}]}
    calls = []
    create = h.create

    async def fail_second(messages):
        calls.append(1)
        if len(calls) == 2:
            raise RuntimeError("network")
        return await create(messages)

    h.planner._create_message = fail_second
    h.run("u_1", module="auto")
    assert h.sent[-1]["generation_offer"]["description"] == "low-poly stone well"
    assert h.sent[-1]["message"].startswith("Proposed generation:")


def NS_text(text):
    from types import SimpleNamespace as NS
    return NS(type="text", text=text)


@pytest.mark.parametrize("params, ok", [
    ({"weather": "storm"}, True),
    ({"weather": "snow", "fog": "light"}, True),
    ({"weather": "hail"}, False),
])
def test_weather_validation(params, ok):
    valid, error, _ = check({"op_id": "b1_0", "op": "set_environment", "params": params})
    assert bool(valid) == ok and (error is None) == ok


def test_snapshot_weather_and_original_ground_are_accepted():
    graph = SceneGraph.model_validate({"environment": {"ground": "original", "weather": "rain", "fog": "none"}})
    assert graph.environment.weather == "rain" and graph.environment.ground == "original"
    assert SceneGraph.model_validate({"environment": {"ground": "sand"}}).environment.weather == "clear"


def test_prompt_reserves_skybox_for_special_skies():
    prompt = load_system_prompt("storytelling")
    assert "procedural sky" in prompt.lower() and "weather" in prompt


def test_ordinary_skies_use_the_procedural_sky_and_never_generate(monkeypatch):
    import asyncio
    from scene_agent import skybox

    async def no_generation(prompt):
        raise AssertionError("ordinary skies must not be generated")

    monkeypatch.setattr(skybox, "generate_skybox_url", no_generation)
    assert asyncio.run(skybox.resolve_skybox_url("clear starry night sky above snowy mountains")) is None
    assert asyncio.run(skybox.resolve_skybox_url("dark stormy sky")) is None
    assert asyncio.run(skybox.resolve_skybox_url("a purple nebula in deep space")) == "file://skybox/nebula_sky"
