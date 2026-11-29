using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace StreemuPlay;

public interface IStreemuKeyStore
{
    byte[]? Read();
    void Save(byte[] key);
    void Delete();
}

// A chave do pareamento (32 bytes) cifrada com o DPAPI do usuário em %LOCALAPPDATA%\StreemuPlay\streemu-ponte.dat. Nunca em settings.json,
// em log nem em mensagem de erro. Outro usuário ou outro PC não abre; arquivo estragado vira "não pareado" (nunca lança na leitura).
public sealed class DpapiKeyStore(string file) : IStreemuKeyStore
{
    // Separa o que o launcher guarda do que outros programas guardam com a mesma API.
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("LazyGaming.StreemuPonte.v1");

    public static string DefaultPath => Path.Combine(AppPaths.DataFolder, "streemu-ponte.dat");

    // Chave revogada que ainda não pôde ser apagada (arquivo em uso): enquanto o marcador existir, ela não vale.
    string Revoked => file + ".revogada";

    public byte[]? Read() {
        try {
            if (File.Exists(Revoked)) { Delete(); return null; }
            if (!File.Exists(file)) return null;
            var json = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(file), Entropy, DataProtectionScope.CurrentUser));
            if (JsonNode.Parse(json) is not JsonObject o) return null;
            var key = Convert.FromBase64String(o["chave"]?.GetValue<string>() ?? "");
            return key.Length == 32 ? key : null;
        } catch { return null; }
    }

    public void Save(byte[] key) {
        var json = new JsonObject { ["v"] = 1, ["chave"] = Convert.ToBase64String(key) }.ToJsonString();
        var protectedBytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(json), Entropy, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".tmp";
        File.WriteAllBytes(temp, protectedBytes);
        File.Move(temp, file, overwrite: true);
        File.Delete(Revoked); // se falhar, o erro sobe e a chave nova também não vale: o pareamento não conclui pela metade
    }

    public void Delete() {
        for (int attempt = 1; ; attempt++) {
            try { if (File.Exists(file)) File.Delete(file); break; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                if (attempt < 3) { Thread.Sleep(50); continue; }
                RuntimeDiagnostics.Report("streemu", "key-delete-failed", e);
                try { File.WriteAllBytes(Revoked, []); }
                catch (Exception w) when (w is IOException or UnauthorizedAccessException) { RuntimeDiagnostics.Report("streemu", "key-revoke-mark-failed", w); }
                return;
            }
        }
        try { File.Delete(Revoked); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

// A chave em uso, com cache em memória (sem decifrar o arquivo a cada consulta). "Revogar só se for a mesma" evita que o aviso
// "desconectado" de uma conexão antiga apague a chave nova que acabou de ser gravada por um pareamento.
public sealed class StreemuKeys(IStreemuKeyStore store)
{
    readonly object gate = new();
    byte[]? key; bool loaded;
    public event Action? Changed;

    public byte[]? Current { get { lock (gate) { Load(); return key == null ? null : (byte[])key.Clone(); } } }
    public bool Paired => Current != null;

    void Load() { if (!loaded) { key = store.Read(); loaded = true; } }

    public void Set(byte[] value) {
        lock (gate) { store.Save(value); key = (byte[])value.Clone(); loaded = true; }
        Changed?.Invoke();
    }

    public bool Revoke(byte[]? onlyIfEqual = null) {
        lock (gate) {
            Load();
            if (key == null) return false;
            if (onlyIfEqual != null && !CryptographicOperations.FixedTimeEquals(key, onlyIfEqual)) return false;
            store.Delete(); key = null;
        }
        Changed?.Invoke();
        return true;
    }
}
