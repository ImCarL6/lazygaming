using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StreemuPlay;

public static class GameDisplaySettings
{
    public static bool CanUseUnityDisplayArguments(Game game) {
        var folder = Path.GetDirectoryName(game.ProcessPath)!;
        return game.ProcessArgument == null && (game.Steam || string.Equals(game.Launch, game.ProcessPath, StringComparison.OrdinalIgnoreCase))
            && File.Exists(Path.Combine(folder, "UnityPlayer.dll"))
            && Directory.Exists(Path.Combine(folder, Path.GetFileNameWithoutExtension(game.ProcessPath) + "_Data"));
    }
    public static string[] UnityDisplayArguments(int monitor, int width, int height) {
        if (monitor < 1 || width < 1 || height < 1) throw new InvalidOperationException("Destino de vídeo indisponível.");
        return ["-monitor", monitor.ToString(), "-screen-fullscreen", "0", "-popupwindow", "-screen-width", width.ToString(), "-screen-height", height.ToString()];
    }
    public static string[] RiskLaunchArguments(int monitor, int width, int height) {
        if (monitor < 1 || width < 1 || height < 1) throw new InvalidOperationException("Destino de vídeo indisponível.");
        return ["-applaunch", "632360", "-monitor", monitor.ToString(), "-screen-fullscreen", "0", "-popupwindow", "-screen-width", width.ToString(), "-screen-height", height.ToString()];
    }
    static readonly string[] Keys = ["DeviceInstanceName", "DisplayName", "NormalWindowResolution", "WindowMode", "FullScreenMode"];
    // Caminho de uma instalação padrão: só vale para backup antigo, que não guardava onde o config.ini estava.
    const string WildsConfig = @"C:\Program Files (x86)\Steam\steamapps\common\MonsterHunterWilds\config.ini";
    const string WildsBackup = "wilds-display-before.ini", WildsRecordFile = "wilds-display-before.path.json";
    sealed record WildsRecord(string ConfigPath);
    // Quantos ajustes de jogos não puderam ser desfeitos agora. Eles continuam guardados nos próprios registros para uma nova tentativa.
    public sealed record GameRestoreReport(int Pending);
    // Somente parâmetros de apresentação do Wilds; preserva as opções gráficas/saves.
    public static LaunchDisplay.Target Prepare(Game game, string directory)
    {
        var target = LaunchDisplay.Current();
        WindowedOptionsProfile.Prepare(game, directory, () => target.Bounds);
        BalatroDisplayProfile.Prepare(game, directory, () => target);
        if (game.Id != "wilds") return target;
        var display = Displays.GameDisplay();
        PrepareReframework(game, directory);
        var path = Path.Combine(Path.GetDirectoryName(game.ProcessPath)!, "config.ini");
        if (!File.Exists(path)) return target;
        // Backup pendente de outro caminho que não pôde ser resolvido: não mexe neste config.ini (não há como desfazer).
        if (!BackupWilds(path, directory)) return target;
        var (original, encoding) = ReadWithEncoding(path);
        var updated = ConfigureWilds(original, display, (uint)target.Bounds.Width, (uint)target.Bounds.Height, Displays.Tv().Name);
        DurableJson.ReplaceText(path, updated, encoding); // a pasta do jogo pode não aceitar arquivo novo
        return target;
    }
    static (string Text, Encoding Encoding) ReadWithEncoding(string path) {
        using var reader = new StreamReader(path, new UTF8Encoding(false), true);
        var text = reader.ReadToEnd(); return (text, reader.CurrentEncoding);
    }
    static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
    static bool ValidWildsPath(string? path) => path is { Length: > 0 and <= 520 } && Path.IsPathFullyQualified(path) && !path.Any(char.IsControl) &&
        string.Equals(Path.GetFileName(path), "config.ini", StringComparison.OrdinalIgnoreCase);
    // Onde está o config.ini a que o backup pertence: o caminho gravado junto dele ou, em backup antigo, o caminho padrão.
    static (string Path, bool Known) RecordedWilds(string directory, string fixedConfig) {
        var record = Path.Combine(directory, WildsRecordFile);
        string text;
        try { text = File.ReadAllText(record); } catch (Exception e) when (DurableJson.Missing(e)) { return (fixedConfig, false); }
        try {
            var saved = JsonSerializer.Deserialize<WildsRecord>(text);
            if (ValidWildsPath(saved?.ConfigPath)) return (saved!.ConfigPath, true);
        } catch (JsonException) { }
        // Registro do próprio app ilegível ou com caminho inválido: vai de lado (não é apagado) e vale o caminho padrão.
        RuntimeDiagnostics.Report("game-settings", "wilds-record-invalid", detail: new { copy = Path.GetFileName(DurableJson.SetAside(record, move: true)) });
        return (fixedConfig, false);
    }
    // Guarda o config.ini original uma única vez e, ANTES de alterá-lo, o caminho real dele. Falso: há backup pendente de outro
    // caminho que não deu para resolver agora; o backup original nunca é sobrescrito.
    public static bool BackupWilds(string path, string directory, string? fixedConfig = null) {
        fixedConfig ??= WildsConfig;
        var backup = Path.Combine(directory, WildsBackup);
        if (File.Exists(backup)) {
            try { if (SamePath(RecordedWilds(directory, fixedConfig).Path, path)) return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { RuntimeDiagnostics.Report("game-settings", "wilds-record-in-use", e); return false; } // o jogo abre sem o ajuste
            // O jogo mudou de pasta: desfaz o que ficou pendente no caminho antigo, ou guarda aquele backup de lado, antes de começar outro.
            var outcome = RestoreWilds(directory, fixedConfig);
            if (outcome == WildsOutcome.Pending) { RuntimeDiagnostics.Report("game-settings", "wilds-previous-pending"); return false; }
            if (outcome == WildsOutcome.Kept) { DurableJson.SetAside(backup, move: true, tag: "anterior"); DiscardRecord(directory); }
        }
        var (original, encoding) = ReadWithEncoding(path);
        DurableJson.Write(Path.Combine(directory, WildsRecordFile), new WildsRecord(Path.GetFullPath(path)));
        DurableJson.WriteText(backup, original, encoding);
        return true;
    }
    static void DiscardRecord(string directory) {
        try { File.Delete(Path.Combine(directory, WildsRecordFile)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
    public static string ConfigureWilds(string original, string display, uint width, uint height, string displayName = "SAMSUNG")
    {
        if (string.IsNullOrWhiteSpace(display) || width == 0 || height == 0)
            throw new InvalidOperationException("O destino de vídeo da TV não está disponível.");
        var values = new Dictionary<string, string>
        {
            ["DeviceInstanceName"] = display, ["DisplayName"] = displayName,
            ["NormalWindowResolution"] = $"({width},{height})", ["WindowMode"] = "Borderless", ["FullScreenMode"] = "false"
        };
        return Regex.Replace(original, @"(?m)^(DeviceInstanceName|DisplayName|NormalWindowResolution|WindowMode|FullScreenMode)=([^\r\n]*)",
            m => m.Groups[1].Value + "=" + values[m.Groups[1].Value]);
    }
    public static void PrepareReframework(Game game, string directory)
    {
        if (game.Id != "wilds") return;
        var path = Path.Combine(Path.GetDirectoryName(game.ProcessPath)!, "re2_fw_config.txt");
        if (!File.Exists(path)) return;
        var original = File.ReadAllText(path);
        var updated = CloseReframeworkMenu(original);
        if (updated == original) return;
        var backupDirectory = Path.Combine(directory, "backups"); Directory.CreateDirectory(backupDirectory);
        var backup = Path.Combine(backupDirectory, "reframework-before-streemuplay.txt");
        // Cópia feita pela versão anterior (nome antigo) já é o original: nunca sobrescrever nem duplicar.
        if (!File.Exists(backup) && !File.Exists(Path.Combine(backupDirectory, LegacyNames.ReframeworkBackup))) File.WriteAllText(backup, original, new UTF8Encoding(false));
        File.WriteAllText(path, updated, new UTF8Encoding(false));
    }
    public static string CloseReframeworkMenu(string config)
    {
        foreach (var entry in new[] { ("REFrameworkConfig_RememberMenuState", "true"), ("REFrameworkConfig_MenuOpen", "false") })
        {
            var pattern = @"(?m)^" + entry.Item1 + @"=[^\r\n]*";
            config = Regex.IsMatch(config, pattern) ? Regex.Replace(config, pattern, entry.Item1 + "=" + entry.Item2)
                : config + Environment.NewLine + entry.Item1 + "=" + entry.Item2 + Environment.NewLine;
        }
        return config;
    }
    public static bool HasPending(string directory) =>
        new[] { WindowedOptionsProfile.Journal, BalatroDisplayProfile.Journal, WildsBackup }.Any(name => File.Exists(Path.Combine(directory, name)));
    // Desfaz os ajustes de apresentação de cada jogo, um por um: o que falha de verdade fica guardado para a próxima tentativa
    // e nunca impede os demais. Registro do próprio app ilegível vai de lado; jogo sumido é descartado com diagnóstico.
    public static GameRestoreReport Restore(string directory, string? fixedWildsConfig = null) {
        int pending = 0;
        pending += Isolate("windowed", () => WindowedOptionsProfile.Restore(directory));
        pending += Isolate("balatro", () => BalatroDisplayProfile.Restore(directory));
        pending += Isolate("wilds", () => RestoreWilds(directory, fixedWildsConfig ?? WildsConfig) == WildsOutcome.Pending ? 1 : 0);
        return new(pending);
    }
    static int Isolate(string part, Func<int> restore) {
        try { return restore(); }
        catch (Exception e) { RuntimeDiagnostics.Report("game-settings", part + "-pending", e); return 1; }
    }
    enum WildsOutcome { Done, Pending, Kept }
    static WildsOutcome RestoreWilds(string directory, string fixedConfig)
    {
        var backup = Path.Combine(directory, WildsBackup);
        if (!File.Exists(backup)) { DiscardRecord(directory); return WildsOutcome.Done; }
        var (config, known) = RecordedWilds(directory, fixedConfig);
        if (!File.Exists(config)) {
            // Backup antigo sem caminho: o padrão pode estar errado, então nada é descartado. Com caminho gravado, pasta presente = jogo desinstalado.
            if (!known) return WildsOutcome.Kept;
            if (!DurableJson.Gone(config)) return WildsOutcome.Pending;
            RuntimeDiagnostics.Report("game-settings", "wilds-uninstalled", detail: new { copy = Path.GetFileName(DurableJson.SetAside(backup, move: true, tag: "descartado")) });
            DiscardRecord(directory); return WildsOutcome.Done;
        }
        var previous = new Dictionary<(string, string), string>();
        string section = "";
        foreach (var raw in File.ReadAllText(backup).Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith('[')) section = line;
            int split = line.IndexOf('=');
            if (split > 0 && Keys.Contains(line[..split])) previous[(section, line[..split])] = line[(split + 1)..];
        }
        var (text, encoding) = ReadWithEncoding(config);
        var lines = text.Split('\n'); section = "";
        for (int i = 0; i < lines.Length; i++)
        {
            var cr = lines[i].EndsWith('\r') ? "\r" : ""; var line = lines[i].TrimEnd('\r');
            if (line.StartsWith('[')) section = line;
            int split = line.IndexOf('=');
            if (split > 0 && previous.TryGetValue((section, line[..split]), out var value)) lines[i] = line[..(split + 1)] + value + cr;
        }
        DurableJson.ReplaceText(config, string.Join('\n', lines), encoding);
        try { File.Delete(backup); DiscardRecord(directory); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { RuntimeDiagnostics.Report("game-settings", "wilds-backup-delete-failed", e); }
        return WildsOutcome.Done;
    }
}
