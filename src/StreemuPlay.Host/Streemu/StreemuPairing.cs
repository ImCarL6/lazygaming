using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

namespace StreemuPlay;

// Prazos da ponte (o teste os encurta).
public sealed class StreemuTimings
{
    // Esperar o pipe aparecer depois de abrir o link (o Streemu pode estar fechado e precisar subir).
    public TimeSpan ConnectWait { get; init; } = TimeSpan.FromSeconds(30);
    // Primeira linha (desafio) depois de conectar.
    public TimeSpan ChallengeWait { get; init; } = TimeSpan.FromSeconds(10);
    // A pessoa tem até 120 s no Streemu (mais 20 s do link): o launcher espera um pouco mais que isso.
    public TimeSpan AnswerWait { get; init; } = TimeSpan.FromSeconds(150);
    // Resposta a um comando com o canal de pé (iniciar espera até 10 s pela janela do jogo).
    public TimeSpan CommandWait { get; init; } = TimeSpan.FromSeconds(20);
    // Reconexão do canal: começa curto e dobra até o teto, sem laço apertado.
    public TimeSpan RetryMin { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan RetryMax { get; init; } = TimeSpan.FromSeconds(10);
}

public static class StreemuPipe
{
    // Conecta ao pipe de controle, tentando de novo até o prazo. Nulo se não apareceu. Não é o pipe da instância única: conectar a este não traz janela nenhuma à frente.
    public static async Task<NamedPipeClientStream?> ConnectAsync(string name, TimeSpan wait, CancellationToken ct) {
        var until = DateTime.UtcNow + wait;
        while (true) {
            var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try {
                var left = until - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) { pipe.Dispose(); return null; }
                await pipe.ConnectAsync((int)Math.Clamp(left.TotalMilliseconds, 50, 1000), ct);
                return pipe;
            } catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) {
                pipe.Dispose();
                if (DateTime.UtcNow >= until) return null;
                await Task.Delay(200, ct);
            } catch { pipe.Dispose(); throw; }
        }
    }

    public static async Task WriteLineAsync(Stream pipe, string line, CancellationToken ct) {
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), ct);
        await pipe.FlushAsync(ct);
    }

    // Primeira linha do Streemu em toda conexão: { v, desafio, pareado }. Nulo se não for isso.
    public static (string Challenge, bool Paired)? ParseChallenge(string? line) {
        var o = StreemuWire.ReadLine(line);
        if (o == null || !(o["v"] is JsonValue vv && vv.TryGetValue<long>(out var v)) || v != StreemuWire.Version) return null;
        if (!(o["desafio"] is JsonValue dv && dv.TryGetValue<string>(out var challenge)) || challenge.Length is 0 or > 200) return null;
        return (challenge, o["pareado"] is JsonValue pv && pv.TryGetValue<bool>(out var paired) && paired);
    }
}

public sealed record StreemuPairingInfo(bool Pairing, string? Code, string? Message);

// Pareamento (spec 039, 4.1): gera pedido e código de 6 dígitos, abre streemu://conectar?v=1&pedido=<id> (só pelo protocolo), conecta ao pipe de controle,
// manda "parear" com o nome do launcher e espera a pessoa decidir no Streemu. Com Permitir, recebe a chave e guarda cifrada.
public sealed class StreemuPairing
{
    readonly string pipeName;
    readonly StreemuKeys keys;
    readonly Action<string> openLink;
    readonly StreemuTimings timings;
    readonly Action<string> trace;
    readonly object gate = new();
    CancellationTokenSource? cancel;
    string? code, message;
    public event Action? Changed;
    public Task? Running { get; private set; }

    public StreemuPairing(string pipeName, StreemuKeys keys, Action<string> openLink, StreemuTimings? timings = null, Action<string>? trace = null) {
        this.pipeName = pipeName; this.keys = keys; this.openLink = openLink; this.timings = timings ?? new();
        this.trace = trace ?? (what => RuntimeDiagnostics.Trace("streemu", "ponte", new { message = what }));
    }

    public StreemuPairingInfo Info { get { lock (gate) return new(cancel != null, code, message); } }

    // Falso se já há um pedido em andamento.
    public bool Begin() {
        CancellationTokenSource source; string request, pairingCode;
        lock (gate) {
            if (cancel != null) return false;
            source = cancel = new(); request = StreemuWire.NewRequest(); pairingCode = code = StreemuWire.NewCode(); message = null;
            Running = Task.Run(() => RunAsync(request, pairingCode, source));
        }
        Changed?.Invoke();
        return true;
    }

    public void Cancel() { lock (gate) cancel?.Cancel(); }

    async Task RunAsync(string request, string pairingCode, CancellationTokenSource source) {
        string? failure = null;
        try { failure = await PairAsync(request, pairingCode, source.Token); }
        catch (OperationCanceledException) { failure = StreemuMessages.For(StreemuMessages.Cancelled); }
        catch (Exception e) { RuntimeDiagnostics.Report("streemu", "pareamento-falhou", e); failure = StreemuMessages.For(StreemuMessages.Closed); }
        lock (gate) { cancel = null; code = null; message = failure; }
        source.Dispose();
        Changed?.Invoke();
    }

    // Devolve a mensagem de falha para a pessoa, ou nulo se deu certo.
    async Task<string?> PairAsync(string request, string pairingCode, CancellationToken ct) {
        trace("pareamento: pedido aberto");
        try { openLink($"streemu://conectar?v=1&pedido={request}"); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or ArgumentException or InvalidOperationException) { return StreemuMessages.For(StreemuMessages.NotInstalled); }
        using var pipe = await StreemuPipe.ConnectAsync(pipeName, timings.ConnectWait, ct);
        if (pipe == null) { trace("pareamento: o canal do Streemu não apareceu"); return "O Streemu não respondeu. Abra o Streemu, confira se ele está atualizado e use Conectar ao Streemu de novo."; }
        var reader = new StreemuLineReader(pipe);
        var first = await ReadAsync(reader, timings.ChallengeWait, ct);
        if (StreemuPipe.ParseChallenge(first.Line) == null) return StreemuMessages.For(first.TimedOut ? StreemuMessages.Timeout : StreemuMessages.Unreadable);
        var ask = new JsonObject { ["v"] = StreemuWire.Version, ["id"] = StreemuWire.NewMessageId(), ["cmd"] = "parear", ["pedido"] = request, ["codigo"] = pairingCode, ["nome"] = StreemuWire.LauncherName };
        await StreemuPipe.WriteLineAsync(pipe, ask.ToJsonString(), ct);
        var answer = await ReadAsync(reader, timings.AnswerWait, ct);
        if (answer.TimedOut) { trace("pareamento: sem resposta da pessoa"); return StreemuMessages.For(StreemuMessages.Timeout); }
        var o = StreemuWire.ReadLine(answer.Line);
        if (answer.Line == null) return StreemuMessages.For(StreemuMessages.Closed);
        if (o == null) return StreemuMessages.For(StreemuMessages.Unreadable);
        if (o["erro"] is JsonValue ev && ev.TryGetValue<string>(out var error)) {
            trace("pareamento: recusado (" + error + ")");
            return StreemuMessages.For(error, o["mensagem"] is JsonValue mv && mv.TryGetValue<string>(out var text) ? text : null);
        }
        byte[] key;
        try { key = Convert.FromBase64String(o["chave"]?.GetValue<string>() ?? ""); } catch (Exception e) when (e is FormatException or InvalidOperationException) { key = []; }
        if (o["ok"] is not JsonValue ok || !ok.TryGetValue<bool>(out var accepted) || !accepted || key.Length != 32) return StreemuMessages.For(StreemuMessages.Unreadable);
        try { keys.Set(key); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) {
            RuntimeDiagnostics.Report("streemu", "chave-nao-gravada", e);
            return "O Windows não guardou a conexão com o Streemu. Tente Conectar ao Streemu de novo.";
        }
        trace("pareamento: concluído");
        return null;
    }

    static async Task<(string? Line, bool TimedOut)> ReadAsync(StreemuLineReader reader, TimeSpan wait, CancellationToken ct) {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(wait);
        try { return (await reader.ReadAsync(limit.Token), false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (null, true); }
        catch (IOException) { return (null, false); }
    }
}
