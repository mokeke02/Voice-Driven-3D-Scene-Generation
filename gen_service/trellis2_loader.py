"""Load TRELLIS 2 with the same open background remover used by TRELLIS 1."""
import json
import ctypes
import gc
import sys
import tempfile
from pathlib import Path


def release_cpu_memory():
    gc.collect()
    if sys.platform.startswith("linux"):
        ctypes.CDLL(None).malloc_trim(0)


def trim_after_transfer(model):
    if sys.platform.startswith("linux"):
        # The next GPU-to-CPU transfer needs room for another copy of the model.
        original_to = model.to

        def transfer(*args, **kwargs):
            result = original_to(*args, **kwargs)
            release_cpu_memory()
            return result

        model.to = transfer


class U2NetBackground:
    def __init__(self):
        import rembg
        self.session = rembg.new_session("u2net", providers=["CPUExecutionProvider"])

    def __call__(self, image):
        import rembg
        return rembg.remove(image, session=self.session)

    def to(self, device):
        return self

    def cpu(self):
        return self


def load_trellis2():
    from prepare_models import DINO_V3, MODEL_REPOS, cached_checkpoint, cached_hub_file
    from trellis2.pipelines import Trellis2ImageTo3DPipeline, rembg
    model = MODEL_REPOS["trellis2"]
    config = json.loads(Path(cached_hub_file(model, "pipeline.json")).read_text())
    # The upstream default uses separately gated BRIA weights. Reuse our U2Net
    # cutout instead; DINOv3 and all TRELLIS 2 weights remain unchanged.
    config["args"]["rembg_model"] = {"name": "U2NetBackground", "args": {}}
    config["args"]["image_cond_model"]["args"]["model_name"] = str(Path(cached_hub_file(DINO_V3, "config.json")).parent)
    config["args"]["default_pipeline_type"] = "512"
    checkpoints = config["args"]["models"]
    config["args"]["models"] = {name: cached_checkpoint(model, path)
                                for name, path in checkpoints.items() if not name.endswith("_1024")}
    rembg.U2NetBackground = U2NetBackground
    with tempfile.TemporaryDirectory(prefix="trellis2-config-") as directory:
        Path(directory, "pipeline.json").write_text(json.dumps(config))
        pipeline = Trellis2ImageTo3DPipeline.from_pretrained(directory)
    encoder = pipeline.image_cond_model.model
    # Transformers 5 moved the unchanged layer stack into a nested encoder.
    if not hasattr(encoder, "layer"):
        encoder.layer = encoder.model.layer
    pipeline.resolution_checkpoints = checkpoints
    for component in [*pipeline.models.values(), pipeline.image_cond_model]:
        trim_after_transfer(component)
    return pipeline


def prepare_trellis2_resolution(pipeline, resolution):
    from prepare_models import MODEL_REPOS, cached_checkpoint
    from trellis2 import models

    # Both cascades use the 512 shape flow and the 1024 shape and texture flows.
    # Keep only the flows used by the current mode to reduce host RAM use.
    low = ("tex_slat_flow_model_512",)
    high = ("shape_slat_flow_model_1024", "tex_slat_flow_model_1024")
    needed, unused = (low, high) if resolution == 512 else (high, low)
    removed = [pipeline.models.pop(name) for name in unused if name in pipeline.models]
    if removed:
        removed.clear()
        release_cpu_memory()
    for name in needed:
        if name not in pipeline.models:
            path = cached_checkpoint(MODEL_REPOS["trellis2"], pipeline.resolution_checkpoints[name])
            model = models.from_pretrained(path).eval()
            trim_after_transfer(model)
            pipeline.models[name] = model
            release_cpu_memory()
