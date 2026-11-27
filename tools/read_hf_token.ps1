# Called only with captured stdout by demo_services.py. Never run to a visible console.
$ErrorActionPreference = 'Stop'
$env:PROTON_PASS_SESSION_DIR = Join-Path $env:LOCALAPPDATA 'ProtonPass/agent-session-codex'
$env:PROTON_PASS_AGENT_REASON = 'Start the requested Unity demo with the approved TRELLIS 2 model credential'
try {
    if (-not (Get-Command pass-cli -ErrorAction SilentlyContinue)) { exit 0 }
    $ErrorActionPreference = 'Continue'
    & pass-cli info *> $null
    $infoExit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if ($infoExit -ne 0) {
        $encryptedPath = Join-Path $env:LOCALAPPDATA 'ProtonPass/agent-credentials/codex-pat.dpapi'
        if (-not (Test-Path -LiteralPath $encryptedPath)) { exit 0 }
        $protectedToken = (Get-Content -LiteralPath $encryptedPath -Raw).Trim() | ConvertTo-SecureString
        $env:PROTON_PASS_PERSONAL_ACCESS_TOKEN = [System.Net.NetworkCredential]::new('', $protectedToken).Password
        try { $ErrorActionPreference = 'Continue'; & pass-cli login *> $null }
        finally { Remove-Item Env:PROTON_PASS_PERSONAL_ACCESS_TOKEN -ErrorAction SilentlyContinue }
    }
    $ErrorActionPreference = 'Continue'
    & pass-cli info *> $null
    if ($LASTEXITCODE -ne 0) { exit 0 }
    $ErrorActionPreference = 'Stop'
    $item = & pass-cli item view --vault-name 'API for AI' --item-title 'Huggingface Other Repo Access' --output json 2>$null | ConvertFrom-Json
    $field = @($item.item.content.extra_fields | Where-Object name -eq 'API Key')
    if ($field.Count -eq 1 -and $field[0].content.Hidden.StartsWith('hf_')) {
        [Console]::Out.Write($field[0].content.Hidden)
    }
} catch {
    # Missing access leaves TRELLIS 1 usable. Do not emit credential command output.
    exit 0
} finally {
    $item = $null
    $field = $null
    $protectedToken = $null
}
