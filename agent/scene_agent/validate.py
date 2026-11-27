"""Agent-side operation validation (decision D1 guard, issue #18).

Every backend's proposed operations pass through validate_operations() before a
batch is dispatched to Unity. Invalid operations are dropped and reported back
to the model as synthetic error results through the existing corrective
machinery, so a malformed plan degrades into a correction round instead of an
exception. Near-miss categories are snapped to the closest known one (D2).

Unity remains the authority: everything checked here is checked there too.
"""

from __future__ import annotations

import os
import re

from . import catalog, online_library
from .tools import OPERATION_NAMES
from .protocol import CancelGenerationParams, Destination, PopulateParams, RemoveParams, SetEnvironmentParams
from pydantic import ValidationError

# Object ids are snake_case with a numeric suffix. Models occasionally emit markup
# or spacing inside one (a real example from the logs: "pine_2<span>"), which then
# fails as an unknown id on a later turn. Strip rather than reject: the intent is
# clear and a correction round would be wasted.
_ID_TAG = re.compile(r"<[^>]*>")
_ID_ALLOWED = re.compile(r"[^a-z0-9_]")

VALID_TIMES_OF_DAY = {"dawn", "day", "dusk", "night"}

_REQUIRED_PARAMS = {
    "add": ("id", "category"),
    "remove": (),
    "move": ("id",),
    "teleport": (),
    "rotate": ("id", "rotation_y"),
    "scale": ("id", "scale"),
    "replace": ("id", "category"),
    "cancel_generation": ("id",),
    "set_property": ("id", "key", "value"),
    "set_skybox": ("prompt",),
    "set_lighting": (),
    "set_environment": (),
    "populate": ("group_id", "items", "center"),
}

# Whole-parameter models; the first error message goes back to the planner.
_MODELS = {"remove": RemoveParams, "populate": PopulateParams, "set_environment": SetEnvironmentParams,
           "cancel_generation": CancelGenerationParams}


def _is_number(value) -> bool:
    return isinstance(value, (int, float)) and not isinstance(value, bool)


def _clean_id(value) -> str | None:
    """Lowercased id with anything outside [a-z0-9_] removed, or None if nothing survives."""
    if not isinstance(value, str):
        return None
    # Drop whole tags first, so "pine_2<span>" becomes "pine_2" and not "pine_2span".
    cleaned = _ID_ALLOWED.sub("", _ID_TAG.sub("", value.strip().lower()))
    return cleaned or None


def _invalid_reason(op: str, params: dict) -> str | None:
    """One human-readable reason this operation is invalid, or None."""
    if op in ("add", "move", "teleport"):
        try:
            Destination.model_validate({key: params[key] for key in ("position", "destination") if key in params})
        except ValidationError:
            return f"invalid params: {op} needs exactly one finite [x, y, z] position or destination='point'"
    for field in _REQUIRED_PARAMS[op]:
        if field not in params or params[field] is None:
            return f"invalid params: missing {field}"
    if op in ("add", "replace") and not isinstance(params["category"], str):
        return "invalid params: category must be a string"
    if params.get("asset_uri") is not None and not isinstance(params["asset_uri"], str):
        return "invalid params: asset_uri must be a string"
    if op in _MODELS:
        try:
            _MODELS[op].model_validate(params)
        except ValidationError as error:
            detail = error.errors()[0]
            where = ".".join(str(part) for part in detail.get("loc", ()))
            message = detail.get("msg", "invalid value").replace("Value error, ", "")
            return f"invalid params: {op} {where}: {message}" if where else f"invalid params: {message}"

    position = params.get("position")
    if position is not None:
        if not (isinstance(position, list) and len(position) == 3
                and all(_is_number(v) for v in position)):
            return "invalid params: position must be [x, y, z] numbers"

    if params.get("height") is not None and (not _is_number(params["height"]) or not 0.05 <= params["height"] <= 40):
        return "invalid height: use 0.05 to 40 metres"

    if "scale" in params and params["scale"] is not None:
        if not _is_number(params["scale"]) or params["scale"] <= 0:
            return "invalid scale"

    if "rotation_y" in params and params["rotation_y"] is not None:
        if not _is_number(params["rotation_y"]):
            return "invalid params: rotation_y must be a number"

    if op == "set_lighting":
        time_of_day = params.get("time_of_day")
        intensity = params.get("intensity")
        if time_of_day is None and intensity is None:
            return "invalid params: set_lighting needs time_of_day or intensity"
        if time_of_day is not None and time_of_day not in VALID_TIMES_OF_DAY:
            return f"invalid time_of_day '{time_of_day}'"
        if intensity is not None and (not _is_number(intensity)
                                      or not 0 <= intensity <= 1.5):
            return "invalid intensity"

    return None


def module_2_enabled() -> bool:
    """MODULE_2=0, off, false or no disables gen:// generation for the session;
    unset or anything else means on. Off is a personal .env setting for
    testing Module 1 alone, never the shipped default."""
    return os.environ.get("MODULE_2", "1").strip().lower() not in ("0", "off", "false", "no")


def _matches_category(requested: str, categories: list[str]) -> bool:
    return any(requested == category or requested.startswith(category + ".") or
               category.startswith(requested + ".") for category in categories)


def _check_populate_items(params: dict, categories: list[str], manifest: dict | None,
                          op_id: str, snaps: list[dict], online_ids: set[str] | None) -> str | None:
    """Exact lib:// items must be advertised; near-miss categories snap like add."""
    advertised = ({asset["asset_uri"]: asset for asset in catalog.assets_from_manifest(manifest)}
                  if manifest is not None and "assets" in manifest else None)
    for item in params["items"]:
        asset_uri = item.get("asset_uri")
        if asset_uri and asset_uri.startswith(online_library.URI_PREFIX):
            if asset_uri[len(online_library.URI_PREFIX):] not in (online_ids or set()):
                return "Use a Poly Pizza asset returned by search_online_library in this conversation."
            continue
        if asset_uri is not None and advertised is not None:
            if asset_uri not in advertised:
                return f"unknown library asset '{asset_uri}'; choose an advertised asset URI"
            item["category"] = advertised[asset_uri]["category"]
            continue
        requested = item["category"]
        if (manifest is not None or categories) and not _matches_category(requested, categories):
            resolved, snap_score = catalog.snap_category(requested, categories)
            if resolved is None or snap_score < catalog.SNAP_THRESHOLD:
                return f"unknown category '{requested}' in populate; choose a saved category or search Poly Pizza"
            item["category"] = resolved
            snaps.append({"op_id": op_id, "category_requested": requested,
                          "category_resolved": resolved, "score": round(snap_score, 3)})
    return None


def validate_operations(
    operations: list[dict], categories: list[str], manifest: dict | None = None,
    online_ids: set[str] | None = None,
) -> tuple[list[dict], list[dict], list[dict]]:
    """Splits a planned batch into (valid_ops, synthetic_error_results, snaps).

    valid_ops go to Unity. synthetic_error_results are per-dropped-operation
    result dicts in the execution_result shape, merged into the tool results the
    model sees. snaps record category rewrites for telemetry:
    {"op_id", "category_requested", "category_resolved", "score"}.
    """
    valid_ops: list[dict] = []
    synthetic: list[dict] = []
    snaps: list[dict] = []
    exact_inventory = manifest is not None and "assets" in manifest

    for operation in operations:
        op = operation.get("op")
        params = operation.get("params")
        op_id = operation.get("op_id", "")

        if op not in OPERATION_NAMES:
            synthetic.append({"op_id": op_id, "status": "error", "error": f"unknown op '{op}'"})
            continue
        if not isinstance(params, dict):
            synthetic.append({"op_id": op_id, "status": "error", "error": "invalid params"})
            continue

        # Repair the id before validating, so a stray tag does not cost a round.
        for key in ("id", "group_id"):
            if key in params:
                cleaned = _clean_id(params[key])
                if cleaned is not None and cleaned != params[key]:
                    params[key] = cleaned

        reason = _invalid_reason(op, params)
        if reason is not None:
            synthetic.append({"op_id": op_id, "status": "error", "error": reason})
            continue

        # Module 2 off: a gen:// request becomes a plain catalog add or replace.
        if not module_2_enabled() and str(params.get("asset_uri") or "").startswith("gen://"):
            del params["asset_uri"]

        if op == "populate":
            reason = _check_populate_items(params, categories, manifest, op_id, snaps, online_ids)
            if reason is not None:
                synthetic.append({"op_id": op_id, "status": "error", "error": reason})
                continue
            valid_ops.append(operation)
            continue

        # Category snapping (D2): only for catalog-resolved adds and replaces,
        # never for gen:// requests, and only when a manifest was received.
        requested = params.get("category")
        asset_uri = params.get("asset_uri") or ""
        if op in ("add", "replace") and asset_uri.startswith(online_library.URI_PREFIX):
            # Only ids from this connection's search results: a guessed id would
            # download an unrelated model.
            if asset_uri[len(online_library.URI_PREFIX):] not in (online_ids or set()):
                synthetic.append({"op_id": op_id, "status": "error",
                                  "error": "Use an online://polypizza asset_uri returned by search_online_library in this conversation."})
                continue
            valid_ops.append(operation)
            continue
        if op in ("add", "replace") and asset_uri.startswith("lib://"):
            if exact_inventory:
                asset = next((asset for asset in catalog.assets_from_manifest(manifest)
                              if asset["asset_uri"] == asset_uri), None)
                if asset is None:
                    synthetic.append({"op_id": op_id, "status": "error",
                                      "error": f"unknown library asset '{asset_uri}'; choose an advertised asset URI"})
                    continue
                # An exact asset defines its category. Do not snap the variant
                # to another asset because a model supplied a near-miss label.
                params["category"] = asset["category"]
            valid_ops.append(operation)
            continue
        if op in ("add", "replace") and exact_inventory and not asset_uri.startswith("gen://"):
            synthetic.append({"op_id": op_id, "status": "error",
                              "error": "Choose an exact saved asset_uri by name or description. "
                                       "Search Poly Pizza if no saved model fits the request."})
            continue
        if (op in ("add", "replace") and (manifest is not None or categories) and not _matches_category(requested, categories)
                and not asset_uri.startswith("gen://")):
            resolved, snap_score = catalog.snap_category(requested, categories)
            if resolved is not None and snap_score >= catalog.SNAP_THRESHOLD:
                params["category"] = resolved
                snaps.append({
                    "op_id": op_id,
                    "category_requested": requested,
                    "category_resolved": resolved,
                    "score": round(snap_score, 3),
                })
            elif manifest is not None:
                synthetic.append({"op_id": op_id, "status": "error",
                                  "error": f"No saved asset matches '{requested}'. Search Poly Pizza if available."})
                continue

        valid_ops.append(operation)

    return valid_ops, synthetic, snaps
