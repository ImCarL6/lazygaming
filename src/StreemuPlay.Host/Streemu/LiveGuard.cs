namespace StreemuPlay;

public interface ILiveState
{
    bool LiveOn { get; }
    event Action<bool>? LiveChanged;
}

// Diz se há live do Streemu no ar. Com o canal pareado de pé (StreemuLink) o estado vem dele; sem canal, na v1 é uma aproximação: existe um ffmpeg.exe cujo processo pai é o
// Streemu.exe (o encoder da live). Quando o contrato da ponte existir (spec 039), o estado vem do canal.
// O Streemu pode abrir um ffmpeg por outros motivos; nesse caso o launcher só adia a troca de telas/áudio,
// o que é o lado seguro do erro.
public sealed class LiveGuard : ILiveState, IDisposable
{
    readonly Func<bool> streemuOpen;
    readonly IProcessSource processes;
    readonly TimeSpan interval;
    readonly int offConfirmations;
    readonly Func<bool?>? channelLive;
    readonly object gate = new();
    System.Threading.Timer? timer;
    int polling, misses;
    volatile bool live;
    public bool LiveOn => live;
    public event Action<bool>? LiveChanged;

    // offConfirmations: o Streemu reinicia o ffmpeg ao reconectar; sem essa tolerância a lacuna viraria "live terminou"
    // e o Restore trocaria monitores no meio da transmissão.
    public LiveGuard(Func<bool> streemuOpen, IProcessSource processes, TimeSpan? interval = null, int offConfirmations = 3, Func<bool?>? channelLive = null) {
        this.streemuOpen = streemuOpen; this.processes = processes; this.channelLive = channelLive;
        this.interval = interval ?? TimeSpan.FromSeconds(2); this.offConfirmations = Math.Max(1, offConfirmations);
    }

    public static bool HasLive(IReadOnlyList<ProcessEntry> snapshot) {
        var byPid = new Dictionary<int, ProcessEntry>();
        foreach (var p in snapshot) byPid[p.Pid] = p;
        return snapshot.Any(p => p.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase) && p.ParentPid != p.Pid &&
            byPid.TryGetValue(p.ParentPid, out var parent) && parent.Name.Equals("Streemu.exe", StringComparison.OrdinalIgnoreCase));
    }

    public void Start() { lock (gate) timer ??= new System.Threading.Timer(_ => Poll(), null, TimeSpan.Zero, interval); }

    // Só consulta a lista de processos com o Streemu aberto; fechado, a live não existe.
    public void Poll() {
        if (Interlocked.Exchange(ref polling, 1) == 1) return;
        bool? changed = null;
        try {
            // Canal pareado de pé: é o Streemu quem diz se há live (sem a tolerância do ffmpeg, que reinicia ao reconectar). Sem canal, a reserva abaixo.
            bool? fromChannel = null;
            try { fromChannel = channelLive?.Invoke(); } catch { }
            if (fromChannel is bool authoritative) {
                lock (gate) { misses = 0; if (authoritative != live) { live = authoritative; changed = authoritative; } }
                if (changed is bool via) { try { LiveChanged?.Invoke(via); } catch { } }
                return;
            }
            bool open, found = false;
            try { open = streemuOpen(); if (open) found = HasLive(processes.Snapshot()); } catch { return; } // leitura falhou: mantém o estado anterior
            lock (gate) {
                if (found) { misses = 0; if (!live) { live = true; changed = true; } }
                else if (live && (!open || ++misses >= offConfirmations)) { misses = 0; live = false; changed = false; }
            }
        } finally { Volatile.Write(ref polling, 0); }
        if (changed is bool value) { try { LiveChanged?.Invoke(value); } catch { /* ouvinte com defeito não derruba o laço */ } }
    }

    public void Dispose() { lock (gate) { timer?.Dispose(); timer = null; } }
}
