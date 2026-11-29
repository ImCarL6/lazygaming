using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace StreemuPlay;

// Pacote baixado, conferido e com os dois scripts do instalador da versão NOVA já separados.
public sealed record StagedUpdate(string Zip, string HelperDirectory, string InstallScript, string Version);

// Download, conferência e extração segura. O hash do versao.json vem da mesma release do ZIP: ele protege contra download
// corrompido ou truncado, mas não contra uma conta do GitHub comprometida (os executáveis também não são assinados).
public static class UpdatePackage
{
    public const string TopFolder = "StreemuPlay/";
    public const int MaxEntries = 20000;
    public const long MaxTotalBytes = 3L << 30, MaxReleaseJsonBytes = 8 << 20;
    public static readonly string[] HelperScripts = ["Instalar-StreemuPlay.ps1", "Desinstalar-StreemuPlay.ps1"];

    public static string Sha256File(string path) {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    // Baixa para um .part, confere tamanho e SHA-256 e só então move (atômico no mesmo volume).
    public static async Task<string> Download(UpdateHttp http, UpdateOffer offer, string versionDirectory, CancellationToken ct) {
        Directory.CreateDirectory(versionDirectory);
        var zip = Path.Combine(versionDirectory, offer.Manifest.Zip.Name);
        var part = zip + ".part";
        try {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(TimeSpan.FromMinutes(20));
            using var response = await http.Send(offer.ZipUrl, null, cts.Token);
            response.EnsureSuccessStatusCode();
            var expected = offer.Manifest.Zip;
            if (response.Content.Headers.ContentLength is { } declared && declared != expected.Size) throw new InvalidDataException("Tamanho do pacote diferente do informado.");
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0;
            await using (var input = await response.Content.ReadAsStreamAsync(cts.Token))
            await using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.WriteThrough)) {
                var buffer = new byte[81920]; int n;
                while ((n = await ReadNetwork(input, buffer, cts.Token)) > 0) {
                    total += n;
                    if (total > expected.Size) throw new InvalidDataException("O pacote é maior que o informado.");
                    hash.AppendData(buffer, 0, n); await output.WriteAsync(buffer.AsMemory(0, n), cts.Token);
                }
                await output.FlushAsync(cts.Token);
            }
            // Queda de conexão estoura na leitura (ReadNetwork, rede). Resposta que terminou limpa com tamanho diferente do versao.json é conteúdo errado.
            if (total != expected.Size) throw new InvalidDataException("O pacote veio incompleto.");
            if (!string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), expected.Sha256, StringComparison.Ordinal)) throw new InvalidDataException("O pacote não confere com o SHA-256 informado.");
            File.Move(part, zip, true);
            return zip;
        } finally { try { if (File.Exists(part)) File.Delete(part); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    // Queda no meio da leitura vira falha de rede; erro de escrita no disco (IOException do FileStream) continua sendo de disco.
    static async Task<int> ReadNetwork(Stream input, byte[] buffer, CancellationToken ct) {
        try { return await input.ReadAsync(buffer, ct); }
        catch (IOException e) { throw new HttpRequestException("A conexão caiu durante o download.", e); }
    }

    // Nome de entrada aceito: relativo, sem "..", sem unidade/ADS, sem barra inicial, sem nomes que o Windows reinterpreta.
    public static string? SafeEntry(string raw) {
        var name = raw.Replace('\\', '/');
        if (name.Length is 0 or > 240 || name.StartsWith('/') || name.Contains(':') || name.Any(c => c < 32 || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|')) return null;
        foreach (var part in name.TrimEnd('/').Split('/')) {
            if (part.Length == 0 || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ')) return null;
            var stem = part.Split('.')[0].ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" || System.Text.RegularExpressions.Regex.IsMatch(stem, "^(COM|LPT)[1-9]$")) return null;
        }
        return name;
    }
    static bool IsLink(ZipArchiveEntry e) {
        var attributes = e.ExternalAttributes;
        return (attributes >> 16 & 0xF000) == 0xA000 || (attributes & 0x400) != 0; // link simbólico (Unix) ou ponto de reanálise (Windows)
    }

    // Hash do conteúdo descompactado, sem passar do tamanho declarado (cabeçalho mentindo não vira bomba de descompressão).
    static string HashEntry(ZipArchiveEntry entry) {
        using var stream = entry.Open(); using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920]; long total = 0; int n;
        while ((n = stream.Read(buffer, 0, buffer.Length)) > 0) {
            total += n; if (total > entry.Length) throw new InvalidDataException("Entrada maior que o declarado.");
            hash.AppendData(buffer, 0, n);
        }
        if (total != entry.Length) throw new InvalidDataException("Entrada menor que o declarado.");
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    sealed record ReleaseFile(string Path, string Sha256);
    // Confere o ZIP inteiro sem extrair: nomes seguros, sem links, tudo sob StreemuPlay/, release.json do produto e da versão certos,
    // e cada arquivo com exatamente o hash listado (sem sobra e sem falta).
    public static string InspectZip(string zip, UpdateOffer offer, string runtime) {
        using var archive = ZipFile.OpenRead(zip);
        if (archive.Entries.Count is 0 or > MaxEntries) throw new InvalidDataException("Pacote com quantidade de arquivos inesperada.");
        long declaredTotal = 0;
        var files = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries) {
            var safe = SafeEntry(entry.FullName) ?? throw new InvalidDataException("Pacote com caminho inseguro.");
            if (IsLink(entry)) throw new InvalidDataException("Pacote com link.");
            if (!safe.StartsWith(TopFolder, StringComparison.Ordinal)) throw new InvalidDataException("Pacote fora da pasta esperada.");
            declaredTotal += entry.Length; if (declaredTotal > MaxTotalBytes) throw new InvalidDataException("Pacote grande demais depois de extraído.");
            if (safe.EndsWith('/')) continue;
            if (!files.TryAdd(safe[TopFolder.Length..], entry)) throw new InvalidDataException("Pacote com nomes repetidos.");
        }
        if (!files.TryGetValue("release.json", out var releaseEntry) || releaseEntry.Length > MaxReleaseJsonBytes) throw new InvalidDataException("Pacote sem release.json.");
        string product, version, rid; List<ReleaseFile> listed = [];
        using (var stream = releaseEntry.Open()) {
            var limited = new MemoryStream(); var cap = new byte[81920]; int got;
            while ((got = stream.Read(cap, 0, cap.Length)) > 0) { limited.Write(cap, 0, got); if (limited.Length > MaxReleaseJsonBytes) throw new InvalidDataException("release.json grande demais."); }
            limited.Position = 0;
            try {
                using var doc = JsonDocument.Parse(limited); var root = doc.RootElement;
                string Str(string n) => root.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : throw new InvalidDataException("release.json incompleto.");
                product = Str("product"); version = Str("version"); rid = Str("runtime");
                if (!root.TryGetProperty("files", out var array) || array.ValueKind != JsonValueKind.Array) throw new InvalidDataException("release.json sem lista de arquivos.");
                foreach (var f in array.EnumerateArray())
                    listed.Add(new(f.GetProperty("path").GetString() ?? "", (f.GetProperty("sha256").GetString() ?? "").ToLowerInvariant()));
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { throw new InvalidDataException("release.json inválido.", e); }
        }
        if (product != "StreemuPlay" || version != offer.Text || rid != runtime) throw new InvalidDataException("release.json de outro produto, versão ou plataforma.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in listed) {
            var path = SafeEntry(item.Path) ?? throw new InvalidDataException("release.json com caminho inseguro.");
            if (!seen.Add(path) || !files.TryGetValue(path, out var entry)) throw new InvalidDataException("release.json lista arquivo ausente do pacote.");
            if (!string.Equals(HashEntry(entry), item.Sha256, StringComparison.Ordinal)) throw new InvalidDataException("Arquivo do pacote não confere: " + path);
        }
        foreach (var name in files.Keys)
            if (name != "release.json" && !seen.Contains(name)) throw new InvalidDataException("Pacote tem arquivo fora do release.json: " + name);
        foreach (var script in HelperScripts) if (!seen.Contains(script)) throw new InvalidDataException("Pacote sem " + script + ".");
        return version;
    }

    // Separa só os dois scripts do instalador, em pasta própria e vazia, e devolve os caminhos. Nada é executado aqui.
    public static StagedUpdate Stage(string zip, UpdateOffer offer, string versionDirectory, string runtime) {
        var version = InspectZip(zip, offer, runtime);
        var helper = Path.Combine(versionDirectory, "instalador");
        if (Directory.Exists(helper)) Directory.Delete(helper, true);
        Directory.CreateDirectory(helper);
        using var archive = ZipFile.OpenRead(zip);
        foreach (var script in HelperScripts) {
            var entry = archive.Entries.First(e => string.Equals(SafeEntry(e.FullName), TopFolder + script, StringComparison.OrdinalIgnoreCase));
            using var input = entry.Open();
            using var output = new FileStream(Path.Combine(helper, script), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var buffer = new byte[81920]; long total = 0; int n;
            while ((n = input.Read(buffer, 0, buffer.Length)) > 0) { total += n; if (total > entry.Length) throw new InvalidDataException("Entrada maior que o declarado."); output.Write(buffer, 0, n); }
        }
        return new(zip, helper, Path.Combine(helper, HelperScripts[0]), version);
    }

    // Último instante antes de executar: o ZIP ainda tem o hash do versao.json, o conteúdo ainda bate com o release.json
    // e os scripts separados são byte a byte os do pacote.
    public static void Reverify(StagedUpdate staged, UpdateOffer offer, string runtime) {
        var info = new FileInfo(staged.Zip);
        if (!info.Exists || info.Length != offer.Manifest.Zip.Size || !string.Equals(Sha256File(staged.Zip), offer.Manifest.Zip.Sha256, StringComparison.Ordinal))
            throw new InvalidDataException("O pacote baixado mudou.");
        InspectZip(staged.Zip, offer, runtime);
        using var archive = ZipFile.OpenRead(staged.Zip);
        foreach (var script in HelperScripts) {
            var entry = archive.Entries.First(e => string.Equals(SafeEntry(e.FullName), TopFolder + script, StringComparison.OrdinalIgnoreCase));
            var expected = HashEntry(entry);
            var path = Path.Combine(staged.HelperDirectory, script);
            if (!File.Exists(path) || !string.Equals(Sha256File(path), expected, StringComparison.Ordinal)) throw new InvalidDataException("O instalador separado mudou.");
        }
    }

    // Remove versões antigas e sobras de download em updates/ (mantém o estado, o resultado, a saúde e a versão indicada).
    public static void Clean(string updatesDirectory, string? keepVersion) {
        if (!Directory.Exists(updatesDirectory)) return;
        foreach (var dir in Directory.GetDirectories(updatesDirectory)) {
            if (keepVersion != null && Path.GetFileName(dir) == keepVersion) continue;
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        foreach (var part in Directory.GetFiles(updatesDirectory, "*.part")) { try { File.Delete(part); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
