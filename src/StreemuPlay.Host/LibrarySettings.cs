using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StreemuPlay;

// Serialize the whole read/modify/write across CLI imports and the running helper.
public sealed class LibraryFileLock : IDisposable
{
    readonly Mutex mutex;
    public LibraryFileLock(string path) {
        mutex = new(false, "Local\\StreemuPlay-library-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToLowerInvariant()))));
        try { if (!mutex.WaitOne(TimeSpan.FromSeconds(15))) throw new IOException("A biblioteca está ocupada. Tente novamente."); }
        catch (AbandonedMutexException) { }
    }
    public void Dispose() { mutex.ReleaseMutex(); mutex.Dispose(); }
}

public static class LibraryJson
{
    public static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };
    public static T Read<T>(string path, Func<T> empty) {
        if (!File.Exists(path) && !File.Exists(path + ".bak")) return empty();
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? throw new JsonException(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) {
            if (!File.Exists(path + ".bak")) throw;
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path + ".bak"), Options) ?? throw new JsonException();
        }
    }
    // Para arquivos do usuário (escolhas, cadastro). O que existe e não serve como T (JSON quebrado ou formato errado) ganha uma cópia
    // de lado antes da troca. Em uso, ou se a cópia falhar, o erro sobe e nada é gravado. Caches e estados internos usam Write.
    public static void WriteProtected<T>(string path, T value, JsonSerializerOptions? options = null) {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string? text = null;
        try { text = DurableJson.ReadText(path); } catch (Exception e) when (DurableJson.Missing(e)) { }
        if (text != null) {
            bool usable;
            try { usable = JsonSerializer.Deserialize<T>(text, options ?? Options) != null; }
            catch (Exception e) when (e is JsonException or NotSupportedException) { usable = false; }
            if (!usable) DurableJson.SetAside(path);
        }
        Write(path, value, options);
    }
    public static void Write<T>(string path, T value, JsonSerializerOptions? options = null) {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp"; var backupTemp = path + ".bak.tmp";
        try {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough)) {
                JsonSerializer.Serialize(file, value, options ?? Options); file.Flush(true);
            }
            File.Copy(temp, backupTemp, true);
            // O principal vai primeiro: se ele falhar (arquivo em uso), o .bak anterior continua intacto.
            File.Move(temp, path, true);
            // The backup is the last committed value, including the first save. Falhar aqui não desfaz o que já foi gravado.
            try { File.Move(backupTemp, path + ".bak", true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        } finally { if (File.Exists(temp)) File.Delete(temp); if (File.Exists(backupTemp)) try { File.Delete(backupTemp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }
}

public record LibraryFolder(string Path, bool Enabled = true);
// Revision: contador gravado a cada alteração. Quem edita a partir de uma tela envia a que leu; se outro já salvou, o pedido é recusado (409)
// e nada é apagado em silêncio. Arquivo antigo sem o campo vale 0.
public record LibraryPreferences(LibraryFolder[] Folders, bool Steam = true, bool Automatic = true, int IntervalMinutes = 5, string[]? Excluded = null, int Revision = 0);
public sealed class StaleRevisionException(string message) : InvalidOperationException(message) { public const string Code = "stale-revision"; }
public sealed class LibrarySettings(string directory)
{
    string FilePath => Path.Combine(directory, "library", "settings.json");
    LibraryPreferences? lastGood;
    // A tela pode ter recebido o padrão no lugar das pastas reais: salvar aquilo apagaria a escolha de verdade.
    volatile bool servedDefaults;
    // Ler a revisão, comparar e gravar são um passo só: este trinco vale dentro do processo e o mutex nomeado (LibraryFileLock), entre processos.
    readonly object saving = new();
    static LibraryPreferences Defaults() => new(Directory.Exists(@"C:\Joguetes") ? [new(@"C:\Joguetes")] : []);
    // Arquivo ilegível ou em uso não derruba a tela nem a busca: vale o último valor lido (ou o padrão) até voltar ao normal.
    public LibraryPreferences Read() {
        try {
            var value = LibraryJson.Read(FilePath, Defaults);
            return lastGood = value.Folders == null ? value with { Folders = [] } : value;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) {
            RuntimeDiagnostics.Report("library", "settings-unreadable", e);
            if (lastGood is { } known) return known;
            // Corrompido sem reserva não tem escolha a esperar: Save guarda a cópia e grava. Em uso, a escolha real ainda está lá.
            if (e is not JsonException) servedDefaults = true;
            return Defaults();
        }
    }
    // expectedRevision: a revisão que a tela leu. Sem ela (gravações internas, como ocultar um jogo) a alteração vale sobre o que está salvo.
    public void Save(LibraryPreferences preferences, int? expectedRevision = null) {
        if (preferences.Folders == null || preferences.Folders.Length > 32 || preferences.IntervalMinutes is not (1 or 5 or 15 or 30)
            || (preferences.Excluded?.Length ?? 0) > 1000) throw new InvalidOperationException("Configuração de busca inválida.");
        var folders = preferences.Folders.Select(f => {
            if (string.IsNullOrWhiteSpace(f.Path) || !Path.IsPathFullyQualified(f.Path) || f.Path.Any(char.IsControl) || f.Path.StartsWith("\\\\"))
                throw new InvalidOperationException("Escolha uma pasta local com caminho completo.");
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(f.Path));
            if (full == Path.GetPathRoot(full)) throw new InvalidOperationException("Escolha a pasta de jogos, em vez do disco inteiro.");
            return f with { Path = full };
        }).DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        lock (saving) {
            using var held = new LibraryFileLock(FilePath);
            if (servedDefaults) {
                try { lastGood = LibraryJson.Read(FilePath, Defaults); }
                catch (JsonException) { }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                    throw new InvalidOperationException("A configuração de busca está em uso por outro programa. Nada foi alterado. Tente novamente em instantes.");
                }
                servedDefaults = false;
                throw new InvalidOperationException("A configuração de busca não tinha sido lida ao abrir esta tela. Nada foi alterado. Reabra a tela, confira as pastas e salve de novo.");
            }
            int current = 0;
            try { current = LibraryJson.Read(FilePath, Defaults).Revision; }
            catch (Exception e) when (e is JsonException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                throw new InvalidOperationException("A configuração de busca está em uso por outro programa. Nada foi alterado. Tente novamente em instantes.");
            }
            if (expectedRevision is { } expected && expected != current)
                throw new StaleRevisionException("A configuração mudou desde que esta tela foi aberta. Nada foi alterado. Confira as pastas e tente de novo.");
            LibraryJson.WriteProtected(FilePath, preferences with { Folders = folders, Excluded = preferences.Excluded?.Distinct().ToArray() ?? [], Revision = current + 1 });
        }
    }
}
