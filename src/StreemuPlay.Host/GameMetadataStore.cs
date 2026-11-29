using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StreemuPlay;

public record CatalogMatch(string Id, string Name, string? Image = null);
public record LocalArtwork(string Cover, string Backdrop, string CoverSourceUrl, string BackdropSourceUrl);
public record GameMetadata(string? StoreId, string Title, int? Year, string[] Developers, string[] Genres, string SourceUrl, DateTime CheckedAt,
    string Source = "steam", string? Description = null, string? Language = null, LocalArtwork? Artwork = null,
    string[]? Platforms = null, string[]? Publishers = null, string? CatalogId = null);
public record GameCustomization(string? Name = null, GameMetadata? Metadata = null, bool Manual = false, DateTime AttemptedAt = default);

// Identidade pública e apresentação nunca autorizam abrir/fechar um processo.
public sealed class GameMetadataStore
{
    readonly object sync = new();
    readonly SemaphoreSlim updates = new(1, 1);
    readonly string file;
    readonly HttpClient http;
    Dictionary<string, GameCustomization> entries = [];
    static readonly JsonSerializerOptions CatalogOptions = new(); // mesmo formato de sempre (sem indentação)
    // unread: arquivo em uso, entries vazio e nada é gravado até uma leitura funcionar. preserve: o original ilegível ganha cópia antes da primeira gravação.
    bool unread, preserve;
    DateTime nextLoad;
    public GameMetadataStore(string directory, HttpClient? client = null)
    {
        file = Path.Combine(directory, "library", "catalog.json");
        http = client ?? new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        Load();
    }
    static Dictionary<string, GameCustomization>? Parse(string text) {
        try { return JsonSerializer.Deserialize<Dictionary<string, GameCustomization>>(text, CatalogOptions); } catch (JsonException) { return null; }
    }
    // Falso: o arquivo está em uso (nada muda). Ilegível usa a cópia .bak, se houver, senão fica vazio, mas só depois de guardar o original.
    bool Load()
    {
        lock (sync) {
            Dictionary<string, GameCustomization>? main = null; bool unreadable = false;
            try { main = Parse(DurableJson.ReadText(file)); unreadable = main == null; }
            catch (Exception e) when (DurableJson.Missing(e)) { }
            catch (Exception e) when (DurableJson.Locked(e)) { if (!unread) RuntimeDiagnostics.Report("library", "catalog-locked", e); unread = true; return false; }
            unread = false;
            if (main != null) { entries = main; preserve = false; return true; }
            Dictionary<string, GameCustomization>? copy = null;
            try { copy = Parse(File.ReadAllText(file + ".bak")); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            entries = copy ?? []; preserve = unreadable;
            if (unreadable) RuntimeDiagnostics.Report("library", copy == null ? "catalog-unreadable" : "catalog-unreadable-backup");
            return true;
        }
    }
    public GameCustomization Customization(Game game) {
        lock (sync) {
            if (unread && DateTime.UtcNow >= nextLoad) { nextLoad = DateTime.UtcNow.AddSeconds(5); Load(); }
            return entries.GetValueOrDefault(game.Id) ?? new();
        }
    }
    public GameMetadata? For(Game game) {
        if (game.LocalMetadata != null) return game.LocalMetadata;
        var saved = Customization(game).Metadata;
        // A varredura é a fonte das imagens ao lado do emulador. Uma ficha antiga não pode
        // impedir a busca pública quando essas imagens deixam de existir.
        return game.Id.StartsWith("emu-", StringComparison.Ordinal) && saved?.Source == "local" ? null : saved;
    }
    public string DisplayName(Game game) => Customization(game).Name ?? For(game)?.Title ?? game.Name;
    public string? ArtworkId(Game game) => For(game)?.Source == "local" ? game.Id : For(game)?.StoreId ?? game.ArtworkId;
    void Save(string id, GameCustomization item)
    {
        lock (sync) {
            if (unread && !Load()) throw new IOException("O catálogo de jogos está em uso por outro programa. Nada foi alterado; tente de novo em instantes.");
            var next = new Dictionary<string, GameCustomization>(entries) { [id] = item };
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (preserve) {
                // Sem cópia do original ilegível, nada é gravado por cima dele.
                try { if (File.Exists(file)) DurableJson.SetAside(file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new IOException("Não foi possível guardar uma cópia do catálogo ilegível; nada foi gravado.", e); }
                preserve = false;
            }
            LibraryJson.Write(file, next, CatalogOptions);
            entries = next;
        }
    }
    public void Rename(Game game, string? name)
    {
        name = name?.Trim();
        if (name?.Length > 120 || name?.Any(char.IsControl) == true) throw new InvalidOperationException("Use um nome de até 120 caracteres.");
        lock (sync) Save(game.Id, Customization(game) with { Name = string.IsNullOrEmpty(name) ? null : name });
    }
    public static string Normalize(string name) => Regex.Replace(new string(WebUtility.HtmlDecode(name).Normalize(NormalizationForm.FormD)
        .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray()).ToLowerInvariant(), "[^a-z0-9]", "");
    public static bool Exact(string title, params string?[] names) => names.Any(n => n != null && Normalize(title) == Normalize(n));
    static string? StoreId(string text)
    {
        if (uint.TryParse(text, out uint id) && id > 0) return id.ToString();
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.Host == "store.steampowered.com") {
            var match = Regex.Match(uri.AbsolutePath, @"^/app/(\d+)(?:/|$)");
            if (match.Success && uint.TryParse(match.Groups[1].Value, out id) && id > 0) return id.ToString();
        }
        return null;
    }
    async Task<JsonDocument> Json(string url)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > 2_000_000) throw new InvalidDataException();
        using var input = await response.Content.ReadAsStreamAsync();
        using var output = new MemoryStream();
        var buffer = new byte[8192]; int read;
        while ((read = await input.ReadAsync(buffer, timeout.Token)) > 0) { if (output.Length + read > 2_000_000) throw new InvalidDataException(); output.Write(buffer, 0, read); }
        return JsonDocument.Parse(output.ToArray());
    }
    public async Task<CatalogMatch[]> Search(string query)
    {
        query = query.Trim();
        if (query.Length is < 2 or > 120 || query.Any(char.IsControl)) throw new InvalidOperationException("Digite o nome ou o link Steam do jogo.");
        try {
            if (StoreId(query) is string id) { var metadata = await Details(id); return metadata == null ? [] : [new(id, metadata.Title)]; }
            query = Regex.Replace(Regex.Replace(query, @"[^\p{L}\p{N}\s]", " "), @"\s+", " ").Trim();
            if (query.Length < 2) return [];
            using var document = await Json("https://store.steampowered.com/api/storesearch/?term=" + Uri.EscapeDataString(query) + "&l=english&cc=BR");
            if (!document.RootElement.TryGetProperty("items", out var items)) return [];
            return items.EnumerateArray().Where(e => e.TryGetProperty("type", out var type) && type.GetString() == "app")
                .Select(e => new CatalogMatch(e.GetProperty("id").ToString(), e.GetProperty("name").GetString() ?? ""))
                .Where(e => uint.TryParse(e.Id, out _) && e.Name.Length > 0).Take(12).ToArray();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidDataException) {
            throw new InvalidOperationException("O catálogo está indisponível. Tente novamente; seus dados locais foram preservados.");
        }
    }
    public async Task<GameMetadata?> Details(string id)
    {
        if (StoreId(id) != id) throw new InvalidOperationException("Escolha um jogo válido no catálogo.");
        using var document = await Json($"https://store.steampowered.com/api/appdetails?appids={id}&l=english&cc=BR");
        if (!document.RootElement.TryGetProperty(id, out var entry) || !entry.TryGetProperty("success", out var success) || !success.GetBoolean() || !entry.TryGetProperty("data", out var data)) return null;
        if (!data.TryGetProperty("type", out var type) || type.GetString() is not ("game" or "mod")) return null;
        var title = data.GetProperty("name").GetString(); if (string.IsNullOrWhiteSpace(title)) return null;
        int? year = null;
        if (data.TryGetProperty("release_date", out var release) && release.TryGetProperty("coming_soon", out var coming) && !coming.GetBoolean() && release.TryGetProperty("date", out var date)) {
            var match = Regex.Match(date.GetString() ?? "", @"\b(19\d{2}|20\d{2})\b"); if (match.Success) year = int.Parse(match.Value);
        }
        var developers = data.TryGetProperty("developers", out var devs) ? devs.EnumerateArray().Select(e => e.GetString() ?? "").ToArray() : [];
        var genres = data.TryGetProperty("genres", out var tags) ? tags.EnumerateArray().Select(e => e.GetProperty("description").GetString() ?? "").ToArray() : [];
        return new(id, title, year, developers, genres, $"https://store.steampowered.com/app/{id}/", DateTime.UtcNow);
    }
    public async Task Assign(Game game, string id)
    {
        if (game.LocalMetadata != null) throw new InvalidOperationException("Este jogo usa uma ficha local. O nome na biblioteca pode ser personalizado.");
        await updates.WaitAsync();
        try {
            GameMetadata? metadata;
            try { metadata = await Details(id); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidDataException) { throw new InvalidOperationException("Não foi possível consultar esse jogo. Os metadados anteriores foram preservados."); }
            if (metadata == null) throw new InvalidOperationException("O catálogo não retornou um jogo válido.");
            lock (sync) Save(game.Id, Customization(game) with { Metadata = metadata, Manual = true, AttemptedAt = DateTime.UtcNow });
        } finally { updates.Release(); }
    }
    public async Task EnsureAll(IEnumerable<Game> games, bool retryMissing = false)
    {
        await updates.WaitAsync();
        try {
            // Catálogo em uso: não grava nada agora (tentaria por cima de dados que não foram lidos); a próxima passada tenta de novo.
            lock (sync) { if (unread && !Load()) return; }
            foreach (var game in games.ToArray()) {
                try {
                var saved = Customization(game);
                if (game.LocalMetadata is GameMetadata local) {
                    if (saved.Metadata != local) lock (sync) Save(game.Id, Customization(game) with { Metadata = local, AttemptedAt = DateTime.UtcNow });
                    continue;
                }
                if (saved.Manual || (!(retryMissing && saved.Metadata == null) && DateTime.UtcNow - saved.AttemptedAt < TimeSpan.FromHours(saved.Metadata == null ? 24 : 168))) continue;
                {
                    GameMetadata? metadata = null;
                    if (game.ArtworkId is string known) metadata = await Details(known);
                    if (metadata == null && !game.Steam) {
                        var names = new[] { game.Name, game.Folder == null ? null : Path.GetFileName(game.Folder) };
                        var hints = new[] { Path.Combine(Path.GetDirectoryName(game.ProcessPath)!, "steam_appid.txt"), Path.Combine(game.Folder ?? Path.GetDirectoryName(game.ProcessPath)!, "steam_appid.txt") };
                        foreach (var hint in hints.Distinct()) if (File.Exists(hint) && new FileInfo(hint).Length < 32 && StoreId(File.ReadAllText(hint).Trim()) is string id) {
                            var candidate = await Details(id); if (candidate != null && Exact(candidate.Title, names)) { metadata = candidate; break; }
                        }
                        if (metadata == null) {
                            var candidates = (await Search(game.Name)).Where(c => Exact(c.Name, names)).ToArray();
                            if (candidates.Length == 1) { var candidate = await Details(candidates[0].Id); if (candidate != null && Exact(candidate.Title, names)) metadata = candidate; }
                        }
                    }
                    lock (sync) Save(game.Id, Customization(game) with { Metadata = metadata ?? saved.Metadata, AttemptedAt = DateTime.UtcNow });
                }
                }
                catch (Exception e) when (e is not OutOfMemoryException) {
                    // Rede/cache/dados de um título (inclusive InvalidDataException) não bloqueiam os demais nem removem o que já funciona.
                    if (e is not (HttpRequestException or TaskCanceledException)) RuntimeDiagnostics.Report("library", "metadata-failed", e, new { game = game.Id });
                }
            }
        } finally { updates.Release(); }
    }
}
