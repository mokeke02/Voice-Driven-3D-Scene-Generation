"""Pins the gen:// cache key rule shared by warm_cache.py and the Unity generator.

The two implementations are independent, so the normalization test vector is written
out here and repeated verbatim in the C# doc comment. If this file changes, the comment
in Assets/SceneGen/Scripts/Execution/CachedFocusObjectGenerator.cs changes with it.

Run directly (no dependency needed) or via pytest:
    python tests/test_cache_key.py
"""

import hashlib
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))

from warm_cache import key, normalize  # noqa: E402

VECTOR = "  Small   GLOWING crystal "
NORMALIZED = "small glowing crystal"


def test_normalize_trims_lowercases_and_collapses():
    assert normalize(VECTOR) == NORMALIZED


def test_normalize_is_idempotent():
    assert normalize(NORMALIZED) == NORMALIZED


def test_key_is_sha1_of_the_normalized_utf8_bytes():
    assert key(VECTOR) == hashlib.sha1(NORMALIZED.encode("utf-8")).hexdigest()
    assert key(VECTOR) == key(NORMALIZED)
    assert len(key(VECTOR)) == 40


def test_different_prompts_get_different_keys():
    assert key("small glowing crystal") != key("large glowing crystal")


if __name__ == "__main__":
    test_normalize_trims_lowercases_and_collapses()
    test_normalize_is_idempotent()
    test_key_is_sha1_of_the_normalized_utf8_bytes()
    test_different_prompts_get_different_keys()
    print("cache key ok")
