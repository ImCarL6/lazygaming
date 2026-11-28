namespace LazyGaming;

// Com live do Streemu no ar a tela e o áudio do PC são dele: trocar monitores (SetDisplayConfig) ou o áudio padrão
// (SetDefaultEndpoint) derruba ou corrompe a captura. Este decorador adia o que mexeria nisso:
//  - Prepare: não faz nada (o jogo abre na configuração atual);
//  - Restore: fica pendente e roda quando a live termina (cancelado se outro Prepare chegar antes);
//  - Tick (áudio), SetMonitors com sessão ativa e ManualAudio: ignorados/recusados enquanto a live durar.
public sealed class LiveAwareEnvironment : IGameEnvironment
{
    readonly IGameEnvironment inner;
    readonly ILiveState live;
    readonly Action<string> log;
    readonly Func<DateTime> now;
    readonly object gate = new();
    bool restorePending;

    public LiveAwareEnvironment(IGameEnvironment inner, ILiveState live, Action<string>? log = null, Func<DateTime>? now = null) {
        this.inner = inner; this.live = live; this.now = now ?? (() => DateTime.Now);
        this.log = log ?? (message => RuntimeDiagnostics.Trace("streemu", "adiado-por-live", new { message }));
        live.LiveChanged += OnLiveChanged;
    }

    public bool RestorePending { get { lock (gate) return restorePending; } }
    string Stamp => now().ToString("yyyy-MM-dd HH:mm:ss");

    void OnLiveChanged(bool on) {
        if (on) return;
        lock (gate) {
            if (!restorePending) return;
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
            if (live.LiveOn) { restorePending = false; log($"{Stamp} Prepare({mode}) adiado por live do Streemu: monitores e áudio ficam como estão"); return; }
            inner.Prepare(mode);
        }
    }
    public void Tick() { if (!live.LiveOn) inner.Tick(); }
    public void Restore() {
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
