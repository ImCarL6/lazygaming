$ErrorActionPreference = 'Stop'
$env:STREEMUPLAY_TESTE = '1' # instalador e desinstalador recusam rodar sem isolamento
# Instalador em raiz isolada (-Sandbox): instalacao nova, por cima da versao anterior (LazyGaming) com integracoes ligadas e
# desligadas, reinstalacao, queda em cada etapa seguida de nova execucao, processo em uso, sessao pendente, links e pacote
# corrompido. Nunca toca no perfil real, no registro real, em atalhos reais nem em tarefas agendadas; nenhum processo e iniciado.
$projectRoot = Split-Path -Parent $PSScriptRoot
$ps51 = "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe"
$testRoot = Join-Path ([IO.Path]::GetFullPath($env:TEMP)) ('sp-install-migration-' + [guid]::NewGuid().ToString('N'))
$utf8 = [Text.UTF8Encoding]::new($false)
$failures = 0
$old = 'LazyGaming'
function Check([bool]$ok, [string]$name) { if ($ok) { Write-Output "PASS $name" } else { Write-Output "FAIL $name"; $script:failures++ } }

# Mesma conversao do Construir-Instalador-PC.ps1: fontes sem BOM, staging com BOM.
$stage = Join-Path $testRoot 'stage'; New-Item -ItemType Directory -Path $stage -Force | Out-Null
foreach ($name in 'Instalar-StreemuPlay.ps1', 'Desinstalar-StreemuPlay.ps1') {
    [IO.File]::WriteAllText((Join-Path $stage $name), [IO.File]::ReadAllText((Join-Path $projectRoot "scripts\$name"), [Text.UTF8Encoding]::new($false, $true)), [Text.UTF8Encoding]::new($true))
}
$wrapper = Join-Path $testRoot 'run.ps1'
@'
param($Script, $Package, $Sandbox, $Out, $FailAt)
$arguments = @{ Package = $Package; Sandbox = $Sandbox; Quiet = $true }
if ($FailAt) { $arguments.FailAt = $FailAt }
$r = & $Script @arguments
[IO.File]::WriteAllText($Out, (@($r) -join "`n"), [Text.UTF8Encoding]::new($false))
exit $LASTEXITCODE
'@ | Set-Content -LiteralPath $wrapper -Encoding Ascii

function New-Package([string]$name, [string]$version) {
    $content = Join-Path $testRoot "payload-$name\StreemuPlay"; New-Item -ItemType Directory -Path $content -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $content 'StreemuPlay.Host.exe'), "fixture never executed $version")
    $sha = (Get-FileHash -LiteralPath (Join-Path $content 'StreemuPlay.Host.exe') -Algorithm SHA256).Hash.ToLowerInvariant()
    @{ version = $version; files = @(@{ path = 'StreemuPlay.Host.exe'; sha256 = $sha }) } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $content 'release.json') -Encoding UTF8
    $zip = Join-Path $testRoot "$name.zip"; Compress-Archive -LiteralPath $content -DestinationPath $zip
    return $zip
}
$package = New-Package 'ok' '0.29.0-test'

function Hashes([string]$dir, [switch]$SkipDiagnostics) {
    if (!(Test-Path -LiteralPath $dir)) { return @() }
    Get-ChildItem -LiteralPath $dir -Recurse -File -Force | Where-Object { !$SkipDiagnostics -or $_.FullName -notmatch '\\diagnostics\\' } | Sort-Object FullName | ForEach-Object {
        $_.FullName.Substring($dir.Length) + '=' + [Convert]::ToBase64String([Security.Cryptography.SHA256]::Create().ComputeHash([IO.File]::ReadAllBytes($_.FullName))) }
}
function Reg([string]$box) { 'HKCU:\Software\StreemuPlay-InstallTest\' + (Split-Path -Leaf $box) }
function Link-To([string]$path) { try { (New-Object -ComObject WScript.Shell).CreateShortcut($path).TargetPath } catch { '' } }

function New-Box([string]$name) {
    $box = Join-Path $testRoot ('acentua' + [char]0xE7 + [char]0xE3 + 'o e espa' + [char]0xE7 + 'o\' + $name)
    New-Item -ItemType Directory -Path (Join-Path $box 'Programs'), (Join-Path $box 'LocalAppData'), (Join-Path $box 'StartMenu'), (Join-Path $box 'Desktop') -Force | Out-Null
    return $box
}
# Instalacao 0.28.x: programa, versao anterior, dados, atalhos, Run, protocolo e entrada de Aplicativos.
function New-Legacy([string]$box, [bool]$withRun = $true, [bool]$withDesktop = $true) {
    $program = Join-Path $box "Programs\$old"; $exe = Join-Path $program "$old.Host.exe"
    New-Item -ItemType Directory -Path $program, (Join-Path $box "Programs\$old.anterior"), (Join-Path $box "LocalAppData\$old\library"), (Join-Path $box "StartMenu\$old") -Force | Out-Null
    [IO.File]::WriteAllText($exe, 'fixture never executed'); [IO.File]::WriteAllText((Join-Path $program "Desinstalar-$old.ps1"), 'old uninstaller')
    [IO.File]::WriteAllText((Join-Path $box "Programs\$old.anterior\old.txt"), 'old')
    foreach ($f in 'pc-settings.json', 'pairing.json', 'streemu-ponte.dat', 'library\catalog.json') { [IO.File]::WriteAllText((Join-Path $box "LocalAppData\$old\$f"), "dados $f " + [char]0xE7) }
    $shell = New-Object -ComObject WScript.Shell
    $links = @((Join-Path $box "StartMenu\$old\$old.lnk"), (Join-Path $box "StartMenu\$old\Central do $old.lnk"))
    if ($withDesktop) { $links += Join-Path $box "Desktop\$old.lnk" }
    foreach ($link in $links) { $l = $shell.CreateShortcut($link); $l.TargetPath = $exe; $l.Save() }
    $reg = Reg $box
    New-Item -Path "$reg\Microsoft\Windows\CurrentVersion\Run" -Force | Out-Null
    if ($withRun) { New-ItemProperty -Path "$reg\Microsoft\Windows\CurrentVersion\Run" -Name $old -Value "`"$exe`" --startup" -Force | Out-Null }
    New-ItemProperty -Path "$reg\Microsoft\Windows\CurrentVersion\Run" -Name OutroApp -Value 'C:\Outro\app.exe' -Force | Out-Null
    New-Item -Path "$reg\Microsoft\Windows\CurrentVersion\Uninstall\$old" -Force | Out-Null
    New-ItemProperty -Path "$reg\Microsoft\Windows\CurrentVersion\Uninstall\$old" -Name InstallLocation -Value $program -Force | Out-Null
    New-Item -Path "$reg\Classes\lazygaming-pc\shell\open\command" -Force | Out-Null
    Set-Item -LiteralPath "$reg\Classes\lazygaming-pc\shell\open\command" -Value "`"$exe`" --open-hub"
    New-ItemProperty -Path "$reg\Classes\lazygaming-pc" -Name "${old}Owner" -Value $old -Force | Out-Null
}
function Install([string]$box, [string]$zip = $package, [string]$failAt = '') {
    $out = Join-Path $testRoot ([guid]::NewGuid().ToString('N') + '.txt')
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $wrapper, '-Script', (Join-Path $stage 'Instalar-StreemuPlay.ps1'), '-Package', $zip, '-Sandbox', $box, '-Out', $out)
    if ($failAt) { $arguments += @('-FailAt', $failAt) }
    & $ps51 @arguments
    $code = $LASTEXITCODE
    return @{ Code = $code; Text = $(if (Test-Path -LiteralPath $out) { [IO.File]::ReadAllText($out, $utf8) } else { '' }) }
}
function Apps([string]$box) { @(Get-ChildItem -LiteralPath "$(Reg $box)\Microsoft\Windows\CurrentVersion\Uninstall" -ErrorAction SilentlyContinue | ForEach-Object { $_.PSChildName }) }
function Run-Values([string]$box) { Get-ItemProperty -LiteralPath "$(Reg $box)\Microsoft\Windows\CurrentVersion\Run" -ErrorAction SilentlyContinue }

try {
    $sentinel = Join-Path $testRoot 'sentinela-fora.txt'; [IO.File]::WriteAllText($sentinel, 'nao apagar')

    # 1. Instalacao nova: programa, atalhos "Streemu Play", atalho da area de trabalho, entrada em Aplicativos; nenhum Run.
    $box = New-Box 'nova'; $r = Install $box; $reg = Reg $box; $exe = Join-Path $box 'Programs\StreemuPlay\StreemuPlay.Host.exe'
    Check ($r.Code -eq 0 -and (Test-Path -LiteralPath $exe)) "instalacao nova ($($r.Code): $($r.Text))"
    Check ((Test-Path -LiteralPath (Join-Path $box 'StartMenu\Streemu Play\Streemu Play.lnk')) -and (Test-Path -LiteralPath (Join-Path $box 'StartMenu\Streemu Play\Central do Streemu Play.lnk'))) 'menu Iniciar Streemu Play'
    Check ((Link-To (Join-Path $box 'Desktop\Streemu Play.lnk')) -ieq $exe) 'instalacao nova cria o atalho da area de trabalho'
    Check ((Apps $box) -join ',' -eq 'StreemuPlay' -and (Get-ItemProperty -LiteralPath "$reg\Microsoft\Windows\CurrentVersion\Uninstall\StreemuPlay").DisplayName -eq 'Streemu Play') 'uma entrada em Aplicativos'
    Check (!(Run-Values $box).StreemuPlay) 'instalacao nova nao liga iniciar com o Windows'
    Check ((Get-ChildItem -LiteralPath $box -Recurse -Force | Where-Object { $_.FullName -match [regex]::Escape($old) }).Count -eq 0) 'instalacao nova nao deixa nome antigo no disco'

    # 2. Por cima da versao anterior com tudo ligado.
    $box = New-Box 'sobre'; New-Legacy $box; $reg = Reg $box; $exe = Join-Path $box 'Programs\StreemuPlay\StreemuPlay.Host.exe'
    $oldData = Join-Path $box "LocalAppData\$old"; $before = Hashes $oldData -SkipDiagnostics
    $r = Install $box
    Check ($r.Code -eq 0) "por cima da anterior termina com sucesso ($($r.Code): $($r.Text))"
    Check (!(Test-Path -LiteralPath (Join-Path $box "Programs\$old")) -and !(Test-Path -LiteralPath (Join-Path $box "Programs\$old.anterior")) -and (Test-Path -LiteralPath $exe)) 'instalacao antiga removida, nova presente'
    $run = Run-Values $box
    Check (!$run.$old -and $run.StreemuPlay -eq "`"$exe`" --startup" -and $run.OutroApp -eq 'C:\Outro\app.exe') 'iniciar com o Windows migrado para o executavel novo; terceiro preservado'
    Check (!(Test-Path -LiteralPath (Join-Path $box "Desktop\$old.lnk")) -and (Link-To (Join-Path $box 'Desktop\Streemu Play.lnk')) -ieq $exe) 'atalho da area de trabalho trocado'
    Check (!(Test-Path -LiteralPath (Join-Path $box "StartMenu\$old")) -and (Link-To (Join-Path $box 'StartMenu\Streemu Play\Streemu Play.lnk')) -ieq $exe) 'menu antigo removido, novo aponta para o executavel novo'
    $alias = "$reg\Classes\lazygaming-pc"
    Check ((Get-Item -LiteralPath "$alias\shell\open\command").GetValue('') -eq "`"$exe`" --open-hub" -and (Get-ItemProperty -LiteralPath $alias).StreemuPlayOwner -eq 'StreemuPlay' -and (Get-ItemProperty -LiteralPath $alias)."${old}Owner" -eq $old) 'alias do protocolo antigo reapontado para o executavel novo'
    Check ((Apps $box) -join ',' -eq 'StreemuPlay') 'nunca duas entradas em Aplicativos'
    Check ((@(Hashes $oldData -SkipDiagnostics) -join '|') -eq ($before -join '|') -and !(Test-Path -LiteralPath (Join-Path $box 'LocalAppData\StreemuPlay'))) 'dados antigos intactos e nenhuma pasta de dados nova criada antes da migracao'
    Check ((@(Get-Content -LiteralPath (Join-Path $oldData 'diagnostics\installer.jsonl') -ErrorAction SilentlyContinue) | Select-Object -Last 1) -match 'completed') 'diagnostico do instalador gravado na pasta antiga enquanto so ela existe'

    # 3. Reinstalacao: nada muda, e o atalho que a pessoa apagou nao volta.
    Remove-Item -LiteralPath (Join-Path $box 'Desktop\Streemu Play.lnk') -Force
    $runBefore = (Run-Values $box).StreemuPlay
    $r = Install $box
    Check ($r.Code -eq 0 -and (Apps $box) -join ',' -eq 'StreemuPlay' -and (Run-Values $box).StreemuPlay -eq $runBefore) "reinstalacao repetida ($($r.Code): $($r.Text))"
    Check (!(Test-Path -LiteralPath (Join-Path $box 'Desktop\Streemu Play.lnk')) -and (Test-Path -LiteralPath (Join-Path $box 'StartMenu\Streemu Play\Streemu Play.lnk'))) 'atualizacao respeita a escolha do atalho da area de trabalho'

    # 4. Tudo desligado na versao anterior: continua desligado.
    $box = New-Box 'desligado'; New-Legacy $box -withRun $false -withDesktop $false; $reg = Reg $box
    $r = Install $box
    Check ($r.Code -eq 0 -and !(Run-Values $box).StreemuPlay -and !(Run-Values $box).$old -and !(Test-Path -LiteralPath (Join-Path $box 'Desktop\Streemu Play.lnk'))) "escolhas desligadas preservadas ($($r.Code): $($r.Text))"

    # 5. Queda em cada etapa e nova execucao: converge para o mesmo estado, sem duas entradas em Aplicativos.
    foreach ($stop in 'extracting-package', 'checking-integrity', 'replacing-program', 'validating-install', 'migrating-integrations', 'registering-uninstall', 'removing-legacy', 'opening-launcher') {
        $box = New-Box ("queda-$stop"); New-Legacy $box; $reg = Reg $box; $exe = Join-Path $box 'Programs\StreemuPlay\StreemuPlay.Host.exe'
        $oldData = Join-Path $box "LocalAppData\$old"; $before = Hashes $oldData -SkipDiagnostics
        $r = Install $box $package $stop
        Check ($r.Code -eq 1 -and $r.Text -match 'Falha simulada') "queda em $stop"
        Check ((@(Apps $box) | Where-Object { $_ -eq 'StreemuPlay' }).Count -le 1 -and ((@(Hashes $oldData -SkipDiagnostics) -join '|') -eq ($before -join '|'))) "queda em ${stop}: dados antigos intactos e no maximo uma entrada nova"
        $r = Install $box
        Check ($r.Code -eq 0) "nova execucao depois da queda em ${stop} ($($r.Code): $($r.Text))"
        $run = Run-Values $box
        Check ((Apps $box) -join ',' -eq 'StreemuPlay' -and !(Test-Path -LiteralPath (Join-Path $box "Programs\$old")) -and (Test-Path -LiteralPath $exe)) "convergiu depois de ${stop}: uma entrada, antigo removido"
        Check (!$run.$old -and $run.StreemuPlay -eq "`"$exe`" --startup" -and (Link-To (Join-Path $box 'Desktop\Streemu Play.lnk')) -ieq $exe -and !(Test-Path -LiteralPath (Join-Path $box "StartMenu\$old"))) "convergiu depois de ${stop}: integracoes migradas"
        Check ((@(Hashes $oldData -SkipDiagnostics) -join '|') -eq ($before -join '|') -and !(Test-Path -LiteralPath (Join-Path $box 'LocalAppData\StreemuPlay'))) "convergiu depois de ${stop}: dados intactos e sem pasta nova"
    }

    # 6. Programa aberto (anterior ou novo): recusa sem alterar nada.
    foreach ($which in "Programs\$old\$old.Host.exe", 'Programs\StreemuPlay\StreemuPlay.Host.exe') {
        $box = New-Box ('aberto' + [Math]::Abs($which.GetHashCode())); New-Legacy $box
        New-Item -ItemType Directory -Path (Join-Path $box 'Programs\StreemuPlay') -Force | Out-Null
        $busy = Join-Path $box $which; Copy-Item -LiteralPath "$env:WINDIR\System32\PING.EXE" -Destination $busy -Force
        $proc = Start-Process -FilePath $busy -ArgumentList '-n', '30', '127.0.0.1' -WindowStyle Hidden -PassThru
        try {
            $before = Hashes $box -SkipDiagnostics; $r = Install $box
            Check ($r.Code -eq 1 -and $r.Text -match ('est' + [char]0xE1 + ' aberto') -and ((@(Hashes $box -SkipDiagnostics) -join '|') -eq ($before -join '|'))) "programa aberto ($which) recusado sem alteracoes"
        } finally { if (!$proc.HasExited) { $proc.Kill(); $proc.WaitForExit() } }
    }

    # 7. Sessao pendente (na pasta antiga ou na nova): recusa sem alterar nada.
    foreach ($data in $old, 'StreemuPlay') {
        $box = New-Box ("sessao-$data"); New-Legacy $box
        New-Item -ItemType Directory -Path (Join-Path $box "LocalAppData\$data") -Force | Out-Null
        [IO.File]::WriteAllText((Join-Path $box "LocalAppData\$data\session.json"), '{}')
        $before = Hashes $box -SkipDiagnostics; $r = Install $box
        Check ($r.Code -eq 1 -and $r.Text -match ('sess' + [char]0xE3 + 'o de jogo') -and ((@(Hashes $box -SkipDiagnostics) -join '|') -eq ($before -join '|'))) "sessao pendente em $data recusada sem alteracoes"
    }

    # 8. Pacote corrompido: recusado antes de mexer na instalacao antiga.
    $bad = New-Package 'corrompido' '0.29.1-test'
    $extract = Join-Path $testRoot 'bad-extract'; Expand-Archive -LiteralPath $bad -DestinationPath $extract
    [IO.File]::WriteAllText((Join-Path $extract 'StreemuPlay\StreemuPlay.Host.exe'), 'corrompido'); Remove-Item -LiteralPath $bad
    Compress-Archive -LiteralPath (Join-Path $extract 'StreemuPlay') -DestinationPath $bad
    $box = New-Box 'corrompido'; New-Legacy $box; $before = Hashes $box -SkipDiagnostics; $r = Install $box $bad
    Check ($r.Code -eq 1 -and $r.Text -match 'corrompido' -and ((@(Hashes $box -SkipDiagnostics) -join '|') -eq ($before -join '|')) -and (Apps $box) -join ',' -eq $old) 'pacote corrompido recusado, instalacao antiga intacta'

    # 9. Itens de terceiros com o nome antigo (atalho, Run, alias) nao sao tocados; pasta antiga que e link nao e atravessada.
    $box = New-Box 'terceiros'; New-Legacy $box -withRun $false -withDesktop $false; $reg = Reg $box
    $foreignExe = Join-Path $testRoot 'outro-programa.exe'; [IO.File]::WriteAllText($foreignExe, 'x')
    $shell = New-Object -ComObject WScript.Shell
    $l = $shell.CreateShortcut((Join-Path $box "Desktop\$old.lnk")); $l.TargetPath = $foreignExe; $l.Save()
    New-ItemProperty -Path "$reg\Microsoft\Windows\CurrentVersion\Run" -Name $old -Value '"C:\Outro\lazygaming-dev.exe"' -Force | Out-Null
    Remove-Item -LiteralPath "$reg\Classes\lazygaming-pc" -Recurse -Force
    New-Item -Path "$reg\Classes\lazygaming-pc\shell\open\command" -Force | Out-Null; Set-Item -LiteralPath "$reg\Classes\lazygaming-pc\shell\open\command" -Value '"C:\Outro\app.exe"'
    $r = Install $box
    Check ($r.Code -eq 0 -and (Link-To (Join-Path $box "Desktop\$old.lnk")) -ieq $foreignExe -and (Run-Values $box).$old -eq '"C:\Outro\lazygaming-dev.exe"' -and !(Test-Path -LiteralPath (Join-Path $box 'Desktop\Streemu Play.lnk')) -and (Get-Item -LiteralPath "$reg\Classes\lazygaming-pc\shell\open\command").GetValue('') -eq '"C:\Outro\app.exe"') "itens de terceiros preservados ($($r.Code): $($r.Text))"
    $box = New-Box 'link'; New-Legacy $box
    Remove-Item -LiteralPath (Join-Path $box "Programs\$old") -Recurse -Force
    $outside = Join-Path $testRoot 'fora-do-destino'; New-Item -ItemType Directory -Path $outside -Force | Out-Null; [IO.File]::WriteAllText((Join-Path $outside 'jogo.sav'), 'save')
    cmd /c mklink /J (Join-Path $box "Programs\$old") "$outside" | Out-Null
    $r = Install $box
    Check ($r.Code -eq 0 -and (Test-Path -LiteralPath (Join-Path $outside 'jogo.sav')) -and (Test-Path -LiteralPath (Join-Path $box "Programs\$old")) -and $r.Text -match 'atalho/link') "pasta antiga que e link nao e atravessada ($($r.Code): $($r.Text))"
    cmd /c rmdir (Join-Path $box "Programs\$old") | Out-Null

    # 9b. Run: so migra se o caminho COMPLETO do executavel e exatamente o da instalacao antiga (com ou sem aspas, com argumentos,
    # com espacos, em REG_EXPAND_SZ); copia portatil com o mesmo nome em outra pasta fica como esta.
    $env:SP_BOX_TESTE = ''
    $cases = @(
        @{ n = 'aspas e argumento'; mine = $true; v = { param($b, $e) "`"$e`" --startup" } },
        @{ n = 'sem aspas, caminho com espacos'; mine = $true; v = { param($b, $e) "$e --startup" } },
        @{ n = 'sem aspas e sem argumentos'; mine = $true; v = { param($b, $e) $e } },
        @{ n = 'caixa diferente'; mine = $true; v = { param($b, $e) "`"$($e.ToUpperInvariant())`" --startup" } },
        @{ n = 'REG_EXPAND_SZ'; mine = $true; expand = $true; v = { param($b, $e) $env:SP_BOX_TESTE = $b; "`"%SP_BOX_TESTE%\Programs\$old\$old.Host.exe`" --startup" } },
        @{ n = 'copia portatil em outra pasta'; mine = $false; v = { param($b, $e) "`"$(Join-Path $testRoot "portatil\$old\$old.Host.exe")`" --startup" } },
        @{ n = 'mesmo nome de arquivo com sufixo'; mine = $false; v = { param($b, $e) "`"$e.exe`" --startup" } },
        @{ n = 'caminho dentro do argumento de outro programa'; mine = $false; v = { param($b, $e) "`"C:\Outro\app.exe`" `"$e`"" } },
        @{ n = 'caminho relativo'; mine = $false; v = { param($b, $e) "$old.Host.exe --startup" } }
    )
    foreach ($case in $cases) {
        $box = New-Box ('run ' + ($case.n -replace '\W', '-')); New-Legacy $box -withRun $false -withDesktop $false; $reg = Reg $box
        $legacyExe = Join-Path $box "Programs\$old\$old.Host.exe"; $exe = Join-Path $box 'Programs\StreemuPlay\StreemuPlay.Host.exe'
        $value = & $case.v $box $legacyExe
        $kind = if ($case.expand) { 'ExpandString' } else { 'String' }
        New-ItemProperty -Path "$reg\Microsoft\Windows\CurrentVersion\Run" -Name $old -Value $value -PropertyType $kind -Force | Out-Null
        $r = Install $box; $run = Run-Values $box
        if ($case.mine) { Check ($r.Code -eq 0 -and !$run.$old -and $run.StreemuPlay -eq "`"$exe`" --startup") "Run ($($case.n)): migrado ($($r.Code): $($r.Text))" }
        else { Check ($r.Code -eq 0 -and $run.$old -eq $value -and !$run.StreemuPlay) "Run ($($case.n)): nao e da instalacao antiga, fica como esta ($($r.Code): $($r.Text))" }
    }
    Remove-Item Env:\SP_BOX_TESTE -ErrorAction SilentlyContinue

    # 10. Conversao do XML da tarefa agendada: so a que aponta para a pasta antiga; caracteres especiais no caminho novo.
    $source = [IO.File]::ReadAllText((Join-Path $projectRoot 'scripts\Instalar-StreemuPlay.ps1'), [Text.UTF8Encoding]::new($false, $true))
    $startAt = $source.IndexOf('function Convert-LegacyTaskXml('); $endAt = $source.IndexOf('# Remove uma pasta sem atravessar links')
    $Old = $old; . ([ScriptBlock]::Create($source.Substring($startAt, $endAt - $startAt)))
    $oldDir = 'C:\Users\x\AppData\Local\Programs\LazyGaming'; $newDir = 'C:\Users\x & y\Programs\StreemuPlay'
    $xml = "<Task><Actions><Exec><Command>$oldDir\LazyGaming.Host.exe</Command><WorkingDirectory>$oldDir</WorkingDirectory></Exec></Actions></Task>"
    $converted = Convert-LegacyTaskXml $xml $oldDir $newDir
    Check ($converted -and $converted -notmatch 'LazyGaming' -and $converted.Contains('<Command>C:\Users\x &amp; y\Programs\StreemuPlay\StreemuPlay.Host.exe</Command>') -and ([xml]$converted)) 'tarefa agendada da instalacao antiga convertida (XML valido)'
    Check ($null -eq (Convert-LegacyTaskXml '<Task><Command>C:\dev\lazygaming\dist\LazyGaming\LazyGaming.Host.exe</Command></Task>' $oldDir $newDir)) 'tarefa que aponta para outro caminho nao e tocada'

    Check (Test-Path -LiteralPath $sentinel) 'sentinela fora dos destinos preservada'
} finally {
    Remove-Item -LiteralPath 'HKCU:\Software\StreemuPlay-InstallTest' -Recurse -Force -ErrorAction SilentlyContinue
    $absolute = [IO.Path]::GetFullPath($testRoot)
    if (!$absolute.StartsWith([IO.Path]::GetFullPath($env:TEMP).TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($absolute) -notlike 'sp-install-migration-*') { throw 'Pasta de teste inesperada.' }
    Get-ChildItem -LiteralPath $absolute -Recurse -Force -Attributes ReparsePoint -ErrorAction SilentlyContinue | ForEach-Object { cmd /c rmdir "$($_.FullName)" | Out-Null }
    Remove-Item -LiteralPath $absolute -Recurse -Force
}
if ($failures) { throw "$failures verificacao(oes) do instalador falharam." }
Write-Output 'PASS: instalador isolado (nova, sobre a anterior, reinstalacao, queda em cada etapa, em uso, sessao pendente, corrompido, terceiros, links, tarefa).'
