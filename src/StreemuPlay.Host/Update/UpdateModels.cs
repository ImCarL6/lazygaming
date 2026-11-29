using System.Text.Json;
using System.Text.RegularExpressions;

namespace StreemuPlay;

// Versões estáveis x.y.z (sem sufixo de pré-lançamento). Comparação numérica, nunca textual.
public static class AppVersion
{
    static readonly Regex Shape = new(@"^v?(\d{1,4})\.(\d{1,4})\.(\d{1,4})\z", RegexOptions.CultureInvariant);
    public static bool TryParse(string? text, out Version version) {
        version = new Version(0, 0, 0);
        if (text == null || text.Length > 16) return false;
        var m = Shape.Match(text);
        if (!m.Success) return false;
        version = new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value));
        return true;
    }
    public static string Text(Version v) => v.ToString(3);
    // Versão do assembly em execução: fonte única é o <Version> do csproj.
    public static Version Current { get; } = typeof(AppVersion).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0)) : new Version(0, 0, 0);
    public static string CurrentText => Text(Current);
}

// De onde vem a atualização. Em produção é fixo no código (GitHub); só testes trocam a origem, por injeção.
public sealed record UpdateSource(Uri ReleaseApi, string AssetPrefix, IReadOnlySet<string> AllowedHosts, bool AllowLoopbackHttp = false)
{
    public static readonly UpdateSource Production = new(
        new Uri("https://api.github.com/repos/Streemu/StreemuPlay/releases/latest"),
        "https://github.com/Streemu/StreemuPlay/releases/download/",
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "api.github.com", "github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com", "github-releases.githubusercontent.com" });
    // Endereço permitido: HTTPS e host da lista (HTTP só em loopback quando a origem de teste pede).
    public bool Allows(Uri uri) => uri.IsAbsoluteUri && string.IsNullOrEmpty(uri.UserInfo) && AllowedHosts.Contains(uri.Host) &&
        (uri.Scheme == Uri.UriSchemeHttps || AllowLoopbackHttp && uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback);
}

public sealed record UpdateFile(string Name, long Size, string Sha256);

// versao.json: o que a release afirma sobre os arquivos dela. Só nomes de arquivo (a URL vem da própria lista de assets).
public sealed record UpdateManifest(int Schema, string Product, string Version, string Runtime, UpdateFile Zip, UpdateFile? Setup)
{
    static readonly Regex Name = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$", RegexOptions.CultureInvariant);
    static readonly Regex Hash = new(@"^[0-9a-f]{64}$", RegexOptions.CultureInvariant);
    public const long MaxZipBytes = 1L << 30;
    public static UpdateManifest Parse(byte[] json) {
        try {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : throw new FormatException(n);
            UpdateFile File(JsonElement e) {
                var name = Str(e, "name"); var hash = Str(e, "sha256").ToLowerInvariant();
                if (!e.TryGetProperty("size", out var s) || !s.TryGetInt64(out var size) || size <= 0 || size > MaxZipBytes) throw new FormatException("size");
                if (!Name.IsMatch(name) || !Hash.IsMatch(hash)) throw new FormatException("file");
                return new UpdateFile(name, size, hash);
            }
            if (!root.TryGetProperty("schema", out var schema) || !schema.TryGetInt32(out var sv) || sv != 1) throw new FormatException("schema");
            var m = new UpdateManifest(sv, Str(root, "product"), Str(root, "version"), Str(root, "runtime"), File(root.GetProperty("zip")),
                root.TryGetProperty("setup", out var setup) && setup.ValueKind == JsonValueKind.Object ? File(setup) : null);
            if (!AppVersion.TryParse(m.Version, out _) || m.Version.StartsWith('v') || m.Runtime.Length is 0 or > 32) throw new FormatException("version");
            return m;
        } catch (Exception e) when (e is JsonException or FormatException or KeyNotFoundException or InvalidOperationException) {
            throw new InvalidDataException("versao.json inválido.");
        }
    }
}

// Uma versão oferecida e validada contra a release (ainda sem arquivo baixado).
public sealed record UpdateOffer(Version Version, UpdateManifest Manifest, Uri ZipUrl)
{
    public string Text => AppVersion.Text(Version);
}

// Estado persistido (updates/state.json): só o necessário para não repetir consulta nem tentar sempre a mesma versão ruim.
public sealed class UpdateState
{
    public string? Etag { get; set; }
    public string? LatestVersion { get; set; }
    public DateTime? LastCheckedUtc { get; set; }
    public DateTime? NextCheckUtc { get; set; }
    public int ErrorStreak { get; set; }
    public Dictionary<string, int> Failures { get; set; } = new();
    public string? LastError { get; set; }
}

// Resultado gravado pelo instalador novo (updates/result.json). O app lê na abertura e mostra uma vez.
public sealed class UpdateResult
{
    public string Status { get; set; } = "";     // ok | ok-unconfirmed | failed | rolledback | aborted (nada mudou; não conta falha)
    public string? From { get; set; }
    public string? To { get; set; }
    public string? Reason { get; set; }
    public DateTime? AtUtc { get; set; }
    public bool Counted { get; set; }
}

public sealed record UpdateNotice(string Kind, string? Version, string? Reason);
