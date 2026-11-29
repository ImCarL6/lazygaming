param([Parameter(Mandatory)][string]$Zip, [Parameter(Mandatory)][string]$Setup, [Parameter(Mandatory)][string]$Output)
# Gera o versao.json de uma release: o que o atualizador automatico confere antes de executar qualquer coisa.
# Produto, versao e plataforma vem do release.json de dentro do proprio ZIP (nunca de argumento), para nao divergirem do pacote.
# Guarda so nomes de arquivo, tamanho e SHA-256; o endereco de download vem da lista de arquivos da release, nunca daqui.
# O hash protege contra download corrompido; nao protege contra uma conta do GitHub comprometida (os executaveis nao sao assinados).
$ErrorActionPreference = 'Stop'
foreach ($path in $Zip, $Setup) { if (!(Test-Path -LiteralPath $path)) { throw "Arquivo nao encontrado: $path" } }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Zip).Path)
try {
    $entry = $archive.Entries | Where-Object { $_.FullName.Replace('\', '/') -eq 'StreemuPlay/release.json' } | Select-Object -First 1
    if (!$entry) { throw 'O ZIP nao tem StreemuPlay/release.json.' }
    $reader = New-Object IO.StreamReader($entry.Open(), [Text.Encoding]::UTF8)
    try { $release = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
} finally { $archive.Dispose() }
if ($release.product -ne 'StreemuPlay') { throw 'release.json de outro produto.' }
if ([string]$release.version -notmatch '^\d{1,4}\.\d{1,4}\.\d{1,4}\z') { throw "Versao fora do formato x.y.z: $($release.version)" }
if (!$release.runtime) { throw 'release.json sem plataforma.' }
function Describe([string]$path) {
    $item = Get-Item -LiteralPath $path
    [ordered]@{ name = $item.Name; size = [long]$item.Length; sha256 = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() }
}
$manifest = [ordered]@{ schema = 1; product = 'StreemuPlay'; version = [string]$release.version; runtime = [string]$release.runtime; zip = (Describe $Zip); setup = (Describe $Setup) }
$text = ($manifest | ConvertTo-Json -Depth 5) + "`n"
New-Item -ItemType Directory -Path (Split-Path -Parent ([IO.Path]::GetFullPath($Output))) -Force | Out-Null
[IO.File]::WriteAllText([IO.Path]::GetFullPath($Output), $text, [Text.UTF8Encoding]::new($false))
Write-Output "versao.json: $Output"
