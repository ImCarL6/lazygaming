param([switch]$SkipRestore)
$ErrorActionPreference = 'Stop'
$env:STREEMUPLAY_TESTE = '1' # instalador e desinstalador recusam rodar sem isolamento
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    if (!$SkipRestore) {
        dotnet restore StreemuPlay.slnx --packages outputs/nuget
        if ($LASTEXITCODE -ne 0) { throw 'Falha na restauração.' }
    }
    dotnet build StreemuPlay.slnx --no-restore -m:1 -p:UseSharedCompilation=false
    if ($LASTEXITCODE -ne 0) { throw 'Falha no build.' }
    foreach ($project in @('tests/Core.Tests', 'tests/Host.Tests')) {
        dotnet run --project $project --no-build
        if ($LASTEXITCODE -ne 0) { throw "Falha em $project" }
    }
    foreach ($test in Get-ChildItem tests -Filter '*.mjs' | Sort-Object Name) {
        node $test.FullName
        if ($LASTEXITCODE -ne 0) { throw "Falha em $($test.Name)" }
    }
    foreach ($test in Get-ChildItem tests -Filter '*.py' | Sort-Object Name) {
        python $test.FullName
        if ($LASTEXITCODE -ne 0) { throw "Falha em $($test.Name)" }
    }
    foreach ($test in Get-ChildItem tests -Filter '*.ps1' | Sort-Object Name) {
        powershell -NoProfile -File $test.FullName
        if ($LASTEXITCODE -ne 0) { throw "Falha em $($test.Name)" }
    }
    Write-Output 'PASS: build e testes isolados; nenhum teste físico de TV ou gameplay foi executado.'
} finally { Pop-Location }
