namespace StreemuPlay;

// Nomes que o produto usava antes do rebrand para StreemuPlay (versões 0.28.x). É o único lugar do código C# que os
// conhece: migração de dados, integração com o Windows, rede e outros pontos importam daqui. A tabela de cada
// identificador (antigo, novo, como migra) está em docs/MIGRACAO-STREEMUPLAY.md; tests/nome-antigo.mjs falha se um
// nome antigo aparecer fora das exceções listadas lá.
public static class LegacyNames
{
    public const string Product = "LazyGaming";
    // Pasta em %LOCALAPPDATA% e em %LOCALAPPDATA%\Programs.
    public const string DataFolder = Product;
    public const string ProgramFolder = Product;
    public const string HostProcess = Product + ".Host";
    public const string HostExe = HostProcess + ".exe";
    // HKCU\...\Run, HKCU\...\Uninstall e a tarefa agendada do auxiliar.
    public const string RunValue = Product;
    public const string UninstallKey = Product;
    public const string ScheduledTask = Product + " - Auxiliar";
    // Protocolo que a Central abria para reabrir o app (alias mantido enquanto existir a instalação nova).
    public const string ProtocolScheme = "lazygaming-pc";
    public const string ProtocolOwnerValue = Product + "Owner";
    public const string ProtocolOwner = Product;
    // Atalhos (nomes de arquivo) e pasta do menu Iniciar.
    public const string DesktopLink = Product + ".lnk";
    public const string MenuFolder = Product;
    public const string MenuLauncherLink = Product + ".lnk";
    public const string MenuHubLink = "Central do " + Product + ".lnk";
    // Cliente do Sunshine criado pelo pareamento integrado da TV.
    public const string IntegratedClient = Product + " integrado";
    // Perfil de segurança Tizen e pasta do certificado de autor/distribuidor Samsung.
    public const string TizenProfile = Product + "TV";
    // Arquivos auxiliares gravados ao lado de dados de terceiros.
    public const string SteamBackupSuffix = ".lazygaming.bak";
    public const string TemporarySuffix = ".lazygaming.tmp";
    public const string ReframeworkBackup = "reframework-before-lazygaming.txt";
    // Zips de diagnóstico: StreemuPlay-run-*.zip hoje, LazyGaming-run-*.zip antes.
    public const string ReportPrefix = Product + "-";
    // Variáveis de ambiente: STREEMUPLAY_* é o nome atual, LAZYGAMING_* continua valendo como reserva.
    const string EnvironmentPrefix = "LAZYGAMING_", CurrentEnvironmentPrefix = "STREEMUPLAY_";

    // Lê STREEMUPLAY_X; se ela não existir, tenta LAZYGAMING_X (quem definiu a variável no PC não precisa mudar nada).
    public static string? EnvironmentVariable(string current, Func<string, string?>? read = null) {
        read ??= System.Environment.GetEnvironmentVariable;
        if (!current.StartsWith(CurrentEnvironmentPrefix, StringComparison.Ordinal)) throw new ArgumentException("Use o nome STREEMUPLAY_*.", nameof(current));
        var value = read(current);
        if (!string.IsNullOrEmpty(value)) return value;
        var legacy = read(EnvironmentPrefix + current[CurrentEnvironmentPrefix.Length..]);
        return string.IsNullOrEmpty(legacy) ? null : legacy;
    }
    public static bool IsHostProcess(string? name) =>
        string.Equals(name, "StreemuPlay.Host", StringComparison.OrdinalIgnoreCase) || string.Equals(name, HostProcess, StringComparison.OrdinalIgnoreCase);
}
