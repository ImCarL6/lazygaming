param([switch]$Quiet, [switch]$RemoveData, [string]$Sandbox)
# Desinstalador por usuário. O instalador copia este arquivo para a pasta do programa em UTF-8 com BOM,
# para o Windows PowerShell 5.1 ler os acentos corretamente.
# -Quiet/-RemoveData: sem janela (testes/automação). -Sandbox: raiz isolada para testes; nada fora dela é tocado
# (programa, dados, menu, área de trabalho e registro ficam sob a raiz/uma chave de teste; tarefa agendada é ignorada).
$ErrorActionPreference = 'Stop'
# Trava dos testes: com STREEMUPLAY_TESTE=1, sem isolamento explícito, sai antes de ler ou gravar qualquer coisa do perfil real.
if ($env:STREEMUPLAY_TESTE -eq '1' -and !$Sandbox) { [Console]::Error.WriteLine('TRAVA-DE-TESTE: execução sem isolamento recusada.'); exit 97 }
$Brand = 'Streemu Play' # nome que a pessoa lê; identificadores técnicos continuam StreemuPlay
$Old = 'LazyGaming' # produto anterior: sobras dele (programa, dados, atalhos, Run, protocolo, tarefa) também saem
Add-Type -AssemblyName System.Windows.Forms
function Say([string]$text, [string]$icon = 'Information') {
    if (!$Quiet) { [void][System.Windows.Forms.MessageBox]::Show($text, "Desinstalar $Brand", 'OK', $icon) } else { Write-Output $text }
}
function Full([string]$path) { [IO.Path]::GetFullPath($path).TrimEnd('\') }

if ($Sandbox) {
    $base = Full $Sandbox
    $programs = Join-Path $base 'Programs'; $dataRoot = Join-Path $base 'LocalAppData'
    $menuRoot = Join-Path $base 'StartMenu'; $desktop = Join-Path $base 'Desktop'
    $registry = 'HKCU:\Software\StreemuPlay-UninstallTest\' + (Split-Path -Leaf $base)
} else {
    $programs = Join-Path $env:LOCALAPPDATA 'Programs'; $dataRoot = $env:LOCALAPPDATA
    $menuRoot = [Environment]::GetFolderPath('Programs'); $desktop = [Environment]::GetFolderPath('Desktop')
    $registry = 'HKCU:\Software'
}
$target = Full (Join-Path $programs 'StreemuPlay')
$previous = Full (Join-Path $programs 'StreemuPlay.anterior')
$data = Full (Join-Path $dataRoot 'StreemuPlay')
$exe = Join-Path $target 'StreemuPlay.Host.exe'
$menu = Join-Path $menuRoot $Brand
$uninstallKey = "$registry\Microsoft\Windows\CurrentVersion\Uninstall\StreemuPlay"
$runKey = "$registry\Microsoft\Windows\CurrentVersion\Run"
$protocolKey = "$registry\Classes\streemuplay-pc"
# Sobras do produto anterior (mesmos destinos exatos, só com o nome antigo).
$legacyTarget = Full (Join-Path $programs $Old)
$legacyPrevious = Full (Join-Path $programs "$Old.anterior")
$legacyData = Full (Join-Path $dataRoot $Old)
$legacyExe = Join-Path $legacyTarget "$Old.Host.exe"
$legacyMenu = Join-Path $menuRoot $Old
$legacyUninstallKey = "$registry\Microsoft\Windows\CurrentVersion\Uninstall\$Old"
$legacyProtocolKey = "$registry\Classes\$($Old.ToLowerInvariant())-pc"

# Sobras do instalador (StreemuPlay.falhou-/preparo-/descartada-<guid>): pasta filha direta de Programs, com o nome exato (tipo + guid).
function Test-Leftover([string]$full) {
    try { return ((Split-Path -Parent $full) -ieq (Full $programs)) -and ((Split-Path -Leaf $full) -cmatch '^StreemuPlay\.(falhou|preparo|descartada)-[0-9a-f]{32}$') } catch { return $false }
}
# Uma tarefa agendada é do app só se a ação cita a pasta exata da instalação (outro caminho com o mesmo nome é do usuário).
function Task-Uses($task, [string]$folder) {
    $pattern = '(?<![\w\\.\-])' + [regex]::Escape($folder) + '(?=$|[\\" ])'
    @($task.Actions | Where-Object { "$($_.Execute) $($_.Arguments)" -match $pattern }).Count -gt 0
}
# Destinos exatos: cada remoção recursiva precisa ser um destes caminhos (ou uma sobra do instalador), existir como pasta real e não ser link.
function Assert-Target([string]$path) {
    $full = Full $path
    $allowed = @($target, $previous, $data, (Full $menu), $legacyTarget, $legacyPrevious, $legacyData, (Full $legacyMenu))
    $leftover = Test-Leftover $full
    if (($allowed -notcontains $full) -and !$leftover) { throw "Caminho inesperado recusado: $full" }
    $leaf = Split-Path -Leaf $full
    if (!$leftover -and $leaf -notin @('StreemuPlay', 'StreemuPlay.anterior', $Brand, $Old, "$Old.anterior")) { throw "Caminho inesperado recusado: $full" }
    $item = Get-Item -LiteralPath $full -Force
    if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "A pasta $full é um atalho/link; remova-a manualmente." }
    return $full
}
# Remove o conteúdo sem atravessar links: um link interno é apagado como link, nunca o destino dele.
function Remove-Tree([string]$path) {
    $full = Assert-Target $path
    foreach ($child in @(Get-ChildItem -LiteralPath $full -Force)) { Remove-Inside $child }
    Remove-Item -LiteralPath $full -Force
}
function Remove-Inside($item) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { $item.Delete(); return }
    if ($item.PSIsContainer) { foreach ($child in @(Get-ChildItem -LiteralPath $item.FullName -Force)) { Remove-Inside $child } }
    else { $item.Attributes = [IO.FileAttributes]::Normal }
    Remove-Item -LiteralPath $item.FullName -Force
}
function Shortcut-Owned([string]$path, [string[]]$executables = @($exe)) {
    if (!(Test-Path -LiteralPath $path)) { return $false }
    try { $link = (New-Object -ComObject WScript.Shell).CreateShortcut($path); $linked = Full $link.TargetPath; return @($executables | Where-Object { (Full $_) -ieq $linked }).Count -gt 0 } catch { return $false }
}

$updateMutex = $null; $gotMutex = $false
function Exit-UpdateLock {
    if ($script:updateMutex) { if ($script:gotMutex) { try { $script:updateMutex.ReleaseMutex() } catch { } }; try { $script:updateMutex.Dispose() } catch { } }
    $script:gotMutex = $false; $script:updateMutex = $null
}
# Conferências feitas antes do diálogo e, com a trava em mãos, de novo depois dele (o app pode ter aberto nesse meio-tempo).
function Assert-Ready {
    # Não desinstala no meio de uma atualização ou instalação (mesma trava do instalador; isolada por pasta no sandbox).
    $script:updateMutex = New-Object Threading.Mutex($false, ('Local\StreemuPlay-Update' + $(if ($Sandbox) { '-' + (Split-Path -Leaf $base) })))
    try { $script:gotMutex = $script:updateMutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $script:gotMutex = $true }
    if (!$script:gotMutex) { throw "Há uma atualização do $Brand em andamento. Espere terminar e desinstale de novo." }
    # Em uso: qualquer processo executando a partir da pasta do programa (auxiliar, launcher ou cópia anterior).
    $inUse = @(Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -and (
        $_.ExecutablePath.StartsWith($target + '\', [StringComparison]::OrdinalIgnoreCase) -or
        $_.ExecutablePath.StartsWith($previous + '\', [StringComparison]::OrdinalIgnoreCase) -or
        $_.ExecutablePath.StartsWith($legacyTarget + '\', [StringComparison]::OrdinalIgnoreCase) -or
        $_.ExecutablePath.StartsWith($legacyPrevious + '\', [StringComparison]::OrdinalIgnoreCase)) })
    if ($inUse.Count) { throw "O $Brand está aberto. Saia pelo ícone da área de notificação (Sair do $Brand) e tente de novo." }
    # Sessão/restauração pendente: os arquivos guardam as telas e o áudio originais; sem eles não há como devolvê-los.
    $pending = @($data, $legacyData | ForEach-Object { foreach ($name in 'session.json', 'display-verification.json') { Join-Path $_ $name } } | Where-Object { Test-Path -LiteralPath $_ })
    if ($pending) { throw "Há uma sessão de jogo ou restauração de telas pendente. Abra o $Brand, encerre a sessão (as telas voltam ao normal) e desinstale de novo." }
}

try {
    Assert-Ready
    $removeAll = [bool]$RemoveData
    if (!$Quiet) {
        Exit-UpdateLock # o diálogo não segura a trava
        $form = New-Object System.Windows.Forms.Form
        $form.Text = "Desinstalar $Brand"; $form.FormBorderStyle = 'FixedDialog'; $form.MaximizeBox = $false; $form.MinimizeBox = $false
        $form.StartPosition = 'CenterScreen'; $form.AutoScaleMode = 'Dpi'; $form.Font = New-Object System.Drawing.Font('Segoe UI', 10)
        $form.ClientSize = New-Object System.Drawing.Size(460, 200); $form.TopMost = $true
        $text = New-Object System.Windows.Forms.Label
        $text.Text = "O $Brand será removido deste computador. Seus jogos e saves são mantidos."
        $text.SetBounds(20, 18, 420, 44)
        $check = New-Object System.Windows.Forms.CheckBox
        $check.Text = 'Apagar também configurações, biblioteca e cache'; $check.SetBounds(20, 70, 420, 26)
        $detail = New-Object System.Windows.Forms.Label
        $detail.Text = "Remove todos os dados de %LOCALAPPDATA%\StreemuPlay (e de %LOCALAPPDATA%\$Old, se ainda existir). Será preciso configurar e parear novamente."
        $detail.ForeColor = [System.Drawing.SystemColors]::GrayText; $detail.SetBounds(38, 98, 402, 44)
        $ok = New-Object System.Windows.Forms.Button; $ok.Text = 'Desinstalar'; $ok.SetBounds(244, 154, 100, 30); $ok.DialogResult = 'OK'
        $cancel = New-Object System.Windows.Forms.Button; $cancel.Text = 'Cancelar'; $cancel.SetBounds(350, 154, 90, 30); $cancel.DialogResult = 'Cancel'
        $form.AcceptButton = $ok; $form.CancelButton = $cancel
        $form.Controls.AddRange(@($text, $check, $detail, $ok, $cancel))
        $form.Add_Shown({ $cancel.Focus() })
        if ($form.ShowDialog() -ne 'OK') { exit 0 }
        $removeAll = $check.Checked
        Assert-Ready
    }

    $left = New-Object System.Collections.Generic.List[string]
    function Try-Step([string]$label, [scriptblock]$step) { try { & $step } catch { $left.Add("$label ($($_.Exception.Message))") } }

    # Integrações do Windows: somente as que apontam para esta instalação.
    $both = @($exe, $legacyExe)
    foreach ($linkName in @("$Brand.lnk", "$Old.lnk")) {
        $desktopLink = Join-Path $desktop $linkName
        if (Shortcut-Owned $desktopLink $both) { Try-Step 'Atalho da área de trabalho' { Remove-Item -LiteralPath $desktopLink -Force } }
    }
    foreach ($folder in @($menu, $legacyMenu)) {
        if (!(Test-Path -LiteralPath $folder)) { continue }
        $foreign = @(Get-ChildItem -LiteralPath $folder -Force | Where-Object { $_.Extension -ne '.lnk' -or !(Shortcut-Owned $_.FullName $both) })
        if ($foreign.Count) { foreach ($link in @(Get-ChildItem -LiteralPath $folder -Filter *.lnk -Force | Where-Object { Shortcut-Owned $_.FullName $both })) { Try-Step 'Atalho do menu Iniciar' { Remove-Item -LiteralPath $link.FullName -Force } } }
        else { Try-Step 'Pasta do menu Iniciar' { Remove-Tree $folder } }
    }
    foreach ($name in @('StreemuPlay', $Old)) {
        $run = (Get-ItemProperty -LiteralPath $runKey -Name $name -ErrorAction SilentlyContinue).$name
        if ($run -and (($run.IndexOf($exe, [StringComparison]::OrdinalIgnoreCase) -ge 0) -or ($run.IndexOf($legacyExe, [StringComparison]::OrdinalIgnoreCase) -ge 0))) {
            Try-Step 'Iniciar com o Windows' { Remove-ItemProperty -LiteralPath $runKey -Name $name -Force }
        }
    }
    # Protocolos: o novo e o alias antigo, cada um só se o dono registrado é o app (alias reapontado tem os dois donos).
    if ((Get-ItemProperty -LiteralPath $protocolKey -Name StreemuPlayOwner -ErrorAction SilentlyContinue).StreemuPlayOwner -eq 'StreemuPlay') {
        Try-Step 'Protocolo streemuplay-pc' { Remove-Item -LiteralPath $protocolKey -Recurse -Force }
    }
    $aliasOwner = Get-ItemProperty -LiteralPath $legacyProtocolKey -ErrorAction SilentlyContinue
    if ($aliasOwner -and (($aliasOwner."${Old}Owner" -eq $Old) -or ($aliasOwner.StreemuPlayOwner -eq 'StreemuPlay'))) {
        Try-Step "Protocolo $($Old.ToLowerInvariant())-pc" { Remove-Item -LiteralPath $legacyProtocolKey -Recurse -Force }
    }
    if (!$Sandbox) {
        $task = Get-ScheduledTask -TaskName 'StreemuPlay - Auxiliar' -ErrorAction SilentlyContinue
        # A tarefa nova (inclusive a convertida pela migração do instalador) aponta para a pasta exata desta instalação.
        if ($task -and (Task-Uses $task $target)) {
            Try-Step 'Tarefa agendada StreemuPlay - Auxiliar' { Unregister-ScheduledTask -TaskName 'StreemuPlay - Auxiliar' -Confirm:$false }
        }
        # Tarefa da instalação antiga: só se ela aponta para a pasta exata dessa instalação.
        $oldTask = Get-ScheduledTask -TaskName "$Old - Auxiliar" -ErrorAction SilentlyContinue
        if ($oldTask -and (Task-Uses $oldTask $legacyTarget)) {
            Try-Step "Tarefa agendada $Old - Auxiliar" { Unregister-ScheduledTask -TaskName "$Old - Auxiliar" -Confirm:$false }
        }
    }

    # Programa e cópia anterior. O próprio script está na pasta do programa: o PowerShell já o leu por inteiro,
    # então a pasta pode ser removida daqui; se algo estiver em uso, informar o que restou.
    foreach ($folder in @($previous, $legacyPrevious)) { if (Test-Path -LiteralPath $folder) { Try-Step "Versão anterior em $folder" { Remove-Tree $folder } } }
    # Sobras de instalações interrompidas (com a trava em mãos nenhum instalador está em curso).
    if (Test-Path -LiteralPath $programs) {
        foreach ($dir in @(Get-ChildItem -LiteralPath $programs -Directory -Force | Where-Object { Test-Leftover $_.FullName })) { Try-Step "Sobra de instalação em $($dir.FullName)" { Remove-Tree $dir.FullName } }
    }
    foreach ($folder in @($target, $legacyTarget)) {
        if (Test-Path -LiteralPath $folder) {
            Set-Location -LiteralPath $programs
            Try-Step "Programa em $folder" { Remove-Tree $folder }
        }
    }
    if ($removeAll) { foreach ($folder in @($data, $legacyData)) { if (Test-Path -LiteralPath $folder) { Try-Step "Dados em $folder" { Remove-Tree $folder } } } }
    # Registro de desinstalação só some quando o programa saiu, para permitir nova tentativa por Aplicativos.
    if (!(Test-Path -LiteralPath $target) -and (Test-Path -LiteralPath $uninstallKey)) { Try-Step 'Entrada em Aplicativos' { Remove-Item -LiteralPath $uninstallKey -Recurse -Force } }
    if (!(Test-Path -LiteralPath $legacyTarget) -and (Test-Path -LiteralPath $legacyUninstallKey)) { Try-Step "Entrada $Old em Aplicativos" { Remove-Item -LiteralPath $legacyUninstallKey -Recurse -Force } }

    Exit-UpdateLock
    if ($left.Count) {
        $retry = if (Test-Path -LiteralPath $target) { "`n`nDepois de fechar o que estiver usando esses arquivos, execute de novo: $target\Desinstalar-StreemuPlay.ps1" } else { '' }
        Say ("A desinstalação não terminou. Ficou para trás:`n- " + ($left -join "`n- ") + $retry) 'Warning'; exit 2
    }
    $kept = if ($removeAll) { 'Configurações, biblioteca e cache também foram apagados.' } else { "Suas configurações continuam em $data para uma reinstalação." }
    Say "$Brand removido. $kept"
} catch {
    Exit-UpdateLock
    Say ('Não foi possível desinstalar: ' + $_.Exception.Message) 'Error'; exit 1
} finally {
    # Solta a trava em toda saída (sucesso, pendência, cancelamento ou erro).
    Exit-UpdateLock
}
