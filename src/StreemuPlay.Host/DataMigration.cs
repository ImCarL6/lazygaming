using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StreemuPlay;

public enum MigrationOutcome { NotNeeded, Moved, KeptNewState }

public sealed record MigrationResult(MigrationOutcome Outcome, string[] RewrittenFiles, string[] PendingFiles);

// A migração não pode seguir: a origem fica intacta e o app não deve criar dados novos no lugar.
public sealed class DataMigrationBlockedException(string message, Exception? inner = null) : InvalidOperationException(message, inner);

// Migra %LOCALAPPDATA%\LazyGaming para %LOCALAPPDATA%\StreemuPlay antes do primeiro uso dos dados. Regras:
//  - só com a versão antiga fechada (host.lock antigo precisa abrir com exclusividade);
//  - Directory.Move no mesmo volume (nunca copiar e apagar); recusa ponto de reanálise (link/junction);
//  - serializada por mutex nomeado; uma queda entre os passos se recupera na execução seguinte;
//  - destino que só tem diagnostics/host.lock vai para uma pasta ao lado e os diagnósticos voltam depois da mudança;
//  - destino com estado real: usa o novo, não apaga o antigo e registra o conflito;
//  - depois de mover, reescreve de forma idempotente e atômica os caminhos absolutos que apontavam para a pasta antiga.
public static class DataMigration
{
    public const string MarkerFile = "migration.json", LogFile = "migration.jsonl";
    const string AsidePrefix = "StreemuPlay.pre-migracao-";
    const long LargestRewrite = 8 * 1024 * 1024;
    static readonly string[] RewriteExtensions = [".json", ".conf", ".cfg", ".ini", ".xml", ".txt", ".vdf", ".yaml", ".yml", ".toml", ".properties", ".bak"];

    public static MigrationResult Run(string localAppData, Action<string>? step = null) {
        step ??= _ => { };
        var legacy = Path.Combine(localAppData, LegacyNames.DataFolder);
        var current = Path.Combine(localAppData, AppPaths.DataFolderName);
        using var mutex = new Mutex(false, @"Local\StreemuPlay-data-migration-" + AppPaths.HashOf(Path.GetFullPath(localAppData)));
        bool owned;
        try { owned = mutex.WaitOne(TimeSpan.FromSeconds(30)); } catch (AbandonedMutexException) { owned = true; }
        if (!owned) throw new DataMigrationBlockedException("Outra janela do " + Brand.Name + " está migrando os dados. Aguarde um instante e abra de novo.");
        try { return RunLocked(localAppData, legacy, current, step); }
        finally { try { mutex.ReleaseMutex(); } catch (ApplicationException) { } }
    }

    static MigrationResult RunLocked(string localAppData, string legacy, string current, Action<string> step) {
        if (!Directory.Exists(legacy)) {
            RecoverAside(localAppData, current, step);
            if (Directory.Exists(current) && !Reparse(current) && !File.Exists(Path.Combine(current, MarkerFile))) {
                var (done, pending) = Rewrite(current, legacy, step);
                if (pending.Length == 0) WriteMarker(current, legacy, false);
                return new(MigrationOutcome.NotNeeded, done, pending);
            }
            return new(MigrationOutcome.NotNeeded, [], []);
        }
        if (Reparse(legacy)) throw Blocked("A pasta de dados antiga é um atalho/link (" + legacy + "); o " + Brand.Name + " não a move. Remova o link ou mova a pasta manualmente.");
        if (Directory.Exists(current) && Reparse(current)) throw Blocked("A pasta de dados nova é um atalho/link (" + current + "); o " + Brand.Name + " não a usa. Remova o link e abra de novo.");
        var kind = Classify(current);
        if (kind == Destination.Real) {
            // Os dois lados têm estado: usa o novo, não apaga o antigo e registra o conflito uma única vez.
            if (!HasConflictMarker(current)) {
                WriteMarker(current, legacy, true);
                Log(current, new { at = DateTime.UtcNow, kind = "conflict", note = "A pasta antiga e a nova têm dados; a nova foi mantida e a antiga não foi apagada." });
            }
            return new(MigrationOutcome.KeptNewState, [], []);
        }
        var oldLock = Path.Combine(legacy, "host.lock");
        if (File.Exists(oldLock)) {
            try { using (new FileStream(oldLock, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { throw Blocked("O " + Brand.Former + " antigo ainda está aberto. Saia dele pelo ícone da área de notificação e abra o " + Brand.Name + " de novo. Seus dados continuam em " + legacy + ".", e); }
        }
        string? aside = null;
        if (kind == Destination.DiagnosticsOnly) {
            aside = Path.Combine(localAppData, AsidePrefix + Guid.NewGuid().ToString("N")[..8]);
            step("aside");
            try { Directory.Move(current, aside); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { throw Blocked("Não foi possível preparar a pasta " + current + " para a migração. Feche programas que a estejam usando e tente de novo. Nada foi alterado em " + legacy + ".", e); }
        }
        step("move");
        try { Directory.Move(legacy, current); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            // A origem continua intacta; devolve o destino como estava.
            if (aside != null && !Directory.Exists(current)) { try { Directory.Move(aside, current); } catch (Exception) { } }
            throw Blocked("Não foi possível mover os dados de " + legacy + " para " + current + ". Eles continuam intactos onde estavam; feche o que estiver usando a pasta e tente de novo.", e);
        }
        MergeAsides(localAppData, current, step);
        var (rewritten, stillPending) = Rewrite(current, legacy, step);
        step("marker");
        if (stillPending.Length == 0) WriteMarker(current, legacy, false);
        Log(current, new { at = DateTime.UtcNow, kind = "moved", rewritten = rewritten.Length, pending = stillPending.Length, files = rewritten });
        return new(MigrationOutcome.Moved, rewritten, stillPending);
    }

    enum Destination { Missing, DiagnosticsOnly, Real }
    static Destination Classify(string folder) {
        if (!Directory.Exists(folder)) return Destination.Missing;
        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos()) {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) return Destination.Real;
            var name = entry.Name;
            if (entry is FileInfo && name.Equals("host.lock", StringComparison.OrdinalIgnoreCase)) continue;
            if (entry is DirectoryInfo && name.Equals("diagnostics", StringComparison.OrdinalIgnoreCase)) continue;
            return Destination.Real;
        }
        return Destination.DiagnosticsOnly;
    }

    static string[] Asides(string localAppData) => Directory.Exists(localAppData)
        ? Directory.GetDirectories(localAppData, AsidePrefix + "*").Where(p => !Reparse(p)).ToArray() : [];

    // Queda depois de guardar o destino e antes de mover a pasta antiga (ou depois de mover e antes de devolver os diagnósticos).
    static void RecoverAside(string localAppData, string current, Action<string> step) {
        var asides = Asides(localAppData);
        if (asides.Length == 0) return;
        if (!Directory.Exists(current)) {
            // Nada foi movido: devolve o destino guardado como estava.
            try { Directory.Move(asides[0], current); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        }
        MergeAsides(localAppData, current, step);
    }

    // Devolve os diagnósticos guardados ao lado (nomes que colidem ganham sufixo) e apaga a pasta só quando sobrar apenas o host.lock.
    static void MergeAsides(string localAppData, string current, Action<string> step) {
        foreach (var aside in Asides(localAppData)) {
            step("merge");
            var from = Path.Combine(aside, "diagnostics");
            if (Directory.Exists(from) && !Reparse(from)) {
                var to = Path.Combine(current, "diagnostics"); Directory.CreateDirectory(to);
                foreach (var entry in new DirectoryInfo(from).EnumerateFileSystemInfos().ToArray()) {
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    var target = Path.Combine(to, entry.Name);
                    for (int n = 1; File.Exists(target) || Directory.Exists(target); n++) target = Path.Combine(to, Path.GetFileNameWithoutExtension(entry.Name) + ".migrado-" + n + (entry is FileInfo ? Path.GetExtension(entry.Name) : ""));
                    try { if (entry is FileInfo file) file.MoveTo(target); else ((DirectoryInfo)entry).MoveTo(target); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
            }
            var left = new DirectoryInfo(aside).EnumerateFileSystemInfos().Where(e => !(e is FileInfo f && f.Name.Equals("host.lock", StringComparison.OrdinalIgnoreCase)) &&
                !(e is DirectoryInfo d && d.Name.Equals("diagnostics", StringComparison.OrdinalIgnoreCase) && !d.EnumerateFileSystemInfos().Any())).ToArray();
            if (left.Length == 0) { try { Directory.Delete(aside, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        }
    }

    // Caminhos absolutos para a pasta antiga em arquivos de texto dos dados (configuração do Sunshine, catálogos, ferramentas).
    // Troca só o prefixo, em todas as grafias (\, \\ de JSON, /, %LOCALAPPDATA%), preservando BOM, quebras de linha e o resto.
    static (string[] Done, string[] Pending) Rewrite(string root, string legacy, Action<string> step) {
        step("rewrite");
        var pairs = new List<(Regex Pattern, string Replacement)>();
        void Add(string from, string to) => pairs.Add((new Regex(@"(?<!\w)" + Regex.Escape(from) + @"(?![\w\-]|\.\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), to));
        var oldRoot = legacy.TrimEnd('\\', '/'); var newRoot = root.TrimEnd('\\', '/');
        Add(oldRoot, newRoot);
        Add(oldRoot.Replace(@"\", @"\\"), newRoot.Replace(@"\", @"\\"));
        Add(oldRoot.Replace('\\', '/'), newRoot.Replace('\\', '/'));
        Add(@"%LOCALAPPDATA%\" + LegacyNames.DataFolder, @"%LOCALAPPDATA%\" + AppPaths.DataFolderName);
        var strict = new UTF8Encoding(false, true);
        var done = new List<string>(); var pending = new List<string>();
        void Visit(string folder) {
            IEnumerable<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(folder).EnumerateFileSystemInfos().ToArray(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { pending.Add(Path.GetRelativePath(root, folder)); return; }
            foreach (var entry in entries) {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (entry is DirectoryInfo directory) { if (!directory.Name.Equals("diagnostics", StringComparison.OrdinalIgnoreCase)) Visit(directory.FullName); continue; }
                var file = (FileInfo)entry;
                if (file.Name.Equals(MarkerFile, StringComparison.OrdinalIgnoreCase)) continue;
                if (file.Length is 0 or > LargestRewrite || !RewriteExtensions.Contains(file.Extension, StringComparer.OrdinalIgnoreCase)) continue;
                try {
                    var bytes = File.ReadAllBytes(file.FullName);
                    int offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
                    string text;
                    try { text = strict.GetString(bytes, offset, bytes.Length - offset); } catch (DecoderFallbackException) { continue; }
                    if (!text.Contains(LegacyNames.DataFolder, StringComparison.OrdinalIgnoreCase)) continue;
                    var next = text;
                    foreach (var (pattern, replacement) in pairs) next = pattern.Replace(next, _ => replacement);
                    if (next == text) continue;
                    if (file.Extension.Equals(".json", StringComparison.OrdinalIgnoreCase) && Parses(text) && !Parses(next)) continue;
                    var output = (offset == 3 ? new byte[] { 0xEF, 0xBB, 0xBF } : []).Concat(strict.GetBytes(next)).ToArray();
                    var stamp = file.LastWriteTimeUtc; var temp = file.FullName + ".migrando.tmp";
                    File.WriteAllBytes(temp, output);
                    File.Move(temp, file.FullName, true);
                    File.SetLastWriteTimeUtc(file.FullName, stamp);
                    done.Add(Path.GetRelativePath(root, file.FullName));
                } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { pending.Add(Path.GetRelativePath(root, file.FullName)); }
            }
        }
        if (Directory.Exists(root)) Visit(root);
        return (done.ToArray(), pending.ToArray());
    }
    static bool Parses(string json) { try { using var _ = JsonDocument.Parse(json); return true; } catch (JsonException) { return false; } }

    static bool HasConflictMarker(string current) {
        try { using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(current, MarkerFile))); return doc.RootElement.TryGetProperty("conflict", out var c) && c.ValueKind == JsonValueKind.True; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return false; }
    }
    static void WriteMarker(string current, string legacy, bool conflict) {
        try {
            var path = Path.Combine(current, MarkerFile); var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new { schema = 1, at = DateTime.UtcNow, from = legacy, pathsRewritten = !conflict, conflict }), new UTF8Encoding(false));
            File.Move(temp, path, true);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
    static void Log(string current, object entry) {
        try {
            var folder = Path.Combine(current, "diagnostics"); Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, LogFile), JsonSerializer.Serialize(entry) + "\n", new UTF8Encoding(false));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
    static bool Reparse(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    static DataMigrationBlockedException Blocked(string message, Exception? inner = null) => new(message, inner);
}
