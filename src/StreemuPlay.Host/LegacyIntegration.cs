using Microsoft.Win32;

namespace StreemuPlay;

// Onde o Windows guarda as integrações do usuário. Windows() é o ambiente real; os testes passam pastas e uma chave
// de teste em HKCU, nunca as reais.
public sealed record IntegrationEnvironment(string RunKey, string UninstallRoot, string ClassesPath, string DesktopDirectory,
    string ProgramsDirectory, string LegacyInstallDirectory, string Executable)
{
    public static IntegrationEnvironment Windows(string executable) => new(PcIntegration.RunKey,
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall", DesktopReopen.ClassesPath,
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", LegacyNames.ProgramFolder), executable);
}

public sealed record IntegrationReport(List<string> Done, List<string> Left);

// Rede de segurança do host: quando o StreemuPlay roda e ainda existem integrações do produto anterior (instalador antigo,
// cópia portátil), leva-as para os nomes novos sem perder a escolha da pessoa (iniciar com o Windows ligado ou desligado,
// atalho na área de trabalho). Idempotente; cada passo é independente e só mexe no que é comprovadamente do produto anterior.
// O instalador (Instalar-StreemuPlay.ps1) faz o mesmo e ainda remove a instalação antiga; a tarefa agendada só ele trata.
public static class LegacyIntegration
{
    public static IntegrationReport Migrate(IntegrationEnvironment env) {
        var report = new IntegrationReport([], []);
        void Step(string label, Action action) {
            try { action(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
            { report.Left.Add(label + " (" + e.Message + ")"); }
        }
        var legacyExe = Path.Combine(env.LegacyInstallDirectory, LegacyNames.HostExe);
        bool IsLegacyLink(string path) => PcIntegration.LinkTarget(path) is { } target && Same(target, legacyExe);

        Step("Iniciar com o Windows", () => {
            using var key = Registry.CurrentUser.OpenSubKey(env.RunKey, true); if (key == null) return;
            // Só o comando cujo executável é do produto anterior (ver IsLegacyRun); uma cópia portátil com o mesmo nome fica intacta.
            if (key.GetValue(LegacyNames.RunValue, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string old
                || !IsLegacyRun(old, key.GetValueKind(LegacyNames.RunValue) == RegistryValueKind.ExpandString, legacyExe, env.Executable)) return;
            // Já existe a entrada nova: ela manda (a pessoa a ligou depois); a antiga some para não abrir dois apps.
            if (key.GetValue(PcIntegration.Name) == null) key.SetValue(PcIntegration.Name, $"\"{env.Executable}\" --startup");
            key.DeleteValue(LegacyNames.RunValue, false); report.Done.Add("Iniciar com o Windows");
        });
        Step("Atalho da área de trabalho", () => {
            var link = Path.Combine(env.DesktopDirectory, LegacyNames.DesktopLink); if (!IsLegacyLink(link)) return;
            var next = Path.Combine(env.DesktopDirectory, PcIntegration.LauncherLinkName);
            if (!File.Exists(next)) PcIntegration.CreateLink(env.Executable, next, "--open-launcher", "Abrir o " + Brand.Name);
            File.Delete(link); report.Done.Add("Atalho da área de trabalho");
        });
        Step("Menu Iniciar", () => {
            var folder = Path.Combine(env.ProgramsDirectory, LegacyNames.MenuFolder); if (!Directory.Exists(folder)) return;
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return;
            var menu = Path.Combine(env.ProgramsDirectory, Brand.Name);
            bool removed = false;
            foreach (var (old, name, args, text) in new[] { (LegacyNames.MenuLauncherLink, PcIntegration.LauncherLinkName, "--open-launcher", "Abrir o " + Brand.Name),
                (LegacyNames.MenuHubLink, PcIntegration.HubLinkName, "--open-hub", "Biblioteca, telas, controle e configurações") }) {
                var link = Path.Combine(folder, old); if (!IsLegacyLink(link)) continue;
                var next = Path.Combine(menu, name);
                if (!File.Exists(next)) PcIntegration.CreateLink(env.Executable, next, args, text);
                File.Delete(link); removed = true;
            }
            if (removed) { if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder); report.Done.Add("Menu Iniciar"); }
        });
        Step("Protocolo", () => {
            // O alias antigo só é reapontado quando existe e é do produto anterior; o registro do protocolo novo (e a criação
            // do alias quando ausente) é do DesktopReopen.Register, que o host chama em toda abertura.
            using (var alias = Registry.CurrentUser.OpenSubKey(env.ClassesPath + @"\" + LegacyNames.ProtocolScheme))
                if (alias == null || alias.GetValue(LegacyNames.ProtocolOwnerValue) as string != LegacyNames.ProtocolOwner) return;
            using (var command = Registry.CurrentUser.OpenSubKey(env.ClassesPath + @"\" + LegacyNames.ProtocolScheme + @"\shell\open\command"))
                if (command?.GetValue("") as string == DesktopReopen.Command(env.Executable)) return;
            if (DesktopReopen.Register(env.Executable, env.ClassesPath)) report.Done.Add("Protocolo");
        });
        Step("Aplicativos instalados", () => {
            using var root = Registry.CurrentUser.OpenSubKey(env.UninstallRoot, true); if (root == null) return;
            using var old = root.OpenSubKey(LegacyNames.UninstallKey);
            if (old == null || old.GetValue("InstallLocation") is not string location || !Same(location, env.LegacyInstallDirectory)) return;
            // A entrada nova precisa existir antes de a antiga sair: nunca deixar a pessoa sem a opção de desinstalar.
            using var current = root.OpenSubKey(PcIntegration.Name); if (current == null) return;
            old.Dispose(); root.DeleteSubKeyTree(LegacyNames.UninstallKey, false); report.Done.Add("Aplicativos instalados");
        });
        return report;
    }
    // Executável de um comando do Run: entre aspas, ou sem aspas (o caminho pode ter espaços): termina no primeiro ".exe" seguido de
    // fim, espaço ou aspas. REG_EXPAND_SZ tem as variáveis de ambiente expandidas. Sem caminho absoluto, null.
    public static string? RunExecutable(string? command, bool expandVariables = false) {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var text = command.Trim();
        if (expandVariables) text = Environment.ExpandEnvironmentVariables(text);
        string? path = null;
        if (text.StartsWith('"')) { var close = text.IndexOf('"', 1); if (close > 1) path = text[1..close].Trim(); }
        else if (RunPath.Match(text) is { Success: true } match) path = match.Groups[1].Value;
        return path != null && Path.IsPathRooted(path) ? path : null;
    }
    static readonly System.Text.RegularExpressions.Regex RunPath = new(@"^(.*?\.exe)(?=$|[ ""])", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    // O Run é do produto anterior se o caminho COMPLETO do executável é (a) o da instalação antiga ou (b) o LegacyNames.HostExe
    // na mesma pasta de quem roda agora, quando esse arquivo já não existe (atualização portátil trocou o programa na própria pasta).
    // Qualquer outro caminho, mesmo com o mesmo nome de arquivo, é de outra cópia e não é tocado.
    public static bool IsLegacyRun(string? command, bool expandVariables, string legacyExe, string runningExecutable, Func<string, bool>? exists = null) {
        if (RunExecutable(command, expandVariables) is not { } path) return false;
        if (Same(path, legacyExe)) return true;
        var folder = Path.GetDirectoryName(runningExecutable);
        return folder != null && string.Equals(Path.GetFileName(path), LegacyNames.HostExe, StringComparison.OrdinalIgnoreCase)
            && Same(Path.GetDirectoryName(path) ?? "", folder) && !(exists ?? File.Exists)(path);
    }
    static bool Same(string a, string b) {
        try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }
}
