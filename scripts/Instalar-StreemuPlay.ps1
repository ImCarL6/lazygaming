param([string]$Package = (Join-Path $PSScriptRoot 'StreemuPlay.zip'), [switch]$Quiet, [string]$Root, [switch]$SkipIntegration, [string]$Sandbox, [string]$FailAt,
    [switch]$Update, [int]$WaitPid, [string]$TargetVersion, [int]$WaitSeconds = 120, [int]$HealthSeconds = 90, [string]$SimulateHealth, [switch]$Lan, [string]$PauseAt, [int]$MoveRetrySeconds = 30)
# -Root/-SkipIntegration: verificação isolada (sem atalhos, registro, dados ou abertura).
# -Sandbox <pasta>: instalação inteira numa raiz isolada (Programs, LocalAppData, StartMenu, Desktop e uma chave de teste do
#   registro); nada fora dela é tocado, nenhum processo é iniciado e a tarefa agendada é ignorada. -FailAt <etapa> só vale com
#   -Sandbox e simula uma falha na etapa (teste de reexecução).
# -Update: atualização automática, chamada pelo próprio app (com este script, da versão NOVA, e -Quiet). Espera o app fechar
#   (-WaitPid, até -WaitSeconds, sem encerrar ninguém), troca só a pasta do programa, reabre em segundo plano (--startup) e confere
#   o arquivo de saúde (updates\health.json) por até -HealthSeconds. Qualquer falha volta a pasta anterior e reabre a versão anterior
#   (só se o app original fechou de fato e nenhum outro host está aberto).
#   Não mexe em dados, Run, atalhos, protocolo, tarefa agendada nem biblioteca. O resultado vai para updates/result.json.
#   -SimulateHealth ok|none só vale com -Sandbox (não há processo para abrir).
#   -Lan: o app que fechou rodava com --lan (a TV precisa do acesso); a reabertura repete o argumento.
#   -PauseAt <etapa>: só com -Sandbox, para testes: espera um arquivo de liberação nessa etapa (ver Stage).
#   -MoveRetrySeconds: por quanto tempo cada renomeação da etapa replacing-program tenta de novo quando algo ainda segura a pasta (30 s).
# A pasta do programa só troca por renomeação (Directory.Move, atômica e no mesmo volume): se algo estiver preso, nada é copiado
# nem aninhado e a versão anterior continua inteira em StreemuPlay.anterior. Logo depois que o app fecha, um arquivo ou a pasta de
# trabalho da pasta instalada ainda pode estar aberto (processos do navegador interno que demoram a sair, antivírus): a renomeação
# tenta de novo, com espera crescente, antes de desistir (Move-Folder). O pacote é extraído em StreemuPlay.preparo-<guid>,
# dentro de Programs (mesmo volume, nunca no TEMP). Sobras StreemuPlay.falhou-/preparo-/descartada-<guid> são limpas no início.
# Instalador por usuário (sem administrador). Executado pelo StreemuPlay-Setup.exe (IExpress).
# Instala em %LOCALAPPDATA%\Programs\StreemuPlay; dados e configurações ficam em %LOCALAPPDATA%\StreemuPlay e são preservados.
# Quem vem da versão anterior (LazyGaming, 0.28.x): instala a nova, confere, leva as integrações do Windows (iniciar com o
# Windows, atalhos, protocolo, tarefa agendada) e só então remove a instalação antiga. Os dados antigos não são tocados aqui:
# o próprio app os migra na primeira abertura (src/StreemuPlay.Host/DataMigration.cs). Pode ser executado de novo após uma falha.
$ErrorActionPreference = 'Stop'
# Trava dos testes: com STREEMUPLAY_TESTE=1, sem isolamento explícito, sai antes de ler ou gravar qualquer coisa do perfil real.
if ($env:STREEMUPLAY_TESTE -eq '1' -and !$Sandbox -and !($Root -and $SkipIntegration)) { [Console]::Error.WriteLine('TRAVA-DE-TESTE: execução sem isolamento recusada.'); exit 97 }
$Brand = 'Streemu Play' # nome que a pessoa lê; identificadores técnicos continuam StreemuPlay
$Old = 'LazyGaming' # produto anterior (nomes só para reconhecer e migrar; ver docs/MIGRACAO-STREEMUPLAY.md)
$installStage = 'preflight'
if ($Update) { $Quiet = [switch]$true }
$swapped = $false; $abortOnly = $false; $oldVersion = $null; $oldRegistryVersion = $null; $newVersion = $TargetVersion; $updateMutex = $null; $gotMutex = $false
# $placedNew: a pasta nova já está em $target (por esta execução). $swapped: a anterior foi para $previous nessa troca.
# $integrationsStarted: o instalador manual já mexeu nas integrações do Windows (a partir daí não volta atrás).
# $appClosed: o app original (-WaitPid) saiu de fato; só então a versão anterior pode ser reaberta.
$placedNew = $false; $integrationsStarted = $false; $appClosed = $false; $restoreNote = $null; $discarded = $null; $stage = $null
$reopenArguments = if ($Lan) { @('--startup', '--lan') } else { @('--startup') }
function Full([string]$path) { [IO.Path]::GetFullPath($path).TrimEnd('\') }
if ($Sandbox) {
    $base = Full $Sandbox
    $programs = Join-Path $base 'Programs'; $localData = Join-Path $base 'LocalAppData'
    $menuRoot = Join-Path $base 'StartMenu'; $desktop = Join-Path $base 'Desktop'
    $registry = 'HKCU:\Software\StreemuPlay-InstallTest\' + (Split-Path -Leaf $base)
} else {
    # Absoluto: Directory.Move resolve caminho relativo pela pasta do processo, não pela do PowerShell.
    $programs = if ($Root) { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Root) } else { Join-Path $env:LOCALAPPDATA 'Programs' }
    $localData = $env:LOCALAPPDATA
    $menuRoot = [Environment]::GetFolderPath('Programs'); $desktop = [Environment]::GetFolderPath('Desktop')
    $registry = 'HKCU:\Software'
}
# Dados e integrações só são lidos quando a execução é de verdade ou isolada por -Sandbox (nunca em -Root/-SkipIntegration).
$touchSystem = [bool]$Sandbox -or (!$Root -and !$SkipIntegration)
$legacyData = Join-Path $localData $Old; $currentData = Join-Path $localData 'StreemuPlay'
# Com só a pasta antiga existindo, o diagnóstico do instalador vai para ela: criar a pasta nova antes da migração a
# faria parecer um destino com dados.
$diagnosticFile = if ($touchSystem) { Join-Path $(if ((Test-Path -LiteralPath $legacyData) -and !(Test-Path -LiteralPath $currentData)) { $legacyData } else { $currentData }) 'diagnostics/installer.jsonl' } else { $null }
function InstallDiagnostic([string]$result, [System.Exception]$failure = $null, [int]$attempt = 0) {
    if (!$diagnosticFile) { return }
    try {
        # Move-Folder deixa em Data (só números, nunca caminho nem nome) o que a falha final tem de diagnóstico.
        $data = @{}
        for ($x = $failure; $x; $x = $x.InnerException) { foreach ($name in 'attempts', 'moduleUsers') { if ($x.Data.Contains($name) -and !$data.ContainsKey($name)) { $data[$name] = $x.Data[$name] } } }
        # O PowerShell embrulha a exceção do .NET (MethodInvocationException, RuntimeException...): o registro leva o tipo e o HResult da causa real.
        # (Tudo aqui dentro, sem função auxiliar: tests/installer-diagnostics.ps1 extrai só este bloco.)
        while ($failure -and $failure.InnerException -and $failure.GetType().Namespace -eq 'System.Management.Automation') { $failure = $failure.InnerException }
        New-Item -ItemType Directory -Path (Split-Path -Parent $diagnosticFile) -Force | Out-Null
        if ((Test-Path -LiteralPath $diagnosticFile) -and (Get-Item -LiteralPath $diagnosticFile).Length -gt 65536) { Move-Item -LiteralPath $diagnosticFile -Destination ($diagnosticFile + '.previous') -Force }
        $entry = @{ at = [DateTime]::UtcNow.ToString('o'); component = 'installer'; result = $result; stage = $installStage; os = [Environment]::OSVersion.Version.ToString(); errorType = $(if ($failure) { $failure.GetType().FullName }); hresult = $(if ($failure) { $failure.HResult }) }
        if ($attempt -gt 0) { $entry.attempt = $attempt }
        foreach ($name in $data.Keys) { $entry[$name] = $data[$name] }
        [IO.File]::AppendAllText($diagnosticFile, ($entry | ConvertTo-Json -Compress) + "`n", [Text.UTF8Encoding]::new($false))
    } catch { }
}
InstallDiagnostic 'started'
Add-Type -AssemblyName System.Windows.Forms
function Say([string]$text, [string]$icon = 'Information') {
    if (!$Quiet) { [void][System.Windows.Forms.MessageBox]::Show($text, $Brand, 'OK', $icon) } else { Write-Output $text }
}
function Stage([string]$name) {
    $script:installStage = $name
    # -PauseAt (só com -Sandbox, para testes): sinaliza com pausa-<etapa>.aguardando e espera pausa-<etapa>.liberar (até 60 s),
    # para o teste mexer na pasta (ex.: prender um arquivo) num ponto exato.
    if ($Sandbox -and $PauseAt -eq $name) {
        [IO.File]::WriteAllText((Join-Path $base "pausa-$name.aguardando"), '')
        $limit = [DateTime]::UtcNow.AddSeconds(60)
        while (!(Test-Path -LiteralPath (Join-Path $base "pausa-$name.liberar")) -and [DateTime]::UtcNow -lt $limit) { Start-Sleep -Milliseconds 100 }
    }
    if ($Sandbox -and $FailAt -eq $name) { throw "Falha simulada na etapa $name." }
}
function FileSha256([string]$path) {
    $stream = [IO.File]::OpenRead($path)
    $hash = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($hash.ComputeHash($stream)).Replace('-', '').ToLowerInvariant() }
    finally { $hash.Dispose(); $stream.Dispose() }
}
# Renomeação de pasta (Directory.Move) que tenta de novo enquanto algo ainda segura a pasta. Logo depois que o app fecha, processos
# filhos (navegador interno, que herda a pasta do programa como pasta de trabalho) e o antivírus podem levar alguns segundos para
# soltá-la. O PowerShell embrulha a exceção do .NET em MethodInvocationException: a causa real é procurada na cadeia.
# Só vale repetir quando a pasta está presa (IOException, UnauthorizedAccessException); origem ausente, destino já existente e
# caminho longo demais não melhoram com o tempo. Espera crescente (0,25 s, 0,5 s, 1 s, 2 s, 3 s, 3 s...) até $MoveRetrySeconds.
function Get-MoveCause([System.Exception]$failure) {
    for ($x = $failure; $x; $x = $x.InnerException) {
        if ($x -is [IO.DirectoryNotFoundException] -or $x -is [IO.FileNotFoundException] -or $x -is [IO.PathTooLongException]) { return $null }
        if ($x.HResult -eq -2147024713) { return $null } # ERROR_ALREADY_EXISTS: o destino existe
        if ($x -is [IO.IOException] -or $x -is [UnauthorizedAccessException]) { return $x }
    }
    return $null
}
# Quantos processos (fora este) têm módulo (exe ou dll) carregado da pasta; só um número, sem nome nem caminho. $null se não deu para contar.
# LIMITE: não enxerga arquivo aberto sem ser carregado, pasta de trabalho de processo nem processo que o Windows não deixa inspecionar:
# 0 não prova que nada segura a pasta. Por isso o campo se chama moduleUsers.
function Get-ModuleUsers([string]$folder) {
    try {
        $prefix = (Full $folder) + '\'; $count = 0
        foreach ($process in @(Get-Process -ErrorAction SilentlyContinue)) {
            if ($process.Id -eq $PID) { continue }
            try { foreach ($module in $process.Modules) { if ($module.FileName.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { $count++; break } } } catch { }
        }
        return $count
    } catch { return $null }
}
function Move-Folder([string]$from, [string]$to) {
    $deadline = [DateTime]::UtcNow.AddSeconds([Math]::Max(0, [Math]::Min($MoveRetrySeconds, 120))); $attempt = 0
    while ($true) {
        try { [IO.Directory]::Move($from, $to); return }
        catch {
            $cause = Get-MoveCause $_.Exception
            $attempt++
            if (!$cause -or [DateTime]::UtcNow -ge $deadline) {
                # Vai na própria exceção (Data): o registro 'failed' que a captura é o certo, seja qual for a ordem das chamadas.
                if ($cause) { $cause.Data['attempts'] = $attempt; $cause.Data['moduleUsers'] = (Get-ModuleUsers $from) }
                throw
            }
            InstallDiagnostic 'retrying' $cause $attempt
            $wait = [Math]::Min([Math]::Min(3000, 250 * [Math]::Pow(2, $attempt - 1)), [Math]::Max(100, ($deadline - [DateTime]::UtcNow).TotalMilliseconds))
            Start-Sleep -Milliseconds ([int]$wait)
        }
    }
}
# --- atualização automática -------------------------------------------------------------------------------------------
$updatesDir = Join-Path $currentData 'updates'
function Write-UpdateResult([string]$status, [string]$from, [string]$to, [string]$reason) {
    try {
        New-Item -ItemType Directory -Path $updatesDir -Force | Out-Null
        $resultFile = Join-Path $updatesDir 'result.json'
        $json = @{ status = $status; from = $from; to = $to; reason = $reason; atUtc = [DateTime]::UtcNow.ToString('o'); counted = $false } | ConvertTo-Json -Compress
        [IO.File]::WriteAllText("$resultFile.tmp", $json, [Text.UTF8Encoding]::new($false)); Move-Item -LiteralPath "$resultFile.tmp" -Destination $resultFile -Force
    } catch { }
}
# Reabre em segundo plano, como o Iniciar com o Windows (bandeja, sem tela cheia, sem tomar o foco), com --lan se o app que
# fechou rodava assim. Só abre se o executável existe. No sandbox só registra (com os argumentos) o que abriria.
function Reopen([string]$exePath, [string]$workDir, [string]$which) {
    try {
        if (!(Test-Path -LiteralPath $exePath)) { return $null }
        if ($Sandbox) { New-Item -ItemType Directory -Path $updatesDir -Force | Out-Null; [IO.File]::AppendAllText((Join-Path $updatesDir 'reopen.log'), "$which $exePath $($reopenArguments -join ' ')`n", [Text.UTF8Encoding]::new($false)); return $null }
        return (Start-Process -FilePath $exePath -ArgumentList $reopenArguments -WorkingDirectory $workDir -PassThru)
    } catch { }
    return $null
}
# Hosts do produto (novo ou anterior) em execução a partir das pastas deste instalador.
function Get-RunningHosts {
    @(Get-CimInstance Win32_Process -Filter "Name='StreemuPlay.Host.exe' OR Name='$Old.Host.exe'" | Where-Object { $_.ExecutablePath -and (@($exe, $legacyExe) -contains $_.ExecutablePath) })
}
# Uma atualização (ou instalação) por vez, mesmo entre processos; o desinstalador usa o mesmo nome. Só vale com integração (não com -Root).
function Enter-UpdateLock {
    $name = 'Local\StreemuPlay-Update' + $(if ($Sandbox) { '-' + (Split-Path -Leaf $base) })
    $script:updateMutex = New-Object Threading.Mutex($false, $name)
    try { $script:gotMutex = $script:updateMutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $script:gotMutex = $true }
    return $script:gotMutex
}
function Exit-UpdateLock {
    if ($script:updateMutex) {
        if ($script:gotMutex) { try { $script:updateMutex.ReleaseMutex() } catch { } }
        try { $script:updateMutex.Dispose() } catch { }
    }
    $script:gotMutex = $false; $script:updateMutex = $null
}
# Executável de um comando do Run: entre aspas, ou sem aspas (o caminho pode ter espaços): termina no primeiro ".exe" seguido de
# fim, espaço ou aspas. Valor REG_EXPAND_SZ tem as variáveis de ambiente expandidas. Sem caminho absoluto, $null.
function Get-RunExecutable([string]$command, [bool]$expand = $false) {
    if (!$command) { return $null }
    $text = $command.Trim()
    if ($expand) { $text = [Environment]::ExpandEnvironmentVariables($text) }
    $path = $null
    if ($text.StartsWith('"')) { $close = $text.IndexOf('"', 1); if ($close -gt 1) { $path = $text.Substring(1, $close - 1).Trim() } }
    elseif ($text -match '^(.*?\.exe)(?=$|[ "])') { $path = $Matches[1] }
    if ($path -and [IO.Path]::IsPathRooted($path)) { return $path }
    return $null
}
# O comando do Run é do produto anterior só se o caminho COMPLETO do executável é exatamente o dele (cópia portátil com o mesmo nome não conta).
function Test-RunOwned([string]$command, [bool]$expand, [string]$legacy) {
    $path = Get-RunExecutable $command $expand
    if (!$path) { return $false }
    try { return (Full $path) -ieq (Full $legacy) } catch { return $false }
}
function Test-ZipSafe([string]$path) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($path)
    try {
        foreach ($entry in $archive.Entries) {
            $name = $entry.FullName.Replace('\', '/')
            if ($name.StartsWith('/') -or $name.Contains(':') -or (@($name.Split('/')) -contains '..')) { throw "Pacote com caminho inseguro: $name" }
        }
    } finally { $archive.Dispose() }
}
# Tarefa agendada do auxiliar (só da instalação antiga, pelo caminho exato dela): o XML passa a apontar para a pasta e o
# executável novos. Devolve $null quando a tarefa não aponta para a pasta antiga (então não é tocada).
function Convert-LegacyTaskXml([string]$xml, [string]$oldDirectory, [string]$newDirectory) {
    $oldText = [Security.SecurityElement]::Escape($oldDirectory); $newText = [Security.SecurityElement]::Escape($newDirectory)
    if ($xml.IndexOf($oldText, [StringComparison]::OrdinalIgnoreCase) -lt 0) { return $null }
    $converted = [regex]::Replace($xml, [regex]::Escape($oldText), $newText.Replace('$', '$$'), 'IgnoreCase')
    [regex]::Replace($converted, [regex]::Escape("$Old.Host.exe"), 'StreemuPlay.Host.exe', 'IgnoreCase')
}
# Remove uma pasta sem atravessar links: um link interno é apagado como link, nunca o destino dele.
function Remove-Inside($item) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { $item.Delete(); return }
    if ($item.PSIsContainer) { foreach ($child in @(Get-ChildItem -LiteralPath $item.FullName -Force)) { Remove-Inside $child } }
    else { $item.Attributes = [IO.FileAttributes]::Normal }
    Remove-Item -LiteralPath $item.FullName -Force
}
# Sobras deste instalador: StreemuPlay.<falhou|preparo|descartada>-<guid>, pasta real, filha direta de $programs (nunca outra coisa).
function New-Leftover([string]$kind) { Join-Path $programs ("StreemuPlay.$kind-" + [guid]::NewGuid().ToString('N')) }
function Test-Leftover([string]$path) {
    try { return ((Split-Path -Parent (Full $path)) -ieq (Full $programs)) -and ((Split-Path -Leaf $path) -cmatch '^StreemuPlay\.(falhou|preparo|descartada)-[0-9a-f]{32}$') } catch { return $false }
}
# Apaga uma sobra sem atravessar links. Nunca lança e nunca muda o resultado de quem chama; devolve se a pasta sumiu.
# Link (ou nome fora do padrão) fica onde está.
function Remove-Leftover([string]$path) {
    try {
        if (!(Test-Leftover $path)) { return $false }
        $item = Get-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
        if (!$item) { return $true }
        if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { return $false }
        foreach ($child in @(Get-ChildItem -LiteralPath $path -Force)) { Remove-Inside $child }
        Remove-Item -LiteralPath $path -Force
        return $true
    } catch { return $false }
}
# No início, limpa sobras de execuções anteriores. Com a trava de atualização em mãos não há outro instalador em curso; sem ela
# (-Root), só o que não muda há mais de 24 h (o preparo de um instalador em execução não pode sumir).
function Remove-OldLeftovers {
    if (!(Test-Path -LiteralPath $programs)) { return }
    $limit = [DateTime]::UtcNow.AddHours(-24)
    foreach ($dir in @(Get-ChildItem -LiteralPath $programs -Directory -Force -ErrorAction SilentlyContinue | Where-Object { Test-Leftover $_.FullName })) {
        if (!$script:gotMutex -and ($dir.LastWriteTimeUtc -gt $limit -or $dir.CreationTimeUtc -gt $limit)) { continue }
        [void](Remove-Leftover $dir.FullName)
    }
}
# Devolve $previous para $target só por renomeação (Directory.Move: atômica no mesmo volume; com arquivo preso falha inteira, sem copiar
# nem aninhar uma pasta dentro da outra; as duas renomeações que importam tentam de novo se a pasta ainda estiver presa, ver Move-Folder).
# Antes, o que sobrou em $target é afastado para uma pasta irmã. $true: a anterior voltou e o
# executável está em $target. $false: nada fica pela metade ($target nunca fica sem programa) e $restoreNote diz onde cada pasta está.
function Restore-Previous {
    $script:restoreNote = $null
    if (!(Test-Path -LiteralPath $previous)) { return $false }
    $side = $null
    if (Test-Path -LiteralPath $target) {
        $side = New-Leftover 'falhou'
        try { Move-Folder $target $side }
        catch { $script:restoreNote = "A pasta nova em $target não pôde ser afastada ($($_.Exception.Message)); a versão anterior continua inteira em $previous."; return $false }
        if (Test-Path -LiteralPath $target) { $script:restoreNote = "A pasta nova continua em $target; a versão anterior continua inteira em $previous."; return $false }
    }
    $moved = $false; $detail = $null
    try { Move-Folder $previous $target; $moved = Test-Path -LiteralPath $exe; if (!$moved) { $detail = 'o executável não está na pasta devolvida' } }
    catch { $detail = $_.Exception.Message }
    if (!$moved) {
        # Desfaz: a anterior volta ao próprio lugar e a pasta afastada volta a ser $target.
        if ((Test-Path -LiteralPath $target) -and !(Test-Path -LiteralPath $previous)) { try { [IO.Directory]::Move($target, $previous) } catch { } }
        if ($side -and !(Test-Path -LiteralPath $target) -and (Test-Path -LiteralPath $side)) { try { [IO.Directory]::Move($side, $target); $side = $null } catch { } }
        $script:restoreNote = "A versão anterior não pôde voltar ($detail): ela está em $previous" + $(if ($side) { "; a versão nova está em $side" }) + '.'
        return $false
    }
    if ($side) { [void](Remove-Leftover $side) }
    return $true
}
# Desfaz o que este instalador fez em $target. $true: voltou ao que era antes (a anterior de volta, ou nada numa instalação nova).
function Undo-Placement {
    if (!$script:placedNew) { return $true }
    if ($script:swapped) {
        $ok = Restore-Previous
        if (!$ok -and !$script:restoreNote) { $script:restoreNote = "A pasta da versão anterior ($previous) não existe mais." }
        # A cópia antiga que a troca afastou volta a ser a anterior.
        if ($ok -and $script:discarded -and (Test-Path -LiteralPath $script:discarded) -and !(Test-Path -LiteralPath $previous)) { try { [IO.Directory]::Move($script:discarded, $previous); $script:discarded = $null } catch { } }
    } elseif (Test-Path -LiteralPath $target) {
        $side = New-Leftover 'falhou'
        try { Move-Folder $target $side } catch { $script:restoreNote = "A instalação incompleta em $target não pôde ser afastada ($($_.Exception.Message))."; return $false }
        [void](Remove-Leftover $side); $ok = $true
    } else { $ok = $true }
    if ($ok) { $script:placedNew = $false; $script:swapped = $false }
    return $ok
}
# Apaga o preparo e a cópia antiga afastada (nunca lança).
function Clean-Temporaries {
    if ($script:stage -and (Remove-Leftover $script:stage)) { $script:stage = $null }
    if ($script:discarded -and (Remove-Leftover $script:discarded)) { $script:discarded = $null }
}
try {
    if (![Environment]::Is64BitOperatingSystem) { throw "O $Brand precisa do Windows de 64 bits." }
    $target = Join-Path $programs 'StreemuPlay'
    $previous = Join-Path $programs 'StreemuPlay.anterior'
    $legacyTarget = Join-Path $programs $Old
    $legacyPrevious = Join-Path $programs "$Old.anterior"
    # Preparo dentro de Programs (mesmo volume: a pasta nova entra por renomeação; o TEMP pode estar em outra unidade ou inválido).
    $stage = New-Leftover 'preparo'
    $exe = Join-Path $target 'StreemuPlay.Host.exe'
    $legacyExe = Join-Path $legacyTarget "$Old.Host.exe"
    $uninstallRoot = "$registry\Microsoft\Windows\CurrentVersion\Uninstall"
    $key = "$uninstallRoot\StreemuPlay"; $legacyKey = "$uninstallRoot\$Old"
    $runKey = "$registry\Microsoft\Windows\CurrentVersion\Run"
    $classes = "$registry\Classes"
    $hasLegacy = $touchSystem -and ((Test-Path -LiteralPath $legacyTarget) -or (Test-Path -LiteralPath $legacyKey))
    # Instalação nova de verdade: sem a versão anterior e sem a entrada de Aplicativos desta (uma falha antes dela conta como nova).
    $freshInstall = $touchSystem -and !$hasLegacy -and !(Test-Path -LiteralPath $key)

    if ($Update) {
        if ($Root -or $SkipIntegration) { throw '-Update não vale com -Root nem -SkipIntegration.' }
        if ($SimulateHealth -and !$Sandbox) { throw '-SimulateHealth só vale com -Sandbox.' }
    }
    # Uma atualização (ou instalação) por vez, mesmo entre processos; o desinstalador usa a mesma trava. Se outra já está em curso,
    # esta não mexe em nada. Fica de fora só a verificação isolada (-Root -SkipIntegration), que não toca no perfil.
    if ($touchSystem -and !(Enter-UpdateLock)) {
        if ($Update) { $abortOnly = $true; throw 'Já há outra atualização em andamento.' }
        throw "Há outra atualização ou instalação do $Brand em andamento. Espere terminar e execute o instalador novamente."
    }
    if ($Update) {
        $oldRegistryVersion = (Get-ItemProperty -LiteralPath $key -Name DisplayVersion -ErrorAction SilentlyContinue).DisplayVersion
        $oldVersion = $oldRegistryVersion
        # Espera o app fechar do jeito normal (ele libera o host.lock ao sair). Nunca encerra processo: passou do prazo, desiste.
        # $appClosed: o app original saiu (já tinha saído ou saiu agora); só então a versão anterior pode ser reaberta.
        if ($WaitPid -gt 0) {
            $waited = Get-Process -Id $WaitPid -ErrorAction SilentlyContinue
            if (!$waited) { $appClosed = $true }
            elseif ($Sandbox -or @('StreemuPlay.Host', "$Old.Host") -contains $waited.ProcessName) {
                if (!$waited.WaitForExit($WaitSeconds * 1000)) { $abortOnly = $true; throw "O $Brand não fechou a tempo; nada foi alterado." }
                $appClosed = $true
            }
        }
    }
    # Nunca substituir binários em uso nem encerrar processos por conta própria (nova ou anterior).
    if (@(Get-RunningHosts).Count) { if ($Update) { $abortOnly = $true }; throw "O $Brand está aberto. Saia pelo ícone da área de notificação (Sair do $Brand) e execute o instalador novamente." }
    # Queda no meio de uma troca anterior: sem programa e com a pasta .anterior, a anterior volta antes de qualquer coisa.
    if ($Update -and !(Test-Path -LiteralPath $target) -and (Test-Path -LiteralPath $previous)) {
        if (!(Restore-Previous)) { throw "Não foi possível restaurar a versão anterior: $restoreNote" }
    }
    # Sessão ou restauração de telas pendente: os arquivos guardam as telas e o áudio originais.
    if ($touchSystem) {
        # A atualização só olha a pasta que o app usa (a mesma que ele confere antes de fechar): uma sobra na pasta antiga não é dele.
        $pendingFolders = if ($Update) { @($currentData) } else { @($legacyData, $currentData) }
        $pending = @($pendingFolders | ForEach-Object { foreach ($name in 'session.json', 'display-verification.json') { Join-Path $_ $name } } | Where-Object { Test-Path -LiteralPath $_ })
        if ($pending.Count) { if ($Update) { $abortOnly = $true }; throw "Há uma sessão de jogo ou restauração de telas pendente. Abra o $Brand, encerre a sessão (as telas voltam ao normal) e execute o instalador novamente." }
    }

    Stage 'extracting-package'
    Test-ZipSafe $Package
    Remove-OldLeftovers
    New-Item -ItemType Directory -Path $programs -Force | Out-Null
    Expand-Archive -LiteralPath $Package -DestinationPath $stage -Force
    $content = Join-Path $stage 'StreemuPlay'
    $release = Get-Content -LiteralPath (Join-Path $content 'release.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    Stage 'checking-integrity'
    if ($release.product -and $release.product -ne 'StreemuPlay') { throw 'Pacote de outro produto.' }
    if ($Update -and $TargetVersion -and [string]$release.version -ne $TargetVersion) { throw "O pacote é da versão $($release.version), não da $TargetVersion." }
    $newVersion = [string]$release.version
    foreach ($file in $release.files) {
        $path = Join-Path $content ($file.path -replace '/', '\')
        if (!(Test-Path -LiteralPath $path) -or (FileSha256 $path) -ne $file.sha256) { throw "Pacote corrompido: $($file.path). Baixe o instalador novamente." }
    }

    $uninstallSource = Join-Path $PSScriptRoot 'Desinstalar-StreemuPlay.ps1'
    if (!(Test-Path -LiteralPath $uninstallSource)) { throw 'Instalador incompleto: Desinstalar-StreemuPlay.ps1 ausente. Baixe o instalador novamente.' }
    Stage 'replacing-program'
    # Só renomeações (Directory.Move). A anterior velha sai do caminho por renomeação e só é apagada depois de a nova ser validada:
    # em nenhum momento falta a versão que estava instalada. Falhou aqui, nada mudou (ou o que mudou volta, ver Undo-Placement).
    if (Test-Path -LiteralPath $target) {
        if (Test-Path -LiteralPath $previous) { $discarded = New-Leftover 'descartada'; Move-Folder $previous $discarded }
        try { Move-Folder $target $previous }
        catch { if ($discarded) { try { [IO.Directory]::Move($discarded, $previous); $discarded = $null } catch { } }; throw }
        $swapped = $true
    }
    $placedNew = $true
    Move-Folder $content $target

    $uninstall = Join-Path $target 'Desinstalar-StreemuPlay.ps1'
    # UTF-8 com BOM: o Windows PowerShell 5.1 lê arquivos sem BOM como ANSI e corromperia os acentos.
    [IO.File]::WriteAllText($uninstall, [IO.File]::ReadAllText($uninstallSource, [Text.UTF8Encoding]::new($false)), [Text.UTF8Encoding]::new($true))

    if ($SkipIntegration) { Clean-Temporaries; Write-Output "OK $($release.version) em $target"; exit 0 }

    # Validar a instalação nova antes de mexer em qualquer integração: se falhar, volta a anterior (ver o catch final).
    Stage 'validating-install'
    foreach ($file in $release.files) {
        $path = Join-Path $target ($file.path -replace '/', '\')
        if (!(Test-Path -LiteralPath $path) -or (FileSha256 $path) -ne $file.sha256) { throw "Instalação incompleta: $($file.path)." }
    }
    if (!(Test-Path -LiteralPath $exe)) { throw 'Executável ausente depois da instalação.' }
    if (!$Sandbox) {
        $reported = (& $exe --package-version | Out-String).Trim()
        if ($LASTEXITCODE -ne 0 -or $reported -ne [string]$release.version) { throw "O executável instalado não respondeu a versão esperada ($($release.version))." }
    }
    Clean-Temporaries # nova validada: o preparo vazio e a cópia antiga afastada já não servem

    Stage 'migrating-integrations'
    $notes = New-Object System.Collections.Generic.List[string]
    # Atualização não toca nas integrações do Windows (iniciar com o Windows, atalhos, protocolo, tarefa): o caminho do programa é o mesmo.
    if (!$Update) {
    $shell = New-Object -ComObject WScript.Shell
    function Shortcut([string]$path, [string]$arguments, [string]$description) {
        New-Item -ItemType Directory -Path (Split-Path -Parent $path) -Force | Out-Null
        $link = $shell.CreateShortcut($path); $link.TargetPath = $exe; $link.Arguments = $arguments
        $link.WorkingDirectory = $target; $link.IconLocation = "$exe,0"; $link.Description = $description; $link.Save()
    }
    function Points-ToLegacy([string]$path) {
        if (!(Test-Path -LiteralPath $path)) { return $false }
        try { return (Full $shell.CreateShortcut($path).TargetPath) -ieq (Full $legacyExe) } catch { return $false }
    }
    $menu = Join-Path $menuRoot $Brand
    $launcherLink = Join-Path $menu "$Brand.lnk"; $hubLink = Join-Path $menu "Central do $Brand.lnk"; $desktopLink = Join-Path $desktop "$Brand.lnk"

    # Iniciar com o Windows: a escolha da pessoa continua (ligado vira ligado; desligado fica desligado).
    # Migra só se o executável do comando é EXATAMENTE o da instalação antiga (cópia portátil com o mesmo nome não é tocada).
    $integrationsStarted = $true # daqui em diante a falha não volta a pasta: as integrações já podem ter mudado
    $runItem = Get-Item -LiteralPath $runKey -ErrorAction SilentlyContinue
    $oldRun = $null; $oldRunExpands = $false
    if ($runItem -and ($runItem.GetValueNames() -contains $Old)) {
        $oldRun = [string]$runItem.GetValue($Old, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        $oldRunExpands = $runItem.GetValueKind($Old) -eq [Microsoft.Win32.RegistryValueKind]::ExpandString
    }
    if ($oldRun -and (Test-RunOwned $oldRun $oldRunExpands $legacyExe)) {
        if (!(Get-ItemProperty -LiteralPath $runKey -Name 'StreemuPlay' -ErrorAction SilentlyContinue).StreemuPlay) {
            New-ItemProperty -LiteralPath $runKey -Name 'StreemuPlay' -Value "`"$exe`" --startup" -PropertyType String -Force | Out-Null
        }
        Remove-ItemProperty -LiteralPath $runKey -Name $Old -Force
    }
    # Atalho da área de trabalho: quem tinha o antigo ganha o novo no lugar; instalação nova cria um; atualização da nova respeita a escolha.
    $oldDesktop = Join-Path $desktop "$Old.lnk"
    if (Points-ToLegacy $oldDesktop) {
        if (!(Test-Path -LiteralPath $desktopLink)) { Shortcut $desktopLink '--open-launcher' "Abrir o launcher do $Brand" }
        Remove-Item -LiteralPath $oldDesktop -Force
    } elseif ($freshInstall) { Shortcut $desktopLink '--open-launcher' "Abrir o launcher do $Brand" }
    # Menu Iniciar: pasta nova; da antiga saem só os atalhos que apontam para a instalação antiga.
    Shortcut $launcherLink '--open-launcher' "Abrir o launcher do $Brand"
    Shortcut $hubLink '--open-hub' 'Biblioteca, telas, controle e configurações'
    $oldMenu = Join-Path $menuRoot $Old
    if ((Test-Path -LiteralPath $oldMenu) -and !((Get-Item -LiteralPath $oldMenu -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        foreach ($link in @(Get-ChildItem -LiteralPath $oldMenu -Filter *.lnk -Force | Where-Object { Points-ToLegacy $_.FullName })) { Remove-Item -LiteralPath $link.FullName -Force }
        if (!@(Get-ChildItem -LiteralPath $oldMenu -Force).Count) { Remove-Item -LiteralPath $oldMenu -Force }
    }
    # Protocolo de reabertura: o app da TV antigo ainda abre o protocolo antigo; o alias (se for nosso) passa a abrir este app.
    $alias = "$classes\$($Old.ToLowerInvariant())-pc"
    if ((Get-ItemProperty -LiteralPath $alias -Name "${Old}Owner" -ErrorAction SilentlyContinue)."${Old}Owner" -eq $Old) {
        New-Item -Path "$alias\shell\open\command" -Force | Out-Null
        Set-Item -LiteralPath "$alias\shell\open\command" -Value "`"$exe`" --open-hub"
        Set-Item -LiteralPath $alias -Value "URL:$Brand"
        New-ItemProperty -LiteralPath $alias -Name 'StreemuPlayOwner' -Value 'StreemuPlay' -PropertyType String -Force | Out-Null
    }
    # Tarefa agendada do auxiliar: só se ela aponta para a pasta da instalação antiga.
    if (!$Sandbox) {
        $task = Get-ScheduledTask -TaskName "$Old - Auxiliar" -ErrorAction SilentlyContinue
        if ($task) {
            $xml = Convert-LegacyTaskXml ((Export-ScheduledTask -TaskName "$Old - Auxiliar") | Out-String) $legacyTarget $target
            if ($xml) {
                if (!(Get-ScheduledTask -TaskName 'StreemuPlay - Auxiliar' -ErrorAction SilentlyContinue)) { Register-ScheduledTask -TaskName 'StreemuPlay - Auxiliar' -Xml $xml | Out-Null }
                Unregister-ScheduledTask -TaskName "$Old - Auxiliar" -Confirm:$false
            } else { $notes.Add("A tarefa agendada '$Old - Auxiliar' aponta para outro lugar e não foi alterada.") }
        }
    }
    }

    Stage 'registering-uninstall'
    # Desinstalação aparece em Configurações > Aplicativos (somente este usuário). A nova entrada existe antes de a antiga sair.
    New-Item -Path $key -Force | Out-Null
    $values = @{ DisplayName = $Brand; DisplayVersion = [string]$release.version; Publisher = $Brand; InstallLocation = $target; DisplayIcon = "$exe,0"; NoModify = 1; NoRepair = 1
        UninstallString = "powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$uninstall`"" }
    foreach ($name in $values.Keys) { New-ItemProperty -Path $key -Name $name -Value $values[$name] -PropertyType ($(if ($values[$name] -is [int]) { 'DWord' } else { 'String' })) -Force | Out-Null }

    Stage 'removing-legacy'
    if ($hasLegacy -and !$Update) {
        $legacyLocation = (Get-ItemProperty -LiteralPath $legacyKey -Name InstallLocation -ErrorAction SilentlyContinue).InstallLocation
        if (Test-Path -LiteralPath $legacyKey) {
            if (!$legacyLocation -or (Full $legacyLocation) -ieq (Full $legacyTarget)) { Remove-Item -LiteralPath $legacyKey -Recurse -Force }
            else { $notes.Add("A entrada '$Old' em Aplicativos aponta para outra pasta e foi mantida.") }
        }
        # Só as duas pastas exatas da instalação antiga, reais (nunca link); o conteúdo é apagado sem atravessar links.
        foreach ($folder in @($legacyTarget, $legacyPrevious)) {
            if (!(Test-Path -LiteralPath $folder)) { continue }
            $item = Get-Item -LiteralPath $folder -Force
            if ((Full $folder) -ine (Full (Join-Path $programs (Split-Path -Leaf $folder))) -or !$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { $notes.Add("A pasta $folder é um atalho/link e foi mantida; remova-a manualmente."); continue }
            try {
                foreach ($child in @(Get-ChildItem -LiteralPath $folder -Force)) { Remove-Inside $child }
                Remove-Item -LiteralPath $folder -Force
            } catch { $notes.Add("Sobrou a versão anterior em $folder ($($_.Exception.Message)). Feche o que a estiver usando e apague a pasta.") }
        }
    }

    # WebView2 costuma vir com o Windows 11; sem ele o app abre a Central no navegador com orientação.
    $webview = @('HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'HKCU:\Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}') |
        Where-Object { (Get-ItemProperty -LiteralPath $_ -Name pv -ErrorAction SilentlyContinue).pv -match '^[1-9]' }
    $note = if ($Sandbox -or $webview) { '' } else { "`n`nAtenção: o Microsoft Edge WebView2 Runtime não foi encontrado. Instale-o em https://developer.microsoft.com/microsoft-edge/webview2/ para o launcher nativo." }
    if ($notes.Count) { $note += "`n`n" + ($notes -join "`n") }
    Clean-Temporaries
    # O diagnóstico é gravado antes de abrir o app: ao abrir, ele migra a pasta de dados antiga e o caminho muda.
    Stage 'opening-launcher'
    InstallDiagnostic 'completed'
    if ($Update) {
        # Reabre como o Iniciar com o Windows e espera o app confirmar que subiu (updates\health.json com a versão nova).
        $healthFile = Join-Path $updatesDir 'health.json'
        New-Item -ItemType Directory -Path $updatesDir -Force | Out-Null
        Remove-Item -LiteralPath $healthFile -Force -ErrorAction SilentlyContinue
        $opened = Reopen $exe $target 'new'
        if ($Sandbox -and $SimulateHealth -eq 'ok') { [IO.File]::WriteAllText($healthFile, (@{ version = $newVersion; pid = 0 } | ConvertTo-Json -Compress), [Text.UTF8Encoding]::new($false)) }
        $deadline = [DateTime]::UtcNow.AddSeconds($HealthSeconds); $confirmed = $false
        while ([DateTime]::UtcNow -lt $deadline) {
            if (Test-Path -LiteralPath $healthFile) {
                try { if ([string](Get-Content -LiteralPath $healthFile -Raw -Encoding UTF8 | ConvertFrom-Json).version -eq $newVersion) { $confirmed = $true; break } } catch { }
            }
            if ($opened -and $opened.HasExited) { break }
            Start-Sleep -Milliseconds 300
        }
        if (!$confirmed) {
            # Processo novo ainda vivo: não se mata nem se volta atrás (a pasta está em uso). Só avisa. Sem processo, volta a anterior.
            if ($opened -and !$opened.HasExited) { Write-UpdateResult 'ok-unconfirmed' $oldVersion $newVersion 'A versão nova abriu, mas não confirmou a tempo.'; exit 0 }
            throw "A versão nova não confirmou que abriu."
        }
        Write-UpdateResult 'ok' $oldVersion $newVersion $null
        exit 0
    }
    if (!$Sandbox) { Start-Process -FilePath $exe -ArgumentList '--open-launcher' -WorkingDirectory $target }
    # O launcher abrindo em tela cheia é a confirmação; uma caixa de sucesso ficaria atrás dele e prenderia o instalador.
    # Nenhuma janela aberta segura a trava: uma atualização abortada por ela deixaria o app fechado.
    Exit-UpdateLock
    if ($note.Trim()) { Say ("$Brand $($release.version) instalado.$note") 'Warning' } elseif ($Quiet) { Write-Output "$Brand $($release.version) instalado." }
} catch {
    $failure = $_.Exception; $reason = $failure.Message
    InstallDiagnostic 'failed' $failure
    if ($stage) { [void](Remove-Leftover $stage) }
    # Desfaz a troca da pasta do programa (só renomeações; ver Restore-Previous). A atualização nunca mexe nas integrações; a
    # instalação manual só volta antes de mexer nelas (depois, voltar deixaria atalhos, Run e protocolo apontando para a pasta errada).
    $hadSwap = $swapped; $hadPlaced = $placedNew; $undone = $true
    if ($hadPlaced -and ($Update -or !$integrationsStarted)) {
        try { $undone = Undo-Placement } catch { $undone = $false; $restoreNote = $_.Exception.Message }
        if (!$undone) { $reason += " A versão anterior não pôde ser restaurada: $restoreNote" }
        elseif (!$Update) { $reason += $(if ($hadSwap) { ' A versão anterior foi restaurada.' } else { ' A instalação incompleta foi removida.' }) }
    } elseif ($hadPlaced) {
        $undone = $false
        $reason += " A versão nova ficou instalada em $target porque as integrações do Windows já tinham sido alteradas e voltar atrás as deixaria apontando para a pasta errada. Execute o instalador novamente para concluir."
    }
    if ($Update) {
        # 'aborted' = nada foi alterado (app ainda aberto, outra atualização em curso ou sessão pendente): não conta como falha da versão.
        $outcome = if ($abortOnly) { 'aborted' } else { 'failed' }
        # rolledback só quando a troca aconteceu e a anterior voltou (a .anterior de antes não vale); a versão registrada volta junto.
        if (!$abortOnly -and $hadSwap -and $undone) {
            $outcome = 'rolledback'
            try { if ($oldRegistryVersion -and (Test-Path -LiteralPath $key)) { Set-ItemProperty -LiteralPath $key -Name DisplayVersion -Value $oldRegistryVersion } } catch { }
        }
        # O resultado é gravado antes da reabertura: o app lê o arquivo uma vez, ao abrir.
        Write-UpdateResult $outcome $oldVersion $newVersion $reason
        # Reabre a anterior só se o app original fechou de fato, a pasta voltou ao que era e nenhum host está aberto (nunca dois apps).
        $anyHost = $true; try { $anyHost = [bool]@(Get-RunningHosts).Count } catch { } # sem conseguir consultar, não reabre
        if ($appClosed -and $undone -and !$anyHost) { [void](Reopen $exe $target 'previous') }
        exit 1
    }
    Exit-UpdateLock
    Say ("Não foi possível instalar: " + $reason) 'Error'; exit 1
} finally { Exit-UpdateLock }
