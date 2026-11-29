$ErrorActionPreference = 'Stop'
$env:STREEMUPLAY_TESTE = '1' # instalador e desinstalador recusam rodar sem isolamento
# Volta da pasta do programa (instalador em -Sandbox): arquivo preso (a pasta nunca é aninhada nem copiada, a anterior fica inteira e o
# resultado é honesto), falha sem arquivo preso (restaura, reabre, limpa a pasta irmã), sobras de execuções anteriores, preparo dentro de
# Programs (mesmo com TEMP inválido), links dentro das pastas (nunca atravessados), reabertura com/sem -Lan, só com o app fechado e sem
# outro host, instalação manual (volta antes das integrações, não depois) e trava de atualização também na instalação manual.
# Nunca toca no perfil real, no registro real (só HKCU\Software\StreemuPlay-InstallTest), em atalhos ou tarefas. O arquivo preso é
# aberto por ESTE processo (FileShare.None) enquanto o instalador roda em outro, e sempre fechado.
$projectRoot = Split-Path -Parent $PSScriptRoot
$ps51 = "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe"
$testRoot = Join-Path ([IO.Path]::GetFullPath($env:TEMP)) ('sp-install-rollback-' + [guid]::NewGuid().ToString('N'))
$utf8 = [Text.UTF8Encoding]::new($false)
$failures = 0
$owned = New-Object System.Collections.Generic.List[System.Diagnostics.Process]
$handles = New-Object System.Collections.Generic.List[IO.FileStream]
$mutexes = New-Object System.Collections.Generic.List[Threading.Mutex]
function Check([bool]$ok, [string]$name) { if ($ok) { Write-Output "PASS $name" } else { Write-Output "FAIL $name"; $script:failures++ } }

$stage = Join-Path $testRoot 'stage'; New-Item -ItemType Directory -Path $stage -Force | Out-Null
foreach ($name in 'Instalar-StreemuPlay.ps1', 'Desinstalar-StreemuPlay.ps1') {
    [IO.File]::WriteAllText((Join-Path $stage $name), [IO.File]::ReadAllText((Join-Path $projectRoot "scripts\$name"), [Text.UTF8Encoding]::new($false, $true)), [Text.UTF8Encoding]::new($true))
}
$installer = Join-Path $stage 'Instalar-StreemuPlay.ps1'
$wrapper = Join-Path $testRoot 'run.ps1'
@'
param($Script, $Out, [string]$Pairs)
$arguments = @{}
if (!($Pairs.Split('|') | Where-Object { $_ -like 'Sandbox=*' })) { [IO.File]::WriteAllText($Out, 'sem Sandbox', [Text.UTF8Encoding]::new($false)); exit 96 }
foreach ($pair in $Pairs.Split('|')) { $i = $pair.IndexOf('='); if ($i -lt 0) { $arguments[$pair] = [switch]$true } else { $arguments[$pair.Substring(0, $i)] = $pair.Substring($i + 1) } }
$r = & $Script @arguments
[IO.File]::WriteAllText($Out, (@($r) -join "`n"), [Text.UTF8Encoding]::new($false))
exit $LASTEXITCODE
'@ | Set-Content -LiteralPath $wrapper -Encoding Ascii

function New-Package([string]$name, [string]$version) {
    $content = Join-Path $testRoot "payload-$name\StreemuPlay"; New-Item -ItemType Directory -Path $content -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $content 'StreemuPlay.Host.exe'), "fixture never executed $version")
    [IO.File]::WriteAllText((Join-Path $content 'LEIA-ME.md'), "leia-me $version")
    $files = foreach ($file in 'StreemuPlay.Host.exe', 'LEIA-ME.md') { @{ path = $file; sha256 = (Get-FileHash -LiteralPath (Join-Path $content $file) -Algorithm SHA256).Hash.ToLowerInvariant() } }
    @{ product = 'StreemuPlay'; version = $version; files = @($files) } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $content 'release.json') -Encoding UTF8
    $zip = Join-Path $testRoot "$name.zip"; Compress-Archive -LiteralPath $content -DestinationPath $zip
    return $zip
}
$v1 = New-Package 'v1' '1.0.0'; $v2 = New-Package 'v2' '2.0.0'; $v3 = New-Package 'v3' '3.0.0'

# Nunca cria o processo sem isolamento: exige Sandbox=<pasta dentro da pasta temporaria deste teste>. Cada argumento vai separado
# (nunca [string[]] por -File): o wrapper recebe uma única string "a=b|c" e a desmonta.
function Run-Installer([string[]]$pairs, [hashtable]$environment = @{}) {
    $given = @($pairs | Where-Object { $_ -like 'Sandbox=*' })
    if ($given.Count -ne 1 -or !$given[0].Substring(8).StartsWith($testRoot + [string][char]92, [StringComparison]::OrdinalIgnoreCase) -or $env:STREEMUPLAY_TESTE -ne '1') {
        throw 'Chamada ao instalador sem Sandbox dentro da pasta de teste (ou sem STREEMUPLAY_TESTE=1): recusada pelo proprio teste.'
    }
    $out = Join-Path $testRoot ([guid]::NewGuid().ToString('N') + '.out')
    $saved = @{}; foreach ($name in $environment.Keys) { $saved[$name] = [Environment]::GetEnvironmentVariable($name); [Environment]::SetEnvironmentVariable($name, $environment[$name]) }
    try { & $ps51 -NoProfile -ExecutionPolicy Bypass -File $wrapper -Script $installer -Out $out -Pairs ($pairs -join '|') | Out-Null; $code = $LASTEXITCODE }
    finally { foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) } }
    [pscustomobject]@{ Code = $code; Output = $(if (Test-Path -LiteralPath $out) { [IO.File]::ReadAllText($out) } else { '' }) }
}
# Roda o instalador num processo à parte e devolve o Process (para o teste agir enquanto ele espera em -PauseAt).
function Start-Installer([string[]]$pairs) {
    $given = @($pairs | Where-Object { $_ -like 'Sandbox=*' })
    if ($given.Count -ne 1 -or !$given[0].Substring(8).StartsWith($testRoot + [string][char]92, [StringComparison]::OrdinalIgnoreCase) -or $env:STREEMUPLAY_TESTE -ne '1') { throw 'Chamada sem Sandbox: recusada pelo proprio teste.' }
    $out = Join-Path $testRoot ([guid]::NewGuid().ToString('N') + '.out')
    $process = Start-Process -FilePath $ps51 -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $wrapper, '-Script', $installer, '-Out', $out, '-Pairs', ('"' + ($pairs -join '|') + '"') -PassThru -WindowStyle Hidden
    $owned.Add($process)
    [pscustomobject]@{ Process = $process; Out = $out }
}
function Finish-Installer($started) {
    if (!$started.Process.WaitForExit(90000)) { $started.Process.Kill(); throw 'O instalador não terminou.' }
    $started.Process.WaitForExit()
    [pscustomobject]@{ Code = $started.Process.ExitCode; Output = $(if (Test-Path -LiteralPath $started.Out) { [IO.File]::ReadAllText($started.Out) } else { '' }) }
}
function Wait-Paused([string]$sandbox, [string]$stageName) {
    $flag = Join-Path $sandbox "pausa-$stageName.aguardando"
    for ($i = 0; $i -lt 300 -and !(Test-Path -LiteralPath $flag); $i++) { Start-Sleep -Milliseconds 100 }
    if (!(Test-Path -LiteralPath $flag)) { throw "O instalador não chegou em $stageName." }
}
function Release-Pause([string]$sandbox, [string]$stageName) { [IO.File]::WriteAllText((Join-Path $sandbox "pausa-$stageName.liberar"), '') }

$closedPid = 2000000000 # pid que não existe: o app original já fechou
function Update-Args([string]$sandbox, [string]$zip, [string]$version, [string[]]$extra = @()) {
    $arguments = @("Package=$zip", "Sandbox=$sandbox", 'Update', "TargetVersion=$version", 'Quiet', 'HealthSeconds=3', 'WaitSeconds=3') + $extra
    if (!@($arguments | Where-Object { $_ -like 'WaitPid=*' }).Count) { $arguments += "WaitPid=$closedPid" }
    $arguments
}
function Install-V1([string]$name) {
    $sandbox = Join-Path $testRoot $name
    $r = Run-Installer @("Package=$v1", "Sandbox=$sandbox", 'Quiet')
    if ($r.Code -ne 0) { throw "Instalação base falhou ($name): $($r.Output)" }
    return $sandbox
}
function Programs([string]$sandbox) { Join-Path $sandbox 'Programs' }
function Text-Of([string]$folder) { $f = Join-Path $folder 'StreemuPlay.Host.exe'; if (Test-Path -LiteralPath $f) { [IO.File]::ReadAllText($f) } else { '<ausente>' } }
function Installed-Text([string]$sandbox) { Text-Of (Join-Path (Programs $sandbox) 'StreemuPlay') }
function Previous-Text([string]$sandbox) { Text-Of (Join-Path (Programs $sandbox) 'StreemuPlay.anterior') }
function Registered-Version([string]$sandbox) { (Get-ItemProperty -LiteralPath ('HKCU:\Software\StreemuPlay-InstallTest\' + (Split-Path -Leaf $sandbox) + '\Microsoft\Windows\CurrentVersion\Uninstall\StreemuPlay')).DisplayVersion }
function Result-Of([string]$sandbox) { $f = Join-Path $sandbox 'LocalAppData\StreemuPlay\updates\result.json'; if (Test-Path -LiteralPath $f) { [IO.File]::ReadAllText($f, $utf8) | ConvertFrom-Json } }
function Reopen-Log([string]$sandbox) { $f = Join-Path $sandbox 'LocalAppData\StreemuPlay\updates\reopen.log'; if (Test-Path -LiteralPath $f) { [IO.File]::ReadAllText($f) } else { '' } }
function Leftovers([string]$sandbox) { @(Get-ChildItem -LiteralPath (Programs $sandbox) -Force | Where-Object { $_.Name -match '^StreemuPlay\.(falhou|preparo|descartada)-' } | ForEach-Object { $_.Name }) }
# Árvore de uma pasta (caminho relativo + hash): prova de que o conteúdo foi preservado e nada foi aninhado nem copiado.
function Tree-Of([string]$folder) {
    if (!(Test-Path -LiteralPath $folder)) { return '<ausente>' }
    (@(Get-ChildItem -LiteralPath $folder -Recurse -File -Force | Sort-Object FullName | ForEach-Object { $_.FullName.Substring($folder.Length) + '=' + (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }) -join '|')
}
function Hold-File([string]$path) { $h = [IO.File]::Open($path, 'Open', 'Read', 'None'); $handles.Add($h); $h }
function Release-File($h) { try { $h.Dispose() } catch { }; [void]$handles.Remove($h) }
# Processo curto que já terminou (existiu e saiu de fato).
function New-ExitedProcess { $p = Start-Process -FilePath $ps51 -ArgumentList '-NoProfile', '-Command', 'exit 0' -PassThru -WindowStyle Hidden; $owned.Add($p); [void]$p.WaitForExit(20000); $p }

try {
    $sentinel = Join-Path $testRoot 'sentinela-fora.txt'; [IO.File]::WriteAllText($sentinel, 'nao apagar')

    # --- 1. arquivo preso depois da troca: a pasta nova não sai do lugar, a anterior fica inteira, nada aninhado ----------------------------
    foreach ($step in 'validating-install', 'removing-legacy') {
        $sb = Install-V1 "preso-$step"; $programs = Programs $sb
        $v1Tree = Tree-Of (Join-Path $programs 'StreemuPlay')
        $started = Start-Installer (Update-Args $sb $v2 '2.0.0' @("FailAt=$step", "PauseAt=$step"))
        Wait-Paused $sb $step
        $lock = Hold-File (Join-Path $programs 'StreemuPlay\LEIA-ME.md')
        try { Release-Pause $sb $step; $r = Finish-Installer $started } finally { Release-File $lock }
        Check ($r.Code -eq 1) "preso em ${step}: o instalador termina em 1"
        Check ((Tree-Of (Join-Path $programs 'StreemuPlay.anterior')) -eq $v1Tree) "preso em ${step}: a versão anterior continua inteira em StreemuPlay.anterior, byte a byte"
        Check (!(Test-Path -LiteralPath (Join-Path $programs 'StreemuPlay\StreemuPlay.anterior')) -and !(Test-Path -LiteralPath (Join-Path $programs 'StreemuPlay.anterior\StreemuPlay')) -and !(Test-Path -LiteralPath (Join-Path $programs 'StreemuPlay\StreemuPlay'))) "preso em ${step}: nada foi aninhado dentro de nenhuma das pastas"
        Check ((Installed-Text $sb) -eq 'fixture never executed 2.0.0' -and (Leftovers $sb).Count -eq 0) "preso em ${step}: a pasta nova ficou onde estava, sem pasta irmã nem cópia"
        $res = Result-Of $sb
        Check ($res.status -eq 'failed' -and $res.reason -match 'Falha simulada' -and $res.reason -match 'não pôde ser restaurada' -and $res.reason.Contains((Join-Path $programs 'StreemuPlay.anterior'))) "preso em ${step}: o resultado é honesto (failed, e diz onde a anterior está): $($res.status) / $($res.reason)"
        Check ((Reopen-Log $sb) -eq '') "preso em ${step}: não reabriu nenhuma versão (a pasta não voltou ao que era)"
        # Com a pasta liberada, uma nova execução converge para a versão nova.
        $r = Run-Installer (Update-Args $sb $v2 '2.0.0' @('SimulateHealth=ok'))
        Check ($r.Code -eq 0 -and (Installed-Text $sb) -eq 'fixture never executed 2.0.0' -and (Registered-Version $sb) -eq '2.0.0' -and (Leftovers $sb).Count -eq 0) "preso em ${step}: liberado o arquivo, outra execução conclui ($($r.Output))"
    }

    # --- 2. o mesmo sem arquivo preso: restaura, reabre a anterior e a pasta irmã some (também com a nova validada e depois falha) --------
    foreach ($step in 'validating-install', 'migrating-integrations', 'registering-uninstall', 'removing-legacy', 'opening-launcher') {
        $sb = Install-V1 "livre-$step"; $programs = Programs $sb
        $v1Tree = Tree-Of (Join-Path $programs 'StreemuPlay')
        $r = Run-Installer (Update-Args $sb $v2 '2.0.0' @("FailAt=$step", 'SimulateHealth=ok'))
        Check ($r.Code -eq 1 -and (Result-Of $sb).status -eq 'rolledback') "livre em ${step}: voltou ($((Result-Of $sb).status))"
        Check ((Tree-Of (Join-Path $programs 'StreemuPlay')) -eq $v1Tree -and !(Test-Path -LiteralPath (Join-Path $programs 'StreemuPlay\StreemuPlay.anterior'))) "livre em ${step}: StreemuPlay tem de volta o conteúdo da anterior, byte a byte, sem nada aninhado"
        Check ((Leftovers $sb).Count -eq 0) "livre em ${step}: nenhuma pasta irmã (falhou/preparo/descartada) sobrou"
        Check ((Registered-Version $sb) -eq '1.0.0') "livre em ${step}: a versão registrada voltou para a anterior"
        Check ((Reopen-Log $sb) -match '(?m)^previous ' -and !((Reopen-Log $sb) -match '(?m)^new .*\r?\n.*never')) "livre em ${step}: reabriu a anterior"
    }

    # --- 3. sobras de execuções anteriores: só o padrão exato, pasta real, filha direta; link e parecidos ficam -----------------------------------
    $sb = Install-V1 'sobras'; $programs = Programs $sb
    $outside = Join-Path $testRoot 'fora-do-destino'; New-Item -ItemType Directory -Path $outside -Force | Out-Null; [IO.File]::WriteAllText((Join-Path $outside 'jogo.sav'), 'save')
    $guid = { [guid]::NewGuid().ToString('N') }
    $junk = foreach ($kind in 'falhou', 'preparo', 'descartada') { $d = Join-Path $programs "StreemuPlay.$kind-$(& $guid)"; New-Item -ItemType Directory -Path "$d\sub" -Force | Out-Null; [IO.File]::WriteAllText("$d\sub\x.txt", 'x'); $d }
    $link = Join-Path $programs "StreemuPlay.falhou-$(& $guid)"; cmd /c mklink /J "$link" "$outside" | Out-Null
    $inner = Join-Path $programs "StreemuPlay.falhou-$(& $guid)"; New-Item -ItemType Directory -Path $inner -Force | Out-Null; cmd /c mklink /J "$inner\atalho" "$outside" | Out-Null
    $lookalikes = foreach ($name in 'StreemuPlay.falhou-abc', 'StreemuPlay.falhou-' + (& $guid).ToUpperInvariant(), 'StreemuPlay.outra-' + (& $guid), 'Outro.falhou-' + (& $guid)) { $d = Join-Path $programs $name; New-Item -ItemType Directory -Path $d -Force | Out-Null; [IO.File]::WriteAllText("$d\keep.txt", 'k'); $d }
    $r = Run-Installer (Update-Args $sb $v2 '2.0.0' @('SimulateHealth=ok'))
    Check ($r.Code -eq 0) "sobras: a atualização conclui ($($r.Output))"
    Check (@($junk | Where-Object { Test-Path -LiteralPath $_ }).Count -eq 0 -and !(Test-Path -LiteralPath $inner)) 'sobras: falhou/preparo/descartada com guid foram limpas (inclusive com link dentro)'
    Check ((Test-Path -LiteralPath (Join-Path $outside 'jogo.sav')) -and ((Get-Item -LiteralPath $link -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) 'sobras: o link com nome de sobra não foi apagado nem atravessado (destino intacto)'
    Check (@($lookalikes | Where-Object { !(Test-Path -LiteralPath "$_\keep.txt") }).Count -eq 0) 'sobras: pastas com nome parecido (guid curto, maiúsculas, outro tipo, outro prefixo) não foram tocadas'
    cmd /c rmdir "$link" | Out-Null

    # --- 4. reopen.log com e sem --lan, inclusive na volta e no caminho de falha -------------------------------------------------------------
    foreach ($withLan in $false, $true) {
        $suffix = if ($withLan) { ' --startup --lan' } else { ' --startup' }; $extra = if ($withLan) { @('Lan') } else { @() }
        $sb = Install-V1 "lan-$withLan"
        $r = Run-Installer (Update-Args $sb $v2 '2.0.0' (@('SimulateHealth=ok') + $extra))
        $line = @((Reopen-Log $sb) -split "`n" | Where-Object { $_ -like 'new *' })
        Check ($r.Code -eq 0 -and $line.Count -eq 1 -and $line[0].TrimEnd() -like "new *StreemuPlay.Host.exe$suffix") "reabertura da nova com Lan=${withLan}: registra os argumentos ($($line -join ';'))"
        Check (($line[0] -match '--lan') -eq $withLan) "reabertura da nova com Lan=${withLan}: --lan só aparece quando pedido"
        $sb = Install-V1 "lan-falha-$withLan"
        $r = Run-Installer (Update-Args $sb $v2 '2.0.0' (@('FailAt=registering-uninstall', 'SimulateHealth=ok') + $extra))
        $line = @((Reopen-Log $sb) -split "`n" | Where-Object { $_ -like 'previous *' })
        Check ($r.Code -eq 1 -and $line.Count -eq 1 -and $line[0].TrimEnd() -like "previous *StreemuPlay.Host.exe$suffix") "reabertura da anterior (volta) com Lan=${withLan}: ($($line -join ';'))"
        $sb = Install-V1 "lan-sem-saude-$withLan"
        $r = Run-Installer (Update-Args $sb $v2 '2.0.0' (@('SimulateHealth=none') + $extra))
        $lines = @((Reopen-Log $sb) -split "`n" | Where-Object { $_ })
        Check ($r.Code -eq 1 -and $lines.Count -eq 2 -and @($lines | Where-Object { $_.TrimEnd() -like "*StreemuPlay.Host.exe$suffix" }).Count -eq 2) "sem confirmação com Lan=${withLan}: nova e anterior reabertas com os mesmos argumentos ($($lines -join ';'))"
    }

    # --- 5. só reabre a anterior se o app original fechou de fato e nenhum host está aberto ---------------------------------------------------
    $sb = Install-V1 'sem-waitpid'
    $r = Run-Installer @("Package=$v2", "Sandbox=$sb", 'Update', 'TargetVersion=2.0.0', 'Quiet', 'HealthSeconds=3', 'WaitSeconds=3', 'FailAt=checking-integrity')
    Check ($r.Code -eq 1 -and (Result-Of $sb).status -eq 'failed' -and (Reopen-Log $sb) -eq '' -and (Installed-Text $sb) -eq 'fixture never executed 1.0.0') 'sem -WaitPid não se sabe se o app fechou: falha sem reabrir nada (nunca dois apps)'
    $sb = Install-V1 'waitpid-real'; $gone = New-ExitedProcess
    $r = Run-Installer (Update-Args $sb $v2 '2.0.0' @("WaitPid=$($gone.Id)", 'FailAt=checking-integrity'))
    Check ($r.Code -eq 1 -and (Reopen-Log $sb) -match '(?m)^previous ') 'o processo do -WaitPid existiu e saiu: a anterior é reaberta na falha'
    $sb = Install-V1 'host-aberto-depois'
    $started = Start-Installer (Update-Args $sb $v2 '2.0.0' @('FailAt=checking-integrity', 'PauseAt=checking-integrity'))
    Wait-Paused $sb 'checking-integrity'
    $hostCopy = Join-Path $sb 'Programs\StreemuPlay\StreemuPlay.Host.exe'
    $copy = Join-Path $testRoot 'host-copy-origem.exe'; Copy-Item -LiteralPath $ps51 -Destination $copy -Force
    $running = $null
    try {
        # outro host do mesmo executável abre depois da checagem inicial: a falha não pode reabrir um segundo
        Copy-Item -LiteralPath $ps51 -Destination $hostCopy -Force
        $running = Start-Process -FilePath $hostCopy -ArgumentList '-NoProfile', '-Command', 'Start-Sleep -Seconds 60' -PassThru -WindowStyle Hidden; $owned.Add($running)
        Start-Sleep -Milliseconds 800
        Release-Pause $sb 'checking-integrity'; $r = Finish-Installer $started
        Check ($r.Code -eq 1 -and (Reopen-Log $sb) -eq '') 'outro host abriu antes da falha: a anterior não é reaberta (nunca dois apps)'
    } finally { if ($running -and !$running.HasExited) { $running.Kill(); [void]$running.WaitForExit(10000) } }

    # --- 6. preparo dentro de Programs, também com TEMP inválido; some no sucesso e na falha ---------------------------------------------------------
    $badTemp = Join-Path $testRoot 'nao-existe\temp'
    foreach ($case in @(@{ n = 'sucesso'; f = @('SimulateHealth=ok'); code = 0 }, @{ n = 'falha'; f = @('FailAt=checking-integrity', 'SimulateHealth=ok'); code = 1 })) {
        $sb = Install-V1 "preparo-$($case.n)"; $programs = Programs $sb
        $started = $null
        $saved = @{ TEMP = $env:TEMP; TMP = $env:TMP }
        try {
            $env:TEMP = $badTemp; $env:TMP = $badTemp
            $started = Start-Installer (Update-Args $sb $v2 '2.0.0' ($case.f + @('PauseAt=checking-integrity')))
        } finally { $env:TEMP = $saved.TEMP; $env:TMP = $saved.TMP }
        Wait-Paused $sb 'checking-integrity'
        $prep = @(Get-ChildItem -LiteralPath $programs -Directory -Force | Where-Object { $_.Name -match '^StreemuPlay\.preparo-[0-9a-f]{32}$' })
        Check ($prep.Count -eq 1 -and (Test-Path -LiteralPath (Join-Path $prep[0].FullName 'StreemuPlay\release.json'))) "preparo ($($case.n)): o pacote foi extraído numa pasta única StreemuPlay.preparo-<guid> dentro de Programs, com TEMP inválido"
        Release-Pause $sb 'checking-integrity'; $r = Finish-Installer $started
        Check ($r.Code -eq $case.code) "preparo ($($case.n)): termina com $($case.code) ($($r.Output))"
        Check ((Leftovers $sb).Count -eq 0 -and @(Get-ChildItem -LiteralPath $badTemp -Recurse -Force -File -ErrorAction SilentlyContinue).Count -eq 0) "preparo ($($case.n)): a pasta de preparo sumiu e nada foi escrito no TEMP inválido"
    }
    # Instalação manual (sem -Update) também não usa o TEMP.
    $sb = Join-Path $testRoot 'preparo-manual'
    $r = Run-Installer @("Package=$v1", "Sandbox=$sb", 'Quiet') @{ TEMP = $badTemp; TMP = $badTemp }
    Check ($r.Code -eq 0 -and (Installed-Text $sb) -eq 'fixture never executed 1.0.0' -and (Leftovers $sb).Count -eq 0) "instalação manual com TEMP inválido: instala e não deixa preparo ($($r.Code) $($r.Output))"

    # --- 7. link dentro das pastas nunca é atravessado: o destino fica intacto -------------------------------------------------------------------
    $sb = Install-V1 'links'; $programs = Programs $sb
    New-Item -ItemType Directory -Path (Join-Path $testRoot 'alvo-link') -Force | Out-Null; $alvo = Join-Path $testRoot 'alvo-link'
    [IO.File]::WriteAllText((Join-Path $alvo 'jogo.sav'), 'save'); New-Item -ItemType Directory -Path "$alvo\pasta" -Force | Out-Null; [IO.File]::WriteAllText("$alvo\pasta\a.txt", 'a')
    cmd /c mklink /J (Join-Path $programs 'StreemuPlay\atalho') "$alvo" | Out-Null
    $r = Run-Installer (Update-Args $sb $v2 '2.0.0' @('SimulateHealth=ok')) # a 1.0.0 (com o link) vira a anterior
    Check ($r.Code -eq 0 -and (Test-Path -LiteralPath (Join-Path $programs 'StreemuPlay.anterior\atalho'))) 'link: a atualização move a pasta com o link como está'
    $r = Run-Installer (Update-Args $sb $v3 '3.0.0' @('SimulateHealth=ok')) # a anterior (com o link) é descartada
    Check ($r.Code -eq 0 -and (Installed-Text $sb) -eq 'fixture never executed 3.0.0' -and (Previous-Text $sb) -eq 'fixture never executed 2.0.0') 'link: descartar a anterior com link dentro conclui'
    Check ((Test-Path -LiteralPath "$alvo\jogo.sav") -and (Test-Path -LiteralPath "$alvo\pasta\a.txt") -and (Leftovers $sb).Count -eq 0) 'link: o destino do link ficou intacto e a cópia descartada saiu'
    # Falha com link dentro da pasta afastada na volta: o destino também fica intacto.
    $sb = Install-V1 'links-volta'; $programs = Programs $sb
    $r = Run-Installer (Update-Args $sb $v2 '2.0.0' @('FailAt=registering-uninstall', 'SimulateHealth=ok'))
    Check ($r.Code -eq 1 -and (Installed-Text $sb) -eq 'fixture never executed 1.0.0') 'link: base para a volta'
    $started = Start-Installer (Update-Args $sb $v3 '3.0.0' @('FailAt=registering-uninstall', 'PauseAt=validating-install'))
    Wait-Paused $sb 'validating-install'
    cmd /c mklink /J (Join-Path $programs 'StreemuPlay\intruso') "$alvo" | Out-Null # link dentro da pasta nova, que será afastada e limpa
    Release-Pause $sb 'validating-install'; $r = Finish-Installer $started
    Check ($r.Code -eq 1 -and (Test-Path -LiteralPath "$alvo\jogo.sav") -and (Test-Path -LiteralPath "$alvo\pasta\a.txt") -and (Installed-Text $sb) -eq 'fixture never executed 1.0.0' -and (Leftovers $sb).Count -eq 0) 'link: link dentro da pasta nova afastada na volta é apagado como link; destino e anterior intactos'

    # --- 8. instalação manual: volta antes de mexer nas integrações, não depois ---------------------------------------------------------------------
    $sb = Install-V1 'manual-antes'; $programs = Programs $sb
    $r = Run-Installer @("Package=$v2", "Sandbox=$sb", 'Quiet', 'FailAt=migrating-integrations')
    Check ($r.Code -eq 1 -and (Installed-Text $sb) -eq 'fixture never executed 1.0.0' -and (Leftovers $sb).Count -eq 0 -and $r.Output -match 'restaurada') "manual: falha antes das integrações restaura a anterior e diz isso ($($r.Output))"
    Check ((Registered-Version $sb) -eq '1.0.0') 'manual: antes das integrações a versão registrada não mudou'
    $sb = Install-V1 'manual-depois'; $programs = Programs $sb
    $r = Run-Installer @("Package=$v2", "Sandbox=$sb", 'Quiet', 'FailAt=registering-uninstall')
    Check ($r.Code -eq 1 -and (Installed-Text $sb) -eq 'fixture never executed 2.0.0' -and (Previous-Text $sb) -eq 'fixture never executed 1.0.0' -and $r.Output -match 'integrações do Windows já tinham sido alteradas') "manual: falha depois das integrações NÃO volta a pasta e explica ($($r.Output))"
    $sb = Join-Path $testRoot 'manual-nova'
    $r = Run-Installer @("Package=$v1", "Sandbox=$sb", 'Quiet', 'FailAt=validating-install')
    Check ($r.Code -eq 1 -and !(Test-Path -LiteralPath (Join-Path (Programs $sb) 'StreemuPlay')) -and (Leftovers $sb).Count -eq 0) 'manual, instalação nova: falha na validação remove a instalação incompleta'

    # --- 9. trava de atualização: vale também na instalação manual; solta em toda saída -------------------------------------------------------------
    $sb = Install-V1 'trava-manual'; $leaf = Split-Path -Leaf $sb
    $held = New-Object Threading.Mutex($false, "Local\StreemuPlay-Update-$leaf"); $mutexes.Add($held); [void]$held.WaitOne(0)
    $before = Tree-Of (Programs $sb)
    $r = Run-Installer @("Package=$v2", "Sandbox=$sb", 'Quiet')
    Check ($r.Code -eq 1 -and $r.Output -match 'em andamento' -and (Tree-Of (Programs $sb)) -eq $before) "trava: instalação manual recusa enquanto outra atualização corre e não altera nada ($($r.Output))"
    $held.ReleaseMutex()
    foreach ($case in @(@{ n = 'ok'; a = @('SimulateHealth=ok') }, @{ n = 'falha'; a = @('FailAt=checking-integrity') }, @{ n = 'sem confirmação com a nova viva'; a = @('SimulateHealth=none') }, @{ n = 'recusa'; a = @('FailAt=extracting-package') })) {
        $sb = Install-V1 ('trava-solta-' + ($case.n -replace '\W', '')); $leaf = Split-Path -Leaf $sb
        $r = Run-Installer (Update-Args $sb $v2 '2.0.0' $case.a)
        $probe = New-Object Threading.Mutex($false, "Local\StreemuPlay-Update-$leaf"); $mutexes.Add($probe)
        $free = $probe.WaitOne(0); if ($free) { $probe.ReleaseMutex() }
        Check $free "trava: solta depois de $($case.n) (código $($r.Code))"
    }
} finally {
    foreach ($h in @($handles)) { try { $h.Dispose() } catch { } }
    foreach ($process in $owned) { try { if (!$process.HasExited) { $process.Kill() } } catch { } }
    foreach ($mutex in $mutexes) { try { $mutex.Dispose() } catch { } }
    Get-ChildItem -LiteralPath $testRoot -Directory -ErrorAction SilentlyContinue | ForEach-Object { Remove-Item -LiteralPath ('HKCU:\Software\StreemuPlay-InstallTest\' + $_.Name) -Recurse -Force -ErrorAction SilentlyContinue }
    if ((Test-Path -LiteralPath 'HKCU:\Software\StreemuPlay-InstallTest') -and !@(Get-ChildItem -LiteralPath 'HKCU:\Software\StreemuPlay-InstallTest' -ErrorAction SilentlyContinue).Count) { Remove-Item -LiteralPath 'HKCU:\Software\StreemuPlay-InstallTest' -Force -ErrorAction SilentlyContinue }
    $absolute = [IO.Path]::GetFullPath($testRoot)
    if ($absolute.StartsWith([IO.Path]::GetFullPath($env:TEMP).TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($absolute) -like 'sp-install-rollback-*') {
        # Junções primeiro (rmdir apaga só o link), para a limpeza nunca atravessar para fora.
        Get-ChildItem -LiteralPath $absolute -Recurse -Force -Attributes ReparsePoint -ErrorAction SilentlyContinue | ForEach-Object { cmd /c rmdir "$($_.FullName)" 2>$null | Out-Null }
        for ($i = 0; $i -lt 5 -and (Test-Path -LiteralPath $absolute); $i++) { try { Remove-Item -LiteralPath $absolute -Recurse -Force } catch { Start-Sleep -Milliseconds 500 } }
    }
}
if ($failures) { Write-Output "FAIL: $failures verificacoes da volta da pasta do programa falharam."; exit 1 }
Write-Output 'PASS: volta da pasta do programa (arquivo preso, sem arquivo preso, sobras, preparo, links, -Lan, reabertura segura, manual e trava).'
