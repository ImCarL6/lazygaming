using System.Drawing;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StreemuPlay;

// Capacidade por formato reconhecido, não por ID/título. Não generalizar este
// schema a todo SDL: engines escolhem seu próprio formato de preferências.
public static class WindowedOptionsProfile
{
    static readonly string[] Keys = ["DisplayMode", "Resolution", "WindowPosition", "WindowMaximized"];
    public const string Journal = "windowed-options-before.json";
    public sealed record Backup(string GamePath, Dictionary<string, string> Values);
    static string Config(string executable) => Path.Combine(Path.GetDirectoryName(executable)!, "options.ini");
    static bool HasSdl(string executable) => new[] { "SDL3.dll", "SDL2.dll" }.Any(name => File.Exists(Path.Combine(Path.GetDirectoryName(executable)!, name)));
    static Dictionary<string, string>? Read(string text) {
        var result = new Dictionary<string, string>();
        foreach (var key in Keys.Append("Monitor")) {
            var matches = Regex.Matches(text, @"(?m)^" + key + @"\s*=\s*([^\r\n]*)");
            if (matches.Count != 1) return null;
            result[key] = matches[0].Groups[1].Value.Trim();
        }
        if (result["DisplayMode"] is not ("Windowed" or "Borderless" or "Fullscreen") ||
            result["WindowMaximized"] is not ("true" or "false") || !int.TryParse(result["Monitor"], out _) ||
            !Regex.IsMatch(result["Resolution"], @"^\d+x\d+$")) return null;
        try {
            using var position = JsonDocument.Parse(result["WindowPosition"]);
            if (position.RootElement.ValueKind != JsonValueKind.Object ||
                !position.RootElement.TryGetProperty("x", out var x) || !x.TryGetInt32(out _) ||
                !position.RootElement.TryGetProperty("y", out var y) || !y.TryGetInt32(out _)) return null;
        } catch (JsonException) { return null; }
        return result;
    }
    static string Set(string text, IReadOnlyDictionary<string, string> values) {
        foreach (var pair in values) text = Regex.Replace(text, @"(?m)^(" + Regex.Escape(pair.Key) + @"\s*=\s*)[^\r\n]*", m => m.Groups[1].Value + pair.Value);
        return text;
    }
    public static string? Configure(string original, Rectangle bounds) {
        if (bounds.Width <= 0 || bounds.Height <= 0 || Read(original) == null) return null;
        return Set(original, new Dictionary<string, string> {
            ["DisplayMode"] = "Windowed", ["Resolution"] = $"{bounds.Width}x{bounds.Height}",
            ["WindowPosition"] = JsonSerializer.Serialize(new { x = bounds.X, y = bounds.Y }), ["WindowMaximized"] = "false"
        });
    }
    public static void Prepare(Game game, string directory, Func<Rectangle> target) {
        if (!HasSdl(game.ProcessPath) || !File.Exists(Config(game.ProcessPath))) return;
        var path = Config(game.ProcessPath); var original = File.ReadAllText(path);
        var values = Read(original); if (values == null) return;
        var configured = Configure(original, target()); if (configured == null || configured == original) return;
        var journal = Path.Combine(directory, Journal);
        List<Backup> backups;
        try { backups = ReadJournal(journal) ?? []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { RuntimeDiagnostics.Report("game-settings", "windowed-journal-in-use", e); return; } // o jogo abre sem o ajuste
        // Entrada antiga (pendente) do mesmo jogo é o original: nunca é sobrescrita.
        if (!backups.Any(b => b != null && string.Equals(b.GamePath, game.ProcessPath, StringComparison.OrdinalIgnoreCase))) {
            backups.Add(new(game.ProcessPath, Keys.ToDictionary(k => k, k => values[k])));
            DurableJson.Write(journal, backups);
        }
        DurableJson.ReplaceText(path, configured, new UTF8Encoding(false));
    }
    // Nulo: sem registro, ou registro do próprio app ilegível (posto de lado, não apagado). Erro de leitura de verdade sobe.
    static List<Backup>? ReadJournal(string journal) {
        string text;
        try { text = File.ReadAllText(journal); } catch (Exception e) when (DurableJson.Missing(e)) { return null; }
        try { return JsonSerializer.Deserialize<List<Backup>>(text) ?? throw new JsonException(); }
        catch (JsonException e) {
            RuntimeDiagnostics.Report("game-settings", "windowed-journal-unreadable", e, new { copy = Path.GetFileName(DurableJson.SetAside(journal, move: true)) });
            return null;
        }
    }
    static bool Valid(Backup? b) => b is { GamePath.Length: > 0, Values: not null } && b.GamePath.IndexOfAny(Path.GetInvalidPathChars()) < 0 &&
        Path.IsPathFullyQualified(b.GamePath) && b.Values.Count == Keys.Length && b.Values.Keys.All(k => Keys.Contains(k));
    enum Outcome { Done, Dropped, Pending }
    static Outcome RestoreOne(Backup backup) {
        var path = Config(backup.GamePath);
        if (!File.Exists(path)) {
            // Arquivo do jogo sumiu com a unidade presente = jogo desinstalado. Unidade ausente continua pendente.
            if (DurableJson.Gone(path)) { RuntimeDiagnostics.Report("game-settings", "windowed-game-gone"); return Outcome.Dropped; }
            return Outcome.Pending;
        }
        if (!HasSdl(backup.GamePath)) { RuntimeDiagnostics.Report("game-settings", "windowed-format-unrecognized"); return Outcome.Dropped; }
        DurableJson.ReplaceText(path, Set(File.ReadAllText(path), backup.Values), new UTF8Encoding(false));
        return Outcome.Done;
    }
    // Devolve quantos jogos continuam pendentes (ficam no registro). Jogo sumido ou entrada inválida é descartado com diagnóstico.
    public static int Restore(string directory) {
        var journal = Path.Combine(directory, Journal);
        if (ReadJournal(journal) is not { } backups) return 0;
        var pending = new List<Backup>(); bool dropped = false;
        foreach (var backup in backups) {
            if (!Valid(backup)) { RuntimeDiagnostics.Report("game-settings", "windowed-entry-invalid"); dropped = true; continue; }
            try {
                var outcome = RestoreOne(backup);
                if (outcome == Outcome.Pending) pending.Add(backup); else if (outcome == Outcome.Dropped) dropped = true;
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { RuntimeDiagnostics.Report("game-settings", "windowed-restore-failed", e); pending.Add(backup); }
        }
        if (backups.Count > 0 && pending.Count == backups.Count) return pending.Count;
        if (dropped) {
            // Antes de perder uma entrada descartada, o registro inteiro fica guardado de lado.
            try { DurableJson.SetAside(journal, tag: "descartado"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { RuntimeDiagnostics.Report("game-settings", "windowed-journal-copy-failed", e); return Math.Max(1, pending.Count); }
        }
        try {
            if (pending.Count > 0) DurableJson.Write(journal, pending);
            else { try { File.Delete(journal); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { DurableJson.Write(journal, pending); } }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { RuntimeDiagnostics.Report("game-settings", "windowed-journal-update-failed", e); }
        return pending.Count;
    }
}
