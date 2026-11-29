using System.Security.Cryptography;
using System.Text.Json;
namespace StreemuPlay;

// Uma TV confiável. Vínculo independente do código/segredo rotativo da API.
// Enrolamento exige HMAC válido da TV; recuperação exige este outro segredo.
public sealed class PairingRecovery
{
    sealed record Credential(string Id, string Key);
    readonly string file;
    Credential? credential;
    readonly object gate = new();
    readonly Dictionary<string, long> used = [];
    public PairingRecovery(string directory) {
        file = Path.Combine(directory, "tv-recovery.json");
        Load();
    }
    // Arquivo em uso/sem permissão não é arquivo ausente nem corrompido: não derruba a abertura, não vale como "sem credencial"
    // (Enroll não troca o que não conseguiu ler) e é relido quando preciso. Corrompido fica guardado de lado antes de qualquer troca.
    bool unread;
    void Load() {
        unread = false;
        string text;
        try { text = DurableJson.ReadText(file); }
        catch (Exception e) when (DurableJson.Missing(e)) { return; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { unread = true; RuntimeDiagnostics.Report("pairing", "recovery-unreadable", e); return; }
        try { var saved = JsonSerializer.Deserialize<Credential>(text); if (saved != null && Hex(saved.Id, 32) && Hex(saved.Key, 64)) { credential = saved; return; } }
        catch (JsonException) { /* Sem credencial válida, não recuperar por inferência. */ }
        try { DurableJson.SetAside(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { unread = true; RuntimeDiagnostics.Report("pairing", "recovery-copy-failed", e); }
    }
    void Reload() { if (credential == null && unread) Load(); }
    static bool Hex(string? value, int length) => value?.Length == length && value.All(Uri.IsHexDigit);
    public object Enroll(string? currentId) { lock (gate) {
        Reload(); if (unread) throw new IOException("A recuperação da TV está indisponível no momento. Tente novamente.");
        if (credential == null || credential.Id != currentId) {
            var next = new Credential(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)), Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)));
            DurableJson.Write(file, next);
            credential = next; used.Clear();
        }
        return new { id = credential.Id, key = credential.Key };
    } }
    public object Discover(string id, string challenge, string identity) { lock (gate) {
        Reload();
        if (credential == null || !Security.Equal(id, credential.Id) || !Hex(challenge, 32)) return new { available = false };
        return new { available = true, identity, proof = Security.Sign($"recovery-discover\n{challenge}\n{identity}\n{id}", Convert.FromHexString(credential.Key)) };
    } }
    public object? Restore(Security security, string body, string time, string nonce, string signature) { lock (gate) {
        Reload();
        if (credential == null || body.Length > 1024 || !Hex(nonce, 32) || !long.TryParse(time, out var stamp) || Math.Abs((double)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - stamp) > 30000) return null;
        string? id;
        try { using var json = JsonDocument.Parse(body); id = json.RootElement.GetProperty("id").GetString(); } catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
        if (id != credential.Id) return null;
        var key = Convert.FromHexString(credential.Key);
        var expected = Security.Sign($"POST\n/api/recovery/restore\n{time}\n{nonce}\n{body}", key);
        if (!Security.Equal(expected, signature)) return null;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var old in used.Where(p => p.Value < now - 60000).Select(p => p.Key).ToArray()) used.Remove(old);
        if (used.Count >= 1024 || !used.TryAdd(nonce, now)) return null;
        var issued = JsonSerializer.SerializeToElement(security.RecoverPairing());
        string identity = issued.GetProperty("identity").GetString()!, secret = issued.GetProperty("key").GetString()!;
        return new { identity, key = secret, proof = Security.Sign($"recovery-restored\n{nonce}\n{identity}\n{secret}", key) };
    } }
}
