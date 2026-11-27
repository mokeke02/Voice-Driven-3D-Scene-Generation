import pytest


@pytest.fixture(autouse=True)
def no_online_library_by_default(monkeypatch):
    """Tests never reach Poly Pizza; online-library tests set a fake key and transport."""
    monkeypatch.delenv("POLY_PIZZA_API_KEY", raising=False)
