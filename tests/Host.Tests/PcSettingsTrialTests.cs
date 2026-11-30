using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using StreemuPlay;

// Fase 4 do controle: revisão de /api/hub/pc-settings e teste com volta automática (tipo de controle e confirmar/voltar).
// Nada aqui abre janela nem toca fora de uma pasta temporária.
static class PcSettingsTrialTests
{
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    static bool Throws<T>(Action action) where T : Exception { try { action(); return false; } catch (T) { return true; } }

    public static async Task Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "sp-trial-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try { Revision(root); Trial(root); await Timeout(root); Restart(root); await Routes(root); }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        Console.WriteLine("PASS: pc-settings recusa revisão velha (e aceita pedido sem revisão); o teste de controle é confirmado, desfeito, expira sozinho e volta depois de um fechamento; as rotas só atendem a janela do PC.");
    }

    static string Dir(string root, string name) { var d = Path.Combine(root, name); Directory.CreateDirectory(d); return d; }
    static string Body(object value) => JsonSerializer.Serialize(value);

    static void Revision(string root)
    {
        var dir = Dir(root, "revision"); var store = new PcPreferenceStore(dir);
        Check(store.Current.Revision == 0, "sem arquivo a revisão é 0");
        store.Update(c => c with { RestoreTvState = !c.RestoreTvState });
        Check(store.Current.Revision == 1, "mudar um campo editável avança a revisão");
        store.Update(c => c with { AutoUpdate = !c.AutoUpdate, TvSetupResume = true });
        Check(store.Current.Revision == 1, "campo com endpoint próprio (AutoUpdate, TvSetupResume) não derruba a tela aberta");
        store.Update(c => c with { RestoreTvState = c.RestoreTvState });
        Check(store.Current.Revision == 1, "gravar o mesmo valor não avança");
        store.Update(c => c with { Revision = 99 });
        Check(store.Current.Revision == 1, "ninguém escolhe a revisão: ela é do registro");
        Check(JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "pc-settings.json"))).RootElement.TryGetProperty("Revision", out var onDisk) && onDisk.GetInt32() == 1, "revisão gravada no arquivo");
        Check(new PcPreferenceStore(dir).Current.Revision == 1, "a revisão volta do arquivo");

        // Pedido com a revisão lida passa; com uma velha, é recusado com o código e não muda nada; sem revisão (app antigo da TV) vale como antes.
        var current = store.Current;
        PcPreferenceMerge.RequireFresh(current, Body(new { revision = 1, restoreTvState = true }));
        PcPreferenceMerge.RequireFresh(current, Body(new { restoreTvState = true }));
        var refused = false;
        try { PcPreferenceMerge.RequireFresh(current, Body(new { revision = 0, restoreTvState = true })); } catch (StaleRevisionException e) { refused = e.Message.Contains("Nada foi alterado"); }
        Check(refused, "revisão velha recusada pelo motivo");
        Check(RequestErrors.Map(new StaleRevisionException("x"), true, true)?.Status == 409 && RequestErrors.Code(new StaleRevisionException("x")) == "stale-revision", "a rota responde 409 com o código");
        Check(Throws<InvalidOperationException>(() => PcPreferenceMerge.RequireFresh(current, "{\"revision\":\"1\"}")), "revisão que não é número é recusada");
        // O objeto inteiro que a tela devolve (com a revisão) continua sendo entendido pelo Apply.
        var whole = JsonSerializer.Serialize(current, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Check(PcPreferenceMerge.Apply(current, whole).Revision == current.Revision, "Apply ignora a revisão do corpo");
        // Arquivo antigo, sem o campo: vale 0.
        var old = Dir(root, "old"); File.WriteAllText(Path.Combine(old, "pc-settings.json"), "{\"RestoreTvState\":true}");
        Check(new PcPreferenceStore(old).Current is { Revision: 0, RestoreTvState: true }, "arquivo sem revisão vale 0");
    }

    static PcSettingsTrial Make(PcPreferenceStore store, string dir, Func<string?>? blocked = null, int seconds = 15, Func<DateTimeOffset>? clock = null) => new(store, dir, blocked, seconds, clock);
    static string IdOf(object status) => JsonDocument.Parse(JsonSerializer.Serialize(status)).RootElement.GetProperty("pending").GetProperty("id").GetString()!;

    static void Trial(string root)
    {
        var dir = Dir(root, "trial"); var store = new PcPreferenceStore(dir); var now = DateTimeOffset.UtcNow;
        using var trial = Make(store, dir, clock: () => now);
        var start = store.Current;

        // Confirmar: a mudança fica e o pendente some.
        var (status, after) = trial.Start("controller", Body(new { kind = "controller", revision = start.Revision, controllerSource = "xinput" }));
        Check(after.ControllerSource == "xinput" && store.Current.ControllerSource == "xinput" && File.Exists(Path.Combine(dir, "pc-settings-trial.json")), "o teste aplica e guarda o pendente");
        Check(after.Revision == start.Revision + 1, "o teste avança a revisão");
        var id = IdOf(status);
        Check(Throws<InvalidOperationException>(() => trial.Start("swap", Body(new { kind = "swap", confirmBackOverride = true }))), "um teste por vez");
        trial.Confirm(id);
        Check(store.Current.ControllerSource == "xinput" && !File.Exists(Path.Combine(dir, "pc-settings-trial.json")), "confirmar mantém a mudança e apaga o pendente");
        Check(Throws<InvalidOperationException>(() => trial.Confirm(id)), "confirmar duas vezes é recusado");

        // Voltar: restaura exatamente os campos de antes, inclusive o que estava nulo.
        var before = store.Current;
        var (s2, _) = trial.Start("swap", Body(new { kind = "swap", revision = before.Revision, confirmBackOverride = true }));
        Check(store.Current.ConfirmBackOverride == true, "troca aplicada");
        trial.Revert(IdOf(s2));
        Check(store.Current.ConfirmBackOverride == before.ConfirmBackOverride && store.Current.ControllerSource == before.ControllerSource && !File.Exists(Path.Combine(dir, "pc-settings-trial.json")), "voltar restaura o anterior");
        Check(trial.Revert("qualquer") is { } && ((JsonElement)JsonSerializer.SerializeToElement(trial.Status)).GetProperty("pending").ValueKind == JsonValueKind.Null, "voltar sem teste pendente não faz nada e não falha");

        // Prazo: confirmar depois dos 15 s é recusado e já desfaz, mesmo que o temporizador ainda não tenha disparado.
        var (s3, _) = trial.Start("controller", Body(new { kind = "controller", controllerSource = "switch-pro" }));
        now = now.AddSeconds(16);
        Check(Throws<InvalidOperationException>(() => trial.Confirm(IdOf(s3))), "confirmar fora do prazo é recusado");
        Check(store.Current.ControllerSource == before.ControllerSource, "fora do prazo, o anterior é restaurado");

        // Recusas.
        Check(Throws<InvalidOperationException>(() => trial.Start("controller", Body(new { kind = "controller", restoreTvState = true }))), "o teste só mexe no controle");
        Check(Throws<InvalidOperationException>(() => trial.Start("controller", Body(new { kind = "controller", controllerSource = store.Current.ControllerSource }))), "sem mudança não há o que testar");
        Check(Throws<InvalidOperationException>(() => trial.Start("outro", Body(new { kind = "outro", controllerSource = "xinput" }))), "teste desconhecido");
        Check(Throws<InvalidOperationException>(() => trial.Start("controller", Body(new { kind = "controller", controllerSource = "joystick" }))), "tipo inválido recusado e nada é gravado");
        Check(store.Current.ControllerSource == before.ControllerSource && !File.Exists(Path.Combine(dir, "pc-settings-trial.json")), "recusa não altera nada");
        Check(Throws<StaleRevisionException>(() => trial.Start("controller", Body(new { kind = "controller", revision = store.Current.Revision - 1, controllerSource = "xinput" }))), "revisão velha no início do teste");
        using var busy = Make(store, dir, () => "Encerre a sessão antes de alterar a configuração do PC.", clock: () => now);
        Check(Throws<InvalidOperationException>(() => busy.Start("controller", Body(new { kind = "controller", controllerSource = "xinput" }))), "sessão de jogo ativa recusa o teste");

        // Outra tela mexeu nos campos depois do início: a volta automática não apaga a mudança dela.
        var (s4, _) = trial.Start("controller", Body(new { kind = "controller", controllerSource = "dualsense" }));
        store.Update(c => c with { RestoreTvState = !c.RestoreTvState }); var theirs = store.Current.RestoreTvState;
        trial.Revert(IdOf(s4));
        Check(store.Current.RestoreTvState == theirs && store.Current.ControllerSource == "dualsense" && !File.Exists(Path.Combine(dir, "pc-settings-trial.json")), "mudança de outra tela não é desfeita; o teste só encerra");
    }

    static async Task Timeout(string root)
    {
        var dir = Dir(root, "timeout"); var store = new PcPreferenceStore(dir);
        using var trial = Make(store, dir, seconds: 1);
        var before = store.Current;
        trial.Start("controller", Body(new { kind = "controller", controllerSource = "xinput" }));
        Check(store.Current.ControllerSource == "xinput", "aplicado durante o teste");
        for (var i = 0; i < 40 && store.Current.ControllerSource != before.ControllerSource; i++) await Task.Delay(100);
        Check(store.Current.ControllerSource == before.ControllerSource, "sem resposta, o servidor desfaz sozinho");
        Check(!File.Exists(Path.Combine(dir, "pc-settings-trial.json")), "e apaga o pendente");
        Check(JsonSerializer.SerializeToElement(trial.Status).GetProperty("pending").ValueKind == JsonValueKind.Null, "o estado não mostra mais teste");
    }

    static void Restart(string root)
    {
        var dir = Dir(root, "restart"); var store = new PcPreferenceStore(dir);
        var before = store.Current;
        var trial = Make(store, dir);
        trial.Start("swap", Body(new { kind = "swap", confirmBackOverride = true }));
        Check(store.Current.ConfirmBackOverride == true, "aplicado");
        // O app fecha no meio do teste: nada confirma nem desfaz. Na abertura seguinte o pendente é desfeito.
        var reopened = new PcPreferenceStore(dir);
        Check(reopened.Current.ConfirmBackOverride == true, "o app reaberto ainda vê a troca aplicada, até recuperar");
        using var next = Make(reopened, dir); next.Recover();
        Check(reopened.Current.ConfirmBackOverride == before.ConfirmBackOverride && !File.Exists(Path.Combine(dir, "pc-settings-trial.json")), "reabrir desfaz o teste que ficou pendente");
        Check(new PcPreferenceStore(dir).Current.ConfirmBackOverride == before.ConfirmBackOverride, "e o que está no disco também voltou");
        trial.Dispose();
        // Pendente ilegível: some, sem derrubar a abertura.
        File.WriteAllText(Path.Combine(dir, "pc-settings-trial.json"), "{ lixo");
        next.Recover(); Check(!File.Exists(Path.Combine(dir, "pc-settings-trial.json")), "pendente ilegível é descartado");
    }

    static async Task Routes(string root)
    {
        var dir = Dir(root, "routes"); var store = new PcPreferenceStore(dir); using var trial = Make(store, dir);
        var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start(); var port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
        var builder = WebApplication.CreateSlimBuilder(); builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:" + port);
        var app = builder.Build();
        // Mesmo papel do middleware do host: exceção do pedido vira JSON com status e código.
        app.Use(async (ctx, next) => {
            try { await next(); }
            catch (Exception e) when (RequestErrors.Map(e, false, true) is { } mapped) {
                ctx.Response.StatusCode = mapped.Status; await ctx.Response.WriteAsJsonAsync(new { error = mapped.Message, code = RequestErrors.Code(e) });
            }
        });
        PcSettingsTrialRoutes.Map(app, trial, ctx => ctx.Request.Cookies["sp-desktop"] == "janela", port);
        await app.StartAsync();
        try {
            using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + port), Timeout = TimeSpan.FromSeconds(20) };
            var origin = "http://127.0.0.1:" + port;
            async Task<(int Status, string Body)> Send(HttpMethod method, string path, string? body = null, bool cookie = true, string? from = null, string? host = null)
            {
                using var request = new HttpRequestMessage(method, path);
                if (cookie) request.Headers.Add("Cookie", "sp-desktop=janela");
                if (from != null) request.Headers.Add("Origin", from);
                if (host != null) request.Headers.Host = host;
                if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using var response = await http.SendAsync(request);
                return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
            }
            var start = Body(new { kind = "controller", revision = store.Current.Revision, controllerSource = "xinput" });
            Check((await Send(HttpMethod.Get, "/api/pc-settings/trial", cookie: false)).Status == 403, "estado sem cookie da janela: 403");
            Check((await Send(HttpMethod.Get, "/api/pc-settings/trial", host: "evil.example")).Status == 403, "host estranho: 403");
            Check((await Send(HttpMethod.Post, "/api/pc-settings/trial", start, from: origin, cookie: false)).Status == 403, "iniciar sem cookie: 403");
            Check((await Send(HttpMethod.Post, "/api/pc-settings/trial", start)).Status == 403, "iniciar sem Origin: 403");
            Check((await Send(HttpMethod.Post, "/api/pc-settings/trial", start, from: "http://evil.example")).Status == 403, "iniciar com outra origem: 403");
            Check((await Send(HttpMethod.Post, "/api/pc-settings/trial/confirm", Body(new { id = "x" }), cookie: false, from: origin)).Status == 403, "confirmar sem cookie: 403");
            Check((await Send(HttpMethod.Post, "/api/pc-settings/trial/revert", Body(new { id = "x" }))).Status == 403, "voltar sem Origin: 403");
            Check(store.Current.ControllerSource == "auto", "as recusas não aplicaram nada");

            var idle = await Send(HttpMethod.Get, "/api/pc-settings/trial");
            Check(idle.Status == 200 && idle.Body.Contains("\"pending\":null"), "sem teste: " + idle.Body);
            var begun = await Send(HttpMethod.Post, "/api/pc-settings/trial", start, from: origin);
            Check(begun.Status == 200 && begun.Body.Contains("\"secondsLeft\"") && store.Current.ControllerSource == "xinput", "iniciar pela rota: " + begun.Status + " " + begun.Body);
            var id = JsonDocument.Parse(begun.Body).RootElement.GetProperty("trial").GetProperty("pending").GetProperty("id").GetString()!;
            var again = await Send(HttpMethod.Post, "/api/pc-settings/trial", start, from: origin);
            Check(again.Status == 409, "segundo teste: 409 " + again.Status);
            Check((await Send(HttpMethod.Post, "/api/pc-settings/trial/confirm", Body(new { id = "errado" }), from: origin)).Status == 409, "id errado: 409");
            Check((await Send(HttpMethod.Post, "/api/pc-settings/trial/confirm", "{}", from: origin)).Status == 409, "sem id: 409");
            var back = await Send(HttpMethod.Post, "/api/pc-settings/trial/revert", Body(new { id }), from: origin);
            Check(back.Status == 200 && store.Current.ControllerSource == "auto", "voltar pela rota: " + back.Status);
            var stale = await Send(HttpMethod.Post, "/api/pc-settings/trial", Body(new { kind = "controller", revision = 0, controllerSource = "xinput" }), from: origin);
            Check(stale.Status == 409 && stale.Body.Contains("\"code\":\"stale-revision\""), "revisão velha pela rota: " + stale.Status + " " + stale.Body);
            Check((await Send(HttpMethod.Post, "/api/pc-settings/trial", "{ não é json", from: origin)).Status == 400, "JSON inválido: 400");
            Check((await Send(HttpMethod.Post, "/api/pc-settings/trial", Body(new { kind = "controller", pad = new string('x', 9000) }), from: origin)).Status == 409, "corpo grande demais é recusado");
            var ok = Body(new { kind = "swap", revision = store.Current.Revision, confirmBackOverride = true });
            var two = await Send(HttpMethod.Post, "/api/pc-settings/trial", ok, from: origin);
            var id2 = JsonDocument.Parse(two.Body).RootElement.GetProperty("trial").GetProperty("pending").GetProperty("id").GetString()!;
            Check((await Send(HttpMethod.Post, "/api/pc-settings/trial/confirm", Body(new { id = id2 }), from: origin)).Status == 200 && store.Current.ConfirmBackOverride == true, "confirmar pela rota mantém a troca");
        } finally { await app.StopAsync(); }
    }
}
