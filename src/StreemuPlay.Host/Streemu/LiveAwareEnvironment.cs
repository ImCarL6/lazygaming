namespace StreemuPlay;

// Com live do Streemu no ar a tela e o áudio do PC são dele: trocar monitores (SetDisplayConfig) ou o áudio padrão
// (SetDefaultEndpoint) derruba ou corrompe a captura. Este decorador adia o que mexeria nisso:
//  - Prepare: não faz nada (o jogo abre na configuração atual);
//  - Restore: se a live é do próprio launcher (ILiveController), manda parar, espera o live-terminou (até 5 s) e só então restaura;
//    se é do Streemu, ou o parar não deu certo, fica pendente e roda quando a live termina (cancelado se outro Prepare chegar antes);
//  - Tick (áudio), SetMonitors com sessão ativa e ManualAudio: ignorados/recusados enquanto a live durar.
public sealed class LiveAwareEnvironment : IGameEnvironment
{
    readonly IGameEnvironment inner;
    readonly ILiveState live;
    readonly Action<string> log;
    readonly Func<DateTime> now;
    readonly ILiveController? controller;
    public static readonly TimeSpan StopWait = TimeSpan.FromSeconds(5);
    readonly object gate = new();
    bool restorePending, stopTried;

    public LiveAwareEnvironment(IGameEnvironment inner, ILiveState live, Action<string>? log = null, Func<DateTime>? now = null, ILiveController? controller = null) {
        this.inner = inner; this.live = live; this.controller = controller; this.now = now ?? (() => DateTime.Now);
        this.log = log ?? (message => RuntimeDiagnostics.Trace("streemu", "adiado-por-live", new { message }));
        live.LiveChanged += OnLiveChanged;
    }

    public bool RestorePending { get { lock (gate) return restorePending; } }
    string Stamp => now().ToString("yyyy-MM-dd HH:mm:ss");

    void OnLiveChanged(bool on) {
        if (on) return;
        lock (gate) {
            stopTried = false;
            if (!restorePending) return;
            // Outra live pode ter começado enquanto este aviso esperava o trinco: continua pendente até ela terminar.
            if (live.LiveOn) return;
            restorePending = false;
            log($"{Stamp} live do Streemu terminou: executando o Restore adiado");
            try { inner.Restore(); } catch (Exception e) { RuntimeDiagnostics.Report("streemu", "restore-adiado-falhou", e); }
        }
    }

    public bool Active => inner.Active;
    public object Status => inner.Status;
    public DisplayControls DisplayControls => inner.DisplayControls;

    public void Prepare(string mode = "cable") {
        lock (gate) {
            stopTried = false;
            if (live.LiveOn) { restorePending = false; log($"{Stamp} Prepare({mode}) adiado por live do Streemu: monitores e áudio ficam como estão"); return; }
            inner.Prepare(mode);
        }
    }
    public void Tick() { if (!live.LiveOn) inner.Tick(); }
    public void Restore() {
        // Live iniciada pelo launcher: parar vem ANTES de trocar tela e áudio (fora do lock: o aviso live-terminou chega por outra thread).
        bool tryStop; lock (gate) { tryStop = !stopTried && inner.Active && controller is { LauncherOwnsLive: true }; if (tryStop) stopTried = true; }
        if (tryStop) {
            log($"{Stamp} fim do jogo com live do launcher: enviando parar");
            bool ended = false;
            try { ended = controller!.StopLauncherLive(StopWait); } catch (Exception e) { RuntimeDiagnostics.Report("streemu", "parar-falhou", e); }
            log($"{Stamp} " + (ended ? "live-terminou recebido" : "a live não terminou em 5 s: o Restore fica adiado"));
            if (ended) lock (gate) stopTried = false;
            // A decisão é sempre a de baixo, sob o trinco: "acabou" também pode ser o canal que caiu com a live ainda no ar.
        }
        lock (gate) {
            if (live.LiveOn) {
                if (inner.Active && !restorePending) log($"{Stamp} Restore adiado por live do Streemu: roda quando ela terminar");
                restorePending = restorePending || inner.Active; return;
            }
            restorePending = false; inner.Restore();
        }
    }
    public void ManualAudio(string id) {
        if (live.LiveOn) throw new InvalidOperationException("Há uma live do Streemu no ar: o áudio do PC fica como está. Encerre a live e tente de novo.");
        inner.ManualAudio(id);
    }
    public void SetMonitors(bool enabled) {
        if (live.LiveOn && inner.Active) throw new InvalidOperationException("Há uma live do Streemu no ar: os monitores ficam como estão. Encerre a live e tente de novo.");
        inner.SetMonitors(enabled);
    }
    public void ReconfirmDesktop() { if (!live.LiveOn) inner.ReconfirmDesktop(); }
}
