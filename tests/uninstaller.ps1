$ErrorActionPreference = 'Stop'
$env:STREEMUPLAY_TESTE = '1' # instalador e desinstalador recusam rodar sem isolamento
# Desinstalador em raiz isolada: acentos pelo Windows PowerShell 5.1, manter/apagar dados, integracoes proprias x de terceiros,
# links, processo em uso, sessao pendente e remocao parcial. Nunca toca no perfil real.
$projectRoot = Split-Path -Parent $PSScriptRoot
$ps51 = "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe"
# PS 5.1 expande nomes 8.3 em GetFullPath; usar a mesma raiz completa nas fixtures,
# no registro e no processo de teste, como o desinstalador faz ao receber -Sandbox.
$testRoot = Join-Path ([IO.Path]::GetFullPath($env:TEMP)) ('sp-uninstall-' + [guid]::NewGuid().ToString('N'))
$utf8 = [Text.UTF8Encoding]::new($false)
$failures = 0
function Check([bool]$ok, [string]$name) { if ($ok) { Write-Output "PASS $name" } else { Write-Output "FAIL $name"; $script:failures++ } }

# Mesma conversao do Construir-Instalador-PC.ps1: fontes sem BOM, staging com BOM.
$stage = Join-Path $testRoot 'stage'; New-Item -ItemType Directory -Path $stage -Force | Out-Null
foreach ($name in 'Instalar-StreemuPlay.ps1', 'Desinstalar-StreemuPlay.ps1') {
    [IO.File]::WriteAllText((Join-Path $stage $name), [IO.File]::ReadAllText((Join-Path $projectRoot "scripts\$name"), [Text.UTF8Encoding]::new($false, $true)), [Text.UTF8Encoding]::new($true))
}
$wrapper = Join-Path $testRoot 'run.ps1'
@'
param($Script, $Sandbox, $Out, [int]$Remove = 0)
$r = & $Script -Quiet -Sandbox $Sandbox -RemoveData:([bool]$Remove)
[IO.File]::WriteAllText($Out, (@($r) -join "`n"), [Text.UTF8Encoding]::new($false))
exit $LASTEXITCODE
'@ | Set-Content -LiteralPath $wrapper -Encoding Ascii

function New-Sandbox([string]$name) {
    $box = Join-Path $testRoot ("acentua" + [char]0xE7 + [char]0xE3 + "o e espa" + [char]0xE7 + "o\$name")
    $program = Join-Path $box 'Programs\StreemuPlay'
    New-Item -ItemType Directory -Path $program, (Join-Path $box 'Programs\StreemuPlay.anterior'), (Join-Path $box 'LocalAppData\StreemuPlay\library\art'),
        (Join-Path $box 'LocalAppData\StreemuPlay\EBWebView\Default'), (Join-Path $box 'StartMenu\Streemu Play'), (Join-Path $box 'Desktop') -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $program 'StreemuPlay.Host.exe'), 'fixture never executed')
    Copy-Item -LiteralPath (Join-Path $stage 'Desinstalar-StreemuPlay.ps1') -Destination $program
    [IO.File]::WriteAllText((Join-Path $box 'Programs\StreemuPlay.anterior\old.txt'), 'old')
    foreach ($f in 'pc-settings.json', 'pairing.json', 'tv-recovery.json', 'library\catalog.json', 'library\art\a.jpg', 'EBWebView\Default\Cookies') {
        [IO.File]::WriteAllText((Join-Path $box "LocalAppData\StreemuPlay\$f"), ("dados $f " + [char]0xE7))
    }
    $shell = New-Object -ComObject WScript.Shell
    foreach ($link in (Join-Path $box 'StartMenu\Streemu Play\Streemu Play.lnk'), (Join-Path $box 'Desktop\Streemu Play.lnk')) {
        $l = $shell.CreateShortcut($link); $l.TargetPath = Join-Path $program 'StreemuPlay.Host.exe'; $l.Save()
    }
    $reg = 'HKCU:\Software\StreemuPlay-UninstallTest\' + $name
    New-Item -Path "$reg\Microsoft\Windows\CurrentVersion\Uninstall\StreemuPlay" -Force | Out-Null
    New-Item -Path "$reg\Microsoft\Windows\CurrentVersion\Run" -Force | Out-Null
    New-ItemProperty -Path "$reg\Microsoft\Windows\CurrentVersion\Run" -Name StreemuPlay -Value "`"$program\StreemuPlay.Host.exe`" --startup" -Force | Out-Null
    New-ItemProperty -Path "$reg\Microsoft\Windows\CurrentVersion\Run" -Name OutroApp -Value 'C:\Outro\app.exe' -Force | Out-Null
    New-Item -Path "$reg\Classes\streemuplay-pc" -Force | Out-Null
    New-ItemProperty -Path "$reg\Classes\streemuplay-pc" -Name StreemuPlayOwner -Value StreemuPlay -Force | Out-Null
    return $box
}
function Run([string]$box, [switch]$RemoveData) {
    $out = Join-Path $testRoot ([guid]::NewGuid().ToString('N') + '.txt')
    & $ps51 -NoProfile -ExecutionPolicy Bypass -File $wrapper -Script (Join-Path $box 'Programs\StreemuPlay\Desinstalar-StreemuPlay.ps1') -Sandbox $box -Out $out -Remove ([int][bool]$RemoveData)
    $code = $LASTEXITCODE
    return @{ Code = $code; Text = $(if (Test-Path -LiteralPath $out) { [IO.File]::ReadAllText($out, $utf8) } else { '' }) }
}
function Hashes([string]$dir) { Get-ChildItem -LiteralPath $dir -Recurse -File -Force | Sort-Object FullName | ForEach-Object { $_.FullName.Substring($dir.Length) + '=' + [Convert]::ToBase64String([Security.Cryptography.SHA256]::Create().ComputeHash([IO.File]::ReadAllBytes($_.FullName))) } }

try {
    $sentinel = Join-Path $testRoot 'sentinela-fora.txt'; [IO.File]::WriteAllText($sentinel, 'nao apagar')

    # 1. Instalador (com BOM, pelo PS 5.1) grava o desinstalador com BOM e conteudo identico a fonte.
    $content = Join-Path $testRoot 'payload\StreemuPlay'; New-Item -ItemType Directory -Path $content -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $content 'StreemuPlay.Host.exe'), 'fixture never executed')
    $sha = (Get-FileHash -LiteralPath (Join-Path $content 'StreemuPlay.Host.exe') -Algorithm SHA256).Hash.ToLowerInvariant()
    @{ version = '0.0.0-test'; files = @(@{ path = 'StreemuPlay.Host.exe'; sha256 = $sha }) } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $content 'release.json') -Encoding UTF8
    Compress-Archive -LiteralPath $content -DestinationPath (Join-Path $testRoot 'payload.zip')
    & $ps51 -NoProfile -ExecutionPolicy Bypass -File (Join-Path $stage 'Instalar-StreemuPlay.ps1') -Package (Join-Path $testRoot 'payload.zip') -Root (Join-Path $testRoot 'inst') -SkipIntegration -Quiet | Out-Null
    $installed = [IO.File]::ReadAllBytes((Join-Path $testRoot 'inst\StreemuPlay\Desinstalar-StreemuPlay.ps1'))
    $expected = [byte[]](0xEF, 0xBB, 0xBF) + [IO.File]::ReadAllBytes((Join-Path $projectRoot 'scripts\Desinstalar-StreemuPlay.ps1'))
    Check ($LASTEXITCODE -eq 0 -and [Convert]::ToBase64String($installed) -eq [Convert]::ToBase64String($expected)) 'instalador grava desinstalador UTF-8 com BOM identico a fonte'

    # 2. Padrao: remove programa e integracoes proprias, mantem dados byte a byte e o Run de terceiros.
    $box = New-Sandbox 'keep'; $data = Join-Path $box 'LocalAppData\StreemuPlay'; $before = Hashes $data
    $r = Run $box
    $reg = 'HKCU:\Software\StreemuPlay-UninstallTest\keep'
    Check ($r.Code -eq 0) "manter dados termina com sucesso ($($r.Code): $($r.Text))"
    Check ($r.Text -match ('Suas configura' + [char]0xE7 + [char]0xF5 + 'es continuam')) 'acentos corretos na mensagem (Windows PowerShell 5.1)'
    Check (!(Test-Path -LiteralPath (Join-Path $box 'Programs\StreemuPlay')) -and !(Test-Path -LiteralPath (Join-Path $box 'Programs\StreemuPlay.anterior'))) 'programa e versao anterior removidos'
    Check ((@(Hashes $data) -join '|') -eq ($before -join '|')) 'dados preservados byte a byte'
    Check (!(Test-Path -LiteralPath (Join-Path $box 'StartMenu\Streemu Play')) -and !(Test-Path -LiteralPath (Join-Path $box 'Desktop\Streemu Play.lnk'))) 'atalhos removidos'
    $run = Get-ItemProperty -LiteralPath "$reg\Microsoft\Windows\CurrentVersion\Run"
    Check (!$run.StreemuPlay -and $run.OutroApp -eq 'C:\Outro\app.exe') 'Run proprio removido, de terceiro preservado'
    Check (!(Test-Path -LiteralPath "$reg\Classes\streemuplay-pc") -and !(Test-Path -LiteralPath "$reg\Microsoft\Windows\CurrentVersion\Uninstall\StreemuPlay")) 'protocolo e entrada de Aplicativos removidos'

    # 3. Apagar tudo: pasta de dados inteira some, inclusive WebView2/chaves; link interno apagado sem seguir o destino.
    $box = New-Sandbox 'all'; $data = Join-Path $box 'LocalAppData\StreemuPlay'
    $outside = Join-Path $testRoot 'fora-do-destino'; New-Item -ItemType Directory -Path $outside -Force | Out-Null; [IO.File]::WriteAllText((Join-Path $outside 'jogo.sav'), 'save')
    cmd /c mklink /J "$data\link-externo" "$outside" | Out-Null
    $r = Run $box -RemoveData
    Check ($r.Code -eq 0 -and $r.Text -match ('tamb' + [char]0xE9 + 'm foram apagados')) "apagar tudo termina com sucesso ($($r.Code): $($r.Text))"
    Check (!(Test-Path -LiteralPath $data)) 'pasta de dados inteira removida'
    Check ((Test-Path -LiteralPath (Join-Path $outside 'jogo.sav')) -and (Test-Path -LiteralPath $sentinel)) 'junction interna nao atravessada; sentinela fora preservada'

    # 4. Sessao pendente: recusa sem alterar nada.
    $box = New-Sandbox 'pending'; [IO.File]::WriteAllText((Join-Path $box 'LocalAppData\StreemuPlay\session.json'), '{}')
    $before = Hashes $box; $r = Run $box -RemoveData
    Check ($r.Code -eq 1 -and $r.Text -match ('sess' + [char]0xE3 + 'o de jogo') -and ((@(Hashes $box) -join '|') -eq ($before -join '|'))) 'sessao pendente recusada sem alteracoes'

    # 5. Pasta de dados como junction para fora: recusada, destino intacto.
    $box = New-Sandbox 'linked'; $data = Join-Path $box 'LocalAppData\StreemuPlay'
    Remove-Item -LiteralPath $data -Recurse -Force
    cmd /c mklink /J "$data" "$outside" | Out-Null
    $r = Run $box -RemoveData
    Check ($r.Code -eq 2 -and $r.Text -match 'atalho/link' -and (Test-Path -LiteralPath (Join-Path $outside 'jogo.sav'))) 'pasta de dados ligada para fora recusada e informada'
    cmd /c rmdir "$data" | Out-Null

    # 6. Processo em uso a partir da pasta do programa: recusa sem alteracoes.
    $box = New-Sandbox 'busy'; $busyExe = Join-Path $box 'Programs\StreemuPlay\StreemuPlay.Host.exe'
    Copy-Item -LiteralPath "$env:WINDIR\System32\PING.EXE" -Destination $busyExe -Force
    $proc = Start-Process -FilePath $busyExe -ArgumentList '-n', '30', '127.0.0.1' -WindowStyle Hidden -PassThru
    try {
        $before = Hashes $box; $r = Run $box
        Check ($r.Code -eq 1 -and $r.Text -match ('est' + [char]0xE1 + ' aberto') -and ((@(Hashes $box) -join '|') -eq ($before -join '|'))) 'programa em uso recusado sem alteracoes'
    } finally { if (!$proc.HasExited) { $proc.Kill(); $proc.WaitForExit() } }

    # 7. Remocao parcial: arquivo de dados aberto fica, erro informado, nova tentativa conclui.
    $box = New-Sandbox 'partial'; $data = Join-Path $box 'LocalAppData\StreemuPlay'
    $lock = [IO.File]::Open((Join-Path $data 'pairing.json'), 'Open', 'Read', 'None')
    try { $r = Run $box -RemoveData } finally { $lock.Dispose() }
    Check ($r.Code -eq 2 -and $r.Text -match ('n' + [char]0xE3 + 'o terminou') -and (Test-Path -LiteralPath $data)) 'remocao parcial informada'
    $retry = Join-Path $testRoot 'retry.ps1'; Copy-Item -LiteralPath (Join-Path $stage 'Desinstalar-StreemuPlay.ps1') -Destination $retry
    $out = Join-Path $testRoot 'retry.txt'
    & $ps51 -NoProfile -ExecutionPolicy Bypass -File $wrapper -Script $retry -Sandbox $box -Out $out -Remove 1
    Check ($LASTEXITCODE -eq 0 -and !(Test-Path -LiteralPath $data)) 'nova tentativa conclui a remocao'

    # 9. Sobras do produto anterior (LazyGaming): programa, versao anterior, atalhos, Run, protocolo e entrada de Aplicativos saem;
    #    dados ficam (ou saem com -RemoveData); atalho/Run de terceiros com o nome antigo sao preservados.
    foreach ($removeData in $false, $true) {
        $name = 'legacy' + [int]$removeData
        $box = New-Sandbox $name
        $old = 'LazyGaming'
        $oldProgram = Join-Path $box "Programs\$old"; $oldExe = Join-Path $oldProgram "$old.Host.exe"
        New-Item -ItemType Directory -Path $oldProgram, (Join-Path $box "Programs\$old.anterior"), (Join-Path $box "LocalAppData\$old\library"), (Join-Path $box "StartMenu\$old") -Force | Out-Null
        [IO.File]::WriteAllText($oldExe, 'fixture never executed'); [IO.File]::WriteAllText((Join-Path $box "Programs\$old.anterior\old.txt"), 'old')
        [IO.File]::WriteAllText((Join-Path $box "LocalAppData\$old\pc-settings.json"), '{"a":1}'); [IO.File]::WriteAllText((Join-Path $box "LocalAppData\$old\library\c.json"), '{}')
        $shell = New-Object -ComObject WScript.Shell
        foreach ($link in (Join-Path $box "StartMenu\$old\$old.lnk"), (Join-Path $box "StartMenu\$old\Central do $old.lnk"), (Join-Path $box "Desktop\$old.lnk")) {
            $l = $shell.CreateShortcut($link); $l.TargetPath = $oldExe; $l.Save()
        }
        $reg = 'HKCU:\Software\StreemuPlay-UninstallTest\' + $name
        New-ItemProperty -Path "$reg\Microsoft\Windows\CurrentVersion\Run" -Name $old -Value "`"$oldExe`" --startup" -Force | Out-Null
        New-Item -Path "$reg\Microsoft\Windows\CurrentVersion\Uninstall\$old" -Force | Out-Null
        New-Item -Path "$reg\Classes\lazygaming-pc" -Force | Out-Null
        New-ItemProperty -Path "$reg\Classes\lazygaming-pc" -Name "${old}Owner" -Value $old -Force | Out-Null
        $oldData = Join-Path $box "LocalAppData\$old"; $newData = Join-Path $box 'LocalAppData\StreemuPlay'
        $beforeOld = Hashes $oldData; $beforeNew = Hashes $newData
        $r = Run $box -RemoveData:$removeData
        Check ($r.Code -eq 0) "sobras antigas ($removeData): termina com sucesso ($($r.Code): $($r.Text))"
        Check (!(Test-Path -LiteralPath $oldProgram) -and !(Test-Path -LiteralPath (Join-Path $box "Programs\$old.anterior")) -and !(Test-Path -LiteralPath (Join-Path $box 'Programs\StreemuPlay'))) "sobras antigas ($removeData): programas removidos"
        Check (!(Test-Path -LiteralPath (Join-Path $box "StartMenu\$old")) -and !(Test-Path -LiteralPath (Join-Path $box "Desktop\$old.lnk"))) "sobras antigas ($removeData): atalhos antigos removidos"
        $run = Get-ItemProperty -LiteralPath "$reg\Microsoft\Windows\CurrentVersion\Run"
        Check (!$run.$old -and !$run.StreemuPlay -and $run.OutroApp -eq 'C:\Outro\app.exe') "sobras antigas ($removeData): Run antigo removido, de terceiro preservado"
        Check (!(Test-Path -LiteralPath "$reg\Classes\lazygaming-pc") -and !(Test-Path -LiteralPath "$reg\Microsoft\Windows\CurrentVersion\Uninstall\$old")) "sobras antigas ($removeData): protocolo antigo e Aplicativos antigo removidos"
        if ($removeData) { Check (!(Test-Path -LiteralPath $oldData) -and !(Test-Path -LiteralPath $newData)) 'sobras antigas: -RemoveData apaga as duas pastas de dados' }
        else { Check ((@(Hashes $oldData) -join '|') -eq ($beforeOld -join '|') -and (@(Hashes $newData) -join '|') -eq ($beforeNew -join '|')) 'sobras antigas: dados das duas pastas preservados byte a byte' }
    }
    # 9b. Atalho/Run/pasta de menu com o nome antigo que NAO apontam para o produto anterior sao do usuario.
    $box = New-Sandbox 'foreign'
    $foreignExe = Join-Path $testRoot 'outro-programa.exe'; [IO.File]::WriteAllText($foreignExe, 'x')
    New-Item -ItemType Directory -Path (Join-Path $box 'StartMenu\LazyGaming') -Force | Out-Null
    $shell = New-Object -ComObject WScript.Shell
    foreach ($link in (Join-Path $box 'Desktop\LazyGaming.lnk'), (Join-Path $box 'StartMenu\LazyGaming\LazyGaming.lnk')) { $l = $shell.CreateShortcut($link); $l.TargetPath = $foreignExe; $l.Save() }
    $reg = 'HKCU:\Software\StreemuPlay-UninstallTest\foreign'
    New-ItemProperty -Path "$reg\Microsoft\Windows\CurrentVersion\Run" -Name 'LazyGaming' -Value '"C:\Outro\lazygaming-dev.exe"' -Force | Out-Null
    New-Item -Path "$reg\Classes\lazygaming-pc" -Force | Out-Null; New-ItemProperty -Path "$reg\Classes\lazygaming-pc" -Name 'OutroDono' -Value 'x' -Force | Out-Null
    $r = Run $box
    $run = Get-ItemProperty -LiteralPath "$reg\Microsoft\Windows\CurrentVersion\Run"
    Check ($r.Code -eq 0 -and (Test-Path -LiteralPath (Join-Path $box 'Desktop\LazyGaming.lnk')) -and (Test-Path -LiteralPath (Join-Path $box 'StartMenu\LazyGaming\LazyGaming.lnk')) -and $run.LazyGaming -eq '"C:\Outro\lazygaming-dev.exe"' -and (Test-Path -LiteralPath "$reg\Classes\lazygaming-pc")) 'itens de terceiros com o nome antigo preservados'

    # 10. Trava de atualizacao: enquanto outro processo segura o mutex (da atualizacao/instalacao), recusa sem alterar nada;
    #     solto o mutex, desinstala. O mutex e isolado por pasta no sandbox (sufixo = nome da pasta, como no instalador).
    $box = New-Sandbox 'mutex'; $before = Hashes $box
    $held = New-Object Threading.Mutex($false, ('Local\StreemuPlay-Update-' + (Split-Path -Leaf $box))); [void]$held.WaitOne(0)
    try {
        $r = Run $box
        Check ($r.Code -eq 1 -and $r.Text -match ('atualiza' + [char]0xE7 + [char]0xE3 + 'o do Streemu Play em andamento') -and ((@(Hashes $box) -join '|') -eq ($before -join '|'))) "durante uma atualizacao recusa sem alterar nada ($($r.Code): $($r.Text))"
    } finally { $held.ReleaseMutex(); $held.Dispose() }
    $r = Run $box
    $probe = New-Object Threading.Mutex($false, ('Local\StreemuPlay-Update-' + (Split-Path -Leaf $box))); $free = $probe.WaitOne(0); if ($free) { $probe.ReleaseMutex() }; $probe.Dispose()
    Check ($r.Code -eq 0 -and !(Test-Path -LiteralPath (Join-Path $box 'Programs\StreemuPlay')) -and $free) "solto o mutex, desinstala e deixa a trava solta ($($r.Code): $($r.Text))"
    $box = New-Sandbox 'mutex-busy'; $busyExe = Join-Path $box 'Programs\StreemuPlay\StreemuPlay.Host.exe'
    Copy-Item -LiteralPath "$env:WINDIR\System32\PING.EXE" -Destination $busyExe -Force
    $proc = Start-Process -FilePath $busyExe -ArgumentList '-n', '30', '127.0.0.1' -WindowStyle Hidden -PassThru
    try { $r = Run $box } finally { if (!$proc.HasExited) { $proc.Kill(); $proc.WaitForExit() } }
    $probe = New-Object Threading.Mutex($false, ('Local\StreemuPlay-Update-' + (Split-Path -Leaf $box))); $free = $probe.WaitOne(0); if ($free) { $probe.ReleaseMutex() }; $probe.Dispose()
    Check ($r.Code -eq 1 -and $free) 'recusa por programa aberto tambem solta a trava'

    # 11. Sobras do instalador (falhou/preparo/descartada + guid): saem, link interno nao e atravessado; nomes parecidos ficam.
    $box = New-Sandbox 'sobras'; $programs = Join-Path $box 'Programs'
    $guid = { [guid]::NewGuid().ToString('N') }
    $junk = foreach ($kind in 'falhou', 'preparo', 'descartada') { $d = Join-Path $programs "StreemuPlay.$kind-$(& $guid)"; New-Item -ItemType Directory -Path "$d\sub" -Force | Out-Null; [IO.File]::WriteAllText("$d\sub\x.txt", 'x'); $d }
    $withLink = Join-Path $programs "StreemuPlay.falhou-$(& $guid)"; New-Item -ItemType Directory -Path $withLink -Force | Out-Null; cmd /c mklink /J "$withLink\atalho" "$outside" | Out-Null
    $lookalikes = foreach ($name in 'StreemuPlay.falhou-abc', ('StreemuPlay.falhou-' + (& $guid).ToUpperInvariant()), ('StreemuPlay.outra-' + (& $guid)), ('Outro.falhou-' + (& $guid))) { $d = Join-Path $programs $name; New-Item -ItemType Directory -Path $d -Force | Out-Null; [IO.File]::WriteAllText("$d\keep.txt", 'k'); $d }
    $r = Run $box
    Check ($r.Code -eq 0 -and @($junk | Where-Object { Test-Path -LiteralPath $_ }).Count -eq 0 -and !(Test-Path -LiteralPath $withLink)) "sobras do instalador removidas ($($r.Code): $($r.Text))"
    Check ((Test-Path -LiteralPath (Join-Path $outside 'jogo.sav')) -and @($lookalikes | Where-Object { !(Test-Path -LiteralPath "$_\keep.txt") }).Count -eq 0) 'link dentro da sobra nao atravessado; pastas de nome parecido preservadas'
    $box = New-Sandbox 'sobra-link'; $programs = Join-Path $box 'Programs'
    $fake = Join-Path $programs "StreemuPlay.preparo-$(& $guid)"; cmd /c mklink /J "$fake" "$outside" | Out-Null
    $r = Run $box
    Check ((Test-Path -LiteralPath (Join-Path $outside 'jogo.sav')) -and (Test-Path -LiteralPath $fake) -and $r.Code -eq 2 -and $r.Text -match 'atalho/link') "link com nome de sobra nao e apagado nem atravessado ($($r.Code): $($r.Text))"
    cmd /c rmdir "$fake" | Out-Null

    # 12. Tarefa agendada so e do app se cita a pasta EXATA da instalacao; texto do dialogo usa o nome do produto anterior pela variavel.
    $src = [IO.File]::ReadAllText((Join-Path $projectRoot 'scripts\Desinstalar-StreemuPlay.ps1'), [Text.UTF8Encoding]::new($false, $true))
    $a = $src.IndexOf('function Task-Uses('); $b = $src.IndexOf('# Destinos exatos')
    . ([ScriptBlock]::Create($src.Substring($a, $b - $a)))
    $folder = 'C:\Users\x\AppData\Local\Programs\StreemuPlay'
    function Fake-Task([string]$execute, [string]$arguments = '') { [pscustomobject]@{ Actions = @([pscustomobject]@{ Execute = $execute; Arguments = $arguments }) } }
    Check (Task-Uses (Fake-Task "`"$folder\StreemuPlay.Host.exe`"") $folder) 'tarefa: executavel da pasta exata (com aspas)'
    Check (Task-Uses (Fake-Task "$folder\StreemuPlay.Host.exe" '--auxiliar') $folder) 'tarefa: executavel da pasta exata (sem aspas)'
    Check (Task-Uses (Fake-Task 'powershell.exe' "-File `"$folder\Auxiliar.ps1`"") $folder) 'tarefa: pasta citada nos argumentos'
    Check (!(Task-Uses (Fake-Task "$folder.anterior\StreemuPlay.Host.exe") $folder) -and !(Task-Uses (Fake-Task "${folder}2\StreemuPlay.Host.exe") $folder)) 'tarefa: pasta parecida (.anterior, sufixo) nao e do app'
    Check (!(Task-Uses (Fake-Task "X$folder\StreemuPlay.Host.exe") $folder) -and !(Task-Uses (Fake-Task 'C:\Dev\StreemuPlay\StreemuPlay.Host.exe') $folder)) 'tarefa: outro caminho com o mesmo nome nao e do app'
    Check ($src.Contains('%LOCALAPPDATA%\$Old') -and !$src.Contains("%LOCALAPPDATA%\$old")) 'texto do dialogo usa $Old, sem o nome antigo escrito'

    # 8. Controle negativo: sem BOM o PS 5.1 corromperia o texto (prova que o teste detecta o defeito).
    $box = New-Sandbox 'nobom'
    [IO.File]::WriteAllText((Join-Path $box 'Programs\StreemuPlay\Desinstalar-StreemuPlay.ps1'), [IO.File]::ReadAllText((Join-Path $projectRoot 'scripts\Desinstalar-StreemuPlay.ps1'), $utf8), $utf8)
    $r = Run $box
    Check ($r.Text -notmatch ('Suas configura' + [char]0xE7 + [char]0xF5 + 'es continuam')) 'controle: copia sem BOM produz texto corrompido'

    Check (Test-Path -LiteralPath $sentinel) 'sentinela fora dos destinos preservada'
} finally {
    Remove-Item -LiteralPath 'HKCU:\Software\StreemuPlay-UninstallTest' -Recurse -Force -ErrorAction SilentlyContinue
    $absolute = [IO.Path]::GetFullPath($testRoot)
    if (!$absolute.StartsWith([IO.Path]::GetFullPath($env:TEMP).TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($absolute) -notlike 'sp-uninstall-*') { throw 'Pasta de teste inesperada.' }
    Get-ChildItem -LiteralPath $absolute -Recurse -Force -Attributes ReparsePoint -ErrorAction SilentlyContinue | ForEach-Object { cmd /c rmdir "$($_.FullName)" | Out-Null }
    Remove-Item -LiteralPath $absolute -Recurse -Force
}
if ($failures) { throw "$failures verificacao(oes) do desinstalador falharam." }
Write-Output 'PASS: desinstalador isolado.'
