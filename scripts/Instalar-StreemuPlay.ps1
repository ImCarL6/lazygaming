param([string]$Package = (Join-Path $PSScriptRoot 'StreemuPlay.zip'), [switch]$Quiet, [string]$Root, [switch]$SkipIntegration, [string]$Sandbox, [string]$FailAt)
# -Root/-SkipIntegration: verificação isolada (sem atalhos, registro, dados ou abertura).
# -Sandbox <pasta>: instalação inteira numa raiz isolada (Programs, LocalAppData, StartMenu, Desktop e uma chave de teste do
#   registro); nada fora dela é tocado, nenhum processo é iniciado e a tarefa agendada é ignorada. -FailAt <etapa> só vale com
#   -Sandbox e simula uma falha na etapa (teste de reexecução).
# Instalador por usuário (sem administrador). Executado pelo StreemuPlay-Setup.exe (IExpress).
# Instala em %LOCALAPPDATA%\Programs\StreemuPlay; dados e configurações ficam em %LOCALAPPDATA%\StreemuPlay e são preservados.
# Quem vem da versão anterior (LazyGaming, 0.28.x): instala a nova, confere, leva as integrações do Windows (iniciar com o
# Windows, atalhos, protocolo, tarefa agendada) e só então remove a instalação antiga. Os dados antigos não são tocados aqui:
# o próprio app os migra na primeira abertura (src/StreemuPlay.Host/DataMigration.cs). Pode ser executado de novo após uma falha.
$ErrorActionPreference = 'Stop'
$Brand = 'Streemu Play' # nome que a pessoa lê; identificadores técnicos continuam StreemuPlay
$Old = 'LazyGaming' # produto anterior (nomes só para reconhecer e migrar; ver docs/MIGRACAO-STREEMUPLAY.md)
$installStage = 'preflight'
function Full([string]$path) { [IO.Path]::GetFullPath($path).TrimEnd('\') }
if ($Sandbox) {
    $base = Full $Sandbox
    $programs = Join-Path $base 'Programs'; $localData = Join-Path $base 'LocalAppData'
    $menuRoot = Join-Path $base 'StartMenu'; $desktop = Join-Path $base 'Desktop'
    $registry = 'HKCU:\Software\StreemuPlay-InstallTest\' + (Split-Path -Leaf $base)
} else {
    $programs = if ($Root) { $Root } else { Join-Path $env:LOCALAPPDATA 'Programs' }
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
function InstallDiagnostic([string]$result, [System.Exception]$failure = $null) {
    if (!$diagnosticFile) { return }
    try {
        New-Item -ItemType Directory -Path (Split-Path -Parent $diagnosticFile) -Force | Out-Null
        if ((Test-Path -LiteralPath $diagnosticFile) -and (Get-Item -LiteralPath $diagnosticFile).Length -gt 65536) { Move-Item -LiteralPath $diagnosticFile -Destination ($diagnosticFile + '.previous') -Force }
        $entry = @{ at = [DateTime]::UtcNow.ToString('o'); component = 'installer'; result = $result; stage = $installStage; os = [Environment]::OSVersion.Version.ToString(); errorType = $(if ($failure) { $failure.GetType().FullName }); hresult = $(if ($failure) { $failure.HResult }) }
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
    if ($Sandbox -and $FailAt -eq $name) { throw "Falha simulada na etapa $name." }
}
function FileSha256([string]$path) {
    $stream = [IO.File]::OpenRead($path)
    $hash = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($hash.ComputeHash($stream)).Replace('-', '').ToLowerInvariant() }
    finally { $hash.Dispose(); $stream.Dispose() }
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
try {
    if (![Environment]::Is64BitOperatingSystem) { throw "O $Brand precisa do Windows de 64 bits." }
    $target = Join-Path $programs 'StreemuPlay'
    $previous = Join-Path $programs 'StreemuPlay.anterior'
    $legacyTarget = Join-Path $programs $Old
    $legacyPrevious = Join-Path $programs "$Old.anterior"
    $stage = Join-Path $env:TEMP ('StreemuPlay-setup-' + [guid]::NewGuid().ToString('N'))
    $exe = Join-Path $target 'StreemuPlay.Host.exe'
    $legacyExe = Join-Path $legacyTarget "$Old.Host.exe"
    $uninstallRoot = "$registry\Microsoft\Windows\CurrentVersion\Uninstall"
    $key = "$uninstallRoot\StreemuPlay"; $legacyKey = "$uninstallRoot\$Old"
    $runKey = "$registry\Microsoft\Windows\CurrentVersion\Run"
    $classes = "$registry\Classes"
    $hasLegacy = $touchSystem -and ((Test-Path -LiteralPath $legacyTarget) -or (Test-Path -LiteralPath $legacyKey))
    # Instalação nova de verdade: sem a versão anterior e sem a entrada de Aplicativos desta (uma falha antes dela conta como nova).
    $freshInstall = $touchSystem -and !$hasLegacy -and !(Test-Path -LiteralPath $key)

    # Nunca substituir binários em uso nem encerrar processos por conta própria (nova ou anterior).
    $running = @(Get-CimInstance Win32_Process -Filter "Name='StreemuPlay.Host.exe' OR Name='$Old.Host.exe'" | Where-Object { $_.ExecutablePath -and (@($exe, $legacyExe) -contains $_.ExecutablePath) })
    if ($running.Count) { throw "O $Brand está aberto. Saia pelo ícone da área de notificação (Sair do $Brand) e execute o instalador novamente." }
    # Sessão ou restauração de telas pendente: os arquivos guardam as telas e o áudio originais.
    if ($touchSystem) {
        $pending = @($legacyData, $currentData | ForEach-Object { foreach ($name in 'session.json', 'display-verification.json') { Join-Path $_ $name } } | Where-Object { Test-Path -LiteralPath $_ })
        if ($pending.Count) { throw "Há uma sessão de jogo ou restauração de telas pendente. Abra o $Brand, encerre a sessão (as telas voltam ao normal) e execute o instalador novamente." }
    }

    Stage 'extracting-package'
    Expand-Archive -LiteralPath $Package -DestinationPath $stage -Force
    $content = Join-Path $stage 'StreemuPlay'
    $release = Get-Content -LiteralPath (Join-Path $content 'release.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    Stage 'checking-integrity'
    foreach ($file in $release.files) {
        $path = Join-Path $content ($file.path -replace '/', '\')
        if (!(Test-Path -LiteralPath $path) -or (FileSha256 $path) -ne $file.sha256) { throw "Pacote corrompido: $($file.path). Baixe o instalador novamente." }
    }

    $uninstallSource = Join-Path $PSScriptRoot 'Desinstalar-StreemuPlay.ps1'
    if (!(Test-Path -LiteralPath $uninstallSource)) { throw 'Instalador incompleto: Desinstalar-StreemuPlay.ps1 ausente. Baixe o instalador novamente.' }
    Stage 'replacing-program'
    New-Item -ItemType Directory -Path $programs -Force | Out-Null
    if (Test-Path -LiteralPath $target) {
        if (Test-Path -LiteralPath $previous) { Remove-Item -LiteralPath $previous -Recurse -Force }
        Move-Item -LiteralPath $target -Destination $previous
    }
    try { Move-Item -LiteralPath $content -Destination $target }
    catch { if (Test-Path -LiteralPath $previous) { Move-Item -LiteralPath $previous -Destination $target }; throw }

    $uninstall = Join-Path $target 'Desinstalar-StreemuPlay.ps1'
    # UTF-8 com BOM: o Windows PowerShell 5.1 lê arquivos sem BOM como ANSI e corromperia os acentos.
    [IO.File]::WriteAllText($uninstall, [IO.File]::ReadAllText($uninstallSource, [Text.UTF8Encoding]::new($false)), [Text.UTF8Encoding]::new($true))

    if ($SkipIntegration) { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue; Write-Output "OK $($release.version) em $target"; exit 0 }

    # Validar a instalação nova antes de mexer em qualquer integração: se falhar, volta a anterior e nada mais foi alterado.
    Stage 'validating-install'
    try {
        foreach ($file in $release.files) {
            $path = Join-Path $target ($file.path -replace '/', '\')
            if (!(Test-Path -LiteralPath $path) -or (FileSha256 $path) -ne $file.sha256) { throw "Instalação incompleta: $($file.path)." }
        }
        if (!(Test-Path -LiteralPath $exe)) { throw 'Executável ausente depois da instalação.' }
        if (!$Sandbox) {
            $reported = (& $exe --package-version | Out-String).Trim()
            if ($LASTEXITCODE -ne 0 -or $reported -ne [string]$release.version) { throw "O executável instalado não respondeu a versão esperada ($($release.version))." }
        }
    } catch {
        $failure = $_
        if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Recurse -Force -ErrorAction SilentlyContinue }
        if (Test-Path -LiteralPath $previous) { Move-Item -LiteralPath $previous -Destination $target }
        throw $failure
    }

    Stage 'migrating-integrations'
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
    $notes = New-Object System.Collections.Generic.List[string]

    # Iniciar com o Windows: a escolha da pessoa continua (ligado vira ligado; desligado fica desligado).
    $oldRun = (Get-ItemProperty -LiteralPath $runKey -Name $Old -ErrorAction SilentlyContinue).$Old
    if ($oldRun -and $oldRun.IndexOf("$Old.Host.exe", [StringComparison]::OrdinalIgnoreCase) -ge 0) {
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

    Stage 'registering-uninstall'
    # Desinstalação aparece em Configurações > Aplicativos (somente este usuário). A nova entrada existe antes de a antiga sair.
    New-Item -Path $key -Force | Out-Null
    $values = @{ DisplayName = $Brand; DisplayVersion = [string]$release.version; Publisher = $Brand; InstallLocation = $target; DisplayIcon = "$exe,0"; NoModify = 1; NoRepair = 1
        UninstallString = "powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$uninstall`"" }
    foreach ($name in $values.Keys) { New-ItemProperty -Path $key -Name $name -Value $values[$name] -PropertyType ($(if ($values[$name] -is [int]) { 'DWord' } else { 'String' })) -Force | Out-Null }

    Stage 'removing-legacy'
    if ($hasLegacy) {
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
    Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
    # O diagnóstico é gravado antes de abrir o app: ao abrir, ele migra a pasta de dados antiga e o caminho muda.
    Stage 'opening-launcher'
    InstallDiagnostic 'completed'
    if (!$Sandbox) { Start-Process -FilePath $exe -ArgumentList '--open-launcher' -WorkingDirectory $target }
    # O launcher abrindo em tela cheia é a confirmação; uma caixa de sucesso ficaria atrás dele e prenderia o instalador.
    if ($note.Trim()) { Say ("$Brand $($release.version) instalado.$note") 'Warning' } elseif ($Quiet) { Write-Output "$Brand $($release.version) instalado." }
} catch {
    InstallDiagnostic 'failed' $_.Exception
    if ($stage -and (Test-Path -LiteralPath $stage)) { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue }
    Say ("Não foi possível instalar: " + $_.Exception.Message) 'Error'; exit 1
}
