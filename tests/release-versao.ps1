$ErrorActionPreference = 'Stop'
# Gerar-VersaoJson.ps1: o versao.json sai do release.json de dentro do ZIP (com BOM e entradas com barra invertida, como o
# Windows PowerShell 5.1 grava), com tamanho e SHA-256 corretos, e recusa pacote de outro produto ou versao fora do formato.
$projectRoot = Split-Path -Parent $PSScriptRoot
$ps51 = "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe"
$testRoot = Join-Path ([IO.Path]::GetFullPath($env:TEMP)) ('sp-versao-json-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
$failures = 0
function Check([bool]$ok, [string]$name) { if ($ok) { Write-Output "PASS $name" } else { Write-Output "FAIL $name"; $script:failures++ } }
function New-Zip([string]$name, [hashtable]$release) {
    $content = Join-Path $testRoot "payload-$name\StreemuPlay"; New-Item -ItemType Directory -Path $content -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $content 'StreemuPlay.Host.exe'), 'fixture never executed')
    if ($release) { $release | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $content 'release.json') -Encoding UTF8 }
    $zip = Join-Path $testRoot "$name.zip"; Compress-Archive -LiteralPath $content -DestinationPath $zip; $zip
}
function Generate([string]$zip, [string]$out) {
    $ErrorActionPreference = 'Continue'
    $setup = Join-Path $testRoot 'Setup.exe'; [IO.File]::WriteAllBytes($setup, [byte[]](1..200))
    $text = & $ps51 -NoProfile -ExecutionPolicy Bypass -File (Join-Path $projectRoot 'scripts\Gerar-VersaoJson.ps1') -Zip $zip -Setup $setup -Output $out 2>&1 | Out-String
    [pscustomobject]@{ Code = $LASTEXITCODE; Text = $text; Setup = $setup }
}
try {
    $zip = New-Zip 'ok' @{ product = 'StreemuPlay'; version = '1.2.3'; runtime = 'win-x64'; files = @() }
    $out = Join-Path $testRoot 'saida\versao.json'
    $r = Generate $zip $out
    Check ($r.Code -eq 0 -and (Test-Path -LiteralPath $out)) 'gera o versao.json'
    $bytes = [IO.File]::ReadAllBytes($out)
    Check (!($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB)) 'versao.json sem BOM'
    $json = [Text.UTF8Encoding]::new($false).GetString($bytes) | ConvertFrom-Json
    Check ($json.schema -eq 1 -and $json.product -eq 'StreemuPlay' -and $json.version -eq '1.2.3' -and $json.runtime -eq 'win-x64') 'produto, versao e plataforma vem do release.json do ZIP'
    Check ($json.zip.name -eq 'ok.zip' -and $json.zip.size -eq (Get-Item -LiteralPath $zip).Length -and $json.zip.sha256 -eq (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()) 'nome, tamanho e SHA-256 do ZIP conferem'
    Check ($json.setup.name -eq 'Setup.exe' -and $json.setup.size -eq 200 -and $json.setup.sha256 -eq (Get-FileHash -LiteralPath $r.Setup -Algorithm SHA256).Hash.ToLowerInvariant()) 'nome, tamanho e SHA-256 do instalador conferem'
    Check ($json.zip.sha256 -cmatch '^[0-9a-f]{64}$') 'hash em minusculas, 64 caracteres'
    Check (@($json.PSObject.Properties.Name | Sort-Object) -join ',' -eq 'product,runtime,schema,setup,version,zip') 'sem campos extras (nada de dado pessoal ou caminho local)'
    Check (!([IO.File]::ReadAllText($out) -match [regex]::Escape($env:USERNAME)) -and !([IO.File]::ReadAllText($out) -match '[A-Za-z]:[\/]')) 'sem nome de usuario nem caminho local no arquivo'

    foreach ($bad in @(
        @{ n = 'outro produto'; r = @{ product = 'Outro'; version = '1.2.3'; runtime = 'win-x64'; files = @() } },
        @{ n = 'versao com sufixo'; r = @{ product = 'StreemuPlay'; version = '1.2.3-beta'; runtime = 'win-x64'; files = @() } },
        @{ n = 'versao com quebra de linha'; r = @{ product = 'StreemuPlay'; version = "1.2.3`n"; runtime = 'win-x64'; files = @() } },
        @{ n = 'versao curta'; r = @{ product = 'StreemuPlay'; version = '1.2'; runtime = 'win-x64'; files = @() } },
        @{ n = 'sem plataforma'; r = @{ product = 'StreemuPlay'; version = '1.2.3'; files = @() } },
        @{ n = 'sem release.json'; r = $null })) {
        $z = New-Zip ('ruim-' + ($bad.n -replace '\W', '')) $bad.r
        $o = Join-Path $testRoot ('ruim-' + ($bad.n -replace '\W', '') + '.json')
        $r = Generate $z $o
        Check ($r.Code -ne 0 -and !(Test-Path -LiteralPath $o)) "recusa pacote com $($bad.n) sem gerar arquivo"
    }
} finally {
    $absolute = [IO.Path]::GetFullPath($testRoot)
    if ($absolute.StartsWith([IO.Path]::GetFullPath($env:TEMP).TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($absolute) -like 'sp-versao-json-*') { Remove-Item -LiteralPath $absolute -Recurse -Force -ErrorAction SilentlyContinue }
}
if ($failures) { Write-Output "FAIL: $failures verificacoes do versao.json falharam."; exit 1 }
Write-Output 'PASS: versao.json confere com o ZIP e o instalador, sem dado pessoal, e recusa pacote de outro produto ou versao invalida.'
