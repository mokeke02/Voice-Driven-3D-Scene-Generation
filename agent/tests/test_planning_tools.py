import asyncio
import json
from types import SimpleNamespace as NS

import pytest

from scene_agent import catalog
from scene_agent.planner import ScenePlanner
from test_generation_handoff import Harness, add, tool

MANIFEST = {"packs": [{"id": "nature", "categories": ["tree.pine", "rock.boulder"]}], "sizes": {"tree.pine": [4, 8]}}


def test_catalog_search_returns_real_matches_sizes_and_empty_results():
    assert catalog.search(MANIFEST, "pine trees")["matches"] == [{"category": "tree.pine", "size_metres": [4, 8]}]
    assert catalog.search(MANIFEST, "telescope")["matches"] == []
    assert catalog.search(None, "tree")["available"] is False
    assert "error" in catalog.search(MANIFEST, "")


def test_tree_request_gets_inventory_before_first_model_call_and_places_library_asset():
    h = Harness()
    h.session.catalog = MANIFEST
    calls = 0

    async def create(messages):
        nonlocal calls
        calls += 1
        if calls == 1:
            assert "tree.pine" in messages[0]["content"]
            assert '"category_count": 2' in messages[0]["content"]
            return NS(content=[tool("search_catalog", query="tree")])
        if calls == 2:
            matches = json.loads(messages[-1]["content"][0]["content"])["matches"]
            return NS(content=[tool("add", id="tree_1", category=matches[0]["category"], position=[0, 0, 10])])
        return NS(content=[NS(type="text", text="Added a tree.")])

    h.planner._create_message = create
    record = asyncio.run(h.planner.handle_utterance(h.session, "tree_request", "Place a tree", h.send, h.execute, module="auto"))
    assert h.batches[0][0]["params"]["category"] == "tree.pine"
    assert "asset_uri" not in h.batches[0][0]["params"]
    assert h.session.generation_offer is None
    assert record["catalog_searches"] == [{"query": "tree", "available": True, "matches": ["tree.pine"], "error": None}]


@pytest.mark.parametrize("manifest, expected", [(None, "Library unavailable"), ({"packs": []}, "Library empty")])
def test_missing_library_is_distinguished_from_a_search_miss(manifest, expected):
    assert catalog.planner_context(manifest).startswith(expected)
    h = Harness([add("telescope_1", generated=True)])
    h.session.catalog = manifest
    record = h.run("u_1", module="auto")
    assert "Not in the catalog" not in h.sent[-1]["message"]
    assert record["catalog_available"] == (manifest is not None)
    assert record["catalog_category_count"] == 0
    assert not h.batches


def test_large_inventory_is_bounded_and_marked_as_incomplete():
    manifest = {"packs": [{"categories": [f"object.kind{i}" for i in range(130)]}],
                "sizes": {f"object.kind{i}": [1, 2] for i in range(130)}}
    context = catalog.planner_context(manifest)
    assert '"truncated": true' in context and '"category_count": 130' in context
    assert '"object.kind127"' in context and '"object.kind128"' not in context


def test_inventory_includes_available_sizes_without_inventing_missing_ones():
    inventory = json.loads(catalog.planner_context(MANIFEST).split("\n", 1)[0].split(": ", 1)[1])
    assert inventory["categories"] == ["tree.pine", "rock.boulder"]
    assert inventory["sizes"] == {"tree.pine": [4, 8]}
    assert inventory["truncated"] is False


def test_keyword_miss_supplies_inventory_separately_from_matches():
    result = catalog.search(MANIFEST, "telescope")
    assert result["matches"] == []
    assert result["inventory"]["categories"] == ["tree.pine", "rock.boulder"]
    assert result["inventory"]["sizes"] == {"tree.pine": [4, 8]}


@pytest.mark.parametrize("op", ["add", "replace"])
def test_library_operation_can_select_from_inventory_without_lookup(op):
    h = Harness([tool(op, id="rock_1", category="rock.boulder", position=[5, 0, 5])])
    h.session.catalog = MANIFEST
    if op == "replace":
        h.session.scene["objects"] = [{"id": "rock_1", "category": "tree.pine"}]
    record = asyncio.run(h.planner.handle_utterance(
        h.session, "u_1", "Place a random object from the library" if op == "add" else "Replace the tree with a rock",
        h.send, h.execute, module="auto"))
    assert len(h.batches) == 1
    assert h.batches[0][0]["op"] == op
    assert h.batches[0][0]["params"]["category"] == "rock.boulder"
    assert "asset_uri" not in h.batches[0][0]["params"]
    assert record["catalog_searches"] == []
    assert h.session.generation_offer is None


def test_empty_catalog_rejects_unresolved_placement_before_sending_to_unity():
    h = Harness([tool("add", id="telescope_1", category="instrument.telescope", position=[5, 0, 5])])
    h.session.catalog = {"assets": [], "sizes": {}}
    assert "search_online_library" in catalog.planner_context(h.session.catalog)
    assert "search_online_library" in catalog.search(h.session.catalog, "telescope")["message"]
    record = h.run("u_1", module="auto")
    assert not h.batches
    assert record["ops_error"] == 1
    assert "Search Poly Pizza" in record["error_reasons"][0]


def test_missing_asset_can_be_offered_from_complete_inventory_without_lookup():
    h = Harness([add("telescope_1", generated=True)])
    h.session.catalog = MANIFEST
    record = h.run("u_1", module="auto")
    assert not h.batches
    assert h.session.generation_offer["id"] == "u_1"
    assert record["catalog_searches"] == []


def test_absent_asset_offers_then_spoken_confirmation_executes_once():
    h = Harness([tool("search_catalog", query="telescope")], [add("telescope_1", generated=True)])
    h.session.catalog = MANIFEST
    h.run("u_1", module="auto")
    assert not h.batches
    assert h.session.generation_offer["id"] == "u_1"
    assert "Would you like" in h.sent[-1]["message"]
    h.responses = [[tool("enable_generation", offer_id="u_1")]]
    h.run("u_2", module="auto")
    assert len(h.batches) == 1 and len(h.session.scene["objects"]) == 1
    h.responses = [[tool("enable_generation", offer_id="u_1")]]
    h.run("u_3", module="auto")
    assert len(h.batches) == 1


def test_decline_does_not_generate():
    h = Harness([add("telescope_1", generated=True)])
    h.run("u_1", module="auto")
    h.responses = [[NS(type="text", text="Okay, I will not generate it.")]]
    h.run("u_2", module="auto")
    assert h.session.generation_offer is None and not h.batches


def test_explicit_generation_skips_library_with_enable_tool():
    h = Harness([tool("enable_generation")],
                [tool("add", id="tree_1", category="tree.pine", position=[0, 0, 10],
                      asset_uri="gen://low-poly pine tree, isolated object")])
    h.session.catalog = MANIFEST
    record = asyncio.run(h.planner.handle_utterance(h.session, "u_1", "generate a tree", h.send, h.execute, module="auto"))
    assert len(h.batches) == 1 and h.session.generation_offer is None
    assert h.batches[0][0]["params"]["asset_uri"].startswith("gen://")
    assert record["gen_requests"] == 1 and record["catalog_searches"] == []
    assert "generation_offer" not in h.sent[-1]


@pytest.mark.parametrize("module", ["auto", "generate"])
def test_generation_approval_is_idempotent_and_executes_once(module):
    h = Harness([tool("enable_generation")], [tool("enable_generation")],
                [add("telescope_1", generated=True)])
    approvals = []

    async def create(messages):
        if len(messages) > 1:
            for result in messages[-1]["content"]:
                if result.get("tool_use_id") == "enable_generationenable_generation":
                    assert not result["is_error"]
                    approvals.append(json.loads(result["content"])["status"])
        return await h.create(messages)

    h.planner._create_message = create
    record = h.run("u_1", module=module)
    assert approvals == ["ok", "ok"]
    assert len(h.batches) == 1 and record["gen_requests"] == 1
    assert h.session.generation_offer is None


@pytest.mark.parametrize("module, enabled", [("catalog", "1"), ("auto", "0")])
def test_approval_still_rejects_catalog_mode_and_disabled_generation(monkeypatch, module, enabled):
    monkeypatch.setenv("MODULE_2", enabled)
    h = Harness([tool("enable_generation")])

    async def create(messages):
        if len(messages) > 1:
            assert messages[-1]["content"][0]["is_error"]
        return await h.create(messages)

    h.planner._create_message = create
    record = h.run("u_1", module=module)
    assert not h.batches and record["gen_requests"] == 0


def test_mixed_approval_and_operation_do_not_execute():
    h = Harness([tool("enable_generation"), add("telescope_1", generated=True)])
    h.run("u_1", module="auto")
    assert not h.batches


@pytest.mark.parametrize("generation", [
    {"object_id": "telescope_1", "prompt": "brass telescope", "stage": "Creating image with GPT Image", "finished": False, "cancelled": False, "object_present": True},
    {"object_id": "telescope_1", "prompt": "brass telescope", "stage": "Generation failed. HTTP 503", "finished": True, "cancelled": False, "object_present": False},
    {"object_id": "telescope_1", "prompt": "brass telescope", "stage": "Cancelled", "finished": True, "cancelled": True, "object_present": False},
    {"object_id": "telescope_1", "prompt": "brass telescope", "stage": "Object ready", "finished": True, "cancelled": False, "object_present": True},
])
def test_generation_status_reaches_planner_without_operations_or_offer(generation):
    h = Harness()
    h.session.scene["generation"] = generation
    h.planner._system_prompt = "test"
    calls = []

    async def create(**kwargs):
        calls.append(kwargs)
        assert "get_generation_status" in {t["name"] for t in kwargs["tools"]}
        if len(calls) == 1:
            return NS(content=[tool("get_generation_status")])
        result = kwargs["messages"][-1]["content"][0]
        assert result["is_error"] is False
        assert json.loads(result["content"]) == {"status": "available", "generation": generation}
        return NS(content=[NS(type="text", text=generation["stage"])])

    h.planner._llm = NS(create=create)
    h.planner._create_message = ScenePlanner._create_message.__get__(h.planner)
    record = asyncio.run(h.planner.handle_utterance(
        h.session, "status_1", "What happened to the preview?", h.send, h.execute, module="auto"))
    assert record["outcome"] == "done"
    assert record["llm_calls"] == 2
    assert h.sent[-1]["message"] == generation["stage"]
    assert not h.batches and h.session.generation_offer is None
    assert h.session.scene["generation"] == generation


def test_cancel_generation_targets_generation_even_with_another_object_selected():
    h = Harness([tool("cancel_generation", id="telescope_1")])
    h.session.scene.update(
        objects=[{"id": "rock_1"}],
        selected_object_id="rock_1",
        generation={"object_id": "telescope_1", "finished": False, "cancelled": False},
    )
    h.run("cancel_1", module="auto")
    assert [(op["op"], op["params"]) for op in h.batches[0]] == [
        ("cancel_generation", {"id": "telescope_1"}),
    ]


@pytest.mark.parametrize("scene", [None, {"objects": []}, {"objects": [], "generation": None}])
def test_generation_status_explicitly_unavailable_without_report(scene):
    h = Harness([tool("get_generation_status")])
    h.session.scene = scene
    results = []

    async def create(messages):
        if len(messages) > 1:
            results.append(json.loads(messages[-1]["content"][0]["content"]))
        return await h.create(messages)

    h.planner._create_message = create
    h.run("status_1", module="auto")
    assert results[0]["status"] == "unavailable"
    assert results[0]["generation"] is None
    assert "has not reported" in results[0]["message"]
    assert not h.batches and h.session.generation_offer is None


def test_generation_status_cannot_approve_generation_in_same_round():
    h = Harness([tool("get_generation_status"), tool("enable_generation")],
                [add("telescope_1", generated=True)])
    h.run("u_1", module="auto")
    assert not h.batches
    assert h.session.generation_offer is not None


def test_services_available_to_planner_before_first_generation():
    h = Harness([tool("get_generation_status")])
    services = {"gpu_status": "Not ready: Loading trellis2_image", "selected_model": "gpt_trellis1_image"}
    h.session.scene["services"] = services
    results = []

    async def create(messages):
        if len(messages) > 1:
            results.append(json.loads(messages[-1]["content"][0]["content"]))
        return await h.create(messages)

    h.planner._create_message = create
    h.run("status_1", module="auto")
    assert results[0]["generation"] is None and results[0]["services"] == services
    assert not h.batches and h.session.generation_offer is None
