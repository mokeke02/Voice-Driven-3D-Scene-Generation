"""Measure generation HTTP requests and save their outputs and timings."""
import argparse
import base64
import datetime
import hashlib
import json
from pathlib import Path
import struct
import subprocess
import threading
import time
from urllib.error import HTTPError
from urllib.request import Request, urlopen


OPENAI_IMAGES = {
    "sunburst": "gpt-image-2.5-sunburst",
    "flare": "gpt-image-2.5-flare",
}


def gpu_offers(image_model, health):
    # The GPU health lists its image models. Services before image_models offered only SANA.
    return health.get("image_preview", True) and image_model in health.get("image_models", ["sana"])


def inspect_glb(data):
    magic, version, length = struct.unpack_from("<4sII", data)
    if magic != b"glTF" or version != 2 or length != len(data):
        raise ValueError("Invalid GLB header or length")
    chunk_length, chunk_type = struct.unpack_from("<II", data, 12)
    if chunk_type != 0x4E4F534A:
        raise ValueError("GLB has no JSON first chunk")
    document = json.loads(data[20:20 + chunk_length])
    primitives = [p for m in document.get("meshes", []) for p in m["primitives"]]
    triangles = sum(document["accessors"][p["indices"]]["count"] // 3
                    for p in primitives if p.get("mode", 4) == 4 and "indices" in p)
    if not primitives or not triangles:
        raise ValueError("GLB has no indexed triangles")
    return {"indexed_triangles": triangles, "primitives": len(primitives),
            "materials": len(document.get("materials", [])), "images": len(document.get("images", []))}


def monitor(url, output, stopped, gpu, start):
    with output.open("w", encoding="utf-8") as stream:
        while not stopped.is_set():
            sample = {"elapsed_seconds": time.perf_counter() - start}
            try:
                with urlopen(url + "/health", timeout=2) as response:
                    sample["health"] = json.load(response)
            except Exception as error:
                sample["health_error"] = type(error).__name__
            if gpu:
                try:
                    result = subprocess.run(["nvidia-smi", "--query-gpu=index,memory.used,utilization.gpu",
                                             "--format=csv,noheader,nounits"], capture_output=True,
                                            text=True, encoding="utf-8", timeout=3)
                    sample["host_gpu_csv"] = result.stdout.strip()
                except (OSError, subprocess.TimeoutExpired) as error:
                    sample["gpu_error"] = type(error).__name__
            stream.write(json.dumps(sample) + "\n")
            stream.flush()
            stopped.wait(1)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--url", default="http://127.0.0.1:8766")
    parser.add_argument("--agent-url", default="http://127.0.0.1:8765")
    parser.add_argument("--model", choices=("trellis1_image", "trellis2_image"), default="trellis2_image")
    parser.add_argument("--resolution", type=int, choices=(512, 1024, 1536), help="TRELLIS 2 mesh resolution")
    parser.add_argument("--image-source", default="sana", help="Image model ID: GPU models from /health, other IDs through the agent, or the sunburst or flare alias")
    parser.add_argument("--prompt", default="a small wooden lantern")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--input-image", type=Path, help="Reuse the exact PNG and measure mesh generation only")
    mode.add_argument("--image-only", action="store_true", help="Stop after saving the source image")
    parser.add_argument("--seed", type=int, default=1)
    parser.add_argument("--repeat", type=int, default=1, help="Sequential requests with the same input and seed")
    parser.add_argument("--gpu-telemetry", action="store_true", help="Sample this host's GPU; only use for a local service")
    parser.add_argument("--output", type=Path, default=Path("gen_service/test_outputs/local-" + time.strftime("%Y%m%d-%H%M%S")))
    args = parser.parse_args()
    if args.repeat < 1:
        parser.error("--repeat must be positive")
    if args.resolution is not None and (args.model != "trellis2_image" or args.image_only):
        parser.error("--resolution requires a TRELLIS 2 mesh request")
    if args.input_image and args.image_source != "sana":
        parser.error("--image-source applies only when generating a source image")
    image_model = OPENAI_IMAGES.get(args.image_source, args.image_source)
    # Only a hosted alias can skip the GPU health that routes other image IDs.
    uses_gpu_service = not args.image_only or args.image_source not in OPENAI_IMAGES
    args.output.mkdir(parents=True, exist_ok=False)
    failed = False
    for index in range(args.repeat):
        output = args.output if args.repeat == 1 else args.output / f"run-{index + 1:02d}"
        output.mkdir(exist_ok=True)
        run_started = time.perf_counter()
        input_mode = "fixed_image" if args.input_image else "generated_image"
        if args.image_only:
            input_mode = "image_only"
        record = {"prompt": args.prompt,
                  "started_utc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
                  "input_mode": input_mode,
                  "timing_scope": "HTTP request through full response body; excludes server startup",
                  "status": "running", "requests": []}
        if not args.input_image:
            record["image_source"] = image_model
        if uses_gpu_service:
            record["seed"] = args.seed
        if not args.image_only:
            record["model"] = args.model
            if args.model == "trellis2_image":
                record["resolution"] = args.resolution or 512
        stopped = threading.Event()
        observer = None
        if uses_gpu_service:
            observer = threading.Thread(target=monitor, args=(args.url, output / "telemetry.jsonl", stopped, args.gpu_telemetry, run_started))
            observer.start()
        try:
            if uses_gpu_service:
                with urlopen(args.url + "/health", timeout=10) as response:
                    record["health_before"] = json.load(response)
                if not record["health_before"].get("ready"):
                    raise RuntimeError("GPU service is not ready")
                if not args.image_only and args.model not in record["health_before"].get("models", []):
                    raise RuntimeError("GPU service does not support " + args.model)
            payload = {"prompt": args.prompt, "seed": args.seed, "model": args.model}
            if args.resolution is not None:
                payload["resolution"] = args.resolution
            endpoints = [("image", "source.png", b"\x89PNG"), ("generate", "object.glb", b"glTF")]
            if args.image_only:
                endpoints = endpoints[:1]
            if args.input_image:
                data = args.input_image.read_bytes()
                (output / "source.png").write_bytes(data)
                payload["image_base64"] = base64.b64encode(data).decode()
                record["input_sha256"] = hashlib.sha256(data).hexdigest()
                endpoints = endpoints[1:]
            for endpoint, name, magic in endpoints:
                request_record = {"endpoint": endpoint}
                record["requests"].append(request_record)
                url = args.url + "/" + endpoint
                body = payload
                if endpoint == "image":
                    if uses_gpu_service and gpu_offers(image_model, record["health_before"]):
                        body = {**payload, "image_model": image_model}
                    else:
                        url = args.agent_url + "/images/generate"
                        body = {"prompt": args.prompt, "image_model": image_model}
                request = Request(url, data=json.dumps(body).encode(), headers={"Content-Type": "application/json"})
                started = time.perf_counter()
                request_record["started_run_seconds"] = started - run_started
                try:
                    with urlopen(request, timeout=1200) as response:
                        request_record["http_status"] = response.status
                        data = response.read()
                except HTTPError as error:
                    request_record.update(http_status=error.code, error_body=error.read().decode("utf-8", errors="replace"))
                    raise
                finally:
                    request_record["seconds"] = time.perf_counter() - started
                    record[endpoint + "_seconds"] = request_record["seconds"]
                (output / name).write_bytes(data)
                request_record.update(bytes=len(data), sha256=hashlib.sha256(data).hexdigest())
                if not data.startswith(magic):
                    raise ValueError(endpoint + " returned an invalid file")
                if endpoint == "generate":
                    record["glb"] = inspect_glb(data)
                print(f"Run {index + 1} {name}: {request_record['seconds']:.2f} s, {len(data)} bytes", flush=True)
                if endpoint == "image":
                    payload["image_base64"] = base64.b64encode(data).decode()
                    record["input_sha256"] = request_record["sha256"]
            record["status"] = "passed"
        except Exception as error:
            record.update(status="failed", error_type=type(error).__name__, error=str(error))
            failed = True
        finally:
            stopped.set()
            if observer is not None:
                observer.join()
            (output / "timing.json").write_text(json.dumps(record, indent=2), encoding="utf-8")
        if failed:
            stage = record["requests"][-1]["endpoint"] if record["requests"] else "preflight"
            print(f"Stopped after {stage} failure ({record['error_type']}: {record['error']}). Evidence saved in {output}", flush=True)
            break
    print("Saved to " + str(args.output.resolve()))
    return 1 if failed else 0


if __name__ == "__main__":
    raise SystemExit(main())
