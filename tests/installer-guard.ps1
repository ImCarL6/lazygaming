$ErrorActionPreference = 'Stop'
$env:STREEMUPLAY_TESTE = '1' # instalador e desinstalador recusam rodar sem isolamento
# Trava dos testes do instalador e do desinstalador. NAO executa os scripts completos: copia para a pasta temporaria so o
# comeco de cada um, ate a linha da trava, e acrescenta um marcador. Sem isolamento a copia sai com 97 antes do marcador;
# com isolamento o marcador aparece. Tambem confere que a trava vem antes de qualquer gravacao e que todo teste .ps1 que
# cita esses scripts define STREEMUPLAY_TESTE.
$projectRoot = Split-Path -Parent $PSScriptRoot
$ps51 = "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe"
$testRoot = Join-Path ([IO.Path]::GetFullPath($env:TEMP)) ('sp-install-guard-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
$failures = 0
function Check([bool]$ok, [string]$name) { if ($ok) { Write-Output "PASS $name" } else { Write-Output "FAIL $name"; $script:failures++ } }
$marker = 'MARCADOR-DEPOIS-DA-TRAVA'
function Prefix([string]$script) {
    $lines = [IO.File]::ReadAllLines((Join-Path $projectRoot "scripts\$script"), [Text.UTF8Encoding]::new($false))
    $guard = -1
    for ($i = 0; $i -lt $lines.Count; $i++) { if ($lines[$i] -match '^if \(\$env:STREEMUPLAY_TESTE -eq ''1''') { $guard = $i; break } }
    if ($guard -lt 0) { return $null }
    [pscustomobject]@{ Lines = $lines; Guard = $guard; Text = (($lines[0..$guard] -join "`n") + "`nWrite-Output '$marker'`n") }
}
# Executa a COPIA curta (nunca o script inteiro). Os argumentos so existem para satisfazer o param() da copia.
function Run-Prefix([string]$file, [string[]]$arguments, [bool]$withVariable = $true) {
    $before = $env:STREEMUPLAY_TESTE; $ErrorActionPreference = 'Continue'
    try {
        if ($withVariable) { $env:STREEMUPLAY_TESTE = '1' } else { Remove-Item Env:\STREEMUPLAY_TESTE -ErrorAction SilentlyContinue }
        $out = & $ps51 -NoProfile -ExecutionPolicy Bypass -File $file @arguments 2>&1 | Out-String
        [pscustomobject]@{ Code = $LASTEXITCODE; Output = $out }
    } finally { $env:STREEMUPLAY_TESTE = $before }
}
try {
    $install = Prefix 'Instalar-StreemuPlay.ps1'; $remove = Prefix 'Desinstalar-StreemuPlay.ps1'
    Check ($null -ne $install) 'Instalar tem a trava'; Check ($null -ne $remove) 'Desinstalar tem a trava'
    if ($install -and $remove) {
        $a = Join-Path $testRoot 'instalar-prefixo.ps1'; $b = Join-Path $testRoot 'desinstalar-prefixo.ps1'
        [IO.File]::WriteAllText($a, $install.Text, [Text.UTF8Encoding]::new($true)); [IO.File]::WriteAllText($b, $remove.Text, [Text.UTF8Encoding]::new($true))
        $iso = Join-Path $testRoot 'raiz'
        foreach ($case in @(
            @{ n = 'Instalar sem isolamento'; f = $a; a = @(); ok = $false },
            @{ n = 'Instalar -Update sem isolamento'; f = $a; a = @('-Update', '-Quiet'); ok = $false },
            @{ n = 'Instalar so com -Root'; f = $a; a = @('-Root', $iso); ok = $false },
            @{ n = 'Instalar so com -SkipIntegration'; f = $a; a = @('-SkipIntegration'); ok = $false },
            @{ n = 'Instalar com -Sandbox'; f = $a; a = @('-Sandbox', $iso); ok = $true },
            @{ n = 'Instalar -Update com -Sandbox'; f = $a; a = @('-Update', '-Sandbox', $iso); ok = $true },
            @{ n = 'Instalar com -Root e -SkipIntegration'; f = $a; a = @('-Root', $iso, '-SkipIntegration'); ok = $true },
            @{ n = 'Desinstalar sem isolamento'; f = $b; a = @(); ok = $false },
            @{ n = 'Desinstalar -RemoveData sem isolamento'; f = $b; a = @('-RemoveData', '-Quiet'); ok = $false },
            @{ n = 'Desinstalar com -Sandbox'; f = $b; a = @('-Sandbox', $iso); ok = $true })) {
            $r = Run-Prefix $case.f $case.a
            if ($case.ok) { Check ($r.Code -eq 0 -and $r.Output -match $marker) "$($case.n): passa pela trava" }
            else { Check ($r.Code -eq 97 -and $r.Output -match 'TRAVA-DE-TESTE' -and $r.Output -notmatch $marker) "$($case.n): recusado com 97 antes de qualquer coisa" }
        }
        # Fora de teste (sem a variavel) a trava nao interfere.
        $r = Run-Prefix $a @() $false; Check ($r.Code -eq 0 -and $r.Output -match $marker) 'sem STREEMUPLAY_TESTE a trava nao interfere'
        # A trava vem antes de qualquer gravacao, criacao de processo ou leitura do perfil.
        foreach ($item in @(@{ n = 'Instalar'; v = $install }, @{ n = 'Desinstalar'; v = $remove })) {
            $before = ($item.v.Lines[0..($item.v.Guard - 1)] | Where-Object { $_ -notmatch '^\s*#' }) -join "`n"
            Check ($before -notmatch 'New-Item|Set-|Remove-|WriteAll|AppendAll|Move-|Copy-|Start-Process|Add-Type|InstallDiagnostic|Get-ItemProperty|LOCALAPPDATA|Register-|Unregister-|MessageBox|Say ') "$($item.n): nada de gravacao, processo, perfil ou janela antes da trava"
        }
    }
    # Todo teste .ps1 que cita o instalador ou o desinstalador define a variavel; a suite tambem.
    $citing = @(Get-ChildItem (Join-Path $projectRoot 'tests') -Filter '*.ps1' | Where-Object { (Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8) -match 'Instalar-StreemuPlay|Desinstalar-StreemuPlay' })
    Check ($citing.Count -ge 5) "encontrou os testes que usam os scripts ($($citing.Count))"
    foreach ($file in $citing) { Check ((Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8) -match '(?m)^\$env:STREEMUPLAY_TESTE\s*=\s*''1''') "$($file.Name) define STREEMUPLAY_TESTE" }
    Check ((Get-Content -LiteralPath (Join-Path $projectRoot 'scripts\Testar.ps1') -Raw -Encoding UTF8) -match '(?m)^\$env:STREEMUPLAY_TESTE\s*=\s*''1''') 'Testar.ps1 define STREEMUPLAY_TESTE'
} finally {
    $absolute = [IO.Path]::GetFullPath($testRoot)
    if ($absolute.StartsWith([IO.Path]::GetFullPath($env:TEMP).TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($absolute) -like 'sp-install-guard-*') { Remove-Item -LiteralPath $absolute -Recurse -Force -ErrorAction SilentlyContinue }
}
if ($failures) { Write-Output "FAIL: $failures verificacoes da trava falharam."; exit 1 }
Write-Output 'PASS: a trava de teste recusa execucao sem isolamento (97), vem antes de qualquer gravacao e todos os testes a ativam.'
