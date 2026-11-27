"""Exact saved variants stay selectable across search and operation validation."""
import asyncio
from copy import deepcopy

import pytest

from scene_agent import catalog
from scene_agent.protocol import CatalogManifest, SceneObject
from scene_agent.validate import validate_operations
from test_generation_handoff import Harness, tool


BLUE = "lib://generated/gpt_trellis2_image/" + "a" * 32
RED = "lib://generated/gpt_trellis2_image/" + "b" * 32
MANIFEST = {
    "packs": [{"id": "saved", "categories": ["prop.teapot"]}],
    "assets": [
        {"asset_uri": BLUE, "category": "prop.teapot", "name": "Blue teapot",
         "description": "Low-poly blue teapot with a lid", "size": [1, 0.8]},
        {"asset_uri": RED, "category": "prop.teapot", "name": "Red teapot",
         "description": "Low-poly red teapot without a handle", "size": [0.9, 0.7],
         "parent_asset_uri": BLUE},
    ],
}


def operation(uri, category="prop.teapot", op="add"):
    return {"op_id": "o1", "op": op, "params": {
        "id": "teapot_1", "category": category, "asset_uri": uri, "position": [4, 0, 4]}}


def test_search_keeps_same_category_variants_and_deduplicates_only_uris():
    manifest = deepcopy(MANIFEST)
    manifest["assets"].append(deepcopy(manifest["assets"][0]))
    matches = catalog.search(manifest, "teapot")["matches"]
    assert [match["asset_uri"] for match in matches] == [BLUE, RED]
    assert [match["name"] for match in matches] == ["Blue teapot", "Red teapot"]
    assert matches[0]["description"] == "Low-poly blue teapot with a lid"
    assert matches[0]["size_metres"] == [1, 0.8]
    assert matches[1]["parent_asset_uri"] == BLUE


def test_name_description_and_exact_uri_find_the_requested_variant():
    assert catalog.search(MANIFEST, "Red teapot")["matches"][0]["asset_uri"] == RED
    assert catalog.search(MANIFEST, "without a handle")["matches"][0]["asset_uri"] == RED
    assert catalog.search(MANIFEST, BLUE)["matches"][0]["asset_uri"] == BLUE


def test_asset_search_does_not_match_a_wrong_category_label():
    asset = {**MANIFEST["assets"][0], "category": "tree.pine"}
    manifest = {"assets": [asset]}
    assert catalog.search(manifest, "pine tree")["matches"] == []
    assert catalog.search(manifest, "teapot")["matches"][0]["asset_uri"] == BLUE


@pytest.mark.parametrize("op", ["add", "replace"])
def test_advertised_uri_defines_category_without_snapping(op):
    valid, errors, snaps = validate_operations(
        [operation(RED, "seating.armchair", op)], ["prop.teapot", "furniture.armchair"], MANIFEST)
    assert not errors and not snaps
    assert valid[0]["params"]["asset_uri"] == RED
    assert valid[0]["params"]["category"] == "prop.teapot"


@pytest.mark.parametrize("assets", [[], MANIFEST["assets"]])
def test_missing_exact_uri_is_rejected_without_category_substitution(assets):
    unknown = "lib://generated/gpt_trellis2_image/" + "c" * 32
    valid, errors, snaps = validate_operations(
        [operation(unknown)], ["prop.teapot"], {"assets": assets})
    assert not valid and not snaps
    assert errors[0]["status"] == "error" and unknown in errors[0]["error"]


def test_old_manifest_preserves_uri_and_category_only_lookup():
    manifest = CatalogManifest.model_validate({"packs": [{"id": "old", "categories": ["tree.pine"]}]})
    assert manifest.assets == [] and "assets" not in manifest.model_dump()
    assert catalog.search(manifest.model_dump(), "pine")["matches"] == [
        {"category": "tree.pine", "size_metres": None}]
    valid, errors, snaps = validate_operations(
        [operation("lib://old/pine", "tree.pine")], ["tree.pine"], manifest.model_dump())
    assert len(valid) == 1 and not errors and not snaps
    assert CatalogManifest.model_validate({"assets": []}).model_dump()["assets"] == []


def test_exact_variants_survive_protocol_roundtrip_and_assets_only_inventory():
    manifest = CatalogManifest.model_validate(MANIFEST).model_dump()
    assert manifest["assets"][1]["parent_asset_uri"] == BLUE
    assert catalog.categories_from_manifest({"assets": manifest["assets"]}) == ["prop.teapot"]
    assert SceneObject(id="teapot_1", category="prop.teapot", source_asset_uri=BLUE).model_dump()["source_asset_uri"] == BLUE


def test_exact_variant_inventory_and_search_are_bounded():
    manifest = {"assets": [{**MANIFEST["assets"][0], "asset_uri": f"lib://test/{i}"} for i in range(70)]}
    inventory = catalog.search(manifest, "missing name")["inventory"]
    assert inventory["asset_count"] == 70 and inventory["assets_truncated"] is True
    assert len(inventory["assets"]) == 64
    matches = catalog.search(manifest, "teapot")
    assert len(matches["matches"]) == 12 and matches["truncated"] is True


def test_named_saved_variant_reuse_executes_in_module1_with_generation_disabled(monkeypatch):
    monkeypatch.setenv("MODULE_2", "0")
    h = Harness([tool("search_catalog", query="Red teapot")],
                [tool("add", **operation(RED)["params"])])
    h.session.catalog = CatalogManifest.model_validate(MANIFEST).model_dump()
    record = asyncio.run(h.planner.handle_utterance(
        h.session, "reuse_1", "Add the saved Red teapot", h.send, h.execute, module="catalog"))
    assert len(h.batches) == 1
    assert h.batches[0][0]["params"]["asset_uri"] == RED
    assert h.session.generation_offer is None and record["gen_requests"] == 0


def test_missing_exact_selection_never_dispatches_a_category_fallback():
    h = Harness([tool("add", **operation("lib://missing/teapot")["params"])])
    h.session.catalog = MANIFEST
    record = h.run("missing_1", module="catalog")
    assert not h.batches and h.session.generation_offer is None
    assert record["ops_dropped_invalid"] == 1


def test_revised_appearance_holds_replacement_for_approval_and_keeps_original():
    h = Harness([tool("replace", id="teapot_1", category="prop.teapot",
                      asset_uri="gen://low-poly green teapot with a lid")])
    h.session.catalog = MANIFEST
    h.session.scene["objects"] = [{"id": "teapot_1", "category": "prop.teapot", "asset_uri": BLUE}]
    h.run("revise_1", module="auto")
    assert not h.batches and h.session.scene["objects"][0]["asset_uri"] == BLUE
    assert h.session.generation_offer["tool_uses"][0].input["id"] == "teapot_1"
