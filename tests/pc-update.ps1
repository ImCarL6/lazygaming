$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ('sp-update-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
$source = Join-Path $root 'nova versao & [pacote]'
$target = Join-Path $root ('OneDrive - Equipe Jo' + [char]0x00e3 + 'o\Area de Trabalho\StreemuPlay (amigos)')
New-Item -ItemType Directory -Path $source,$target -Force | Out-Null
function Assert($value, $message) { if (!$value) { throw $message } }
function Manifest([string]$folder, [string]$version, [string]$product = 'StreemuPlay', [string]$exeName = 'StreemuPlay.Host.exe') {
    @{ product=$product; version=$version; runtime='win-x64'; files=@(
        @{path=$exeName;sha256=(Get-FileHash -LiteralPath (Join-Path $folder $exeName)).Hash},
        @{path='payload.txt';sha256=(Get-FileHash -LiteralPath (Join-Path $folder 'payload.txt')).Hash}
    ) } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $folder 'release.json') -Encoding UTF8
}
function Update([switch]$Verify) {
    $arguments = @('-NoProfile','-File',(Join-Path $source 'Atualizar-PC.ps1'),'-InstallationDirectory',$target)
    if ($Verify) { $arguments += '-VerifyOnly' }
    $oldPreference = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    $result = & powershell @arguments 2>&1 | Out-String
    $code = $LASTEXITCODE; $ErrorActionPreference = $oldPreference
    if ($code -ne 0) { throw $result }; return $result
}
function Refused([scriptblock]$action, [string]$message) { $failed=$false; try { & $action | Out-Null } catch { $failed=$true }; Assert $failed $message }
try {
    # Only redirect the data directory in the fixture copy; never inspect real session/profile.
    $script = [IO.File]::ReadAllText((Join-Path (Split-Path -Parent $PSScriptRoot) 'scripts/Atualizar-PC.ps1'))
    $needle = '$data = Join-Path ([Environment]::GetFolderPath(''LocalApplicationData'')) ''StreemuPlay'''
    Assert ($script.Contains($needle)) 'fixture must redirect exactly the data directory'
    $legacyNeedle = '$legacyData = Join-Path ([Environment]::GetFolderPath(''LocalApplicationData'')) ''LazyGaming'''
    Assert ($script.Contains($legacyNeedle)) 'fixture must redirect exactly the legacy data directory'
    [IO.File]::WriteAllText((Join-Path $source 'Atualizar-PC.ps1'), $script.Replace($needle, '$data = Join-Path $PSScriptRoot ''fixture-data''').Replace($legacyNeedle, '$legacyData = Join-Path $PSScriptRoot ''fixture-legacy-data'''))
    $cs = Join-Path $root 'Fixture.cs'
    [IO.File]::WriteAllText($cs, 'class Fixture { static void Main(string[] a) { if(a.Length>0 && a[0]=="--hold") { System.Threading.Thread.Sleep(30000); return; } System.Console.WriteLine("0.18.0"); } }')
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    & $compiler /nologo /target:exe ('/out:' + (Join-Path $source 'StreemuPlay.Host.exe')) $cs
    Assert ($LASTEXITCODE -eq 0) 'fixture compile'
    Copy-Item -LiteralPath (Join-Path $source 'StreemuPlay.Host.exe') -Destination $target
    Set-Content -LiteralPath (Join-Path $source 'payload.txt') -Value 'new'
    Set-Content -LiteralPath (Join-Path $target 'payload.txt') -Value 'old'
    Manifest $source '0.18.0'; Manifest $target '0.17.0'
    Update -Verify | Out-Null
    Set-Content -LiteralPath (Join-Path $source 'payload.txt') -Value 'corrupt'
    Refused { Update -Verify } 'corrupt payload must fail before replacement'
    Assert ((Get-Content -LiteralPath (Join-Path $target 'payload.txt')) -eq 'old') 'old files intact after rejection'
    Set-Content -LiteralPath (Join-Path $source 'payload.txt') -Value 'new'; Manifest $source '0.18.0'
    New-Item -ItemType Directory -Path (Join-Path $source 'fixture-data') | Out-Null
    Set-Content -LiteralPath (Join-Path $source 'fixture-data/session.json') -Value '{}'
    Refused { Update } 'pending session must block'
    Remove-Item -LiteralPath (Join-Path $source 'fixture-data/session.json')
    $fixture = Start-Process -FilePath (Join-Path $target 'StreemuPlay.Host.exe') -ArgumentList '--hold' -WindowStyle Hidden -PassThru
    try { Refused { Update } 'running verified helper must block' }
    finally { if (!$fixture.HasExited) { $fixture.Kill(); $fixture.WaitForExit() }; $fixture.Dispose() }
    Update | Out-Null
    Assert ((Get-Content -LiteralPath (Join-Path $target 'payload.txt')) -eq 'new') 'new payload installed'
    Assert (@(Get-ChildItem -LiteralPath (Split-Path -Parent $target) -Directory -Filter 'StreemuPlay (amigos).backup-*').Count -eq 1) 'previous version retained'
    Refused { Update -Verify } 'same version must fail'
    # Trigger the post-swap version failure: valid hashes but an exe claiming the old version.
    Set-Content -LiteralPath (Join-Path $source 'payload.txt') -Value 'next'
    Manifest $source '0.19.0'
    Refused { Update } 'failed version smoke must rollback'
    Assert ((Get-Content -LiteralPath (Join-Path $target 'payload.txt')) -eq 'new') 'rollback restores previous payload'
    Assert ((Get-Content -LiteralPath (Join-Path $target 'release.json') -Raw | ConvertFrom-Json).version -eq '0.18.0') 'rollback restores manifest'
    $originalTarget = $target
    $junction = Join-Path $root 'linked-install'
    New-Item -ItemType Junction -Path $junction -Target $target | Out-Null
    try {
        $target = $junction
        Refused { Update -Verify } 'linked cloud-style installation must be refused safely'
    } finally {
        $target = $originalTarget
        [IO.Directory]::Delete($junction)
    }
    $manifest = Get-Content -LiteralPath (Join-Path $source 'release.json') -Raw | ConvertFrom-Json
    $manifest.files[1].path = '../escape.txt'; $manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $source 'release.json')
    Refused { Update -Verify } 'traversal must fail'
    # Instalacao anterior do produto LazyGaming (0.28.x): aceita; sessao antiga pendente e processo antigo aberto bloqueiam;
    # a pasta passa a ter o executavel novo e o antigo sai (fica no backup); pacote novo do produto antigo e recusado.
    $manifest = Get-Content -LiteralPath (Join-Path $source 'release.json') -Raw | ConvertFrom-Json
    $manifest.files[1].path = 'payload.txt'; $manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $source 'release.json')
    Set-Content -LiteralPath (Join-Path $source 'payload.txt') -Value 'new'; Manifest $source '0.18.0'
    $target = Join-Path $root 'Programs\LazyGaming'
    New-Item -ItemType Directory -Path $target -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $source 'StreemuPlay.Host.exe') -Destination (Join-Path $target 'LazyGaming.Host.exe')
    Set-Content -LiteralPath (Join-Path $target 'payload.txt') -Value 'old'
    # A mesma versao com o nome antigo (0.28.5 -> 0.28.5) precisa poder trocar de nome; uma mais nova nunca volta.
    foreach ($legacyVersion in '9.0.0', 'igual', '0.17.0') {
        if ($legacyVersion -eq 'igual') { $legacyVersion = (Get-Content -LiteralPath (Join-Path $source 'release.json') -Raw | ConvertFrom-Json).version }
        Manifest $target $legacyVersion 'LazyGaming' 'LazyGaming.Host.exe'
        if ($legacyVersion -eq '9.0.0') { Refused { Update -Verify } 'a newer legacy installation must not be downgraded' } else { Update -Verify | Out-Null }
    }
    New-Item -ItemType Directory -Path (Join-Path $source 'fixture-legacy-data') -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $source 'fixture-legacy-data/session.json') -Value '{}'
    Refused { Update } 'pending session in the legacy data folder must block'
    Remove-Item -LiteralPath (Join-Path $source 'fixture-legacy-data/session.json')
    $fixture = Start-Process -FilePath (Join-Path $target 'LazyGaming.Host.exe') -ArgumentList '--hold' -WindowStyle Hidden -PassThru
    try { Refused { Update } 'running legacy helper must block' }
    finally { if (!$fixture.HasExited) { $fixture.Kill(); $fixture.WaitForExit() }; $fixture.Dispose() }
    Update | Out-Null
    Assert ((Test-Path -LiteralPath (Join-Path $target 'StreemuPlay.Host.exe')) -and !(Test-Path -LiteralPath (Join-Path $target 'LazyGaming.Host.exe'))) 'legacy install now holds the new executable only'
    Assert ((Get-Content -LiteralPath (Join-Path $target 'payload.txt')) -eq 'new') 'legacy install got the new payload'
    Assert (@(Get-ChildItem -LiteralPath (Split-Path -Parent $target) -Directory -Filter 'LazyGaming.backup-*').Count -eq 1) 'legacy version retained as backup'
    $badNew = Get-Content -LiteralPath (Join-Path $source 'release.json') -Raw | ConvertFrom-Json
    $badNew.product = 'LazyGaming'; $badNew.version = '0.20.0'; $badNew | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $source 'release.json')
    Refused { Update -Verify } 'a new package from the previous product must be refused'
    Write-Output 'PASS: isolated updater integrity/path/session/process guards, cloud-style Unicode paths, safe junction refusal, successful upgrade, backup, rollback and legacy (LazyGaming) installation.'
} finally {
    $full = [IO.Path]::GetFullPath($root)
    if (!$full.StartsWith([IO.Path]::GetTempPath(),[StringComparison]::OrdinalIgnoreCase) -or (Split-Path -Leaf $full) -notlike 'sp-update-*') { throw 'Unexpected fixture cleanup path' }
    Remove-Item -LiteralPath $full -Recurse -Force
}
