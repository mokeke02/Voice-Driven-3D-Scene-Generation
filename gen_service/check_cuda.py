"""Run CUDA computation before loading models; nvidia-smi alone is insufficient."""
import importlib.util
import importlib
import sys

stage = "CUDA computation"
try:
    import torch
    print(f"PyTorch {torch.__version__}, CUDA runtime {torch.version.cuda}", flush=True)
    value = torch.ones(4, device="cuda")
    assert (value @ value).item() == 4
    torch.cuda.synchronize()
    print("PyTorch CUDA computation passed: " + torch.cuda.get_device_name(), flush=True)
    modules = ["spconv.pytorch", "xformers.ops", "nvdiffrast.torch", "diff_gaussian_rasterization", "trellis.pipelines"]
    if importlib.util.find_spec("trellis2"):
        modules += ["cumesh", "flex_gemm", "o_voxel", "trellis2.pipelines"]
    for module in modules:
        stage = "Runtime import: " + module
        importlib.import_module(module)
        print("Native/runtime import passed: " + module, flush=True)
    if importlib.util.find_spec("warp"):
        stage = "Warp CUDA allocation"
        import warp as wp
        wp.init()
        wp.zeros(4, dtype=float, device="cuda:0")
        wp.synchronize_device("cuda:0")
        print("Warp CUDA allocation passed.", flush=True)
except Exception as error:
    print(f"{stage} failed: {type(error).__name__}: {error}", file=sys.stderr)
    sys.exit(2 if stage.startswith("Runtime import") else 1)
