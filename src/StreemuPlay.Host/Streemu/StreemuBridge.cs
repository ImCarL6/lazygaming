using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace StreemuPlay;

// Tudo o que o launcher sabe do Streemu mora aqui. Cada leitura do sistema entra por um delegate para o teste
// trocar por uma versão falsa (registro, pipes, mutex e abertura de link).
public sealed class StreemuBridge : IStreemuBridge, ILiveController, IDisposable
{
    readonly StreemuNames names;
    readonly Func<string?> openCommand;
    readonly Func<IEnumerable<string>> pipes;
    readonly Func<string, bool> mutexExists;
    readonly Action<string> openLink;
    readonly LiveGuard guard;
    readonly StreemuKeys keys;
    readonly StreemuPairing pairing;
    readonly StreemuLink link;
    readonly Action<string> trace;
    public event Action<EstadoLive>? LiveMudou;
    public event Action? PareamentoMudou;

    public StreemuBridge(StreemuNames? names = null, Func<string?>? openCommand = null, Func<IEnumerable<string>>? pipes = null,
        Func<string, bool>? mutexExists = null, IProcessSource? processes = null, Action<string>? openLink = null, TimeSpan? interval = null,
        IStreemuKeyStore? keyStore = null, StreemuTimings? timings = null, Action<string>? trace = null) {
        this.names = names ?? StreemuNames.Current();
        this.openCommand = openCommand ?? ReadOpenCommand;
        this.pipes = pipes ?? ListPipes;
        this.mutexExists = mutexExists ?? MutexExists;
        this.openLink = openLink ?? OpenLink;
        this.trace = trace ?? (what => RuntimeDiagnostics.Trace("streemu", "ponte", new { message = what }));
        keys = new(keyStore ?? new DpapiKeyStore(DpapiKeyStore.DefaultPath));
        pairing = new(this.names.ControlPipe, keys, Abrir, timings, trace);
        link = new(this.names.ControlPipe, keys, timings, trace);
        guard = new(() => Aberto, processes ?? new ToolhelpProcessSource(), interval, channelLive: () => link.Connected ? link.LiveOn : null);
        guard.LiveChanged += _ => LiveMudou?.Invoke(EstadoLive);
        keys.Changed += () => PareamentoMudou?.Invoke();
        pairing.Changed += () => PareamentoMudou?.Invoke();
        // Canal conectou, caiu ou trouxe aviso de live: o guarda relê na hora (a leitura de 2 s fica só de reserva).
        link.Changed += () => guard.Poll();
    }

    public ILiveState Guard => guard;
    // Polling leve (2 s): pipes/mutex quando fechado; mais a lista de processos quando aberto.
    public void Start() { guard.Start(); link.Start(); }
    public void Poll() => guard.Poll();
    public void Dispose() { link.Dispose(); guard.Dispose(); }

    public bool Pareado => keys.Paired;
    public StreemuPairingInfo Pareamento => pairing.Info;
    public bool IniciarPareamento() => pairing.Begin();
    public void CancelarPareamento() => pairing.Cancel();
    public void Desconectar() { keys.Revoke(); trace("launcher desconectado neste lado"); }

    public bool Conectado => link.Connected;
    public string? OrigemLive => link.LiveOn == true ? link.LiveOrigin : null;
    public int MensagensRecusadas => link.Rejected;

    public async Task<StreemuResult> Capacidades(CancellationToken ct = default) =>
        !Pareado ? StreemuResult.Failure("nao-pareado") : await link.CapabilitiesAsync(ct);

    public async Task<StreemuResult> Transmitir(int processo, int fps, string som, string privacidade, int? altura = null, CancellationToken ct = default) =>
        !Pareado ? StreemuResult.Failure("nao-pareado")
        : await link.RequestAsync(Iniciar(processo, fps, som, privacidade, altura), ct);

    // processo 0 = sem jogo identificado: o campo vai fora e o Streemu transmite a tela do launcher.
    static JsonObject Iniciar(int processo, int fps, string som, string privacidade, int? altura) {
        var msg = new JsonObject { ["cmd"] = "iniciar", ["fps"] = fps, ["som"] = som, ["privacidade"] = privacidade };
        if (processo > 0) msg["processo"] = processo;
        if (altura is { } escolhida) msg["altura"] = escolhida; // sem escolha, vale a última resolução do Streemu
        return msg;
    }

    public async Task<StreemuResult> Encerrar(CancellationToken ct = default) =>
        !Pareado ? StreemuResult.Failure("nao-pareado") : await link.RequestAsync(new JsonObject { ["cmd"] = "parar" }, ct);

    public bool LauncherOwnsLive => link.Connected && link.LiveOn == true && link.LiveOrigin == "launcher";

    // Chamado por quem fecha o jogo (thread própria, nunca a do canal): parar, esperar live-terminou, e só então o Restore.
    public bool StopLauncherLive(TimeSpan wait) {
        using var limit = new CancellationTokenSource(wait);
        try {
            var stopped = Task.Run(() => Encerrar(limit.Token)).GetAwaiter().GetResult();
            if (!stopped.Ok) { trace("parar recusado (" + stopped.Code + ")"); return false; }
            return Task.Run(() => link.WaitLiveEndedAsync(wait, CancellationToken.None)).GetAwaiter().GetResult();
        } catch (Exception e) when (e is OperationCanceledException or AggregateException) { return false; }
    }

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
