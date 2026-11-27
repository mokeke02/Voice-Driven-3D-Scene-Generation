"""MODULE_2 switch: off turns a gen:// add into a plain catalog add."""

from scene_agent import planner, validate


def _gen_add():
    return [{"op_id": "o1", "op": "add", "params": {
        "id": "crystal_1", "category": "prop.crystal", "position": [0, 0, 3],
        "asset_uri": "gen://small glowing crystal"}}]


def test_unset_means_on(monkeypatch):
    monkeypatch.delenv("MODULE_2", raising=False)
    valid, _, _ = validate.validate_operations(_gen_add(), [])
    assert valid[0]["params"]["asset_uri"] == "gen://small glowing crystal"
    assert "Object generation is disabled" not in planner.load_system_prompt("storytelling")


def test_off_strips_gen_uri(monkeypatch):
    for value in ("0", "off", "false", "no", " OFF "):
        monkeypatch.setenv("MODULE_2", value)
        valid, synthetic, _ = validate.validate_operations(_gen_add(), [])
        assert "asset_uri" not in valid[0]["params"], value
        assert valid[0]["params"]["category"] == "prop.crystal"
        assert synthetic == []
    assert "never use gen://" in planner.load_system_prompt("storytelling")


def test_other_values_mean_on(monkeypatch):
    monkeypatch.setenv("MODULE_2", "")
    assert validate.module_2_enabled()
    monkeypatch.setenv("MODULE_2", "yes")
    assert validate.module_2_enabled()
