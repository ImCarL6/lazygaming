using System.Net;
using System.Text.Json;

namespace StreemuPlay;

// Teste com volta automática (plano do controle, 3.6): trocar o tipo de controle ou confirmar/voltar pode cortar o próprio controle
// de quem está mudando. O servidor aplica a mudança, guarda a configuração anterior e, se ninguém confirmar em Seconds segundos,
// desfaz sozinho. Um temporizador só na página não bastaria: ela pode travar, e o app pode fechar durante o teste (por isso o
// pendente também vai para o disco e a volta é feita na abertura seguinte).
public sealed record PcSettingsTrialState(string Id, string Kind, DateTimeOffset ExpiresAt, int RevisionAfter, PcPreferences Previous);

// Enquanto um teste está pendente, mudar os campos dele por outro caminho (Central web, app antigo da TV) é recusado com 409.
public sealed class TrialInProgressException(string message) : InvalidOperationException(message) { public const string Code = "trial-pending"; }

public sealed class PcSettingsTrial : IDisposable
{
    public const int DefaultSeconds = 15;
    // O teste só mexe no que pode cortar o controle; qualquer outro campo no pedido é recusado. São também os únicos campos que a volta
    // restaura (sempre, a partir do anterior), e os que o pc-settings não pode mudar durante o teste.
    public static readonly string[] Allowed = ["ControllerSource", "ConfirmBackOverride", "Controller"];
    static readonly string[] Kinds = ["controller", "swap"];
    readonly PcPreferenceStore store;
    readonly string file;
    readonly Func<DateTimeOffset> clock;
    readonly int seconds;
    readonly Func<string?> blocked;
    readonly object gate = new();
    System.Threading.Timer? timer;
    PcSettingsTrialState? pending;
    bool disposed;

    // blocked: motivo que impede o teste agora (ex.: sessão de jogo ativa), ou nulo.
    public PcSettingsTrial(PcPreferenceStore store, string directory, Func<string?>? blocked = null, int seconds = DefaultSeconds, Func<DateTimeOffset>? clock = null)
    {
        this.store = store; file = Path.Combine(directory, "pc-settings-trial.json");
        this.blocked = blocked ?? (() => null); this.seconds = seconds; this.clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    // Só para teste: roda no começo de cada volta (permite simular uma falha inesperada no temporizador).
    public Action<string>? BeforeRevert { get; set; }

    public object Status { get { lock (gate) return StatusCore(); } }
    object StatusCore() => pending == null ? new { pending = (object?)null, seconds }
        : new { pending = new { id = pending.Id, kind = pending.Kind, secondsLeft = Math.Max(0, (int)Math.Ceiling((pending.ExpiresAt - clock()).TotalSeconds)) }, seconds };

    // Na abertura do app: um teste que ficou no disco é desfeito agora (o app fechou antes da confirmação).
    public void Recover()
    {
        lock (gate) {
            // O app tem que abrir sempre: arquivo ausente, ilegível, incompleto ou qualquer outro erro só descarta o pendente.
            try {
                if (!File.Exists(file)) { Forget(); return; }
                var left = JsonSerializer.Deserialize<PcSettingsTrialState>(File.ReadAllText(file), LibraryJson.Options);
                if (!Valid(left)) { RuntimeDiagnostics.Report("preferences", "trial-recover-invalid"); Forget(); return; }
                pending = left; RevertCore("recovered");
            } catch (Exception e) {
                RuntimeDiagnostics.Report("preferences", "trial-recover-failed", e);
                try { Forget(); } catch (Exception) { }
            }
        }
    }

    static bool Valid(PcSettingsTrialState? state)
    {
        if (state == null || string.IsNullOrEmpty(state.Id) || Array.IndexOf(Kinds, state.Kind) < 0 || state.RevisionAfter < 0 || state.Previous == null) return false;
        try { state.Previous.Validate(); return true; } catch (InvalidOperationException) { return false; }
    }

    // Caminho do pc-settings (Central web, app antigo da TV) durante um teste: confere a revisão e recusa mudar os campos do teste;
    // os outros campos passam, para não quebrar quem não conhece o teste. Sob o mesmo trinco do teste: ele não começa no meio.
    public PcPreferences UpdateFromHub(string body)
    {
        lock (gate) {
            if (pending != null && clock() >= pending.ExpiresAt) RevertCore("expired");
            return store.Update(c => {
                PcPreferenceMerge.RequireFresh(c, body);
                if (pending != null && PcPreferenceMerge.ChangesFields(c, body, Allowed))
                    throw new TrialInProgressException("Há um teste de controle em andamento. Confirme ou espere voltar antes de mudar o tipo de controle ou confirmar/voltar.");
                return PcPreferenceMerge.Apply(c, body);
            });
        }
    }

    // Aplica a mudança do corpo (mesmo formato de pc-settings, com `revision`) e abre o teste. Devolve o estado e as preferências novas.
    public (object Status, PcPreferences Preferences) Start(string kind, string body)
    {
        if (Array.IndexOf(Kinds, kind) < 0) throw new InvalidOperationException("Teste desconhecido.");
        if (blocked() is { } reason) throw new InvalidOperationException(reason);
        using (var doc = JsonDocument.Parse(body)) {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("Configuração inválida.");
            var hasRevision = false;
            foreach (var property in doc.RootElement.EnumerateObject()) {
                if (property.Name.Equals("revision", StringComparison.OrdinalIgnoreCase)) { hasRevision = true; continue; }
                if (property.Name == "kind") continue;
                if (!Allowed.Contains(property.Name, StringComparer.OrdinalIgnoreCase)) throw new InvalidOperationException("Este teste só muda o controle.");
            }
            // Rota nova, só a tela nova a chama e ela sempre lê a revisão antes: sem ela, o pedido não vem de uma leitura conferida.
            if (!hasRevision) throw new InvalidOperationException("O pedido veio sem a revisão das configurações. Atualize a tela e tente de novo.");
        }
        lock (gate) {
            if (disposed) throw new InvalidOperationException("O app está encerrando.");
            if (pending != null && clock() >= pending.ExpiresAt) RevertCore("expired");
            if (pending != null) throw new InvalidOperationException("Já existe um teste em andamento. Confirme ou espere voltar.");
            var previous = store.Current;
            var after = store.Update(c => {
                PcPreferenceMerge.RequireFresh(c, body);
                var next = PcPreferenceMerge.Apply(c, body);
                if (!PcPreferenceMerge.EditableChanged(c, next)) throw new InvalidOperationException("Nada mudou para testar.");
                return next;
            });
            var state = new PcSettingsTrialState(Guid.NewGuid().ToString("N"), kind, clock().AddSeconds(seconds), after.Revision, previous);
            try { LibraryJson.Write(file, state); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                // Sem o registro em disco a volta depois de um fechamento não seria garantida: desfaz já e recusa.
                pending = state; RevertCore("not-persisted");
                throw new InvalidOperationException("Não foi possível guardar o teste. Nada foi alterado.", e);
            }
            pending = state; Arm(seconds * 1000 + 250);
            return (StatusCore(), after);
        }
    }

    // O usuário confirmou com o controle novo: a mudança fica.
    public PcPreferences Confirm(string id)
    {
        lock (gate) {
            if (pending == null || pending.Id != id) throw new InvalidOperationException("Este teste já terminou. A configuração anterior foi restaurada.");
            if (clock() >= pending.ExpiresAt) { RevertCore("expired"); throw new InvalidOperationException("O tempo acabou e a configuração anterior foi restaurada."); }
            Forget(); return store.Current;
        }
    }

    // Voltar (ou cancelar) o teste. Sem teste pendente é um não-fazer: a volta automática pode ter passado na frente.
    public PcPreferences Revert(string id)
    {
        lock (gate) {
            if (pending == null) return store.Current;
            if (pending.Id != id) throw new InvalidOperationException("Este teste já terminou.");
            // Nunca diz que voltou sem ter voltado: se a gravação falhou, o teste continua pendente e o servidor tenta de novo sozinho.
            if (!RevertCore("user")) throw new InvalidOperationException("Não foi possível voltar a configuração agora. O Streemu Play tenta de novo sozinho em instantes; se o controle não responder, reinicie o app.");
            return store.Current;
        }
    }

    void Arm(int milliseconds)
    {
        timer?.Dispose();
        var id = pending!.Id;
        // Thread do pool: uma exceção solta aqui derrubaria o processo inteiro.
        timer = new System.Threading.Timer(_ => {
            try { lock (gate) { if (pending?.Id == id && !disposed) RevertCore("timeout"); } }
            catch (Exception e) {
                RuntimeDiagnostics.Report("preferences", "trial-timer-failed", e);
                try { lock (gate) { if (pending?.Id == id) Forget(); } } catch (Exception) { }
            }
        }, null, milliseconds, Timeout.Infinite);
    }

    void Forget()
    {
        timer?.Dispose(); timer = null; pending = null;
        try { if (File.Exists(file)) File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // Restaura SEMPRE os campos do teste a partir do anterior e deixa os outros como estão (outra tela pode ter mudado o resto durante
    // os 15 s). Antes só desfazia se a revisão não tivesse mudado: qualquer gravação de outro campo deixava a troca valendo sem confirmação.
    // Verdadeiro = voltou e o pendente foi encerrado. Falso = não voltou (E/S: o pendente fica e tenta de novo; outro erro: é descartado).
    bool RevertCore(string why)
    {
        var state = pending!;
        try {
            BeforeRevert?.Invoke(why);
            store.Update(c => PcPreferenceMerge.RestoreFields(c, state.Previous, Allowed));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            // As preferências estão em uso: o pendente fica no disco e a volta é tentada de novo em instantes.
            RuntimeDiagnostics.Report("preferences", "trial-revert-retry", e, new { why });
            if (!disposed) Arm(3000);
            return false;
        } catch (Exception e) {
            RuntimeDiagnostics.Report("preferences", "trial-revert-failed", e, new { why });
            Forget();
            return false;
        }
        RuntimeDiagnostics.Report("preferences", "trial-reverted", detail: new { why, kind = state.Kind });
        Forget();
        return true;
    }

    public void Dispose() { lock (gate) { disposed = true; timer?.Dispose(); timer = null; } }
}

// Rotas fora de /api/hub, como as de arquivos: lá a sessão da Central web também entra, e aqui só vale o launcher do PC.
public static class PcSettingsTrialRoutes
{
    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    const int MaxBody = 8192;

    static string Text(string body, string name)
    {
        if (body.Length > MaxBody) throw new InvalidOperationException("Pedido grande demais.");
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(v.GetString()))
            throw new InvalidOperationException("Pedido inválido.");
        return v.GetString()!;
    }

    public static void Map(WebApplication app, PcSettingsTrial trial, Func<HttpContext, bool> desktopSession, int port)
    {
        async Task<IResult> Guard(HttpContext ctx, Func<Task<IResult>> action)
        {
            if (!FileBrowserRoutes.Allowed(ctx.Connection.RemoteIpAddress, ctx.Request.Host.Host, ctx.Request.Method, ctx.Request.Headers.Origin.ToString(), port, desktopSession(ctx)))
                return Results.Json(new { error = "Acesso negado." }, Web, statusCode: 403);
            return await action();
        }
        // No app, o middleware já leu o corpo (Items["body"]); fora dele (teste das rotas isoladas) lê aqui, com o mesmo limite.
        async Task<string> BodyOf(HttpContext ctx)
        {
            var text = ctx.Items["body"] as string;
            if (text == null) { using var reader = new StreamReader(ctx.Request.Body); var buffer = new char[MaxBody + 1]; text = new string(buffer, 0, await reader.ReadBlockAsync(buffer, 0, buffer.Length)); }
            if (text.Length > MaxBody) throw new InvalidOperationException("Pedido grande demais.");
            return text;
        }
        // { return ...; } de propósito, como nas rotas de arquivos: com "=> Guard(...)" o C# escolhe RequestDelegate e responde 200 vazio.
        app.MapGet("/api/pc-settings/trial", async (HttpContext ctx) => { return await Guard(ctx, () => Task.FromResult(Results.Json(trial.Status, Web))); });
        app.MapPost("/api/pc-settings/trial", async (HttpContext ctx) => { return await Guard(ctx, async () => {
            var body = await BodyOf(ctx); var kind = Text(body, "kind");
            var (status, preferences) = trial.Start(kind, body);
            return Results.Json(new { trial = status, preferences }, Web);
        }); });
        app.MapPost("/api/pc-settings/trial/confirm", async (HttpContext ctx) => { return await Guard(ctx, async () => Results.Json(new { preferences = trial.Confirm(Text(await BodyOf(ctx), "id")) }, Web)); });
        app.MapPost("/api/pc-settings/trial/revert", async (HttpContext ctx) => { return await Guard(ctx, async () => Results.Json(new { preferences = trial.Revert(Text(await BodyOf(ctx), "id")) }, Web)); });
    }
}
