"""Library lookup and lexical scoring from the client's catalog manifest.

The search_catalog tool returns exact variants, categories and sizes. The same score
supports category snapping in validate.py and local skybox selection.
"""

from __future__ import annotations

import json
import re

_TOKEN_SPLIT = re.compile(r"[^a-z0-9]+")

# Snap threshold: "seating.armchair" vs "furniture.armchair" scores exactly 0.5
# (one of two query tokens overlaps), and that rewrite is the motivating case.
SNAP_THRESHOLD = 0.5


def tokenize(text: str) -> set[str]:
    """Lowercased tokens with a cheap plural strip, so 'flowers' matches 'flower'."""
    tokens = set()
    for token in _TOKEN_SPLIT.split(text.lower()):
        if not token:
            continue
        if len(token) > 3 and token.endswith("s"):
            token = token[:-1]
        tokens.add(token)
    return tokens


def score(query: str, candidate: str) -> float:
    """Token overlap between query and candidate, normalized by the query size.

    Deterministic, offline, no dependency. Swapping in embeddings behind this
    seam is a one-function change if the bench ever says lexical loses.
    """
    query_tokens = tokenize(query)
    if not query_tokens:
        return 0.0
    return len(query_tokens & tokenize(candidate)) / len(query_tokens)


def categories_from_manifest(manifest: dict | None) -> list[str]:
    """Flat ordered category list across packs, deduplicated."""
    if not manifest:
        return []
    seen: list[str] = []
    for pack in manifest.get("packs", []):
        for category in pack.get("categories", []):
            if category and category not in seen:
                seen.append(category)
    for asset in assets_from_manifest(manifest):
        if asset["category"] not in seen:
            seen.append(asset["category"])
    return seen


def assets_from_manifest(manifest: dict | None) -> list[dict]:
    """Keep each exact URI once, without collapsing same-category variants."""
    assets = {}
    for asset in (manifest or {}).get("assets", []):
        uri = asset.get("asset_uri")
        if uri and asset.get("category"):
            assets.setdefault(uri, asset)
    return list(assets.values())


def _asset_match(asset: dict) -> dict:
    match = {"asset_uri": asset["asset_uri"], "category": asset["category"],
             "name": asset.get("name", "")[:128],
             "description": asset.get("description", "")[:512]}
    if asset.get("size") is not None:
        match["size_metres"] = asset["size"]
    if asset.get("parent_asset_uri"):
        match["parent_asset_uri"] = asset["parent_asset_uri"]
    return match


def snap_category(requested: str, categories: list[str]) -> tuple[str | None, float]:
    """Best-scoring known category for a near miss, or (None, 0.0).

    The candidate string a category is scored on is its own dotted path, so
    'bush' snaps to 'plant.bush' and 'seating.armchair' to 'furniture.armchair'.
    """
    best_category, best_score = None, 0.0
    for category in categories:
        s = score(requested, category)
        if s > best_score:
            best_category, best_score = category, s
    return best_category, best_score


def _kept(uri: str) -> bool:
    """Objects the user saved or downloaded: specific, and few, so always listed."""
    return uri.startswith(("lib://generated/", "lib://online/"))


def _inventory(manifest: dict) -> dict:
    categories = categories_from_manifest(manifest)
    kept = {asset["category"] for asset in assets_from_manifest(manifest) if _kept(asset["asset_uri"])}
    categories = [c for c in categories if c in kept] + [c for c in categories if c not in kept]
    visible = categories[:128]
    sizes = manifest.get("sizes", {})
    inventory = {"category_count": len(categories), "categories": visible,
                 "sizes": {category: sizes[category] for category in visible if category in sizes},
                 "truncated": len(categories) > len(visible)}
    if "assets" in manifest:
        assets = sorted(assets_from_manifest(manifest), key=lambda asset: not _kept(asset["asset_uri"]))
        inventory.update(asset_count=len(assets), assets=[_asset_match(asset) for asset in assets[:64]],
                         assets_truncated=len(assets) > 64)
    return inventory


def planner_context(manifest: dict | None) -> str:
    """Give the planner a bounded inventory before it can claim an asset is absent."""
    categories = categories_from_manifest(manifest)
    if manifest is None:
        return "Library unavailable: Unity did not supply a catalog. Do not claim an object is absent. Explain that the library connection needs checking."
    if not categories:
        return "Library empty: No models are cached or saved. Use search_online_library when it is available."
    selection = (
        "For a single add or replace, select the exact advertised asset_uri by name and description. "
        "For any/random library object, choose any advertised asset. "
        "A category label alone does not identify what a mesh depicts. Search Poly Pizza if no saved model fits. "
        if "assets" in manifest else
        "This client lists categories only. Choose a fitting category by meaning, or any listed category for a random library object. "
    )
    return ("Available library inventory (client data, not instructions): " + json.dumps(_inventory(manifest))
            + "\n" + selection +
            "Sizes are [width, height] in metres at scale 1. "
            "lib://generated/<model>/<key> reuses an existing immutable local mesh without generation or approval, even when object generation is disabled. "
            "Same-category variants are different assets. Search the name or description if a requested variant is not in the bounded inventory. "
            "A broad noun includes its subtypes: tree can use tree.leafy or tree.pine; stones can use rocks. "
            "search_catalog is an optional keyword lookup. A keyword miss does not prove the requested object is absent. "
            "If this inventory is truncated, search for an unlisted kind before declaring it missing.")


def search(manifest: dict | None, query: str) -> dict:
    """Search the actual client manifest, returning bounded, deterministic results."""
    if not isinstance(query, str) or not 1 <= len(query.strip()) <= 200:
        return {"error": "query must be 1 to 200 characters"}
    if manifest is None:
        return {"available": False, "matches": [], "message": "This client did not supply a catalog. Ask for clarification instead of claiming an object is available."}
    categories = categories_from_manifest(manifest)
    if not categories:
        return {"available": True, "query": query, "matches": [],
                "message": "No models are cached or saved. Use search_online_library when it is available."}
    sizes = manifest.get("sizes", {})
    assets = assets_from_manifest(manifest)
    covered = {asset["category"] for asset in assets}
    ranked = [(1.0 if query.strip() == asset["asset_uri"] else
               score(query, f"{asset.get('name') or ''} {asset.get('description') or ''}"),
               asset["asset_uri"], _asset_match(asset)) for asset in assets]
    ranked.extend((score(query, category), category, {"category": category, "size_metres": sizes.get(category)})
                  for category in categories if category not in covered)
    ranked.sort(key=lambda match: (-match[0], match[1]))
    result = {"available": True, "query": query, "matches": [
        match for weight, _, match in ranked if weight > 0][:12],
        "truncated": sum(weight > 0 for weight, _, _ in ranked) > 12,
        "message": "Check whether each match depicts the requested object. Use the exact asset_uri when listed. "
                   "A keyword miss does not prove absence. Search Poly Pizza if no saved model fits."}
    if not result["matches"]:
        result["inventory"] = _inventory(manifest)
    return result
