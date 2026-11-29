using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace StreemuPlay;

// Independent browser session: opening settings never takes controller ownership.
public sealed class HubSession
{
    readonly object gate = new();
    readonly Dictionary<string, DateTime> tokens = [];
    readonly string cookie = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    public string Issue() { lock (gate) {
        foreach (var expired in tokens.Where(p => p.Value < DateTime.UtcNow).Select(p => p.Key).ToArray()) tokens.Remove(expired);
        if (tokens.Count >= 16) tokens.Clear();
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)); tokens[token] = DateTime.UtcNow.AddMinutes(1); return token;
    } }
    public string? Redeem(string token) { lock (gate) { return tokens.Remove(token, out var expiry) && expiry > DateTime.UtcNow ? cookie : null; } }
    public bool Authenticate(string supplied) => Security.Equal(cookie, supplied);
}

public sealed class PcHub(GameLibrary library, GameService games, Func<Task> enrich, Func<bool>? enabled = null, IStreemuBridge? streemu = null)
{
    readonly SemaphoreSlim scan = new(1, 1);
    readonly LocalFilePicker picker = new();
    public bool Busy { get; private set; }
    public string? Notice { get; private set; }
    public DateTime? NextScan { get; private set; }
    public async Task Index(Action? change = null, bool enrichAfter = true) {
        if (!await scan.WaitAsync(0)) throw new InvalidOperationException("Uma busca já está em andamento.");
        Busy = true;
        try { await games.Rescan(change); Notice = "Biblioteca atualizada."; }
        catch (Exception e) { Notice = e is InvalidOperationException ? e.Message : "A busca não foi concluída. Confira as pastas e tente novamente."; throw; }
        finally { Busy = false; scan.Release(); }
        // Artwork downloads must not hold the game service or delay configuration saves.
        if (enrichAfter) _ = EnrichSafely();
    }
    async Task EnrichSafely() { try { await enrich(); } catch (Exception e) { RuntimeDiagnostics.Report("library", "enrichment-failed", e); } }
    public async Task AutomaticTick(DateTime now) {
        if (enabled?.Invoke() == false) { NextScan = null; return; }
        var preferences = library.Settings.Read();
        if (!preferences.Automatic) { NextScan = null; return; }
        NextScan ??= now.AddMinutes(preferences.IntervalMinutes);
        if (now < NextScan) return;
        try { await Index(); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or JsonException) { }
        NextScan = now.AddMinutes(preferences.IntervalMinutes);
    }
    public async Task Automatic(CancellationToken cancellation) {
        while (!cancellation.IsCancellationRequested) {
            try {
                await AutomaticTick(DateTime.UtcNow);
                await Task.Delay(TimeSpan.FromSeconds(10), cancellation);
            } catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { break; }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) {
                Notice = "Configuração de busca indisponível. Confira o cadastro no PC.";
                await Task.Delay(TimeSpan.FromSeconds(10), cancellation);
            }
        }
    }
    public object Snapshot(ArtworkStore art) {
        var preferences = library.Settings.Read();
        return new {
            preferences, busy = Busy, notice = Notice, lastScan = library.LastScan, nextScan = NextScan,
            folders = preferences.Folders.Select(f => new { path = f.Path, enabled = f.Enabled, available = Directory.Exists(f.Path) }),
            steamPath = library.SteamPath,
            games = library.Discovered.Concat(library.Games).DistinctBy(g => g.Id).Select(g => new {
                g.Id, name = library.Metadata.DisplayName(g), origin = g.Steam ? "Steam" : g.LocalMetadata != null ? "Cadastro local" : "Pasta automática",
                executable = g.ProcessPath, folder = g.Folder, contentPath = g.ProcessArgument,
                available = File.Exists(g.ProcessPath), enabled = library.Games.Any(item => item.Id == g.Id),
                cover = art.Url(g, "cover"), backdrop = art.Url(g, "backdrop"), wallpaper = art.Wallpapers.For(g.Id), metadata = library.Metadata.For(g)
            }),
            registrations = new LocalGameStore(library.Directory).Inspect(), notes = library.Notes
        };
    }
    // Seção Streemu da Central (ponte, P3). Sem ponte (teste automático) a seção some; os nomes dos estados são os que o hub.js conhece.
    public object StreemuSnapshot() {
        if (streemu == null) return new { disponivel = false, estado = "indisponivel" };
        var pairing = streemu.Pareamento; var installed = streemu.Instalado;
        var state = pairing.Pairing ? "pareando" : !installed ? "nao-instalado" : streemu.Pareado ? "conectado" : "desconectado";
        return new { disponivel = true, estado = state, instalado = installed, pareado = streemu.Pareado, canal = streemu.Conectado, aoVivo = streemu.EstadoLive == EstadoLive.NoAr, origem = streemu.OrigemLive,
            codigo = pairing.Pairing ? pairing.Code : null, mensagem = pairing.Pairing ? null : pairing.Message };
    }
    public void Map(WebApplication app, ArtworkStore art, HubSession session, int port) {
        var catalog = new GameCatalog(library.Directory);
        var wallpapers = new WallpaperCatalog(library.Directory);
        Game FindGame(string id) => library.Discovered.Concat(library.Games).FirstOrDefault(g => g.Id == id) ?? throw new InvalidOperationException("Jogo não encontrado na biblioteca.");
        T Body<T>(HttpContext ctx) => JsonSerializer.Deserialize<T>((string)ctx.Items["body"]!, new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidOperationException("Pedido vazio.");
        app.MapPost("/hub-session", async (HttpContext ctx) => {
            if (ctx.Connection.RemoteIpAddress == null || !IPAddress.IsLoopback(ctx.Connection.RemoteIpAddress) || ctx.Request.Headers.Origin != $"http://127.0.0.1:{port}") return Results.StatusCode(403);
            var request = await ctx.Request.ReadFromJsonAsync<HubToken>();
            var cookie = session.Redeem(request?.Token ?? "");
            if (cookie == null) return Results.StatusCode(403);
            ctx.Response.Cookies.Append("sp-hub", cookie, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/" });
            return Results.Ok(new { accepted = true });
        });
        app.MapPost("/api/hub/open", () => Results.Ok(new { url = $"http://127.0.0.1:{port}/hub.html#" + session.Issue() }));
        app.MapPost("/api/hub/launch", () => {
            var url = $"http://127.0.0.1:{port}/hub.html#" + session.Issue();
            _ = Task.Run(() => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { } });
            return Results.Ok(new { accepted = true });
        });
        app.MapGet("/api/hub", () => Results.Ok(Snapshot(art)));
        app.MapGet("/api/hub/streemu", () => Results.Ok(StreemuSnapshot()));
        app.MapPost("/api/hub/streemu/conectar", () => {
            if (streemu != null && streemu.Instalado) streemu.IniciarPareamento();
            return Results.Ok(StreemuSnapshot());
        });
        app.MapPost("/api/hub/streemu/cancelar", () => { streemu?.CancelarPareamento(); return Results.Ok(StreemuSnapshot()); });
        app.MapPost("/api/hub/streemu/desconectar", () => { streemu?.Desconectar(); return Results.Ok(StreemuSnapshot()); });
        app.MapGet("/api/hub/catalog/search", async (string query, HttpContext ctx) => Results.Ok(await catalog.Search(query, ctx.RequestAborted)));
        app.MapGet("/api/hub/catalog/details", async (string id, HttpContext ctx) => Results.Ok(await catalog.Details(id, ctx.RequestAborted)));
        app.MapGet("/api/hub/catalog/art/{id}/{kind}", async (string id, string kind, HttpContext ctx) =>
            await catalog.Image(id, kind, ctx.RequestAborted) is string path ? Results.File(path, "image/jpeg") : Results.NotFound());
        app.MapGet("/api/hub/wallpapers/search", async (string query, int? page, string? gameId, string? catalogId, HttpContext ctx) => {
            var game = gameId == null ? null : FindGame(gameId);
            var metadata = game == null ? null : library.Metadata.For(game);
            var steamId = metadata?.StoreId ?? (game?.Steam == true ? game.ArtworkId : null) ?? catalog.KnownSteamId(metadata?.CatalogId ?? catalogId ?? "");
            return Results.Ok(await wallpapers.Search(query, steamId, page ?? 1, ctx.RequestAborted));
        });
        app.MapGet("/api/hub/wallpapers/image/{id}/{kind}", async (string id, string kind, HttpContext ctx) =>
            await wallpapers.ImageFile(id, kind, ctx.RequestAborted) is string path ? Results.File(path, "image/jpeg") : Results.NotFound());
        app.MapPost("/api/hub/games/{id}/wallpaper", async (string id, HttpContext ctx) => {
            var game = FindGame(id); var request = Body<HubWallpaper>(ctx);
            var chosen = request.WallpaperId == null ? null : await wallpapers.Select(request.WallpaperId, ctx.RequestAborted);
            ctx.RequestAborted.ThrowIfCancellationRequested(); art.Wallpapers.Save(game.Id, chosen);
            return Results.Ok(Snapshot(art));
        });
        app.MapPost("/api/hub/scan", async () => { await Index(); return Results.Ok(Snapshot(art)); });
        app.MapPost("/api/hub/settings", async (HttpContext ctx) => {
            var preferences = Body<LibraryPreferences>(ctx);
            using var fields = JsonDocument.Parse((string)ctx.Items["body"]!);
            // Sem a revisão que a tela leu não dá para saber se este pedido apagaria uma alteração mais nova: recusa em vez de sobrescrever.
            if (!fields.RootElement.EnumerateObject().Any(p => p.Name.Equals("revision", StringComparison.OrdinalIgnoreCase)))
                throw new StaleRevisionException("A tela está desatualizada. Atualize a biblioteca e tente de novo.");
            await Index(() => library.Settings.Save(preferences, preferences.Revision)); NextScan = null; return Results.Ok(Snapshot(art));
        });
        app.MapPost("/api/hub/games/{id}/enabled", async (string id, HttpContext ctx) => {
            var request = Body<HubEnabled>(ctx);
            if (!library.Discovered.Any(g => g.Id == id) && !library.Games.Any(g => g.Id == id)) throw new InvalidOperationException("Jogo desconhecido.");
            await Index(() => {
                var preferences = library.Settings.Read(); var excluded = (preferences.Excluded ?? []).ToHashSet();
                if (request.Enabled) excluded.Remove(id); else excluded.Add(id);
                library.Settings.Save(preferences with { Excluded = excluded.ToArray() });
            });
            return Results.Ok(Snapshot(art));
        });
        app.MapPost("/api/hub/import", async (HttpContext ctx) => {
            var request = Body<HubImport>(ctx);
            using var fields = JsonDocument.Parse((string)ctx.Items["body"]!);
            bool yearEdited = fields.RootElement.EnumerateObject().Any(p => p.Name.Equals("year", StringComparison.OrdinalIgnoreCase));
            GameMetadata? chosen = null;
            var chosenWallpaper = string.IsNullOrWhiteSpace(request.Manifest) && request.WallpaperId != null ? await wallpapers.Select(request.WallpaperId, ctx.RequestAborted) : null;
            string? catalogCover = null, catalogBackdrop = null;
            if (string.IsNullOrWhiteSpace(request.Manifest) && !string.IsNullOrEmpty(request.CatalogId)) {
                chosen = (await catalog.Details(request.CatalogId, ctx.RequestAborted)).Metadata;
                // Remote addresses never come from the browser. Only known catalog entries can download images.
                var covers = string.IsNullOrWhiteSpace(request.Cover) ? catalog.Image(request.CatalogId, "cover", ctx.RequestAborted) : Task.FromResult<string?>(null);
                var backdrops = string.IsNullOrWhiteSpace(request.Backdrop) ? catalog.Image(request.CatalogId, "backdrop", ctx.RequestAborted) : Task.FromResult<string?>(null);
                await Task.WhenAll(covers, backdrops); catalogCover = covers.Result; catalogBackdrop = backdrops.Result;
            }
            static string Text(string? value, int max) {
                value = value?.Trim() ?? "";
                if (value.Length > max || value.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'))) throw new InvalidOperationException("A ficha contém um texto muito longo ou inválido.");
                return value;
            }
            static string[] List(string? value) => Text(value, 1000).Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Take(20).ToArray();
            if (request.Year is < 1900 or > 2199) throw new InvalidOperationException("Informe um ano válido.");
            string? importedId = null;
            ctx.RequestAborted.ThrowIfCancellationRequested();
            await Index(() => {
                var store = new LocalGameStore(library.Directory);
                if (!string.IsNullOrWhiteSpace(request.Manifest)) { importedId = store.Import(request.Manifest); return; }
                var executable = request.Executable ?? "";
                var metadata = new GameMetadata(null, Text(request.Title, 120), yearEdited ? request.Year : chosen?.Year,
                    request.Developers == null ? chosen?.Developers ?? [] : List(request.Developers), request.Genres == null ? chosen?.Genres ?? [] : List(request.Genres),
                    chosen?.SourceUrl ?? "", DateTime.UtcNow, Source: "local", Description: Text(request.Description ?? chosen?.Description, 4000),
                    Artwork: new(string.IsNullOrWhiteSpace(request.Cover) ? catalogCover ?? "" : request.Cover, string.IsNullOrWhiteSpace(request.Backdrop) ? catalogBackdrop ?? "" : request.Backdrop, chosen?.SourceUrl ?? "", chosen?.SourceUrl ?? ""),
                    Platforms: request.Platforms == null ? chosen?.Platforms : List(request.Platforms), Publishers: request.Publishers == null ? chosen?.Publishers : List(request.Publishers), CatalogId: request.CatalogId);
                var registration = new LocalGameRegistration(executable, Path.GetDirectoryName(executable) ?? "", metadata, ContentPath: string.IsNullOrWhiteSpace(request.ContentPath) ? null : request.ContentPath);
                // Same import validation as the CLI. No commands or arbitrary arguments.
                var temp = Path.Combine(Path.GetTempPath(), "sp-import-" + Guid.NewGuid().ToString("N") + ".json");
                try { File.WriteAllText(temp, JsonSerializer.Serialize(registration)); importedId = store.Import(temp); }
                finally { File.Delete(temp); }
            }, enrichAfter: false);
            // Indexing schedules artwork in the background; this explicit registration is small and must be ready on return.
            if (importedId != null && chosenWallpaper != null) art.Wallpapers.Save(importedId, chosenWallpaper);
            if (library.Games.FirstOrDefault(g => g.Id == importedId) is { } imported) await art.EnsureImported(imported);
            if (chosen != null && (catalogCover == null && string.IsNullOrWhiteSpace(request.Cover) || catalogBackdrop == null && string.IsNullOrWhiteSpace(request.Backdrop)))
                Notice = "Jogo adicionado. Algumas imagens não estão disponíveis; você pode usar imagens locais.";
            _ = EnrichSafely();
            return Results.Ok(Snapshot(art));
        });
        app.MapPost("/api/hub/repair", async (HttpContext ctx) => {
            var request = Body<HubRepair>(ctx);
            await Index(() => {
                var path = Path.Combine(library.Directory, "library", "local-games.json");
                var entries = LibraryJson.Read<List<LocalGameRegistration>>(path, () => []);
                var item = entries.SingleOrDefault(e => LocalGameStore.Identity(e) is { Length: > 0 } id && id == request.Id) ?? throw new InvalidOperationException("Cadastro local não encontrado.");
                var artRoot = Path.Combine(library.Directory, "library"); var images = item.Metadata.Artwork!;
                var updated = item with { Executable = request.Executable, WorkingDirectory = Path.GetDirectoryName(request.Executable) ?? "", Id = null,
                    ContentPath = string.IsNullOrWhiteSpace(request.ContentPath) ? null : request.ContentPath,
                    Metadata = item.Metadata with { Artwork = images with { Cover = string.IsNullOrEmpty(images.Cover) ? "" : Path.Combine(artRoot, images.Cover), Backdrop = string.IsNullOrEmpty(images.Backdrop) ? "" : Path.Combine(artRoot, images.Backdrop) } } };
                var temp = Path.Combine(Path.GetTempPath(), "sp-repair-" + Guid.NewGuid().ToString("N") + ".json");
                try { File.WriteAllText(temp, JsonSerializer.Serialize(updated)); new LocalGameStore(library.Directory).Import(temp, request.Id); }
                finally { File.Delete(temp); }
            });
            return Results.Ok(Snapshot(art));
        });
        app.MapPost("/api/hub/pick", async (HttpContext ctx) => {
            var request = Body<HubPick>(ctx);
            if (request.Kind is not ("folder" or "executable" or "manifest" or "image" or "content")) throw new InvalidOperationException("Escolha de arquivo inválida.");
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, app.Lifetime.ApplicationStopping);
            cancellation.CancelAfter(TimeSpan.FromMinutes(10));
            return Results.Ok(new { path = await picker.Pick(request.Kind, cancellation.Token) });
        });
    }
    record HubToken(string Token);
    record HubEnabled(bool Enabled);
    record HubImport(string? Title, string? Executable, string? Cover, string? Backdrop, string? ContentPath, string? Manifest,
        string? CatalogId = null, string? Description = null, int? Year = null, string? Developers = null, string? Genres = null, string? Platforms = null, string? Publishers = null, string? WallpaperId = null);
    record HubWallpaper(string? WallpaperId);
    record HubRepair(string Id, string Executable, string? ContentPath);
    record HubPick(string Kind);
}
