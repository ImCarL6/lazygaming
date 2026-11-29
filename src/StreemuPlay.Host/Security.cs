using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StreemuPlay;

public sealed class Security
{
    public string Identity { get; private set; }
    public string Code { get; private set; } = "";
    byte[]? key;
    public bool Paired { get { lock (gate) { Recheck(); return key != null; } } }
    // Alguém já tentou o código atual e ele ainda vale: há um pareamento com a TV em andamento (o atualizador espera).
    public bool PairingInProgress { get { lock (gate) return attempts > 0 && DateTime.UtcNow <= expires; } }
    readonly string file;
    // blocked: pairing.json existe mas está em uso; nada é aceito nem emitido até ele poder ser lido (nunca é substituído às cegas).
    // needsCopy: o arquivo estava ilegível; ele é copiado de lado antes de ser substituído por um pareamento novo.
    bool blocked, needsCopy;
    DateTime expires, nextLoad;
    int attempts;
    readonly Dictionary<string, long> nonces = [];
    readonly object gate = new();
    public Security(string directory)
    {
        Directory.CreateDirectory(directory);
        file = Path.Combine(directory, "pairing.json");
        Identity = Guid.NewGuid().ToString("N");
        if (File.Exists(file)) Load();
        Renew();
    }
    // Falso: o arquivo está em uso e o pareamento continua desconhecido. Ilegível = não pareado (falha fechada), com cópia antes de trocar.
    bool Load()
    {
        string text;
        try { text = DurableJson.ReadText(file); }
        catch (Exception e) when (DurableJson.Missing(e)) { blocked = false; return true; }
        catch (Exception e) when (DurableJson.Locked(e)) { if (!blocked) RuntimeDiagnostics.Report("pairing", "record-locked", e); blocked = true; return false; }
        blocked = false;
        try {
            var stored = JsonSerializer.Deserialize<Stored>(text);
            if (string.IsNullOrEmpty(stored?.Identity) || string.IsNullOrEmpty(stored.Key)) throw new JsonException();
            key = Convert.FromHexString(stored.Key); Identity = stored.Identity; needsCopy = false;
        }
        catch (Exception e) when (e is JsonException or FormatException) {
            key = null; needsCopy = true;
            RuntimeDiagnostics.Report("pairing", "record-unreadable", e);
        }
        return true;
    }
    void Recheck() { if (blocked && DateTime.UtcNow >= nextLoad) { nextLoad = DateTime.UtcNow.AddSeconds(5); Load(); } }
    public string Renew()
    {
        lock (gate) { Code = RandomNumberGenerator.GetInt32(10000000, 100000000).ToString(); expires = DateTime.UtcNow.AddMinutes(5); attempts = 0; return Code; }
    }
    public object Pair(string code)
    {
        lock (gate)
        {
            if (DateTime.UtcNow > expires || ++attempts > 5 || !Equal(Code, code))
                throw new InvalidOperationException("Código inválido ou expirado. Gere outro no PC.");
            return Issue();
        }
    }
    // Convite embutido no app instalado pelo próprio PC (via SDB, na TV em Developer Mode apontando para este PC):
    // ficha aleatória de uso único, guardada só como hash, válida por tempo limitado e resistente a reinício do auxiliar.
    string InviteFile => Path.Combine(Path.GetDirectoryName(file)!, "install-invite.json");
    public string IssueInvite(TimeSpan ttl) {
        lock (gate) {
            var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            var invite = new Invite(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token))), DateTime.UtcNow.Add(ttl));
            DurableJson.Write(InviteFile, invite);
            inviteAttempts = 0; return token;
        }
    }
    int inviteAttempts;
    public object PairInvite(string token) {
        lock (gate) {
            Invite? invite = null;
            try { invite = JsonSerializer.Deserialize<Invite>(File.ReadAllText(InviteFile)); }
            catch (Exception e) when (e is JsonException || DurableJson.Missing(e)) { }
            catch (Exception e) when (DurableJson.Locked(e)) { throw InUse(e); }
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token ?? "")));
            if (invite == null || DateTime.UtcNow > invite.Expires || ++inviteAttempts > 10 || !Equal(invite.Hash, hash))
                throw new InvalidOperationException("Convite de instalação inválido ou expirado. Mostre o código no PC.");
            // Uso único: o convite sai do lugar antes de parear (sem isso, não pareia) e volta se o pareamento não concluir.
            var used = InviteFile + ".usado";
            try { File.Move(InviteFile, used, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw InUse(e); }
            object paired;
            try { paired = Issue(); }
            catch {
                try { File.Move(used, InviteFile, true); inviteAttempts--; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { RuntimeDiagnostics.Report("pairing", "invite-return-failed", e); }
                throw;
            }
            try { File.Delete(used); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // nunca é lido como convite
            return paired;
        }
    }
    static InvalidOperationException InUse(Exception? inner = null) => new("O arquivo de pareamento está em uso por outro programa. Tente de novo em instantes.", inner);
    record Invite(string Hash, DateTime Expires);
    // Só chamado após autorização pelo vínculo independente de recuperação.
    public object RecoverPairing() { lock (gate) return Issue(); }
    object Issue() {
        if (blocked && !Load()) throw InUse();
        if (needsCopy) {
            // Sem cópia do pareamento ilegível, nada é substituído.
            try { if (File.Exists(file)) DurableJson.SetAside(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException("Não foi possível guardar uma cópia do pareamento antigo. Nada foi alterado.", e); }
            needsCopy = false;
        }
        var next = RandomNumberGenerator.GetBytes(32);
        DurableJson.Write(file, new Stored(Identity, Convert.ToHexStringLower(next)));
        key = next; expires = DateTime.MinValue; nonces.Clear();
        return new { identity = Identity, key = Convert.ToHexStringLower(key) };
    }
    public string Proof(string challenge)
    {
        lock (gate) { Recheck(); return key == null ? "" : Sign("discover\n" + challenge + "\n" + Identity, key); }
    }
    public bool Verify(string method, string path, string body, string time, string nonce, string signature)
    {
        lock (gate)
        {
            Recheck();
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (key == null || !long.TryParse(time, out var timestamp) || Math.Abs((double)now - timestamp) > 30000 ||
                nonce.Length is < 16 or > 100 || nonce.Contains('\n')) return false;
            foreach (var old in nonces.Where(n => n.Value < now - 60000).Select(n => n.Key).ToList()) nonces.Remove(old);
            var expected = Sign($"{method}\n{path}\n{time}\n{nonce}\n{body}", key);
            if (!Equal(expected, signature) || !nonces.TryAdd(nonce, now)) return false;
            return true;
        }
    }
    public static string Sign(string text, byte[] secret) => Convert.ToHexStringLower(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(text)));
    public static bool Equal(string a, string b) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
    record Stored(string Identity, string Key);
}
