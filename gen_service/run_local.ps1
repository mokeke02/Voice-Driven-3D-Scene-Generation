param(
    [ValidateSet('check', 'build', 'start', 'stop', 'logs')][string]$Action = 'check',
    [ValidateSet('trellis1', 'trellis2')][string]$Model = 'trellis2',
    [string]$ModelCache = ''
)
$ErrorActionPreference = 'Stop'
$imageName = "scenegen-${Model}:latest"
$containerName = 'scenegen-local-gpu'
if (-not $ModelCache) {
    $settingsPath = Join-Path $PSScriptRoot 'local-settings.json'
    if (Test-Path -LiteralPath $settingsPath) {
        $settings = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
        $ModelCache = $settings.$Model
        if (-not $ModelCache) {
            $otherModel = if ($Model -eq 'trellis2') { 'trellis1' } else { 'trellis2' }
            $ModelCache = $settings.$otherModel
        }
    }
    if (-not $ModelCache) {
        $cacheRoot = if (Test-Path -LiteralPath 'F:/') { 'F:/AI Models' } else { Join-Path $PSScriptRoot 'model-cache' }
        $prefix = if (Test-Path -LiteralPath 'F:/') { 'scenegen-' } else { '' }
        foreach ($family in @('trellis2', 'trellis1')) {
            $legacy = Join-Path $cacheRoot "$prefix$family"
            if (Test-Path -LiteralPath $legacy -PathType Container) { $ModelCache = $legacy; break }
        }
        if (-not $ModelCache) { $ModelCache = Join-Path $cacheRoot 'scenegen' }
    }
}
if (-not (Get-Command docker -ErrorAction SilentlyContinue)) { throw 'Install Docker Desktop with the WSL2 Linux engine first.' }
$engine = docker info --format '{{.OSType}}'
if ($LASTEXITCODE -ne 0) { throw 'Start Docker Desktop and wait for its Linux engine, then retry.' }
if ($engine -ne 'linux') { throw 'Switch Docker Desktop to Linux containers with the WSL2 backend.' }
switch ($Action) {
    'check' {
        nvidia-smi --query-gpu=name,memory.total,driver_version --format=csv,noheader
        $ramGb = [math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB, 1)
        Write-Host "Windows RAM: $ramGb GB"
        docker info --format 'Docker RAM limit: {{.MemTotal}} bytes'
        docker image inspect $imageName --format '{{.Id}}' 2>$null
        if ($LASTEXITCODE -ne 0) { throw "Build or import $imageName first. This check must use the same CUDA runtime as the service." }
        $probe = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'check_cuda.py')).Path
        docker run --rm --gpus all --entrypoint python --mount "type=bind,source=$probe,target=/check_cuda.py,readonly" $imageName /check_cuda.py
        if ($LASTEXITCODE -eq 2) { throw 'A GPU runtime package could not import. Read the failing module above. Import the matching verified image or rebuild its dependencies; model credentials do not fix an import failure.' }
        if ($LASTEXITCODE -eq 137) { throw 'The GPU probe was killed. Check Docker RAM and other running model processes before retrying.' }
        if ($LASTEXITCODE -ne 0) { throw 'CUDA computation failed before model loading. Check the NVIDIA driver and WSL using the error above, then retry check. See SETUP.md in the repository root.' }
        Write-Host 'CUDA computation passed in the service image. Model downloads and generation are separate checks.'
    }
    'build' {
        if ($Model -eq 'trellis2') {
            docker build --progress plain --target runtime -t scenegen-trellis1-runtime -f (Join-Path $PSScriptRoot 'Dockerfile') $PSScriptRoot
            if ($LASTEXITCODE -ne 0) { throw 'TRELLIS 1 base build failed.' }
            docker build --progress plain -t $imageName -f (Join-Path $PSScriptRoot 'Dockerfile.trellis2') $PSScriptRoot
        } else { docker build --progress plain -t $imageName -f (Join-Path $PSScriptRoot 'Dockerfile') $PSScriptRoot }
        if ($LASTEXITCODE -ne 0) { throw 'GPU image build failed. Read the first failing build step above.' }
    }
    'start' {
        $generationModel = if ($Model -eq 'trellis2') { 'trellis2_image' } else { 'trellis1_image' }
        New-Item -ItemType Directory -Path $ModelCache -Force | Out-Null
        $cachePath = (Resolve-Path -LiteralPath $ModelCache).Path
        $existing = docker ps -a --filter "name=^/$containerName`$" --format '{{.Names}}'
        if ($existing -eq $containerName) {
            $state = (docker inspect $containerName | ConvertFrom-Json)[0]
            if ($state.Config.Image -notmatch '^scenegen-trellis[12](:[^/]+)?$') { throw 'The container name belongs to another image. Resolve the name conflict first.' }
            if ($state.State.Running) {
                $mountedCache = ($state.Mounts | Where-Object { $_.Destination -eq '/models' }).Source
                if ($mountedCache -ne $cachePath) { throw 'Local GPU uses a different model cache. Stop it before changing cache.' }
                $health = Invoke-RestMethod -Uri 'http://127.0.0.1:8766/health' -TimeoutSec 5
                if ($generationModel -notin $health.models) { throw "The running service does not support $Model. Stop it, then start the selected model." }
                Write-Host "Local GPU already supports $Model. It loads the selected model on the next generation request."
                return
            }
            # Preserve the failed attempt before recreating our stopped container.
            $logRoot = Join-Path $PSScriptRoot '../Logs/demo-services'
            New-Item -ItemType Directory -Path $logRoot -Force | Out-Null
            $stamp = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
            $ErrorActionPreference = 'Continue'
            docker logs $containerName 2>&1 | Out-File (Join-Path $logRoot "local-$stamp.log") -Encoding utf8
            $ErrorActionPreference = 'Stop'
            $state.State | ConvertTo-Json | Out-File (Join-Path $logRoot "local-$stamp-state.json") -Encoding utf8
            docker rm $containerName | Out-Null
            if ($LASTEXITCODE -ne 0) { throw 'Could not remove the stopped local service container.' }
        }
        $appPath = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'app.py')).Path
        $loaderPath = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'trellis2_loader.py')).Path
        $preparePath = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'prepare_models.py')).Path
        # Pass HF_TOKEN by environment name only. Never include its value in argv or a file.
        docker run --detach --gpus all --shm-size 2g --name $containerName -p 127.0.0.1:8766:8766 --mount "type=bind,source=$cachePath,target=/models" --mount "type=bind,source=$appPath,target=/service/app.py,readonly" --mount "type=bind,source=$loaderPath,target=/service/trellis2_loader.py,readonly" --mount "type=bind,source=$preparePath,target=/service/prepare_models.py,readonly" -e HF_TOKEN -e HF_HOME=/models/huggingface -e TORCH_HOME=/models/torch -e U2NET_HOME=/models/u2net -e "WARM_MODEL=$generationModel" $imageName
        if ($LASTEXITCODE -ne 0) { throw 'Could not start the GPU service. Check the port and existing container.' }
        Write-Host "Model cache: $cachePath"
        Write-Host 'Starting the GPU service. Use http://127.0.0.1:8766 in Unity Services, then check model files in AI models.'
    }
    'stop' {
        docker stop $containerName
        if ($LASTEXITCODE -ne 0) { throw 'Could not stop the local GPU container. Check docker ps -a.' }
    }
    'logs' {
        docker logs --tail 80 $containerName
        if ($LASTEXITCODE -ne 0) { throw 'No local container log is available. Run setup_lab.py doctor before starting it.' }
    }
}
