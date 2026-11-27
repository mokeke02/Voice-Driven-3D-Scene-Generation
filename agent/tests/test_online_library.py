"""Poly Pizza tier against a fake API: filtering, download, errors and planner use."""

import asyncio
import base64
import json

import httpx
import pytest
from fastapi.testclient import TestClient

from scene_agent import online_library
from scene_agent.main import app
from scene_agent.validate import validate_operations
from test_generation_handoff import Harness, tool

GLB = b"glTF" + b"\x02\x00\x00\x00" + b"\x00" * 64


def model(id, title, licence="CC0 1.0", tris=800, download=True, creator="Quaternius"):
    raw = {"ID": id, "Title": title, "Description": "A " + title.lower(), "Creator": {"Username": creator},
           "Licence": licence, "Tri Count": tris, "Tags": ["test"], "Category": "Objects",
           "Attribution": f'"{title}" by {creator}, https://poly.pizza/m/{id}. Licence at https://creativecommons.org/licenses/by/3.0'}
    if download:
        raw["Download"] = f"https://static.example/{id}.glb"
    return raw


SEARCH = [
    model("tele1", "Telescope"),
    model("tele2", "Brass telescope", licence="Creative Commons Attribution", creator="Poly by Google"),
    model("tele3", "Telescope NC", licence="CC BY-NC 4.0"),
    model("tele4", "Huge telescope", tris=90000),
    model("tele5", "Telescope without file", download=False),
]


@pytest.fixture
def fake_api(monkeypatch):
    seen = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        if request.url.host == "static.example":
            return httpx.Response(200, content=GLB)
        if request.url.path.endswith("/search/telescope"):
            return httpx.Response(200, json={"total": 5, "results": SEARCH})
        if request.url.path.endswith("/search/limited"):
            return httpx.Response(429, json={"error": "too many"})
        if request.url.path.endswith("/model/tele1"):
            return httpx.Response(200, json=SEARCH[0])
        if request.url.path.endswith("/model/tele3"):
            return httpx.Response(200, json=SEARCH[2])
        return httpx.Response(404, json={"error": "missing"})

    monkeypatch.setenv("POLY_PIZZA_API_KEY", "test-key")
    monkeypatch.delenv("ONLINE_LIBRARY", raising=False)
    monkeypatch.setattr(online_library, "transport", httpx.MockTransport(handler))
    return seen


def test_search_keeps_only_usable_models_and_hides_download_links(fake_api):
    result = asyncio.run(online_library.search("telescope"))
    assert result["available"] is True
    assert [m["id"] for m in result["results"]] == ["tele1", "tele2"]
    assert result["results"][0]["asset_uri"] == "online://polypizza/tele1"
    assert result["results"][1]["license"] == "CC-BY" and result["results"][1]["creator"] == "Poly by Google"
    assert result["results"][1]["attribution"].startswith('"Brass telescope" by Poly by Google')
    assert result["results"][1]["license_url"] == "https://creativecommons.org/licenses/by/3.0"
    assert all("download" not in m for m in result["results"])
    assert fake_api[0].headers["x-auth-token"] == "test-key"


def test_rate_limit_and_missing_key_are_reported_not_raised(fake_api, monkeypatch):
    limited = asyncio.run(online_library.search("limited"))
    assert limited["available"] is False and "rate limit" in limited["message"]
    monkeypatch.delenv("POLY_PIZZA_API_KEY")
    assert asyncio.run(online_library.search("telescope"))["available"] is False
    monkeypatch.setenv("POLY_PIZZA_API_KEY", "test-key")
    monkeypatch.setenv("ONLINE_LIBRARY", "0")
    assert asyncio.run(online_library.search("telescope"))["available"] is False


def test_fetch_downloads_glb_without_sending_the_key_to_the_file_host(fake_api):
    fetched = asyncio.run(online_library.fetch("tele1"))
    assert fetched["glb"] == GLB and fetched["license"] == "CC0"
    file_request = next(r for r in fake_api if r.url.host == "static.example")
    assert "x-auth-token" not in file_request.headers


def test_download_endpoint_returns_metadata_and_base64(fake_api):
    client = TestClient(app)
    response = client.get("/online/polypizza/tele1")
    assert response.status_code == 200
    body = response.json()
    assert base64.b64decode(body["glb_base64"]) == GLB
    assert body["source_url"] == "https://poly.pizza/m/tele1" and "download" not in body
    assert client.get("/online/polypizza/tele3").status_code == 422, "non-commercial licence is refused"
    assert client.get("/online/polypizza/nothing").status_code == 404
    assert client.get("/online/polypizza/bad id!").status_code in (400, 404)


def test_online_uri_must_come_from_this_conversations_search():
    op = {"op_id": "b1_0", "op": "add", "params": {"id": "telescope_1", "category": "prop.telescope",
                                                     "asset_uri": "online://polypizza/tele1", "height": 1.4,
                                                     "position": [0, 0, 3]}}
    valid, synthetic, _ = validate_operations([dict(op, params=dict(op["params"]))], ["tree.pine"], None, set())
    assert not valid and "search_online_library" in synthetic[0]["error"]
    valid, synthetic, _ = validate_operations([dict(op, params=dict(op["params"]))], ["tree.pine"], None, {"tele1"})
    assert valid and valid[0]["params"]["category"] == "prop.telescope", "online categories are not snapped"
    bad = dict(op, params=dict(op["params"], height=90))
    assert "invalid height" in validate_operations([bad], ["tree.pine"], None, {"tele1"})[1][0]["error"]


def test_planner_searches_online_then_adds_the_result(fake_api):
    h = Harness([tool("add", id="telescope_1", category="prop.telescope", position=[0, 0, 3])],
                [tool("search_online_library", query="telescope")],
                [tool("add", id="telescope_1", category="prop.telescope", asset_uri="online://polypizza/tele1",
                      height=1.4, position=[0, 0, 3])])
    h.session.catalog = {"assets": [{"asset_uri": "lib://generated/model/teapot", "name": "Teapot",
                                    "description": "Red ceramic teapot", "category": "prop.telescope"}]}
    record = h.run("u_1", module="auto")
    assert record["ops_dropped_invalid"] == 1
    assert h.session.online_ids == {"tele1", "tele2"}
    assert len(h.batches) == 1
    assert h.batches[0][0]["params"]["asset_uri"] == "online://polypizza/tele1"
    assert record["online_searches"][0]["matches"] == ["Telescope", "Brass telescope"]
    assert "generation_offer" not in h.sent[-1]


def test_explicit_generate_requests_never_use_online_models(fake_api):
    h = Harness([tool("add", id="telescope_1", category="prop.telescope", asset_uri="online://polypizza/tele1",
                      height=1.4, position=[0, 0, 3])])
    h.session.online_ids = {"tele1"}
    h.run("u_1", module="generate")
    assert h.batches == []


def test_turn_prompt_puts_the_online_search_before_generation(fake_api, monkeypatch):
    from scene_agent.planner import _initial_prompt
    prompt = _initial_prompt({"objects": []}, "a red vintage bicycle", "", "auto")
    assert prompt.index("search_online_library") < prompt.index("propose add or replace with gen://")
    monkeypatch.delenv("POLY_PIZZA_API_KEY")
    assert "search_online_library" not in _initial_prompt({"objects": []}, "a bicycle", "", "auto")


def test_generation_offer_waits_for_one_online_search(fake_api):
    h = Harness([tool("add", id="scope_1", category="prop.telescope", asset_uri="gen://brass telescope", position=[0, 0, 3])],
                [tool("search_online_library", query="telescope")],
                [tool("add", id="scope_1", category="prop.telescope", asset_uri="online://polypizza/tele1", height=1.4, position=[0, 0, 3])])
    h.session.catalog = {"packs": [{"id": "nature", "categories": ["tree.pine"]}]}
    h.run("u_1", module="auto")
    assert [op["params"]["asset_uri"] for op in h.batches[0]] == ["online://polypizza/tele1"]
    assert "generation_offer" not in h.sent[-1]


def test_offer_follows_when_the_online_search_has_nothing(fake_api):
    gen = tool("add", id="bike_1", category="prop.bicycle", asset_uri="gen://red vintage bicycle", position=[0, 0, 3])
    h = Harness([gen], [tool("search_online_library", query="limited")], [gen])
    h.session.catalog = {"packs": [{"id": "nature", "categories": ["tree.pine"]}]}
    h.run("u_1", module="auto")
    assert h.sent[-1]["generation_offer"]["description"] == "red vintage bicycle"


def test_without_online_library_the_offer_is_immediate(monkeypatch):
    monkeypatch.delenv("POLY_PIZZA_API_KEY", raising=False)
    h = Harness([tool("add", id="bike_1", category="prop.bicycle", asset_uri="gen://red vintage bicycle", position=[0, 0, 3])])
    h.session.catalog = {"packs": [{"id": "nature", "categories": ["tree.pine"]}]}
    h.run("u_1", module="auto")
    assert h.sent[-1]["generation_offer"]["description"] == "red vintage bicycle"


def test_each_missing_object_gets_its_own_online_check(fake_api):
    scope = tool("add", id="scope_1", category="prop.telescope", asset_uri="gen://brass telescope", position=[0, 0, 3])
    piano = tool("add", id="piano_1", category="prop.piano", asset_uri="gen://grand piano", position=[2, 0, 3])
    h = Harness([scope], [tool("search_online_library", query="telescope")],
                [tool("add", id="scope_1", category="prop.telescope", asset_uri="online://polypizza/tele1", height=1.4, position=[0, 0, 3]), piano],
                [tool("search_online_library", query="limited")], [piano])
    h.session.catalog = {"packs": [{"id": "nature", "categories": ["tree.pine"]}]}
    h.run("u_1", module="auto")
    assert h.batches[0][0]["params"]["asset_uri"] == "online://polypizza/tele1"
    assert h.sent[-1]["generation_offer"]["description"] == "grand piano"


def test_kept_models_lead_the_bounded_inventory():
    from scene_agent.catalog import _inventory
    assets = [{"asset_uri": f"lib://nature/rock_{i}", "category": f"rock.kind{i}"} for i in range(200)]
    assets.append({"asset_uri": "lib://online/polypizza/abc", "category": "prop.instrument", "name": "Piano"})
    manifest = {"packs": [{"id": "nature", "categories": [a["category"] for a in assets[:-1]]},
                          {"id": "online", "categories": ["prop.instrument"]}], "assets": assets}
    inventory = _inventory(manifest)
    assert inventory["categories"][0] == "prop.instrument"
    assert inventory["assets"][0]["asset_uri"] == "lib://online/polypizza/abc"
