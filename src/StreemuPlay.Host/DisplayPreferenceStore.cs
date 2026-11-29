using System.Text.Json;

namespace StreemuPlay;

// A preferência do usuário não é o perfil temporário de recuperação da sessão.
public sealed class DisplayPreferenceStore(string directory)
{
    readonly string file = Path.Combine(directory, "display-profile.json");
    public bool Load() => Read(file) ?? Read(file + ".bak") ?? true;
    // Nulo = sem valor aproveitável. Ausente, em uso (insiste um pouco) e corrompido são tratados à parte:
    // só o corrompido é guardado de lado, para a escolha antiga não se perder quando Save trocar o arquivo.
    static bool? Read(string path)
    {
        string text;
        try { text = DurableJson.ReadText(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            if (!DurableJson.Missing(e)) RuntimeDiagnostics.Report("display-preference", "read-blocked", e);
            return null;
        }
        try {
            using var json = JsonDocument.Parse(text);
            if (json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.TryGetProperty("MonitorsEnabled", out var enabled) &&
                enabled.ValueKind is JsonValueKind.True or JsonValueKind.False) return enabled.GetBoolean();
        }
        catch (JsonException) { }
        try { DurableJson.SetAside(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { RuntimeDiagnostics.Report("display-preference", "copy-failed", e); }
        return null;
    }
    public void Save(bool enabled)
    {
        var value = new TvSession.DisplayPreference(enabled);
        // A cópia reserva também contém a última escolha confirmada. Cada destino
        // só é substituído depois de gravar e descarregar o arquivo completo.
        DurableJson.Write(file, value);
        DurableJson.Write(file + ".bak", value);
    }
}

public static class DurableJson
{
    public static void Write<T>(string file, T value, JsonSerializerOptions? options = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.WriteThrough)) {
                JsonSerializer.Serialize(stream, value, options);
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(file)) File.Replace(temporary, file, null);
            else File.Move(temporary, file);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    // Texto gravado por inteiro e trocado de uma vez (o jogo nunca vê o arquivo pela metade). A codificação vem de quem chama.
    public static void WriteText(string file, string text, System.Text.Encoding encoding)
    {
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough)) {
                var preamble = encoding.GetPreamble(); stream.Write(preamble);
                stream.Write(encoding.GetBytes(text));
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(file)) File.Replace(temporary, file, null);
            else File.Move(temporary, file);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    // Como WriteText, mas em pasta que não aceita arquivo novo (permissão) grava o próprio arquivo, que o usuário já podia alterar.
    // Arquivo em uso por outro programa continua sendo erro: nada é gravado pela metade.
    public static void ReplaceText(string file, string text, System.Text.Encoding encoding)
    {
        try { WriteText(file, text, encoding); }
        catch (UnauthorizedAccessException) when (File.Exists(file)) {
            using var stream = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
            stream.Write(encoding.GetPreamble()); stream.Write(encoding.GetBytes(text)); stream.Flush(flushToDisk: true);
        }
    }
    // Arquivo sumiu (nunca existiu, pasta apagada) não é o mesmo que arquivo em uso ou sem permissão.
    public static bool Missing(Exception e) => e is FileNotFoundException or DirectoryNotFoundException;
    // Ausente com a unidade presente = apagado/desinstalado. Unidade ausente = desconectada: continua pendente.
    public static bool Gone(string path) { var root = Path.GetPathRoot(path); return !File.Exists(path) && !string.IsNullOrEmpty(root) && Directory.Exists(root); }
    public static bool Locked(Exception e) => e is UnauthorizedAccessException || e is IOException && !Missing(e);
    // Leitura que insiste um pouco quando outro programa segura o arquivo. Ausente ou ilegível sobem para quem chama.
    public static string ReadText(string path, int attempts = 3, int delayMs = 100)
    {
        for (int attempt = 1; ; attempt++) {
            try { return File.ReadAllText(path); }
            catch (Exception e) when (Locked(e) && attempt < attempts) { Thread.Sleep(delayMs); }
        }
    }
    // Guarda de lado (cópia, ou renomeação com move) um arquivo ruim sob nome único: nunca sobrescreve outra cópia.
    // Mantém só as `keep` mais recentes do mesmo arquivo, reconhecidas pelo padrão exato do nome. Falha = IOException.
    public static string SetAside(string file, bool move = false, int keep = 5, string tag = "invalido")
    {
        var folder = Path.GetDirectoryName(file)!; var name = Path.GetFileName(file);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        for (int n = 0; ; n++) {
            var target = Path.Combine(folder, name + "." + tag + "-" + stamp + (n == 0 ? "" : "-" + n.ToString("D2")));
            try { if (move) File.Move(file, target); else File.Copy(file, target); }
            catch (IOException) when (n < 99 && File.Exists(target)) { continue; }
            Prune(folder, name, tag, keep);
            return target;
        }
    }
    static void Prune(string folder, string name, string tag, int keep)
    {
        try {
            var pattern = new System.Text.RegularExpressions.Regex("^" + System.Text.RegularExpressions.Regex.Escape(name + "." + tag + "-") + @"\d{8}-\d{6}(-\d{2})?$");
            foreach (var old in Directory.GetFiles(folder, name + "." + tag + "-*").Where(f => pattern.IsMatch(Path.GetFileName(f)))
                .OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal).Skip(keep))
                try { File.Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
