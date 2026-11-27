# GPU generation service

This service turns a source image into a textured GLB with TRELLIS 1 or 2. It can also create source images with Z-Image Turbo or SANA. OpenAI source images come from the agent's `/images/generate` endpoint. [Installation](../SETUP.md) · [Service operation and troubleshooting](../SETUP_REFERENCE.md)

## Request contract

The local Docker launcher binds the service to `http://127.0.0.1:8766`. Unity can also use a configured GPU endpoint. [GPU configuration](../SETUP.md#agent-and-saved-objects)

| Endpoint | Request | Response |
|---|---|---|
| `GET /health` | None | Readiness, available models, loaded model, capabilities and current stage. |
| `POST /image` | `prompt`, optional `seed`, mesh `model` and `image_model` (`sana` or `z-image-turbo`) | Generated `image/png`. This consumes local GPU memory. |
| `POST /generate` | `prompt`, explicit `model`, optional `seed`, `image_base64`, `return_image`, `resolution` | Binary `model/gltf-binary`, or JSON when `return_image` is true. |
| `POST /models/download` | `model`, optional TRELLIS 2 `resolution` | Starts a background download and returns 202, or returns 200 if the files are present. |
| `POST /models/select` | `model`, optional TRELLIS 2 `resolution` | Returns 202 with `state: "loading"`, or 200 with `state: "ready"` if the requested pipeline is loaded. |

The current image-to-mesh choices are `trellis1_image` and `trellis2_image`. Send the model explicitly. Existing callers that omit it retain the service's legacy TRELLIS 1 default. The application chooses the image source independently from the mesh model.

For TRELLIS 2, `resolution` selects 512 (default), 1024 or 1536. The two higher settings use the upstream cascade, which can reduce its effective resolution to stay within the model's token budget. The exported texture size is 1024 and the existing mesh decimation settings apply to all three modes. Check `/health.mesh_resolutions` before sending a higher resolution to a service.

For a supplied PNG, send its base64 bytes as `image_base64`. This bypasses local image generation. Without an image, `/generate` uses optional `image_model` (`sana` by default) before building the mesh. For a preview-first workflow, call `/image` or the agent's OpenAI endpoint, show the PNG, then pass that exact image to `/generate`.

Z-Image Turbo uses `Tongyi-MAI/Z-Image-Turbo`, 9 steps, zero guidance and 1024-square output. It uses the existing Diffusers 0.36 pipeline support and CPU offload. Only an explicit generation request loads or downloads weights. Image and mesh pipelines are released when switching stages. See the [model card](https://huggingface.co/Tongyi-MAI/Z-Image-Turbo).

For a Diffusers pipeline that supports the existing image call, add its ID, label, repository, pipeline class and inference options to `IMAGE_MODELS` in [app.py](app.py). Keep existing IDs stable for saved objects. After deployment, Unity and the lab tools read the available IDs from GPU `/health`. Unity uses the labels in its menu. Reading health does not load model weights.

```json
{
  "prompt": "a small wooden lantern",
  "model": "trellis2_image",
  "seed": 1,
  "image_base64": "<base64 PNG bytes>",
  "return_image": true
}
```

`return_image: true` returns `glb_base64` and `image_base64`, so the caller can retain the source image for later edits. Omit the flag for a binary GLB. Empty descriptions and malformed image inputs return 400. Unknown model identifiers return 422; unavailable models, model-loading failures and GPU out-of-memory conditions return 503. Read the service log for the failing stage.

## Readiness and progress

`/health.ready` reports CUDA availability after startup. `models` lists the supported mesh models. `model_downloads` reports which model files are cached. `download_key` identifies the active download and `model_download_error` reports failures.

`POST /models/select` loads cached files in the background. A busy GPU or missing model files returns 409. Unsupported installed models return 400 and invalid model IDs return 422. If `/health.model_selection` indicates this endpoint is available, poll `loading_model`, `loaded_model`, `loaded_resolution` and `model_load_error` to track load progress. Start the service before selecting a model. A compatible TRELLIS 2 container can also serve TRELLIS 1.

`busy`, `stage` and `stage_seconds` let the client distinguish loading, image creation, shape generation and texture export. The right-wrist activity panel shows the stage and its elapsed time. Requests are serialized through one lock. Discarding a client result lets any active GPU kernel finish.

The service releases TRELLIS before local image creation and releases the image pipeline before mesh creation. Both image models use component CPU offload. A local image-plus-mesh request therefore includes a mesh-model reload; repeated supplied-image requests can retain the same mesh pipeline. Switching models also releases the previous pipeline.

## Dependencies and cache

| File | Responsibility |
|---|---|
| `app.py` | HTTP validation, request serialization, pipeline selection and export. |
| `trellis2_loader.py` | TRELLIS 2 checkpoint selection, DINOv3 compatibility, CPU U2Net cutout and low-memory transfers. |
| `Dockerfile` | TRELLIS 1 and SANA dependencies on PyTorch 2.6 / CUDA 12.4. |
| `Dockerfile.trellis2` | Adds TRELLIS 2, O-Voxel, CuMesh and FlexGEMM to that base. |
| `run_local.ps1` | Windows Docker adapter called by setup and the Unity launcher. Retains failed-container evidence. |
| `prepare_models.py` | Checks or downloads the selected mesh checkpoints, encoder and U2Net without CUDA inference. |
| `check_cuda.py` | Performs CUDA computation inside the actual service image before model loading. |
| `check_generation.py` | Measures a real HTTP request and saves its inputs, outputs, timings and telemetry. |
| `fake_app.py` | No-GPU HTTP fixture using a colored test swatch and bundled GLB. |
| `requirements.txt` | Web layer only; GPU dependencies come from the Docker recipes or a prepared runtime. |

The launcher mounts the host cache at `/models`. Hugging Face files use `/models/huggingface`, DINOv2 uses `/models/torch`, and U2Net uses `/models/u2net`. The running container uses this cache for every model it serves. [Cache configuration](../SETUP_REFERENCE.md#model-cache)

TRELLIS 2 uses `microsoft/TRELLIS.2-4B`, the gated `facebook/dinov3-vitl16-pretrain-lvd1689m` encoder and CPU U2Net. The 1024 and 1536 modes share about 5.2 GB of additional checkpoints. TRELLIS 1 uses public `microsoft/TRELLIS-image-large` and DINOv2 weights. [TRELLIS 2 installation and resolution downloads](../SETUP.md#optional-trellis-2)

TRELLIS 1 moves its inference weights to system RAM before mesh cleanup and texture export. Export still runs on the GPU, with room for its working buffers and Unity rendering. The loaded weights return to CUDA for the next request. This changes memory placement without reducing model resolution, sampling steps or export quality.

The GPU service needs no OpenAI key. That key stays on the agent. `WARM_MODEL` selects the startup mesh pipeline; `TRELLIS2_DIR` locates its checkout. Runtime source files are mounted from this checkout, while CUDA dependencies remain in the image. Rebuild when dependencies change, and restart the service after runtime Python changes.

## Verification

Use the [generation test commands](../SETUP_REFERENCE.md#test-the-selected-route) to check image and mesh inference. For fixed-image measurements, `check_generation.py` records GLB validation, request times and stage samples. Its `--gpu-telemetry` option samples the GPU on the machine running the command, including other applications.
