param([string]$OutputDirectory = '')
# Monta os arquivos de uma release em uma pasta: ZIP, StreemuPlay-Setup-<versao>.exe, os .sha256 e o versao.json.
# Usa os scripts existentes (Distribuir-PC.ps1 e Construir-Instalador-PC.ps1); nada e publicado aqui.
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
if (!$OutputDirectory) { $OutputDirectory = Join-Path $projectRoot 'outputs/release' }
$line = & (Join-Path $PSScriptRoot 'Construir-Instalador-PC.ps1') | Select-Object -Last 1
$setup = ($line -replace '^Instalador: ', '').Trim()
if (!(Test-Path -LiteralPath $setup)) { throw "Instalador nao encontrado: $setup" }
$zip = Get-ChildItem -LiteralPath (Split-Path -Parent $setup) -Filter 'StreemuPlay-*-win-x64.zip' | Select-Object -First 1
if (!$zip) { throw 'ZIP do pacote nao encontrado ao lado do instalador.' }
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
foreach ($file in $zip.FullName, ($zip.FullName + '.sha256'), $setup, ($setup + '.sha256')) { Copy-Item -LiteralPath $file -Destination $OutputDirectory -Force }
& (Join-Path $PSScriptRoot 'Gerar-VersaoJson.ps1') -Zip (Join-Path $OutputDirectory $zip.Name) -Setup (Join-Path $OutputDirectory (Split-Path -Leaf $setup)) -Output (Join-Path $OutputDirectory 'versao.json') | Out-Null
Get-ChildItem -LiteralPath $OutputDirectory -File | ForEach-Object { Write-Output ("{0}  {1:N0} bytes" -f $_.Name, $_.Length) }
