FROM pytorch/pytorch:2.6.0-cuda12.4-cudnn9-devel@sha256:0cf3402e946b7c384ba943ee05c90b4c5a4a05227923921f2b0918c011cfaf56 AS runtime

ENV DEBIAN_FRONTEND=noninteractive PIP_NO_CACHE_DIR=1 MAX_JOBS=2 \
    TORCH_CUDA_ARCH_LIST=8.9 ATTN_BACKEND=xformers \
    CUMM_DISABLE_JIT=1 SPCONV_DISABLE_JIT=1 \
    BLUEPRINT_DIR=/opt/models PYTHONPATH=/opt/models/trellis \
    HF_HOME=/models/huggingface U2NET_HOME=/models/u2net PYTHONUNBUFFERED=1
RUN apt-get update && apt-get install -y --no-install-recommends git build-essential libgl1 libglib2.0-0 libgomp1
RUN git clone https://github.com/microsoft/TRELLIS.git /opt/models/trellis && \
    cd /opt/models/trellis && git checkout 442aa1e1afb9014e80681d3bf604e8d728a86ee7 && git submodule update --init --recursive
RUN pip install xformers==0.0.29.post3 --index-url https://download.pytorch.org/whl/cu124
COPY requirements-trellis1.txt /opt/requirements-trellis1.txt
RUN pip install -r /opt/requirements-trellis1.txt && \
    pip install git+https://github.com/EasternJournalist/utils3d.git@9a4eb15e4021b67b12c460c7057d642626897ec8 && \
    pip install kaolin==0.18.0 -f https://nvidia-kaolin.s3.us-east-2.amazonaws.com/torch-2.6.0_cu124.html
RUN git clone https://github.com/JeffreyXiang/diffoctreerast.git /opt/diffoctreerast && \
    cd /opt/diffoctreerast && git checkout b09c20b84ec3aace4729e6e18a613112320eca3a && git submodule update --init --recursive && \
    pip install --no-build-isolation /opt/diffoctreerast
RUN git clone https://github.com/autonomousvision/mip-splatting.git /opt/mip-splatting && \
    cd /opt/mip-splatting && git checkout dda02ab5ecf45d6edb8c540d9bb65c7e451345a9 && git submodule update --init --recursive && \
    pip install --no-build-isolation /opt/mip-splatting/submodules/diff-gaussian-rasterization
RUN pip install --no-build-isolation git+https://github.com/NVlabs/nvdiffrast.git@253ac4fcea7de5f396371124af597e6cc957bfae
WORKDIR /service
ENV TORCH_HOME=/models/torch

FROM runtime AS service
COPY app.py trellis2_loader.py prepare_models.py ./
EXPOSE 8766
CMD ["python", "-m", "uvicorn", "app:app", "--host", "0.0.0.0", "--port", "8766"]
