using System.Diagnostics;
using Microsoft.Win32;

namespace LazyGaming;

// Tudo o que o launcher sabe do Streemu mora aqui. Cada leitura do sistema entra por um delegate para o teste
// trocar por uma versão falsa (registro, pipes, mutex e abertura de link).
public sealed class StreemuBridge : IStreemuBridge, IDisposable
{
    readonly StreemuNames names;
    readonly Func<string?> openCommand;
    readonly Func<IEnumerable<string>> pipes;
    readonly Func<string, bool> mutexExists;
    readonly Action<string> openLink;
    readonly LiveGuard guard;
    public event Action<EstadoLive>? LiveMudou;

    public StreemuBridge(StreemuNames? names = null, Func<string?>? openCommand = null, Func<IEnumerable<string>>? pipes = null,
        Func<string, bool>? mutexExists = null, IProcessSource? processes = null, Action<string>? openLink = null, TimeSpan? interval = null) {
        this.names = names ?? StreemuNames.Current();
        this.openCommand = openCommand ?? ReadOpenCommand;
        this.pipes = pipes ?? ListPipes;
        this.mutexExists = mutexExists ?? MutexExists;
        this.openLink = openLink ?? OpenLink;
        guard = new(() => Aberto, processes ?? new ToolhelpProcessSource(), interval);
        guard.LiveChanged += _ => LiveMudou?.Invoke(EstadoLive);
    }

    public ILiveState Guard => guard;
    // Polling leve (2 s): pipes/mutex quando fechado; mais a lista de processos quando aberto.
    public void Start() => guard.Start();
    public void Poll() => guard.Poll();
    public void Dispose() => guard.Dispose();

    public bool Instalado {
        get {
            try { return !string.IsNullOrWhiteSpace(openCommand()); }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
        }
    }

    // Existir o pipe da instância única (ou do canal de controle) ou o mutex por usuário. Listar \\.\pipe\ não abre
    // nenhum pipe: conectar ao da instância única faria o Streemu trazer a janela para a frente.
    public bool Aberto {
        get {
            try {
                var existing = pipes().Select(p => p.Replace('/', '\\').Split('\\').Last()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (existing.Contains(names.InstancePipe) || existing.Contains(names.ControlPipe)) return true;
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
            try { return mutexExists(names.Mutex); } catch { return false; }
        }
    }

    public EstadoLive EstadoLive => !Aberto ? EstadoLive.Fechado : guard.LiveOn ? EstadoLive.NoAr : EstadoLive.SemLive;

    public void Abrir(string uri) {
        if (!uri.StartsWith("streemu://", StringComparison.OrdinalIgnoreCase) || uri.Any(char.IsControl))
            throw new ArgumentException("A ponte só abre links streemu://.", nameof(uri));
        openLink(uri);
    }

    static string? ReadOpenCommand() {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Classes\streemu\shell\open\command");
        return key?.GetValue("") as string;
    }
    static IEnumerable<string> ListPipes() => Directory.EnumerateFiles(@"\\.\pipe\");
    static bool MutexExists(string name) {
        if (!Mutex.TryOpenExisting(name, out var mutex)) return false;
        mutex.Dispose(); return true;
    }
    // Sempre pelo protocolo: o Windows entrega ao Streemu registrado e, se já estiver aberto, a instância única recebe.
    static void OpenLink(string uri) => Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
}
