using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace StreemuPlay;

public enum CheckKind { UpToDate, Available, NotModified, NoRelease, Error }
public sealed record CheckOutcome(CheckKind Kind, UpdateOffer? Offer = null, string? Etag = null, string? Reason = null, string? LatestVersion = null);

// Acesso HTTP do atualizador: tempo limite, limite de tamanho e redirecionamento só para hosts da lista fixa.
public sealed class UpdateHttp
{
    public const long MaxReleaseBytes = 1 << 20, MaxManifestBytes = 64 << 10;
    readonly HttpClient client;
    readonly UpdateSource source;
    public UpdateHttp(UpdateSource source, HttpClient? client = null) {
        this.source = source;
        // Redirecionamento é seguido aqui, um salto por vez, conferindo cada destino.
        this.client = client ?? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(15) }) { Timeout = Timeout.InfiniteTimeSpan };
    }
    public UpdateSource Source => source;
    public static string UserAgent => "StreemuPlay-Updater/" + AppVersion.CurrentText;

    // Segue até 4 redirecionamentos, todos para hosts permitidos. A resposta final vem com os cabeçalhos lidos; quem chama descarta.
    public async Task<HttpResponseMessage> Send(Uri url, string? etag, CancellationToken ct) {
        for (var hop = 0; hop < 5; hop++) {
            if (!source.Allows(url)) throw new InvalidOperationException("Endereço não permitido.");
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd(UserAgent);
            request.Headers.Accept.ParseAdd("application/vnd.github+json, application/octet-stream, application/json");
            if (etag != null && hop == 0 && url == source.ReleaseApi && EntityTagHeaderValue.TryParse(etag, out var tag)) request.Headers.IfNoneMatch.Add(tag);
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308) {
                var next = response.Headers.Location; response.Dispose();
                if (next == null) throw new InvalidOperationException("Redirecionamento inválido.");
                url = next.IsAbsoluteUri ? next : new Uri(url, next); continue;
            }
            return response;
        }
        throw new InvalidOperationException("Redirecionamentos demais.");
    }

    public async Task<byte[]> Bytes(Uri url, long max, TimeSpan timeout, CancellationToken ct) {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(timeout);
        using var response = await Send(url, null, cts.Token);
        response.EnsureSuccessStatusCode();
        return await ReadLimited(response, max, cts.Token);
    }
    public static async Task<byte[]> ReadLimited(HttpResponseMessage response, long max, CancellationToken ct) {
        if (response.Content.Headers.ContentLength is { } declared && declared > max) throw new InvalidDataException("Resposta grande demais.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream(); var chunk = new byte[16384]; int n;
        while ((n = await stream.ReadAsync(chunk, ct)) > 0) {
            if (buffer.Length + n > max) throw new InvalidDataException("Resposta grande demais.");
            buffer.Write(chunk, 0, n);
        }
        return buffer.ToArray();
    }
}

// Consulta a última release estável e publicada. Nada é enviado além do User-Agent; erro de rede nunca estoura para quem chama.
public sealed class UpdateChecker(UpdateHttp http, string runtime = "win-x64")
{
    public async Task<CheckOutcome> Check(Version current, string? etag, CancellationToken ct) {
        try {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(TimeSpan.FromSeconds(30));
            string? newTag; byte[] body;
            using (var response = await http.Send(http.Source.ReleaseApi, etag, cts.Token)) {
                if (response.StatusCode == HttpStatusCode.NotModified) return new(CheckKind.NotModified, Etag: etag);
                if (response.StatusCode == HttpStatusCode.NotFound) return new(CheckKind.NoRelease);
                if (!response.IsSuccessStatusCode) return new(CheckKind.Error, Reason: "O servidor de atualizações respondeu " + (int)response.StatusCode + ".");
                newTag = response.Headers.ETag?.ToString();
                body = await UpdateHttp.ReadLimited(response, UpdateHttp.MaxReleaseBytes, cts.Token);
            }
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            bool Flag(string n) => root.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
            // /releases/latest já exclui rascunho e pré-lançamento; conferir de novo não custa nada.
            if (Flag("draft") || Flag("prerelease")) return new(CheckKind.NoRelease, Etag: newTag);
            var tag = root.TryGetProperty("tag_name", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            if (!AppVersion.TryParse(tag, out var version) || tag!.Length == 0 || tag[0] != 'v') return new(CheckKind.NoRelease, Etag: newTag);
            if (version <= current) return new(CheckKind.UpToDate, Etag: newTag, LatestVersion: AppVersion.Text(version));
            var latest = AppVersion.Text(version);
            var assets = new Dictionary<string, Uri>(StringComparer.Ordinal);
            if (root.TryGetProperty("assets", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var asset in list.EnumerateArray()) {
                    if (!asset.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String ||
                        !asset.TryGetProperty("browser_download_url", out var u) || u.ValueKind != JsonValueKind.String) continue;
                    // A URL do asset precisa estar sob o endereço fixo da própria release; nada de link livre.
                    if (Uri.TryCreate(u.GetString(), UriKind.Absolute, out var uri) && http.Source.Allows(uri) &&
                        uri.AbsoluteUri.StartsWith(http.Source.AssetPrefix, StringComparison.Ordinal) && uri.AbsoluteUri.EndsWith("/" + Uri.EscapeDataString(n.GetString()!), StringComparison.Ordinal))
                        assets[n.GetString()!] = uri;
                }
            if (!assets.TryGetValue("versao.json", out var manifestUrl)) return new(CheckKind.Error, Etag: newTag, Reason: "A release não tem versao.json.", LatestVersion: latest);
            var manifest = UpdateManifest.Parse(await http.Bytes(manifestUrl, UpdateHttp.MaxManifestBytes, TimeSpan.FromSeconds(30), ct));
            if (manifest.Product != "StreemuPlay" || manifest.Runtime != runtime || manifest.Version != latest)
                return new(CheckKind.Error, Etag: newTag, Reason: "O pacote da release não é deste produto ou desta plataforma.", LatestVersion: latest);
            if (!assets.TryGetValue(manifest.Zip.Name, out var zipUrl)) return new(CheckKind.Error, Etag: newTag, Reason: "A release não tem o pacote listado.", LatestVersion: latest);
            return new(CheckKind.Available, new UpdateOffer(version, manifest, zipUrl), newTag, LatestVersion: latest);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or JsonException or InvalidOperationException or System.Security.Authentication.AuthenticationException) {
            return new(CheckKind.Error, Reason: e is JsonException or InvalidOperationException ? "Resposta inesperada do servidor de atualizações." : "Sem conexão com o servidor de atualizações.");
        }
        catch (InvalidDataException) { return new(CheckKind.Error, Reason: "Resposta inesperada do servidor de atualizações."); }
    }
}
