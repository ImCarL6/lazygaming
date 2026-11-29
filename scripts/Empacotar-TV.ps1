param(
    [string]$TizenCli = $(if ($env:STREEMUPLAY_TIZEN_CLI) { $env:STREEMUPLAY_TIZEN_CLI } else { $env:LAZYGAMING_TIZEN_CLI }), # LAZYGAMING_*: nome anterior, só como alternativa
    [string]$SigningProfile = $(if ($env:STREEMUPLAY_TIZEN_PROFILE) { $env:STREEMUPLAY_TIZEN_PROFILE } else { $env:LAZYGAMING_TIZEN_PROFILE }),
    [string]$OutputDirectory,
    [switch]$StageOnly
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$outputDir = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $projectRoot 'outputs' }
$stage = Join-Path $outputDir ('staging-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
if (!$StageOnly) {
    if (!$TizenCli) { $command = Get-Command tizen,tizen.bat -ErrorAction SilentlyContinue | Select-Object -First 1; if ($command) { $TizenCli = $command.Source } }
    if (!$TizenCli -or !(Test-Path -LiteralPath $TizenCli)) { throw 'Informe -TizenCli ou coloque a CLI Tizen no PATH.' }
    if (!$SigningProfile) { throw 'Informe -SigningProfile com um perfil local existente. Não copie certificados para o projeto.' }
}
foreach ($required in @('moonlight-wasm.js','moonlight-wasm.js.mem','moonlight-wasm.wasm','moonlight-wasm.worker.js')) {
    if (!(Test-Path -LiteralPath (Join-Path $projectRoot "tv/stream-engine/$required"))) { throw 'Prepare o motor com scripts/Obter-Motor.py antes de empacotar.' }
}
[IO.Directory]::CreateDirectory($stage) | Out-Null
foreach ($name in @('brand.js','storage-migration.js','icon.png','marca.png','pairing.js','index.html','style.css','controller-art.css','notices.js','diagnostics.js','app.js','platform.js','presentation.js','crypto.js','config.xml','stream.js','stream-policy.js','controller-art.js','first-run.js','advanced.js')) {
    Copy-Item -LiteralPath (Join-Path $projectRoot "tv/$name") -Destination $stage
}
foreach ($folder in @('stream-engine','assets')) {
    Copy-Item -LiteralPath (Join-Path $projectRoot "tv/$folder") -Destination $stage -Recurse
}
Copy-Item -LiteralPath (Join-Path $projectRoot 'LICENSE'),(Join-Path $projectRoot 'THIRD_PARTY.md') -Destination $stage
if ($StageOnly) { Write-Output "Staging sem assinatura: $stage"; return }
& $TizenCli package -t wgt -s $SigningProfile -o $outputDir -- $stage
if ($LASTEXITCODE -ne 0) { throw 'Falha ao empacotar/assinar.' }
Get-FileHash -LiteralPath (Join-Path $outputDir 'StreemuPlay.wgt') -Algorithm SHA256
