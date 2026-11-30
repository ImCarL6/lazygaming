$ErrorActionPreference = 'Stop'
$env:STREEMUPLAY_TESTE = '1' # instalador e desinstalador recusam rodar sem isolamento
# Instalador em modo -Update, sempre em raiz isolada (-Sandbox): sucesso, falha em cada etapa com volta da versão anterior,
# pacote ruim, programa aberto, espera que estoura, versão nova que não confirma, outra atualização em curso e reexecução.
# Nunca toca no perfil real, no registro real (só HKCU\Software\StreemuPlay-InstallTest), em atalhos reais nem em tarefas
# agendadas. Os únicos processos criados são os de espera deste teste, encerrados por ele mesmo.
$projectRoot = Split-Path -Parent $PSScriptRoot
$ps51 = "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe"
$testRoot = Join-Path ([IO.Path]::GetFullPath($env:TEMP)) ('sp-install-update-' + [guid]::NewGuid().ToString('N'))
$utf8 = [Text.UTF8Encoding]::new($false)
$failures = 0
$owned = New-Object System.Collections.Generic.List[System.Diagnostics.Process]
$mutexes = New-Object System.Collections.Generic.List[Threading.Mutex]
function Check([bool]$ok, [string]$name) { if ($ok) { Write-Output "PASS $name" } else { Write-Output "FAIL $name"; $script:failures++ } }

# Mesma conversão do Construir-Instalador-PC.ps1: fontes sem BOM, cópia de trabalho com BOM.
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

function New-Package([string]$name, [string]$version, [string]$product = 'StreemuPlay', [switch]$Corrupt, [switch]$Unsafe) {
    $content = Join-Path $testRoot "payload-$name\StreemuPlay"; New-Item -ItemType Directory -Path $content -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $content 'StreemuPlay.Host.exe'), "fixture never executed $version")
    [IO.File]::WriteAllText((Join-Path $content 'LEIA-ME.md'), "leia-me $version")
    $files = foreach ($file in 'StreemuPlay.Host.exe', 'LEIA-ME.md') { @{ path = $file; sha256 = (Get-FileHash -LiteralPath (Join-Path $content $file) -Algorithm SHA256).Hash.ToLowerInvariant() } }
    @{ product = $product; version = $version; files = @($files) } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $content 'release.json') -Encoding UTF8
    if ($Corrupt) { [IO.File]::WriteAllText((Join-Path $content 'LEIA-ME.md'), 'adulterado') }
    $zip = Join-Path $testRoot "$name.zip"
    Compress-Archive -LiteralPath $content -DestinationPath $zip
    if ($Unsafe) {
        Add-Type -AssemblyName System.IO.Compression
        $archive = [IO.Compression.ZipFile]::Open($zip, 'Update')
        $entry = $archive.CreateEntry('StreemuPlay/../fugiu.txt'); $writer = New-Object IO.StreamWriter($entry.Open()); $writer.Write('x'); $writer.Dispose(); $archive.Dispose()
    }
    return $zip
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$v1 = New-Package 'v1' '1.0.0'; $v2 = New-Package 'v2' '2.0.0'

function Run-Installer([string]$sandbox, [string[]]$pairs) {
    # Nunca cria o processo sem isolamento: exige Sandbox=<pasta dentro da pasta temporaria deste teste>.
    $given = @($pairs | Where-Object { $_ -like 'Sandbox=*' })
    if ($given.Count -ne 1 -or !$given[0].Substring(8).StartsWith($testRoot + [string][char]92, [StringComparison]::OrdinalIgnoreCase) -or $env:STREEMUPLAY_TESTE -ne '1') {
        throw 'Chamada ao instalador sem Sandbox dentro da pasta de teste (ou sem STREEMUPLAY_TESTE=1): recusada pelo proprio teste.'
    }
    $out = Join-Path $testRoot ([guid]::NewGuid().ToString('N') + '.out')
    & $ps51 -NoProfile -ExecutionPolicy Bypass -File $wrapper -Script $installer -Out $out -Pairs ($pairs -join '|') | Out-Null
    [pscustomobject]@{ Code = $LASTEXITCODE; Output = $(if (Test-Path -LiteralPath $out) { [IO.File]::ReadAllText($out) } else { '' }) }
}
# Mesma trava de Run-Installer, mas sem esperar: devolve o processo e o arquivo de saída (para mexer na pasta enquanto o instalador roda).
function Start-Installer([string[]]$pairs) {
    $given = @($pairs | Where-Object { $_ -like 'Sandbox=*' })
    if ($given.Count -ne 1 -or !$given[0].Substring(8).StartsWith($testRoot + [string][char]92, [StringComparison]::OrdinalIgnoreCase) -or $env:STREEMUPLAY_TESTE -ne '1') {
        throw 'Chamada ao instalador sem Sandbox dentro da pasta de teste (ou sem STREEMUPLAY_TESTE=1): recusada pelo proprio teste.'
    }
    $out = Join-Path $testRoot ([guid]::NewGuid().ToString('N') + '.out')
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$wrapper`"", '-Script', "`"$installer`"", '-Out', "`"$out`"", '-Pairs', "`"$($pairs -join '|')`"")
    $process = Start-Process -FilePath $ps51 -ArgumentList $arguments -PassThru -WindowStyle Hidden; $owned.Add($process)
    $null = $process.Handle # sem isso o ExitCode pode vir vazio depois de a espera terminar
    [pscustomobject]@{ Process = $process; Out = $out }
}
function Install-V1([string]$name) {
    $sandbox = Join-Path $testRoot $name
    $r = Run-Installer $sandbox @("Package=$v1", "Sandbox=$sandbox", 'Quiet')
    if ($r.Code -ne 0) { throw "Instalação base falhou ($name): $($r.Output)" }
    $data = Join-Path $sandbox 'LocalAppData\StreemuPlay'; New-Item -ItemType Directory -Path "$data\library\covers", "$data\webview-profile" -Force | Out-Null
    [IO.File]::WriteAllText("$data\pc-settings.json", '{"AutoUpdate":false,"ControllerSource":"dualsense","CampoDoFuturo":{"a":1}}')
    [IO.File]::WriteAllText("$data\pairing.json", '{"Identity":"fixture"}'); [IO.File]::WriteAllBytes("$data\streemu-ponte.dat", [byte[]](1, 2, 3, 250))
    [IO.File]::WriteAllText("$data\library\settings.json", '{"Folders":[]}'); [IO.File]::WriteAllBytes("$data\library\covers\a.jpg", [byte[]](9, 8))
    [IO.File]::WriteAllText("$data\webview-profile\Local Storage", 'localStorage')
    return $sandbox
}
# O host sempre passa -WaitPid (o dele, que sai logo depois de iniciar o instalador). Pid que já não existe = app original já fechado:
# só então a versão anterior pode ser reaberta numa falha. Sem -WaitPid o instalador não sabe se o app fechou e não reabre nada.
$closedPid = 2000000000
function Update-Args([string]$sandbox, [string]$zip, [string]$version, [string[]]$extra = @()) {
    $arguments = @("Package=$zip", "Sandbox=$sandbox", 'Update', "TargetVersion=$version", 'Quiet', 'HealthSeconds=3', 'WaitSeconds=3') + $extra
    if (!@($arguments | Where-Object { $_ -like 'WaitPid=*' }).Count) { $arguments += "WaitPid=$closedPid" }
    $arguments
}
# Tudo que uma atualização não pode mexer: dados do app, atalhos, Run do registro e protocolo. (updates/ é a área do atualizador.)
function Protected-State([string]$sandbox) {
    $parts = @()
    foreach ($dir in 'LocalAppData', 'StartMenu', 'Desktop') {
        $root = Join-Path $sandbox $dir
        if (Test-Path -LiteralPath $root) {
            $parts += Get-ChildItem -LiteralPath $root -Recurse -File -Force | Where-Object { $_.FullName -notmatch '\\(updates|diagnostics)\\' } | Sort-Object FullName |
                ForEach-Object { $_.FullName.Substring($sandbox.Length) + '=' + (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash + '@' + $_.LastWriteTimeUtc.Ticks }
        }
    }
    $registry = 'HKCU:\Software\StreemuPlay-InstallTest\' + (Split-Path -Leaf $sandbox)
    foreach ($sub in 'Microsoft\Windows\CurrentVersion\Run', 'Classes') {
        $path = "$registry\$sub"
        if (Test-Path -LiteralPath $path) { $parts += Get-ChildItem -LiteralPath $path -Recurse | ForEach-Object { $_.Name + '=' + ((Get-ItemProperty -LiteralPath $_.PSPath | Out-String).Trim()) } }
    }
    $parts -join "`n"
}
function Installed-Text([string]$sandbox) { [IO.File]::ReadAllText((Join-Path $sandbox 'Programs\StreemuPlay\StreemuPlay.Host.exe')) }
function Registered-Version([string]$sandbox) { (Get-ItemProperty -LiteralPath ('HKCU:\Software\StreemuPlay-InstallTest\' + (Split-Path -Leaf $sandbox) + '\Microsoft\Windows\CurrentVersion\Uninstall\StreemuPlay')).DisplayVersion }
function Result-Of([string]$sandbox) { $f = Join-Path $sandbox 'LocalAppData\StreemuPlay\updates\result.json'; if (Test-Path -LiteralPath $f) { [IO.File]::ReadAllText($f, $utf8) | ConvertFrom-Json } }
function Reopen-Log([string]$sandbox) { $f = Join-Path $sandbox 'LocalAppData\StreemuPlay\updates\reopen.log'; if (Test-Path -LiteralPath $f) { [IO.File]::ReadAllText($f) } else { '' } }
function Intact-V1([string]$sandbox, [string]$label) {
    Check ((Installed-Text $sandbox) -eq 'fixture never executed 1.0.0') "$label : programa continua na versão anterior"
    Check ((Registered-Version $sandbox) -eq '1.0.0') "$label : versão registrada continua a anterior"
}

try {
    # --- sucesso -----------------------------------------------------------------------------------------------------
    $sb = Install-V1 'ok'; $before = Protected-State $sb
    $r = Run-Installer $sb (Update-Args $sb $v2 '2.0.0' @('SimulateHealth=ok'))
    Check ($r.Code -eq 0) "atualização com sucesso termina em 0 ($($r.Output))"
    Check ((Installed-Text $sb) -eq 'fixture never executed 2.0.0') 'programa passou para a versão nova'
    Check ((Registered-Version $sb) -eq '2.0.0') 'versão registrada atualizada'
    Check ((Result-Of $sb).status -eq 'ok' -and (Result-Of $sb).from -eq '1.0.0' -and (Result-Of $sb).to -eq '2.0.0') 'resultado ok com de/para'
    Check ((Reopen-Log $sb) -match '(?m)^new ') 'reabriu a versão nova (--startup, sem janela)'
    Check (Test-Path -LiteralPath (Join-Path $sb 'Programs\StreemuPlay.anterior\StreemuPlay.Host.exe')) 'versão anterior guardada até a próxima'
    Check ((Protected-State $sb) -eq $before) 'dados, biblioteca, capas, pareamento, ponte, perfil do WebView2, atalhos, Run e protocolo ficaram idênticos'
    Check (!(Test-Path -LiteralPath (Join-Path $sb 'LocalAppData\StreemuPlay\updates\result.json.tmp'))) 'sem arquivo temporário sobrando'

    # --- reexecução --------------------------------------------------------------------------------------------------
    $r = Run-Installer $sb (Update-Args $sb $v2 '2.0.0' @('SimulateHealth=ok'))
    Check ($r.Code -eq 0 -and (Installed-Text $sb) -eq 'fixture never executed 2.0.0') 'repetir a mesma atualização não quebra nada'
    Check ((Protected-State $sb) -eq $before) 'repetição também não tocou nos dados'
    $r = Run-Installer $sb @("Package=$v2", "Sandbox=$sb", 'Quiet')
    Check ($r.Code -eq 0 -and (Registered-Version $sb) -eq '2.0.0') 'instalação normal por cima da atualizada funciona'

    # --- falha em cada etapa: volta a anterior e reabre a anterior; depois uma nova tentativa passa ----------------------
    foreach ($step in 'extracting-package', 'checking-integrity', 'replacing-program', 'validating-install', 'migrating-integrations', 'registering-uninstall', 'removing-legacy', 'opening-launcher') {
        $sb = Install-V1 "falha-$step"; $before = Protected-State $sb
        $r = Run-Installer $sb (Update-Args $sb $v2 '2.0.0' @("FailAt=$step", 'SimulateHealth=ok'))
        Check ($r.Code -eq 1) "falha simulada em $step termina em 1"
        Intact-V1 $sb "falha em $step"
        $res = Result-Of $sb
        Check (@('failed', 'rolledback') -contains $res.status -and $res.reason -match 'Falha simulada') "falha em $step : resultado explica o motivo ($($res.status))"
        Check ((Reopen-Log $sb) -match '(?m)^previous ') "falha em $step : reabriu a versão anterior"
        Check (!((Reopen-Log $sb) -match '(?m)^new ')) "falha em $step : não deixou a nova aberta"
        Check ((Protected-State $sb) -eq $before) "falha em $step : dados, atalhos e Run intactos"
        $r = Run-Installer $sb (Update-Args $sb $v2 '2.0.0' @('SimulateHealth=ok'))
        Check ($r.Code -eq 0 -and (Installed-Text $sb) -eq 'fixture never executed 2.0.0') "depois da falha em $step uma nova execução conclui"
    }

    # --- pacote ruim: nada muda --------------------------------------------------------------------------------------
    $bad = @(
        @{ name = 'hash errado'; zip = (New-Package 'corrompido' '2.0.0' -Corrupt); version = '2.0.0'; text = 'corrompido' },
        @{ name = 'caminho inseguro'; zip = (New-Package 'inseguro' '2.0.0' -Unsafe); version = '2.0.0'; text = 'inseguro' },
        @{ name = 'outro produto'; zip = (New-Package 'produto' '2.0.0' 'Outro'); version = '2.0.0'; text = 'outro produto' },
        @{ name = 'versão diferente da esperada'; zip = $v2; version = '3.0.0'; text = 'não é da versão|versão' },
        @{ name = 'arquivo inexistente'; zip = (Join-Path $testRoot 'nao-existe.zip'); version = '2.0.0'; text = '.' })
    foreach ($case in $bad) {
        $sb = Install-V1 ('ruim-' + ($case.name -replace '\W', '')); $before = Protected-State $sb
        $r = Run-Installer $sb (Update-Args $sb $case.zip $case.version @('SimulateHealth=ok'))
        Check ($r.Code -eq 1) "pacote com $($case.name) é recusado"
        Intact-V1 $sb "pacote com $($case.name)"
        Check ((Result-Of $sb).status -eq 'failed') "pacote com $($case.name) : resultado failed"
        Check ((Protected-State $sb) -eq $before) "pacote com $($case.name) : dados intactos"
        Check (!(Test-Path -LiteralPath (Join-Path $sb 'Programs\fugiu.txt')) -and !(Test-Path -LiteralPath (Join-Path $sb 'fugiu.txt'))) "pacote com $($case.name) : nada escrito fora da pasta"
    }

    # --- programa aberto: desiste sem mudar nada e sem encerrar ninguém --------------------------------------------------
    $sb = Install-V1 'aberto'; $before = Protected-State $sb
    $hostExe = Join-Path $sb 'Programs\StreemuPlay\StreemuPlay.Host.exe'
    Copy-Item -LiteralPath $ps51 -Destination $hostExe -Force
    $running = Start-Process -FilePath $hostExe -ArgumentList '-NoProfile', '-Command', 'Start-Sleep -Seconds 90' -PassThru -WindowStyle Hidden; $owned.Add($running)
    Start-Sleep -Milliseconds 800
    $r = Run-Installer $sb (Update-Args $sb $v2 '2.0.0' @('SimulateHealth=ok'))
    Check ($r.Code -eq 1) 'com o programa aberto a atualização desiste'
    $res = Result-Of $sb
    Check ($res.status -eq 'aborted' -and $res.reason -match 'aberto') "desistência vira 'aborted' (não conta falha da versão) com o motivo ($($res.status))"
    Check (!$running.HasExited) 'o programa aberto não foi encerrado pelo instalador'
    Check ((Registered-Version $sb) -eq '1.0.0' -and !(Test-Path -LiteralPath (Join-Path $sb 'Programs\StreemuPlay.anterior'))) 'nada foi trocado'
    Check ((Reopen-Log $sb) -eq '') 'não reabriu nada (a versão anterior ainda está aberta)'
    Check ((Protected-State $sb) -eq $before) 'dados intactos'
    $running.Kill(); $running.WaitForExit(5000) | Out-Null

    # --- espera pelo fechamento: estoura e desiste; termina a tempo e segue ----------------------------------------------
    $sb = Install-V1 'espera'; $before = Protected-State $sb
    $sleeper = Start-Process -FilePath $ps51 -ArgumentList '-NoProfile', '-Command', 'Start-Sleep -Seconds 90' -PassThru -WindowStyle Hidden; $owned.Add($sleeper)
    $r = Run-Installer $sb (Update-Args $sb $v2 '2.0.0' @("WaitPid=$($sleeper.Id)", 'WaitSeconds=2', 'SimulateHealth=ok'))
    Check ($r.Code -eq 1 -and (Result-Of $sb).status -eq 'aborted' -and (Result-Of $sb).reason -match 'fechou a tempo') 'espera que estoura: desiste com o motivo'
    Check (!$sleeper.HasExited -and (Installed-Text $sb) -eq 'fixture never executed 1.0.0' -and (Protected-State $sb) -eq $before) 'espera que estoura: ninguém foi encerrado, nada mudou'
    $sleeper.Kill(); $sleeper.WaitForExit(5000) | Out-Null
    $short = Start-Process -FilePath $ps51 -ArgumentList '-NoProfile', '-Command', 'Start-Sleep -Seconds 2' -PassThru -WindowStyle Hidden; $owned.Add($short)
    $r = Run-Installer $sb (Update-Args $sb $v2 '2.0.0' @("WaitPid=$($short.Id)", 'WaitSeconds=30', 'SimulateHealth=ok'))
    Check ($r.Code -eq 0 -and (Installed-Text $sb) -eq 'fixture never executed 2.0.0') 'o app fecha a tempo: a atualização segue'

    # --- sessão pendente: desiste sem contar falha e reabre o app; sobra na pasta antiga não impede --------------------
    foreach ($name in 'session.json', 'display-verification.json') {
        $sb = Install-V1 ('pendente-' + $name.Split('.')[0])
        $pendingFile = Join-Path $sb "LocalAppData\StreemuPlay\$name"
        New-Item -ItemType Directory -Path (Split-Path -Parent $pendingFile) -Force | Out-Null
        [IO.File]::WriteAllText($pendingFile, '{}')
        $before = Protected-State $sb
        $gone = Start-Process -FilePath $ps51 -ArgumentList '-NoProfile', '-Command', 'exit' -PassThru -WindowStyle Hidden; $owned.Add($gone); $gone.WaitForExit()
        $r = Run-Installer $sb (Update-Args $sb $v2 '2.0.0' @("WaitPid=$($gone.Id)", 'SimulateHealth=ok'))
        Check ($r.Code -eq 1 -and (Result-Of $sb).status -eq 'aborted' -and (Result-Of $sb).reason -match 'pendente') "$name pendente: desiste sem contar falha da versão"
        Check ((Reopen-Log $sb) -match '(?m)^previous ') "$name pendente: o app que fechou é reaberto"
        Check ((Installed-Text $sb) -eq 'fixture never executed 1.0.0' -and (Protected-State $sb) -eq $before) "$name pendente: nada mudou"
    }
    $sb = Install-V1 'sobra-antiga'
    $legacyFile = Join-Path $sb 'LocalAppData\LazyGaming\session.json'
    New-Item -ItemType Directory -Path (Split-Path -Parent $legacyFile) -Force | Out-Null
    [IO.File]::WriteAllText($legacyFile, '{}')
    $r = Run-Installer $sb (Update-Args $sb $v2 '2.0.0' @('SimulateHealth=ok'))
    Check ($r.Code -eq 0 -and (Installed-Text $sb) -eq 'fixture never executed 2.0.0' -and (Test-Path -LiteralPath $legacyFile)) 'sobra na pasta antiga não impede a atualização e não é apagada'
    # O app lê o resultado ao abrir: ele precisa existir antes da reabertura.
    $failureBlock = [IO.File]::ReadAllText((Join-Path $projectRoot 'scripts\Instalar-StreemuPlay.ps1'), [Text.UTF8Encoding]::new($false))
    Check ($failureBlock.IndexOf('Write-UpdateResult $outcome') -gt 0 -and $failureBlock.IndexOf('Write-UpdateResult $outcome') -lt $failureBlock.IndexOf("Reopen `$exe `$target 'previous'")) 'o resultado é gravado antes de reabrir a anterior'

    # --- versão nova que não confirma: volta a anterior ------------------------------------------------------------------
    $sb = Install-V1 'sem-saude'; $before = Protected-State $sb
    $r = Run-Installer $sb (Update-Args $sb $v2 '2.0.0' @('SimulateHealth=none'))
    Check ($r.Code -eq 1) 'sem confirmação de saúde a atualização falha'
    Intact-V1 $sb 'sem confirmação'
    Check ((Result-Of $sb).status -eq 'rolledback' -and (Result-Of $sb).reason -match 'confirmou') 'sem confirmação: resultado rolledback com o motivo'
    $log = Reopen-Log $sb
    Check ($log -match '(?m)^new ' -and $log -match '(?m)^previous ') 'sem confirmação: abriu a nova, depois reabriu a anterior'
    Check ((Protected-State $sb) -eq $before) 'sem confirmação: dados intactos'

    # --- outra atualização em andamento (mesma exclusão mútua) -----------------------------------------------------------
    $sb = Install-V1 'mutex'; $before = Protected-State $sb
    $held = New-Object Threading.Mutex($false, 'Local\StreemuPlay-Update-mutex'); $mutexes.Add($held); [void]$held.WaitOne(0)
    $r = Run-Installer $sb (Update-Args $sb $v2 '2.0.0' @('SimulateHealth=ok'))
    Check ($r.Code -eq 1 -and (Result-Of $sb).status -eq 'aborted' -and (Result-Of $sb).reason -match 'outra atualização') 'com outra atualização em curso esta não mexe em nada'
    Check ((Installed-Text $sb) -eq 'fixture never executed 1.0.0' -and (Reopen-Log $sb) -eq '' -and (Protected-State $sb) -eq $before) 'outra atualização em curso: nada trocado nem reaberto'
    $held.ReleaseMutex()
    $r = Run-Installer $sb (Update-Args $sb $v2 '2.0.0' @('SimulateHealth=ok'))
    Check ($r.Code -eq 0) 'liberada a exclusão, a atualização conclui'

    # --- queda no meio da troca: sem programa e com a pasta anterior, a anterior volta antes de tudo ----------------------
    $sb = Install-V1 'queda'
    Move-Item -LiteralPath (Join-Path $sb 'Programs\StreemuPlay') -Destination (Join-Path $sb 'Programs\StreemuPlay.anterior')
    $r = Run-Installer $sb (Update-Args $sb $v2 '2.0.0' @('FailAt=checking-integrity', 'SimulateHealth=ok'))
    Check ((Installed-Text $sb) -eq 'fixture never executed 1.0.0') 'queda no meio da troca: a versão anterior volta mesmo quando a nova falha'
    $r = Run-Installer $sb (Update-Args $sb $v2 '2.0.0' @('SimulateHealth=ok'))
    Check ($r.Code -eq 0 -and (Installed-Text $sb) -eq 'fixture never executed 2.0.0') 'e uma nova execução conclui'

    # --- arquivo da pasta instalada ainda aberto na hora da troca (processo do navegador interno, antivírus) ---------------
    # O instalador para na etapa replacing-program (-PauseAt); o teste abre um arquivo da pasta instalada sem permitir renomear a
    # pasta e solta depois de alguns segundos (a atualização precisa passar, tentando de novo) ou só depois do prazo (precisa falhar e
    # desfazer, com a versão anterior intacta). Só dentro do Sandbox, nunca no perfil real.
    # $stage: etapa em que o instalador para (replacing-program: a troca; validating-install com FailAt: a volta atrás depois da troca).
    function Update-With-Locked-File([string]$sandbox, [string]$zip, [string]$version, [int]$retrySeconds, [int]$holdSeconds, [string]$stage = 'replacing-program', [string[]]$extra = @()) {
        foreach ($suffix in 'aguardando', 'liberar') { Remove-Item -LiteralPath (Join-Path $sandbox "pausa-$stage.$suffix") -Force -ErrorAction SilentlyContinue }
        $run = Start-Installer (Update-Args $sandbox $zip $version (@('SimulateHealth=ok', "PauseAt=$stage", "MoveRetrySeconds=$retrySeconds") + $extra))
        $limit = [DateTime]::UtcNow.AddSeconds(60)
        while (!(Test-Path -LiteralPath (Join-Path $sandbox "pausa-$stage.aguardando")) -and [DateTime]::UtcNow -lt $limit -and !$run.Process.HasExited) { Start-Sleep -Milliseconds 100 }
        $locked = [IO.File]::Open((Join-Path $sandbox 'Programs\StreemuPlay\LEIA-ME.md'), 'Open', 'Read', 'None')
        try {
            [IO.File]::WriteAllText((Join-Path $sandbox "pausa-$stage.liberar"), '')
            Start-Sleep -Seconds $holdSeconds
        } finally { $locked.Dispose() }
        if (!$run.Process.WaitForExit(120000)) { try { $run.Process.Kill() } catch { } }
        [pscustomobject]@{ Code = $run.Process.ExitCode; Output = $(if (Test-Path -LiteralPath $run.Out) { [IO.File]::ReadAllText($run.Out) } else { '' }) }
    }
    function Installer-Log([string]$sandbox) {
        $f = Join-Path $sandbox 'LocalAppData\StreemuPlay\diagnostics\installer.jsonl'
        if (Test-Path -LiteralPath $f) { @([IO.File]::ReadAllLines($f, $utf8) | Where-Object { $_.Trim() } | ForEach-Object { $_ | ConvertFrom-Json }) } else { @() }
    }
    function Leftovers([string]$sandbox) { @(Get-ChildItem -LiteralPath (Join-Path $sandbox 'Programs') -Directory -Force | Where-Object { $_.Name -match '^StreemuPlay\.(falhou|preparo|descartada)-' }) }
    $v3 = New-Package 'v3' '3.0.0'

    # Solto depois de alguns segundos: a troca tenta de novo e conclui (aqui já existe a pasta .anterior, então as três renomeações rodam).
    $sb = Install-V1 'trava-solta'
    $r = Run-Installer $sb (Update-Args $sb $v2 '2.0.0' @('SimulateHealth=ok'))
    Check ($r.Code -eq 0 -and (Installed-Text $sb) -eq 'fixture never executed 2.0.0') 'arquivo preso: preparo, atualização 1.0.0 para 2.0.0'
    $before = Protected-State $sb
    $r = Update-With-Locked-File $sb $v3 '3.0.0' 25 4
    Check ($r.Code -eq 0) "arquivo preso e solto depois de 4 s: a atualização conclui ($($r.Output))"
    Check ((Installed-Text $sb) -eq 'fixture never executed 3.0.0' -and (Registered-Version $sb) -eq '3.0.0') 'arquivo preso e solto: a versão nova está instalada e registrada'
    Check ((Result-Of $sb).status -eq 'ok') 'arquivo preso e solto: resultado ok'
    Check ([IO.File]::ReadAllText((Join-Path $sb 'Programs\StreemuPlay.anterior\StreemuPlay.Host.exe')) -eq 'fixture never executed 2.0.0') 'arquivo preso e solto: a anterior guardada é a 2.0.0'
    $log = @(Installer-Log $sb)
    $retries = @($log | Where-Object { $_.result -eq 'retrying' })
    Check ($retries.Count -ge 1 -and @($retries | Where-Object { $_.stage -ne 'replacing-program' -or !$_.attempt -or !$_.errorType }).Count -eq 0) "cada nova tentativa foi registrada com etapa, número e tipo do erro ($($retries.Count))"
    Check (@($log | Where-Object { $_.result -eq 'failed' }).Count -eq 0) 'arquivo preso e solto: nenhuma falha registrada'
    Check (!([IO.File]::ReadAllText((Join-Path $sb 'LocalAppData\StreemuPlay\diagnostics\installer.jsonl')) -match [regex]::Escape($testRoot))) 'o registro das tentativas não traz caminho'
    Check ((Protected-State $sb) -eq $before -and (Leftovers $sb).Count -eq 0) 'arquivo preso e solto: dados intactos e sem sobras'

    # Preso além do prazo: falha, nada mudou, a anterior guardada continua no lugar e o app que fechou é reaberto.
    $sb = Install-V1 'trava-prazo'
    $r = Run-Installer $sb (Update-Args $sb $v2 '2.0.0' @('SimulateHealth=ok'))
    $before = Protected-State $sb; Remove-Item -LiteralPath (Join-Path $sb 'LocalAppData\StreemuPlay\updates\reopen.log') -Force -ErrorAction SilentlyContinue
    $r = Update-With-Locked-File $sb $v3 '3.0.0' 3 9
    Check ($r.Code -eq 1) 'arquivo preso além do prazo: a atualização falha'
    Check ((Installed-Text $sb) -eq 'fixture never executed 2.0.0' -and (Registered-Version $sb) -eq '2.0.0') 'arquivo preso além do prazo: a versão instalada continua intacta'
    Check ([IO.File]::ReadAllText((Join-Path $sb 'Programs\StreemuPlay.anterior\StreemuPlay.Host.exe')) -eq 'fixture never executed 1.0.0') 'arquivo preso além do prazo: a anterior guardada voltou ao lugar (não foi descartada)'
    Check ((Leftovers $sb).Count -eq 0) 'arquivo preso além do prazo: sem sobras (descartada, preparo e falhou limpas)'
    Check ((Result-Of $sb).status -eq 'failed' -and (Result-Of $sb).reason) 'arquivo preso além do prazo: resultado failed com o motivo'
    Check ((Reopen-Log $sb) -match '(?m)^previous ') 'arquivo preso além do prazo: reabriu a versão anterior'
    $log = @(Installer-Log $sb)
    $final = @($log | Where-Object { $_.result -eq 'failed' })
    Check ($final.Count -eq 1 -and $final[0].stage -eq 'replacing-program' -and $final[0].attempts -ge 2 -and $null -ne $final[0].PSObject.Properties['moduleUsers']) 'arquivo preso além do prazo: a falha final registra tentativas e a contagem de processos com módulo na pasta'
    Check ($final[0].errorType -match '^System\.(IO\.IOException|UnauthorizedAccessException)$' -and $final[0].hresult -ne -2146233087) "arquivo preso além do prazo: a falha final registra o tipo e o HResult da causa real, não o do embrulho ($($final[0].errorType))"
    Check ($log.Count -ge 1 -and @($log | Where-Object { $_.result -ne 'failed' -and ($null -ne $_.PSObject.Properties['moduleUsers'] -or $null -ne $_.PSObject.Properties['attempts']) }).Count -eq 0) 'arquivo preso além do prazo: tentativas e moduleUsers só aparecem no registro failed'
    Check ((Protected-State $sb) -eq $before) 'arquivo preso além do prazo: dados intactos'
    $r = Run-Installer $sb (Update-Args $sb $v3 '3.0.0' @('SimulateHealth=ok'))
    Check ($r.Code -eq 0 -and (Installed-Text $sb) -eq 'fixture never executed 3.0.0') 'depois de solto, uma nova execução conclui'

    # Volta atrás com a pasta nova presa por alguns segundos: a troca já foi feita (3.0.0 em Programs\StreemuPlay) e a etapa seguinte falha;
    # o desfazer (Restore-Previous) precisa tentar de novo em vez de deixar a versão nova no lugar da anterior.
    $sb = Install-V1 'volta-presa'
    $r = Run-Installer $sb (Update-Args $sb $v2 '2.0.0' @('SimulateHealth=ok'))
    $before = Protected-State $sb
    $r = Update-With-Locked-File $sb $v3 '3.0.0' 25 4 'validating-install' @('FailAt=validating-install')
    Check ($r.Code -eq 1) "volta atrás com a pasta presa por 4 s: a atualização falha como esperado ($($r.Output))"
    Check ((Installed-Text $sb) -eq 'fixture never executed 2.0.0' -and (Registered-Version $sb) -eq '2.0.0') 'volta atrás com a pasta presa: a versão anterior voltou e continua registrada'
    Check ([IO.File]::ReadAllText((Join-Path $sb 'Programs\StreemuPlay.anterior\StreemuPlay.Host.exe')) -eq 'fixture never executed 1.0.0') 'volta atrás com a pasta presa: a anterior guardada continua a 1.0.0'
    Check ((Result-Of $sb).status -eq 'rolledback' -and (Result-Of $sb).reason -match 'Falha simulada') "volta atrás com a pasta presa: resultado rolledback ($((Result-Of $sb).status))"
    Check ((Leftovers $sb).Count -eq 0) 'volta atrás com a pasta presa: sem sobras'
    $retries = @(Installer-Log $sb | Where-Object { $_.result -eq 'retrying' })
    Check ($retries.Count -ge 1 -and @($retries | Where-Object { $_.stage -ne 'validating-install' }).Count -eq 0) "volta atrás com a pasta presa: as novas tentativas do desfazer foram registradas ($($retries.Count))"
    Check ((Protected-State $sb) -eq $before) 'volta atrás com a pasta presa: dados intactos'

    # --- a validacao de parametros de -Update (-Root, -SimulateHealth) e conferida estaticamente: rodar o instalador sem isolamento nao e permitido em teste.
    $source = [IO.File]::ReadAllText((Join-Path $projectRoot 'scripts\Instalar-StreemuPlay.ps1'), [Text.UTF8Encoding]::new($false))
    Check ($source -match 'if \(\$Root -or \$SkipIntegration\) \{ throw ''-Update') '-Update com -Root ou -SkipIntegration e recusado (validacao presente no script)'
    Check ($source -match 'if \(\$SimulateHealth -and !\$Sandbox\) \{ throw') '-SimulateHealth sem -Sandbox e recusado (validacao presente no script)'
} finally {
    foreach ($process in $owned) { try { if (!$process.HasExited) { $process.Kill() } } catch { } }
    foreach ($mutex in $mutexes) { try { $mutex.Dispose() } catch { } }
    # Chaves de teste do registro e pasta temporária, só dentro dos limites esperados.
    Get-ChildItem -LiteralPath $testRoot -Directory -ErrorAction SilentlyContinue | ForEach-Object { Remove-Item -LiteralPath ('HKCU:\Software\StreemuPlay-InstallTest\' + $_.Name) -Recurse -Force -ErrorAction SilentlyContinue }
    if ((Test-Path -LiteralPath 'HKCU:\Software\StreemuPlay-InstallTest') -and !@(Get-ChildItem -LiteralPath 'HKCU:\Software\StreemuPlay-InstallTest' -ErrorAction SilentlyContinue).Count) { Remove-Item -LiteralPath 'HKCU:\Software\StreemuPlay-InstallTest' -Force -ErrorAction SilentlyContinue }
    $absolute = [IO.Path]::GetFullPath($testRoot)
    if ($absolute.StartsWith([IO.Path]::GetFullPath($env:TEMP).TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($absolute) -like 'sp-install-update-*') {
        for ($i = 0; $i -lt 5 -and (Test-Path -LiteralPath $absolute); $i++) { try { Remove-Item -LiteralPath $absolute -Recurse -Force } catch { Start-Sleep -Milliseconds 500 } }
    }
}
if ($failures) { Write-Output "FAIL: $failures verificações do instalador em modo de atualização falharam."; exit 1 }
Write-Output 'PASS: instalador em modo de atualização (sucesso, falha em cada etapa com volta, pacote ruim, programa aberto, espera, sem confirmação, outra atualização e reexecução).'
