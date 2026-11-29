using System.Text.Json;
using StreemuPlay;

// P5: a lógica por trás dos endpoints /api/streemu/* (StreemuCast) e o pid vindo da sessão de jogo (GameService.RunningPid).
static class StreemuCastTests
{
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }

    sealed class FakeBridge : IStreemuBridge
    {
        public bool Instalado { get; set; } = true;
        public bool Aberto { get; set; }
        public EstadoLive EstadoLive => !Aberto ? EstadoLive.Fechado : OrigemLive != null ? EstadoLive.NoAr : EstadoLive.SemLive;
        public event Action<EstadoLive>? LiveMudou { add { } remove { } }
        public List<string> Opened = [];
        public Action<string>? OnOpen;
        public void Abrir(string uri) { Opened.Add(uri); OnOpen?.Invoke(uri); }
        public bool Pareado { get; set; } = true;
        public StreemuPairingInfo Pareamento => new(false, null, null);
        public event Action? PareamentoMudou { add { } remove { } }
        public bool IniciarPareamento() => false;
        public void CancelarPareamento() { }
        public void Desconectar() { }
        public bool Conectado { get; set; }
        public string? OrigemLive { get; set; }
        public StreemuResult CapsResult = StreemuResult.Success(new System.Text.Json.Nodes.JsonObject());
        public StreemuResult StartResult = StreemuResult.Success();
        public StreemuResult StopResult = StreemuResult.Success();
        public (int Pid, int Fps, string Sound, string Privacy)? Started; public int? StartedHeight; public int Stops;
        public Task<StreemuResult> Capacidades(CancellationToken ct = default) => Task.FromResult(CapsResult);
        public Task<StreemuResult> Transmitir(int processo, int fps, string som, string privacidade, int? altura = null, CancellationToken ct = default) { Started = (processo, fps, som, privacidade); StartedHeight = altura; return Task.FromResult(StartResult); }
        public Task<StreemuResult> Encerrar(CancellationToken ct = default) { Stops++; return Task.FromResult(StopResult); }
    }

    static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();
    static string S(object state) => JsonSerializer.Serialize(state);

    public static async Task Run() {
        States(); await Transmit(); await Prepare(); await Stop(); await SessionPid();
        Console.WriteLine("PASS: endpoints Streemu da TV (estado, preparar/abrir, transmitir com pid da sessão, encerrar) e pid do jogo.");
    }

    static void States() {
        Check(S(new StreemuCast(null, () => 1).State()) == "{\"disponivel\":false}", "sem ponte (teste automático): indisponível");
        var bridge = new FakeBridge { Pareado = false };
        var cast = new StreemuCast(bridge, () => null);
        var s = JsonDocument.Parse(S(cast.State())).RootElement;
        Check(s.GetProperty("disponivel").GetBoolean() && !s.GetProperty("pareado").GetBoolean() && s.GetProperty("live").GetString() == "nenhuma" && !s.GetProperty("jogo").GetBoolean(), "sem pareamento e sem jogo");
        bridge.Pareado = true; bridge.Aberto = true; bridge.Conectado = true;
        cast = new StreemuCast(bridge, () => 77);
        s = JsonDocument.Parse(S(cast.State())).RootElement;
        Check(s.GetProperty("conectado").GetBoolean() && s.GetProperty("jogo").GetBoolean() && s.GetProperty("live").GetString() == "nenhuma", "pareado, canal de pé e jogo com processo");
        bridge.OrigemLive = "launcher";
        Check(JsonDocument.Parse(S(cast.State())).RootElement.GetProperty("live").GetString() == "launcher", "live do launcher");
        bridge.OrigemLive = "streemu";
        Check(JsonDocument.Parse(S(cast.State())).RootElement.GetProperty("live").GetString() == "streemu", "live do Streemu");
        bridge.OrigemLive = null; bridge.Conectado = false;
        Check(!S(cast.State()).Contains("pid") && !S(cast.State()).Contains("77"), "o estado nunca devolve o pid");
    }

    static async Task Transmit() {
        var bridge = new FakeBridge { Conectado = true, Aberto = true };
        int? pid = 4321;
        var cast = new StreemuCast(bridge, () => pid);
        // O corpo pode até trazer "processo"/"pid": é ignorado, vale o da sessão.
        var ok = await cast.Transmit(Json("{\"fps\":60,\"som\":\"so-app\",\"privacidade\":\"aberta\",\"processo\":1,\"pid\":2}"), default);
        Check(ok.Ok && bridge.Started == (4321, 60, "so-app", "aberta"), "transmitir usa o pid da sessão do launcher, não o da interface");
        Check(bridge.StartedHeight == null, "sem resolução escolhida: fica a do Streemu");
        await cast.Transmit(Json("{\"fps\":60,\"som\":\"pc\",\"privacidade\":\"aberta\",\"altura\":0}"), default);
        Check(bridge.StartedHeight == 0, "Original (0) é uma escolha e vai para o Streemu");
        bridge.Started = null; pid = null;
        var none = await cast.Transmit(Json("{\"fps\":60,\"som\":\"pc\",\"privacidade\":\"aberta\"}"), default);
        Check(none.Ok && bridge.Started == (0, 60, "pc", "aberta"), "sem jogo identificado: pede a tela inteira (processo 0)");
        bridge.Started = null; pid = 5;
        foreach (var bad in new[] { "{}", "{\"fps\":0,\"som\":\"pc\",\"privacidade\":\"aberta\"}", "{\"fps\":30,\"som\":\"\",\"privacidade\":\"aberta\"}", "{\"fps\":30,\"som\":\"pc\"}", "{\"fps\":\"30\",\"som\":\"pc\",\"privacidade\":\"aberta\"}", "{\"fps\":30,\"som\":\"pc\",\"privacidade\":\"aberta\",\"altura\":\"1080\"}", "[]" }) {
            var r = await cast.Transmit(Json(bad), default); Check(!r.Ok && r.Code == "parametro" && bridge.Started == null, "parâmetro inválido recusado: " + bad);
        }
        bridge.OrigemLive = "streemu";
        var already = await cast.Transmit(Json("{\"fps\":30,\"som\":\"pc\",\"privacidade\":\"aberta\"}"), default);
        Check(!already.Ok && already.Code == "ja-ao-vivo" && already.Message!.Contains("Encerre"), "já há live: texto com a próxima ação, sem pedir ao Streemu");
        bridge.OrigemLive = null; bridge.StartResult = StreemuResult.Failure("sem-conta");
        var failed = await cast.Transmit(Json("{\"fps\":30,\"som\":\"pc\",\"privacidade\":\"aberta\"}"), default);
        Check(!failed.Ok && failed.Message == "Entre na sua conta no Streemu e tente de novo.", "erro do Streemu vira texto curto em pt-BR");
        var reply = JsonSerializer.Serialize(StreemuCast.Reply(failed));
        Check(reply.Contains("\"ok\":false") && reply.Contains("sem-conta") && reply.Contains("Entre na sua conta"), "resposta HTTP 200 com ok=false, código e texto");
        // Capacidades vão como o Streemu respondeu; nada de privacidade fixa no launcher.
        bridge.CapsResult = StreemuResult.Success(System.Text.Json.Nodes.JsonNode.Parse("{\"fps\":[30,60],\"som\":[\"pc\"],\"privacidade\":[\"aberta\"],\"ultimo_fps\":60,\"ultimo_som\":\"pc\"}")!.AsObject());
        var caps = JsonSerializer.Serialize(StreemuCast.Reply(await cast.Capabilities(default)));
        Check(caps.Contains("\"privacidade\":[\"aberta\"]") && caps.Contains("\"ultimoFps\":60") && !caps.Contains("privada"), "capacidades repassadas como vieram");
        Check(caps.Contains("\"alturas\":[]"), "Streemu antigo: sem resoluções");
        bridge.CapsResult = StreemuResult.Success(System.Text.Json.Nodes.JsonNode.Parse("{\"fps\":[60],\"alturas\":[720,0],\"ultima_altura\":0}")!.AsObject());
        caps = JsonSerializer.Serialize(StreemuCast.Reply(await cast.Capabilities(default)));
        Check(caps.Contains("\"alturas\":[720,0]") && caps.Contains("\"ultimaAltura\":0"), "resoluções e a última (0 = Original) repassadas");
    }

    static async Task Prepare() {
        // Streemu fechado: abre por streemu:// e espera o canal.
        var bridge = new FakeBridge();
        bridge.OnOpen = uri => { bridge.Aberto = true; _ = Task.Run(async () => { await Task.Delay(300); bridge.Conectado = true; }); };
        var cast = new StreemuCast(bridge, () => 1, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(20));
        Check(cast.Prepare(), "pedido aceito");
        Check(JsonDocument.Parse(S(cast.State())).RootElement.GetProperty("abrindo").GetBoolean(), "enquanto espera: abrindo");
        Check(cast.Prepare() && bridge.Opened.Count <= 1, "segundo pedido não abre de novo");
        await cast.Preparing!;
        var s = JsonDocument.Parse(S(cast.State())).RootElement;
        Check(bridge.Opened.Count == 1 && bridge.Opened[0] == StreemuCast.OpenLink && bridge.Opened[0].StartsWith("streemu://"), "abriu só pelo protocolo");
        Check(!s.GetProperty("abrindo").GetBoolean() && s.GetProperty("conectado").GetBoolean() && s.GetProperty("erroAbrir").ValueKind == JsonValueKind.Null, "canal subiu: sem erro");

        // Streemu já aberto mas sem canal: só espera, não abre outro.
        bridge = new FakeBridge { Aberto = true }; cast = new StreemuCast(bridge, () => 1, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(20));
        _ = Task.Run(async () => { await Task.Delay(200); bridge.Conectado = true; });
        cast.Prepare(); await cast.Preparing!; Check(bridge.Opened.Count == 0, "Streemu aberto: não abre de novo");

        // Não abriu a tempo: "Abra o Streemu no PC".
        bridge = new FakeBridge(); cast = new StreemuCast(bridge, () => 1, TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(20));
        cast.Prepare(); await cast.Preparing!;
        s = JsonDocument.Parse(S(cast.State())).RootElement;
        Check(!s.GetProperty("abrindo").GetBoolean() && s.GetProperty("erroAbrir").GetString() == StreemuCast.OpenFailed && StreemuCast.OpenFailed.Contains("Abra o Streemu no PC"), "sem resposta: Abra o Streemu no PC");

        // Não instalado / não pareado.
        bridge = new FakeBridge { Instalado = false }; cast = new StreemuCast(bridge, () => 1, TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(20));
        cast.Prepare(); await cast.Preparing!;
        Check(bridge.Opened.Count == 0 && JsonDocument.Parse(S(cast.State())).RootElement.GetProperty("erroAbrir").GetString()!.Contains("não instalado"), "sem Streemu instalado: diz isso e não tenta abrir");
        cast = new StreemuCast(new FakeBridge { Pareado = false }, () => 1); Check(!cast.Prepare() && cast.Preparing == null, "sem pareamento não abre o Streemu");
        // Falha ao abrir o link.
        bridge = new FakeBridge { OnOpen = _ => throw new System.ComponentModel.Win32Exception() }; cast = new StreemuCast(bridge, () => 1, TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(20));
        cast.Prepare(); await cast.Preparing!; Check(JsonDocument.Parse(S(cast.State())).RootElement.GetProperty("erroAbrir").GetString()!.Contains("não instalado"), "falha ao abrir o link: texto com a próxima ação");
    }

    static async Task Stop() {
        var bridge = new FakeBridge { Conectado = true, OrigemLive = "launcher" };
        var cast = new StreemuCast(bridge, () => 1);
        Check((await cast.Stop(default)).Ok && bridge.Stops == 1, "encerrar manda parar");
        bridge.StopResult = StreemuResult.Failure("nao-e-do-launcher");
        var r = await cast.Stop(default);
        Check(!r.Ok && r.Message!.Contains("Encerre por lá"), "live do Streemu: texto da ponte");
        var unavailable = await new StreemuCast(null, () => 1).Stop(default);
        Check(!unavailable.Ok, "sem ponte: recusa sem lançar");
    }

    static async Task SessionPid() {
        var folder = Path.Combine(Path.GetTempPath(), "streemuplay-cast-" + Guid.NewGuid().ToString("N"));
        try {
            var library = new GameLibrary(folder, true);
            var game = library.Games[0];
            var platform = new SimulatedGames();
            var service = new GameService(library, platform, new SimulatedEnvironment());
            Check(service.RunningPid() == null, "sem jogo aberto: sem pid");
            platform.Active.Add(new(42, game.ProcessPath));
            Check(service.RunningPid() == 42, "o pid é o do processo que o launcher acompanha");
            platform.Active.Add(new(43, game.ProcessPath));
            Check(service.RunningPid() == null, "duas instâncias: sem pid (não adivinha)");
            platform.Active.Clear(); platform.Active.Add(new(44, Path.Combine(folder, "Outro.exe")));
            Check(service.RunningPid() == null, "processo que não é jogo da biblioteca: sem pid");
        } finally { try { Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
