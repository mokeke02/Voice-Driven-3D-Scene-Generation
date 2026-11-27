"""Prepare the selected mesh pipeline and encoder without CUDA or SANA inference."""
import argparse
import json
import os
from pathlib import Path
import sys


MODEL_REPOS = {"trellis1": "microsoft/TRELLIS-image-large", "trellis2": "microsoft/TRELLIS.2-4B"}
DINO_V3 = "facebook/dinov3-vitl16-pretrain-lvd1689m"


def checkpoint_location(repository, value):
    if value.startswith("ckpts/"):
        return repository, value
    parts = value.split("/")
    return "/".join(parts[:2]), "/".join(parts[2:])


def checkpoint_files(config, repository, all_resolutions=False):
    for name, value in config["args"]["models"].items():
        if name.endswith("_1024") and not all_resolutions:
            continue
        repo, stem = checkpoint_location(repository, value)
        for suffix in (".json", ".safetensors"):
            yield repo, stem + suffix


def cached_hub_file(repository, filename):
    from huggingface_hub import try_to_load_from_cache

    cached = try_to_load_from_cache(repository, filename)
    if not isinstance(cached, str) or not Path(cached).is_file() or not Path(cached).stat().st_size:
        raise FileNotFoundError(f"{repository}/{filename}")
    return cached


def cached_checkpoint(repository, value):
    repo, stem = checkpoint_location(repository, value)
    cached_hub_file(repo, stem + ".safetensors")
    return cached_hub_file(repo, stem + ".json").removesuffix(".json")


def prepare_encoder(config, model, check_only, download):
    if model == "trellis2":
        for filename in ("config.json", "model.safetensors"):
            download(DINO_V3, filename, local_files_only=check_only)
        return
    # TRELLIS 1 uses Torch Hub, so its encoder cache is separate from HF_HOME.
    import torch
    encoder = config["args"]["image_cond_model"]
    hub = Path(torch.hub.get_dir())
    # DINOv2's *_reg entry points use four register tokens in the file name.
    checkpoint = encoder.removesuffix("_reg") + "_reg4" if encoder.endswith("_reg") else encoder
    files = (hub / "facebookresearch_dinov2_main/hubconf.py",
             hub / "checkpoints" / (checkpoint + "_pretrain.pth"))
    if all(path.is_file() and path.stat().st_size for path in files):
        return
    if check_only:
        raise FileNotFoundError("DINOv2 not cached")
    # This loads the encoder on CPU to fill Torch Hub's own cache. No image is
    # generated, and no mesh pipeline or GPU allocation is needed.
    torch.hub.load("facebookresearch/dinov2", encoder, pretrained=True, trust_repo=True)


def prepare(model, *, check_only, all_resolutions=False):
    from huggingface_hub import hf_hub_download

    def resolve(repository, filename, *, local_files_only):
        try:
            return cached_hub_file(repository, filename)
        except FileNotFoundError:
            if local_files_only:
                raise
        print(repository + "/" + filename, flush=True)
        path = hf_hub_download(repository, filename)
        if not Path(path).stat().st_size:
            raise OSError(f"Empty cached file: {filename}")
        return path

    repository = MODEL_REPOS[model]
    if model == "trellis2":
        resolve(DINO_V3, "config.json", local_files_only=check_only)
    config = json.loads(Path(resolve(repository, "pipeline.json", local_files_only=check_only)).read_text())
    for repo, filename in checkpoint_files(config, repository, all_resolutions):
        resolve(repo, filename, local_files_only=check_only)
    prepare_encoder(config, model, check_only, resolve)
    path = Path(os.environ.get("U2NET_HOME", Path.home() / ".u2net")) / "u2net.onnx"
    if not path.is_file() or not path.stat().st_size:
        if check_only:
            raise FileNotFoundError("U2Net not cached")
        import rembg
        rembg.new_session("u2net", providers=["CPUExecutionProvider"])


def model_downloaded(model, resolution=512):
    try:
        prepare(model, check_only=True, all_resolutions=resolution > 512)
        return True
    except (OSError, ValueError):
        return False


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check-only", action="store_true")
    parser.add_argument("--model", choices=("trellis1", "trellis2"), default="trellis2")
    parser.add_argument("--all-resolutions", action="store_true", help="Include both TRELLIS 2 cascade modes")
    args = parser.parse_args()
    if args.all_resolutions and args.model != "trellis2":
        parser.error("--all-resolutions requires TRELLIS 2")
    try:
        prepare(args.model, check_only=args.check_only, all_resolutions=args.all_resolutions)
        print(args.model + " mesh, encoder and U2Net files ready. SANA loads only on an explicit image request.", flush=True)
        return 0
    except Exception as error:
        print("Model preparation failed: " + type(error).__name__ + ".", file=sys.stderr)
        if args.check_only:
            print("Cache is incomplete. Run setup for the selected model or copy its complete cache.", file=sys.stderr)
        else:
            print("Check network access and free disk space.", file=sys.stderr)
        if args.model == "trellis2":
            print("For TRELLIS 2, HF_TOKEN must have approved access to "
                  "https://huggingface.co/facebook/dinov3-vitl16-pretrain-lvd1689m . "
                  "Do not request BRIA access; this service uses U2Net.", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
