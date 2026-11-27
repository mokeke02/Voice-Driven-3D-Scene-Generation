"""Warm the gen:// focus-object cache by hand (plan.md D3).

The cache is filled deliberately, once, either from meshes produced elsewhere or
from the gen_service running on a GPU box (gen_service/README.md).

    python tools/warm_cache.py add "small glowing crystal" path/to.glb
    python tools/warm_cache.py key "small glowing crystal"
    python tools/warm_cache.py gen "wooden lantern" "old stone well" --url http://lab-box:8766
    python tools/warm_cache.py gen @prompts.txt

`add` copies the GLB to agent/generated/<sha1>.glb and writes the normalized prompt to
<sha1>.txt, which is what the Unity side's fuzzy fallback matches against. Normalization
must stay identical to CachedFocusObjectGenerator.Normalize in
Assets/SceneGen/Scripts/Execution/CachedFocusObjectGenerator.cs.
"""

import argparse
import hashlib
import json
import shutil
import time
import urllib.request
from pathlib import Path

CACHE_DIR = Path(__file__).resolve().parents[1] / "generated"


def normalize(prompt: str) -> str:
    """Trim, lowercase, collapse whitespace runs.

    normalize("  Small   GLOWING crystal ") == "small glowing crystal"
    """
    return " ".join(prompt.split()).lower()


def key(prompt: str) -> str:
    """sha1 of the normalized prompt's UTF-8 bytes, lowercase hex."""
    return hashlib.sha1(normalize(prompt).encode("utf-8")).hexdigest()


def add(prompt: str, glb: Path) -> Path:
    if not glb.is_file():
        raise SystemExit(f"no such file: {glb}")
    CACHE_DIR.mkdir(parents=True, exist_ok=True)
    digest = key(prompt)
    target = CACHE_DIR / f"{digest}.glb"
    shutil.copyfile(glb, target)
    (CACHE_DIR / f"{digest}.txt").write_text(normalize(prompt), encoding="utf-8")
    return target


def gen(prompt: str, url: str) -> Path:
    """Ask the gen_service for a GLB and put it in the cache under the prompt key."""
    body = json.dumps({"prompt": prompt}).encode("utf-8")
    request = urllib.request.Request(
        url.rstrip("/") + "/generate", data=body, headers={"Content-Type": "application/json"}
    )
    started = time.time()
    with urllib.request.urlopen(request, timeout=600) as response:
        data = response.read()
    CACHE_DIR.mkdir(parents=True, exist_ok=True)
    digest = key(prompt)
    target = CACHE_DIR / f"{digest}.glb"
    target.write_bytes(data)
    (CACHE_DIR / f"{digest}.txt").write_text(normalize(prompt), encoding="utf-8")
    print(f"{prompt!r}: {len(data) // 1024} KB in {time.time() - started:.0f}s -> {target.name}")
    return target


def main() -> None:
    parser = argparse.ArgumentParser(description="Warm the gen:// focus-object cache.")
    sub = parser.add_subparsers(dest="command", required=True)
    add_cmd = sub.add_parser("add", help="copy a GLB into the cache under its prompt key")
    add_cmd.add_argument("prompt")
    add_cmd.add_argument("glb", type=Path)
    key_cmd = sub.add_parser("key", help="print the cache key for a prompt")
    key_cmd.add_argument("prompt")
    gen_cmd = sub.add_parser("gen", help="generate through the gen_service and cache the result")
    gen_cmd.add_argument("prompts", nargs="+", help="prompts, or @file with one prompt per line")
    gen_cmd.add_argument("--url", default="http://127.0.0.1:8766")

    args = parser.parse_args()
    if args.command == "add":
        print(add(args.prompt, args.glb))
    elif args.command == "key":
        print(key(args.prompt))
    else:
        prompts = []
        for item in args.prompts:
            if item.startswith("@"):
                prompts += [line.strip() for line in Path(item[1:]).read_text(encoding="utf-8").splitlines() if line.strip()]
            else:
                prompts.append(item)
        for prompt in prompts:
            gen(prompt, args.url)


if __name__ == "__main__":
    main()
