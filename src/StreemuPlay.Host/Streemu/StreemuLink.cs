using System.IO.Pipes;
using System.Text.Json.Nodes;

namespace StreemuPlay;

public sealed record StreemuCapabilities(int[] Fps, string[] Sound, string[] Privacy, int LastFps, string LastSound, int[] Heights, int? LastHeight)
{
    // Tudo que o launcher oferece vem daqui; nada de resolução, FPS, som ou privacidade fixo no código.
    public static StreemuCapabilities? From(JsonObject? o) {
        if (o == null) return null;
        static T[] List<T>(JsonNode? node) => node is JsonArray a ? a.Select(i => i is JsonValue v && v.TryGetValue<T>(out var t) ? t : default).Where(t => t != null).Select(t => t!).ToArray() : [];
        return new(List<int>(o["fps"]), List<string>(o["som"]), List<string>(o["privacidade"]),
            o["ultimo_fps"] is JsonValue f && f.TryGetValue<int>(out var lastFps) ? lastFps : 0,
            o["ultimo_som"] is JsonValue s && s.TryGetValue<string>(out var lastSound) ? lastSound : "",
            // Streemu antigo não manda alturas: a lista fica vazia e a interface esconde a resolução. 0 = Original.
            List<int>(o["alturas"]), o["ultima_altura"] is JsonValue h && h.TryGetValue<int>(out var lastHeight) ? lastHeight : null);
    }
}

// O canal pareado (P4): fica conectado ao pipe de controle enquanto houver chave, reconecta sozinho se o Streemu fechar ou reiniciar
// (espera curta que dobra até um teto, sem laço apertado) e sabe se há live e de quem. Também cuida do "desconectado" (P3): Streemu revogou
// o pareamento (aviso no canal, ou desafio dizendo "não pareado" na próxima conexão) = a chave local é apagada.
public sealed class StreemuLink : IDisposable
{
    sealed class Session(NamedPipeClientStream pipe, StreemuChannel channel)
    {
        public readonly NamedPipeClientStream Pipe = pipe;
        public readonly StreemuChannel Channel = channel;
        public (string Id, TaskCompletionSource<StreemuResult> Reply)? Pending;
    }

    readonly string pipeName;
    readonly StreemuKeys keys;
    readonly StreemuTimings timings;
    readonly Action<string> trace;
    readonly object gate = new();
    readonly SemaphoreSlim sendLock = new(1, 1), wake = new(0, int.MaxValue);
    readonly CancellationTokenSource stop = new();
    Session? current;
    bool? liveOn; string? liveOrigin;
    long liveNotices; // avisos de live recebidos: uma resposta de "estado" pedida antes do último aviso já está velha
    int rejected;
    Task? loop;

    public event Action? Changed;
    // Cada uma das mensagens do Streemu que não passaram na conferência (mac, seq, id), só a contagem; nunca o conteúdo.
    public int Rejected => Volatile.Read(ref rejected);

    public StreemuLink(string pipeName, StreemuKeys keys, StreemuTimings? timings = null, Action<string>? trace = null) {
        this.pipeName = pipeName; this.keys = keys; this.timings = timings ?? new();
        this.trace = trace ?? (what => RuntimeDiagnostics.Trace("streemu", "ponte", new { message = what }));
        keys.Changed += () => {
            // Chave apagada aqui (Desconectar): o canal aberto com ela não vale mais.
            if (!keys.Paired) { Session? old; lock (gate) old = current; try { old?.Pipe.Dispose(); } catch { } }
            try { wake.Release(); } catch (ObjectDisposedException) { }
        };
    }

    public bool Connected { get { lock (gate) return current != null; } }
    // Nulo = não sei (canal fora do ar): quem pergunta usa a reserva.
    public bool? LiveOn { get { lock (gate) return liveOn; } }
    public string? LiveOrigin { get { lock (gate) return liveOrigin; } }

    public void Start() { lock (gate) loop ??= Task.Run(LoopAsync); }

    async Task LoopAsync() {
        var delay = timings.RetryMin;
        var ct = stop.Token;
        while (!ct.IsCancellationRequested) {
            bool talked = false;
            try {
                var key = keys.Current;
                if (key != null) talked = await SessionAsync(key, ct);
            } catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e) { RuntimeDiagnostics.Report("streemu", "canal-falhou", e); }
            delay = talked ? timings.RetryMin : TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, timings.RetryMax.Ticks));
            // Sem chave não há o que conectar: espera mudar (o pareamento acorda) ou o teto.
            try { await wake.WaitAsync(keys.Paired ? delay : timings.RetryMax, ct); } catch (OperationCanceledException) { return; }
        }
    }

    // Verdadeiro se o canal chegou a ficar de pé (a próxima tentativa volta ao tempo curto).
    async Task<bool> SessionAsync(byte[] key, CancellationToken ct) {
        using var pipe = await StreemuPipe.ConnectAsync(pipeName, TimeSpan.FromMilliseconds(300), ct);
        if (pipe == null) return false;
        var reader = new StreemuLineReader(pipe);
        string? first;
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct)) {
            limit.CancelAfter(timings.ChallengeWait);
            try { first = await reader.ReadAsync(limit.Token); } catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; } catch (IOException) { return false; }
        }
        if (StreemuPipe.ParseChallenge(first) is not { } challenge) return false;
        if (!challenge.Paired) {
            // O Streemu não reconhece esta chave: foi desconectado por lá enquanto o launcher estava fora, ou o exe mudou de lugar.
            if (keys.Revoke(key)) trace("o Streemu não reconhece mais o pareamento: chave local apagada");
            return false;
        }
        var session = new Session(pipe, new StreemuChannel(key, challenge.Challenge));
        lock (gate) current = session;
        trace("canal conectado");
        Changed?.Invoke();
        _ = RefreshStateAsync(session);
        try { await ReadLoopAsync(session, key, reader, ct); }
        finally {
            lock (gate) { if (current == session) current = null; liveOn = null; liveOrigin = null; session.Pending?.Reply.TrySetResult(StreemuResult.Failure(StreemuMessages.Closed)); }
            trace("canal fechado");
            Changed?.Invoke();
        }
        return true;
    }

    async Task ReadLoopAsync(Session session, byte[] key, StreemuLineReader reader, CancellationToken ct) {
        int bad = 0;
        while (!ct.IsCancellationRequested) {
            string? line;
            try { line = await reader.ReadAsync(ct); } catch (IOException) { return; } catch (ObjectDisposedException) { return; }
            if (line == null) return;
            var verdict = session.Channel.Verify(line, out var msg);
            if (verdict != StreemuVerdict.Ok) {
                Interlocked.Increment(ref rejected);
                trace("mensagem do Streemu recusada (" + verdict + ")");
                // Erro sem assinatura do Streemu (ele recusou algo nosso): serve só para destravar o pedido em andamento, nunca para decidir estado.
                if (StreemuWire.ReadLine(line) is { } raw && raw["erro"] is JsonValue ev && ev.TryGetValue<string>(out var code) && raw["re"] == null)
                    session.Pending?.Reply.TrySetResult(StreemuResult.Failure(code, raw["mensagem"] is JsonValue mv && mv.TryGetValue<string>(out var reason) ? reason : null));
                if (++bad >= 3) return;
                continue;
            }
            bad = 0;
            if (msg!["aviso"] is JsonValue av && av.TryGetValue<string>(out var notice)) { if (!HandleNotice(notice, msg, key)) return; continue; }
            if (msg["re"] is JsonValue rv && rv.TryGetValue<string>(out var re) && session.Pending is { } pending && pending.Id == re) {
                var ok = msg["ok"] is JsonValue okv && okv.TryGetValue<bool>(out var accepted) && accepted;
                pending.Reply.TrySetResult(ok ? StreemuResult.Success(msg)
                    : StreemuResult.Failure(msg["erro"] is JsonValue c && c.TryGetValue<string>(out var err) ? err : "falhou", msg["mensagem"] is JsonValue m && m.TryGetValue<string>(out var text) ? text : null));
            }
        }
    }

    // Falso = encerrar a conexão.
    bool HandleNotice(string notice, JsonObject msg, byte[] key) {
        switch (notice) {
            case "live-comecou": SetLive(true, msg["origem"] is JsonValue o && o.TryGetValue<string>(out var origin) ? origin : "streemu"); return true;
            case "live-terminou": SetLive(false, null); return true;
            case "desconectado":
                if (keys.Revoke(key)) trace("o Streemu desconectou o launcher: chave local apagada");
                return false;
            default: return true; // aviso que esta versão não conhece: ignorado
        }
    }

    void SetLive(bool on, string? origin) {
        lock (gate) { liveNotices++; if (liveOn == on && liveOrigin == origin) return; liveOn = on; liveOrigin = origin; }
        Changed?.Invoke();
    }

    // Só vale na mesma conexão e se nenhum aviso de live chegou depois do pedido.
    async Task RefreshStateAsync(Session session) {
        long seen; lock (gate) { if (current != session) return; seen = liveNotices; }
        var r = await RequestAsync(new JsonObject { ["cmd"] = "estado" }, stop.Token);
        if (!r.Ok || r.Data == null) return;
        bool on = r.Data["estado"] is JsonValue v && v.TryGetValue<string>(out var s) && s == "ao-vivo";
        var from = on && r.Data["origem"] is JsonValue o && o.TryGetValue<string>(out var origin) ? origin : null;
        lock (gate) {
            if (current != session || liveNotices != seen || liveOn == on && liveOrigin == from) return;
            liveOn = on; liveOrigin = from;
        }
        Changed?.Invoke();
    }

    // Um pedido de cada vez (a resposta traz "re" com o id; erro sem assinatura destrava o pedido em andamento).
    public async Task<StreemuResult> RequestAsync(JsonObject fields, CancellationToken ct) {
        try { await sendLock.WaitAsync(ct); } catch (OperationCanceledException) { return StreemuResult.Failure(StreemuMessages.Cancelled); }
        try {
            Session? session; lock (gate) session = current;
            if (session == null) return StreemuResult.Failure(StreemuMessages.NotConnected);
            var id = StreemuWire.NewMessageId();
            var request = (JsonObject)fields.DeepClone(); request["id"] = id;
            var line = session.Channel.Build(request);
            if (line == null) return StreemuResult.Failure(StreemuMessages.Unreadable);
            var reply = new TaskCompletionSource<StreemuResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (gate) session.Pending = (id, reply);
            try {
                await StreemuPipe.WriteLineAsync(session.Pipe, line, ct);
                return await reply.Task.WaitAsync(timings.CommandWait, ct);
            } catch (TimeoutException) { return StreemuResult.Failure(StreemuMessages.Timeout); }
            catch (OperationCanceledException) { return StreemuResult.Failure(StreemuMessages.Cancelled); }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { return StreemuResult.Failure(StreemuMessages.Closed); }
            finally { lock (gate) session.Pending = null; }
        } finally { sendLock.Release(); }
    }

    public async Task<StreemuResult> CapabilitiesAsync(CancellationToken ct) => await RequestAsync(new JsonObject { ["cmd"] = "capacidades" }, ct);

    // Espera o estado "sem live" (aviso live-terminou, ou o canal cair). Verdadeiro se a live acabou.
    public async Task<bool> WaitLiveEndedAsync(TimeSpan wait, CancellationToken ct) {
        var until = DateTime.UtcNow + wait;
        var gone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check() { if (LiveOn != true) gone.TrySetResult(); }
        Changed += Check;
        try {
            Check();
            await gone.Task.WaitAsync(wait, ct);
            return true;
        } catch (TimeoutException) { return false; }
        finally { Changed -= Check; }
    }

    public void Dispose() {
        stop.Cancel();
        Session? session; lock (gate) session = current;
        try { session?.Pipe.Dispose(); } catch { }
    }
}
