using System.Security.Cryptography;
using System.Text.Json;

namespace StreemuPlay;

// Local OS user only: opening PC windows must not depend on pairing a TV.
public sealed class LocalCommands
{
    readonly string path;
    byte[]? key;
    DateTime nextLoad;
    readonly Dictionary<string,long> nonces = [];
    readonly object gate = new();
    public LocalCommands(string directory) {
        path = Path.Combine(directory,"pc-command.json");
        Prepare();
    }
    // Cria, lê ou repara. Em uso ou sem cópia do ruim: nenhum comando é aceito por ora e o arquivo não é tocado.
    void Prepare() {
        using var held = new LibraryFileLock(path);
        string text;
        try { text = DurableJson.ReadText(path); }
        catch (Exception e) when (DurableJson.Missing(e)) { Create(); return; }
        catch (Exception e) when (DurableJson.Locked(e)) { RuntimeDiagnostics.Report("local-commands", "record-locked", e); return; }
        if (Parse(text) is { } saved) { key = saved; return; }
        // Ilegível ou parcial: nunca vira comando. Cópia de lado, depois chave nova.
        try { DurableJson.SetAside(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { RuntimeDiagnostics.Report("local-commands", "record-aside-failed", e); return; }
        RuntimeDiagnostics.Report("local-commands", "record-unreadable");
        Create();
    }
    static byte[]? Parse(string text) {
        try {
            using var json = JsonDocument.Parse(text);
            if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("Key", out var value) || value.ValueKind != JsonValueKind.String) return null;
            var bytes = Convert.FromHexString(value.GetString()!);
            return bytes.Length == 32 ? bytes : null;
        } catch (Exception e) when (e is JsonException or FormatException) { return null; }
    }
    void Create() {
        var next = RandomNumberGenerator.GetBytes(32);
        try { DurableJson.Write(path,new { Key = Convert.ToHexStringLower(next) }); key = next; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { RuntimeDiagnostics.Report("local-commands", "record-write-failed", e); }
    }
    byte[]? Key() {
        lock (gate) {
            if (key == null && DateTime.UtcNow >= nextLoad) { nextLoad = DateTime.UtcNow.AddSeconds(5); Prepare(); }
            return key;
        }
    }
    public bool Verify(string method, string path, string body, string time, string nonce, string signature) {
        if (method != "POST" || path is not ("/api/hub/open" or "/api/launcher/toggle" or "/api/launcher/central")) return false;
        if (Key() is not { } secret) return false;
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!long.TryParse(time,out long stamp) || Math.Abs((double)now-stamp)>30000 || nonce.Length is < 16 or > 100) return false;
        lock (gate) {
            foreach (var item in nonces.Where(p=>now-p.Value>60000).Select(p=>p.Key).ToArray()) nonces.Remove(item);
            if (nonces.ContainsKey(nonce) || !Security.Equal(Security.Sign($"{method}\n{path}\n{time}\n{nonce}\n{body}",secret),signature)) return false;
            nonces[nonce]=now; return true;
        }
    }
}
