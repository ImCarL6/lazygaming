using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using StreemuPlay;

// Ponte com o Streemu, P3 (pareamento) e P4 (canal e comandos). O "Streemu" aqui é um servidor falso num pipe de teste
// (nunca o pipe real): nada toca o Streemu instalado, o registro nem janelas. A chave de teste é gerada na hora e fica só em pasta temporária.
static class StreemuPonteTests
{
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }

    static async Task WaitFor(Func<bool> condition, string what, int ms = 4000) {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!condition()) { if (DateTime.UtcNow > until) throw new Exception("tempo esgotado esperando: " + what); await Task.Delay(10); }
    }

    sealed class MemoryStore : IStreemuKeyStore
    {
        public byte[]? Key;
        public byte[]? Read() => Key;
        public void Save(byte[] key) => Key = (byte[])key.Clone();
        public void Delete() => Key = null;
    }

    // Uma conexão aceita pelo servidor falso.
    sealed class Conn(NamedPipeServerStream pipe)
    {
        readonly StreemuLineReader reader = new(pipe);
        public StreemuChannel? Channel;
        public string Challenge = Convert.ToBase64String(Guid.NewGuid().ToByteArray());
        public async Task Send(string line) { await pipe.WriteAsync(Encoding.UTF8.GetBytes(line + "\n")); await pipe.FlushAsync(); }
        public Task Hello(bool paired, byte[]? key = null) {
            if (key != null) Channel = new StreemuChannel(key, Challenge, StreemuRole.Streemu);
            return Send(new JsonObject { ["v"] = 1, ["desafio"] = Challenge, ["pareado"] = paired }.ToJsonString());
        }
        public async Task<string?> Read(int ms = 4000) {
            using var limit = new CancellationTokenSource(ms);
            try { return await reader.ReadAsync(limit.Token); } catch (OperationCanceledException) { return null; } catch (IOException) { return null; }
        }
        // Mensagem do launcher conferida (mac, seq, id) como o Streemu confere.
        public async Task<JsonObject> ReadVerified() {
            var line = await Read() ?? throw new Exception("o launcher não mandou nada");
            var verdict = Channel!.Verify(line, out var msg);
            Check(verdict == StreemuVerdict.Ok, "mensagem do launcher não passou na conferência do Streemu: " + verdict);
            return msg!;
        }
        public Task SendSigned(JsonObject fields) => Send(Channel!.Build(fields)!);
        public void Close() => pipe.Dispose();
    }

    sealed class FakeStreemu : IDisposable
    {
        public readonly string PipeName = "streemu-controle-teste-" + Guid.NewGuid().ToString("N");
        public StreemuNames Names => new("teste-" + PipeName["streemu-controle-teste-".Length..]);
        readonly CancellationTokenSource stop = new();
        readonly Func<Conn, Task> handler;
        public int Connections;
        public FakeStreemu(Func<Conn, Task> handler) {
            this.handler = handler;
            _ = Task.Run(async () => {
                while (!stop.IsCancellationRequested) {
                    var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    try { await pipe.WaitForConnectionAsync(stop.Token); } catch { pipe.Dispose(); return; }
                    Interlocked.Increment(ref Connections);
                    _ = Task.Run(async () => { var c = new Conn(pipe); try { await this.handler(c); } catch { } finally { await Task.Delay(100); c.Close(); } });
                }
            });
        }
        public void Dispose() => stop.Cancel();
    }

    static readonly StreemuTimings Fast = new() {
        ConnectWait = TimeSpan.FromSeconds(2), ChallengeWait = TimeSpan.FromSeconds(2), AnswerWait = TimeSpan.FromSeconds(5), CommandWait = TimeSpan.FromSeconds(3),
        RetryMin = TimeSpan.FromMilliseconds(30), RetryMax = TimeSpan.FromMilliseconds(120)
    };

    static byte[] NewKey() => System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);

    public static async Task Run() {
        Wire();
        DpapiStore();
        await PairingOk();
        await PairingRefused();
        await PairingTimeout();
        await PairingWithoutPipeOrLink();
        await PairingCancel();
        await LinkLiveAndNotices();
        await LateStateReply();
        await LinkRejections();
        await LinkReconnects();
        await DisconnectedNotice();
        await RevokedWhileAway();
        await OldDisconnectDoesNotEraseNewKey();
        await BridgeCommands();
        await StopBeforeRestore();
        GuardUsesChannel();
        Console.WriteLine("PASS: ponte com o Streemu (P3 e P4): formato igual ao do Streemu, DPAPI, pareamento (ok, recusa, tempo, cancelar), canal (mac, seq, versão, queda, reconexão, desconectado), comandos e parar antes do Restore.");
    }

    static void Wire() {
        // Vetores gerados pelo próprio código do Streemu (app/Streemu/Ponte/Protocolo.cs) com a chave 1,8,15,... e este desafio.
        var key = Enumerable.Range(0, 32).Select(i => (byte)(i * 7 + 1)).ToArray();
        const string challenge = "desafio/AB+\\x\nz==";
        var msg = new JsonObject { ["cmd"] = "iniciar", ["id"] = "AAAAAAAAAAAA", ["processo"] = 4321, ["fps"] = 60, ["som"] = "so-app", ["privacidade"] = "aberta", ["nota"] = "linha1\nlinha2 \\ fim ção",
            ["lista"] = new JsonArray(1, 2, "a,b"), ["vazio"] = null, ["flag"] = true, ["v"] = 1, ["seq"] = 3 };
        Check(StreemuWire.Sign(key, StreemuWire.Canonical(msg, true, challenge)!) == "gEPyKbhw8+qGC98imlO5ya2HMBP3loi5Xw2JaWLoRNE=", "MAC launcher->Streemu igual ao do Streemu");
        var notice = new JsonObject { ["aviso"] = "desconectado", ["id"] = "BBBBBBBBBBBB", ["v"] = 1, ["seq"] = 1 };
        Check(StreemuWire.Sign(key, StreemuWire.Canonical(notice, false, "d1")!) == "sscHfyWRtw4ObORHzKRLPEk9ho5YIzz484dawEZciQ8=", "MAC Streemu->launcher igual ao do Streemu");
        Check(StreemuWire.Canonical(new JsonObject { ["Maiuscula"] = 1 }, true, "d") == null && StreemuWire.Canonical(new JsonObject { ["a"] = 1.5 }, true, "d") == null && StreemuWire.Canonical(new JsonObject { ["a"] = new JsonObject() }, true, "d") == null,
            "chave fora do formato, número não inteiro e objeto aninhado são recusados");

        var launcher = new StreemuChannel(key, "d", StreemuRole.Launcher); var streemu = new StreemuChannel(key, "d", StreemuRole.Streemu);
        var line = launcher.Build(new JsonObject { ["cmd"] = "estado" })!;
        Check(streemu.Verify(line, out _) == StreemuVerdict.Ok, "mensagem do launcher passa");
        Check(streemu.Verify(line, out _) == StreemuVerdict.BadSeq, "a mesma linha de novo: seq repetido");
        var other = new StreemuChannel(key, "outro-desafio", StreemuRole.Streemu);
        Check(other.Verify(launcher.Build(new JsonObject { ["cmd"] = "estado" }), out _) == StreemuVerdict.BadMac, "desafio de outra conexão não vale");
        Check(new StreemuChannel(NewKey(), "d", StreemuRole.Streemu).Verify(launcher.Build(new JsonObject { ["cmd"] = "estado" }), out _) == StreemuVerdict.BadMac, "chave errada");
        Check(streemu.Verify(launcher.Build(new JsonObject { ["cmd"] = "estado" })!.Replace("\"v\":1", "\"v\":2"), out _) == StreemuVerdict.UnknownVersion, "versão desconhecida");
        Check(streemu.Verify("não é json", out _) == StreemuVerdict.Invalid && streemu.Verify(new string('x', 5000), out _) == StreemuVerdict.Invalid, "lixo e linha grande");
        Check(new StreemuChannel(key, "d", StreemuRole.Launcher).Verify(launcher.Build(new JsonObject { ["cmd"] = "x" }), out _) == StreemuVerdict.BadMac, "a direção entra no MAC (c2s não vale como s2c)");
        Check(StreemuWire.ValidName(StreemuWire.LauncherName) && !StreemuWire.ValidName(new string('x', 33)) && !StreemuWire.ValidName("a\nb") && !StreemuWire.ValidName(" a"), "nome do launcher");
        for (int i = 0; i < 20; i++) Check(StreemuWire.ValidRequest(StreemuWire.NewRequest()) && StreemuWire.ValidCode(StreemuWire.NewCode()), "pedido e código no formato do Streemu");
        // Mesma fórmula do NomeDoCanal.Pipe do Streemu (sem instância de teste).
        Check(StreemuNames.For("CASA", "carlos").ControlPipe == "streemu-controle-6ba76adb0f05", "nome do pipe de controle");
    }

    static void DpapiStore() {
        var dir = Path.Combine(Path.GetTempPath(), "sp-ponte-" + Guid.NewGuid().ToString("N"));
        try {
            var file = Path.Combine(dir, "streemu-ponte.dat");
            var store = new DpapiKeyStore(file); var key = NewKey();
            Check(store.Read() == null, "sem arquivo, não pareado");
            store.Save(key);
            Check(File.Exists(file) && !File.Exists(file + ".tmp"), "gravou sem deixar temporário");
            var raw = File.ReadAllBytes(file);
            Check(!Encoding.UTF8.GetString(raw).Contains(Convert.ToBase64String(key)) && raw.AsSpan().IndexOf(key) < 0, "o arquivo não leva a chave em claro");
            Check(store.Read()!.SequenceEqual(key), "lê a mesma chave (DPAPI do usuário)");
            var keys = new StreemuKeys(new DpapiKeyStore(file)); int changes = 0; keys.Changed += () => changes++;
            Check(keys.Paired && !keys.Revoke(NewKey()) && keys.Paired, "revogar com outra chave não apaga");
            Check(keys.Revoke(key) && !keys.Paired && !File.Exists(file) && changes == 1, "revogar com a mesma apaga o arquivo e avisa");
            File.WriteAllBytes(file, [1, 2, 3]);
            Check(store.Read() == null, "arquivo estragado vira não pareado, sem lançar");
            store.Save(key); store.Delete(); Check(store.Read() == null && !File.Exists(file), "apagar");
            // Arquivo em uso ao desconectar: a chave não volta ao reabrir, some quando liberado, e um pareamento novo vale.
            store.Save(key);
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                var held = new StreemuKeys(new DpapiKeyStore(file));
                Check(held.Revoke(key) && !held.Paired && File.Exists(file), "desconectar com o arquivo em uso");
                Check(new DpapiKeyStore(file).Read() == null, "reabrir com o arquivo ainda em uso: continua desconectado");
            }
            Check(new DpapiKeyStore(file).Read() == null && !File.Exists(file), "arquivo liberado: a chave revogada é apagada");
            Check(Directory.GetFiles(dir).Length == 0, "não sobra marcador");
            store.Save(key);
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) store.Delete();
            var again = NewKey(); store.Save(again);
            Check(new DpapiKeyStore(file).Read()!.SequenceEqual(again), "pareamento novo depois de uma revogação pendente vale");
            Check(DpapiKeyStore.DefaultPath.EndsWith(Path.Combine("StreemuPlay", "streemu-ponte.dat")), "caminho em %LOCALAPPDATA%\\StreemuPlay\\streemu-ponte.dat");
        } finally { try { Directory.Delete(dir, true); } catch { } }
    }

    static StreemuBridge NewBridge(FakeStreemu server, MemoryStore store, List<string> opened, StreemuTimings? timings = null, Func<bool>? mutex = null) =>
        new(server.Names, () => "x", () => [], _ => mutex?.Invoke() ?? true, new FakeProcesses(), opened.Add, TimeSpan.FromHours(1), store, timings ?? Fast, _ => { });

    sealed class FakeProcesses : IProcessSource { public IReadOnlyList<ProcessEntry> Snapshot() => []; }

    static async Task PairingOk() {
        JsonObject? received = null; var key = NewKey();
        using var server = new FakeStreemu(async c => {
            await c.Hello(false);
            received = StreemuWire.ReadLine(await c.Read());
            await c.Send(new JsonObject { ["v"] = 1, ["ok"] = true, ["chave"] = Convert.ToBase64String(key) }.ToJsonString());
        });
        var store = new MemoryStore(); var opened = new List<string>();
        using var bridge = NewBridge(server, store, opened);
        int changes = 0; bridge.PareamentoMudou += () => changes++;
        Check(!bridge.Pareado, "começa sem pareamento");
        Check(bridge.IniciarPareamento() && !bridge.IniciarPareamento(), "um pedido por vez");
        var code = bridge.Pareamento.Code;
        Check(bridge.Pareamento.Pairing && StreemuWire.ValidCode(code), "mostra o código de 6 dígitos enquanto espera");
        await WaitFor(() => bridge.Pareado, "chave recebida");
        await WaitFor(() => !bridge.Pareamento.Pairing, "pedido encerrado");
        Check(opened.Count == 1 && opened[0].StartsWith("streemu://conectar?v=1&pedido=") && opened[0].Length < 120, "abriu só o link streemu://conectar?v=1&pedido=");
        var request = opened[0][(opened[0].IndexOf("pedido=") + 7)..];
        Check(StreemuWire.ValidRequest(request), "id do pedido no formato do Streemu");
        Check(received!["cmd"]!.GetValue<string>() == "parear" && received["v"]!.GetValue<int>() == 1 && received["pedido"]!.GetValue<string>() == request, "parear com o mesmo pedido do link");
        Check(received["codigo"]!.GetValue<string>() == code && received["nome"]!.GetValue<string>() == "Streemu Play" && received["mac"] == null, "código mostrado, nome do launcher e sem mac (ainda não há chave)");
        Check(store.Key!.SequenceEqual(key) && bridge.Pareamento.Message == null && bridge.Pareamento.Code == null, "chave guardada, sem mensagem de erro");
        Check(changes >= 2, "a Central é avisada");
    }

    static async Task PairingRefused() {
        using var server = new FakeStreemu(async c => { await c.Hello(false); await c.Read(); await c.Send("{\"v\":1,\"erro\":\"recusado\",\"mensagem\":\"A pessoa recusou a conexão no Streemu.\"}"); });
        var store = new MemoryStore(); using var bridge = NewBridge(server, store, []);
        bridge.IniciarPareamento(); await WaitFor(() => !bridge.Pareamento.Pairing, "fim do pedido");
        Check(!bridge.Pareado && store.Key == null, "recusado: nada guardado");
        Check(bridge.Pareamento.Message!.Contains("recusada") && bridge.Pareamento.Message.Contains("Conectar ao Streemu"), "motivo e próxima ação: " + bridge.Pareamento.Message);
        Check(bridge.IniciarPareamento(), "pode tentar de novo");
        await WaitFor(() => !bridge.Pareamento.Pairing, "segundo pedido");
        Check(server.Connections == 2, "o segundo pedido abre outra conexão");
    }

    static async Task PairingTimeout() {
        using var server = new FakeStreemu(async c => { await c.Hello(false); await c.Read(); await Task.Delay(3000); });
        var store = new MemoryStore();
        using var bridge = NewBridge(server, store, [], new StreemuTimings { ConnectWait = TimeSpan.FromSeconds(1), ChallengeWait = TimeSpan.FromSeconds(1), AnswerWait = TimeSpan.FromMilliseconds(300) });
        bridge.IniciarPareamento(); await WaitFor(() => !bridge.Pareamento.Pairing, "tempo esgotado");
        Check(!bridge.Pareado && bridge.Pareamento.Message!.Contains("não respondeu") && bridge.Pareamento.Message.Contains("tente de novo"), "tempo esgotado diz o que fazer: " + bridge.Pareamento.Message);
        // Resposta ruim (chave de tamanho errado) não vira pareamento.
        using var bad = new FakeStreemu(async c => { await c.Hello(false); await c.Read(); await c.Send("{\"v\":1,\"ok\":true,\"chave\":\"AAAA\"}"); });
        using var b2 = NewBridge(bad, store, []); b2.IniciarPareamento(); await WaitFor(() => !b2.Pareamento.Pairing, "resposta ruim");
        Check(!b2.Pareado && store.Key == null && b2.Pareamento.Message != null, "chave de tamanho errado é recusada");
    }

    static async Task PairingWithoutPipeOrLink() {
        var server = new FakeStreemu(_ => Task.CompletedTask); var names = server.Names; server.Dispose(); await Task.Delay(100);
        using var absent = new StreemuBridge(new StreemuNames("teste-" + Guid.NewGuid().ToString("N")), () => "x", () => [], _ => false, new FakeProcesses(), _ => { }, TimeSpan.FromHours(1), new MemoryStore(),
            new StreemuTimings { ConnectWait = TimeSpan.FromMilliseconds(400) }, _ => { });
        absent.IniciarPareamento(); await WaitFor(() => !absent.Pareamento.Pairing, "sem pipe");
        Check(absent.Pareamento.Message!.Contains("Abra o Streemu") && !absent.Pareado, "Streemu sem canal: " + absent.Pareamento.Message);
        using var noLink = new StreemuBridge(names, () => "x", () => [], _ => false, new FakeProcesses(), _ => throw new System.ComponentModel.Win32Exception(), TimeSpan.FromHours(1), new MemoryStore(), Fast, _ => { });
        noLink.IniciarPareamento(); await WaitFor(() => !noLink.Pareamento.Pairing, "sem protocolo");
        Check(noLink.Pareamento.Message!.Contains("não instalado") && noLink.Pareamento.Message.Contains("Instale"), "link que o Windows não abre: " + noLink.Pareamento.Message);
    }

    static async Task PairingCancel() {
        using var server = new FakeStreemu(async c => { await c.Hello(false); await c.Read(); await Task.Delay(3000); });
        using var bridge = NewBridge(server, new MemoryStore(), []);
        bridge.IniciarPareamento(); await Task.Delay(150); bridge.CancelarPareamento();
        await WaitFor(() => !bridge.Pareamento.Pairing, "cancelado");
        Check(bridge.Pareamento.Message == "Pedido cancelado." && !bridge.Pareado, "cancelar encerra o pedido sem guardar nada");
    }

    // Servidor pareado que responde ao estado e deixa os testes mandarem avisos.
    static Func<Conn, Task> PairedServer(byte[] key, Func<Conn, JsonObject, Task>? onCommand = null, Action<Conn>? onHello = null, string liveState = "sem-live") => async c => {
        onHello?.Invoke(c); // antes da saudação: depois dela o cliente já pode aparecer conectado e o teste usar a conexão
        await c.Hello(true, key);
        while (true) {
            var line = await c.Read(60000); if (line == null) return;
            if (c.Channel!.Verify(line, out var msg) != StreemuVerdict.Ok) continue;
            if (onCommand != null) { await onCommand(c, msg!); continue; }
            await c.SendSigned(new JsonObject { ["re"] = msg!["id"]!.DeepClone(), ["ok"] = true, ["estado"] = liveState });
        }
    };

    static StreemuLink NewLink(FakeStreemu server, StreemuKeys keys) { var l = new StreemuLink(server.PipeName, keys, Fast, _ => { }); l.Start(); return l; }

    static async Task LinkLiveAndNotices() {
        var key = NewKey(); Conn? conn = null;
        using var server = new FakeStreemu(PairedServer(key, onHello: c => conn = c));
        using var link = NewLink(server, new StreemuKeys(new MemoryStore { Key = key }));
        await WaitFor(() => link.Connected && link.LiveOn == false, "canal e estado inicial (sem live)");
        await conn!.SendSigned(new JsonObject { ["aviso"] = "live-comecou", ["origem"] = "launcher" });
        await WaitFor(() => link.LiveOn == true && link.LiveOrigin == "launcher", "live-comecou");
        await conn.SendSigned(new JsonObject { ["aviso"] = "live-terminou", ["motivo"] = "launcher" });
        await WaitFor(() => link.LiveOn == false, "live-terminou");
        await conn.SendSigned(new JsonObject { ["aviso"] = "aviso-do-futuro" });
        await Task.Delay(100); Check(link.Connected && link.Rejected == 0, "aviso desconhecido é ignorado sem derrubar o canal");
        var caps = await link.CapabilitiesAsync(CancellationToken.None);
        Check(caps.Ok && caps.Data!["estado"] != null, "pedido e resposta passam pela conferência (seq e id crescentes)");
        for (int i = 0; i < 5; i++) Check((await link.RequestAsync(new JsonObject { ["cmd"] = "estado" }, CancellationToken.None)).Ok, "várias respostas seguidas");
    }

    // Um aviso que chega antes da resposta de "estado" é mais novo que ela. Um erro sem texto válido não derruba a conexão.
    static async Task LateStateReply() {
        var key = NewKey(); int commands = 0;
        using var server = new FakeStreemu(PairedServer(key, async (c, msg) => {
            if (Interlocked.Increment(ref commands) > 1) { await c.Send("{\"erro\":\"ocupado\",\"mensagem\":{\"x\":1}}"); return; }
            await c.SendSigned(new JsonObject { ["aviso"] = "live-comecou", ["origem"] = "streemu" });
            await c.SendSigned(new JsonObject { ["re"] = msg["id"]!.DeepClone(), ["ok"] = true, ["estado"] = "sem-live" });
        }));
        using var link = NewLink(server, new StreemuKeys(new MemoryStore { Key = key }));
        await WaitFor(() => link.LiveOn == true, "aviso de live");
        await Task.Delay(200); Check(link.LiveOn == true && link.LiveOrigin == "streemu", "resposta atrasada não apaga o aviso mais novo");
        var refused = await link.RequestAsync(new JsonObject { ["cmd"] = "capacidades" }, CancellationToken.None);
        Check(!refused.Ok && refused.Code == "ocupado" && link.Connected && server.Connections == 1, "mensagem de erro em formato errado não derruba o canal");
    }

    static async Task LinkRejections() {
        var key = NewKey(); Conn? conn = null; string? lastLine = null;
        using var server = new FakeStreemu(PairedServer(key, onHello: c => conn = c));
        using var link = NewLink(server, new StreemuKeys(new MemoryStore { Key = key }));
        await WaitFor(() => link.Connected && link.LiveOn == false, "canal");
        // mac errado: aviso assinado com outra chave não muda nada.
        var forged = new StreemuChannel(NewKey(), conn!.Challenge, StreemuRole.Streemu).Build(new JsonObject { ["aviso"] = "live-comecou", ["origem"] = "streemu" })!;
        await conn.Send(forged); await WaitFor(() => link.Rejected == 1, "mac errado contado");
        Check(link.LiveOn == false && link.Connected, "mac errado: estado intacto");
        // seq repetido: o mesmo aviso válido duas vezes; a segunda é recusada.
        lastLine = conn.Channel!.Build(new JsonObject { ["aviso"] = "live-comecou", ["origem"] = "streemu" });
        await conn.Send(lastLine!); await WaitFor(() => link.LiveOn == true, "aviso válido");
        await conn.Send(lastLine!); await WaitFor(() => link.Rejected == 2, "seq repetido contado");
        // versão desconhecida
        await conn.Send(conn.Channel.Build(new JsonObject { ["aviso"] = "live-terminou" })!.Replace("\"v\":1", "\"v\":9"));
        await WaitFor(() => link.Rejected == 3, "versão desconhecida contada");
        Check(link.LiveOn == true, "versão desconhecida não muda o estado");
    }

    static async Task LinkReconnects() {
        var key = NewKey(); int hellos = 0; Conn? first = null;
        using var server = new FakeStreemu(PairedServer(key, onHello: c => { if (Interlocked.Increment(ref hellos) == 1) first = c; }));
        using var link = NewLink(server, new StreemuKeys(new MemoryStore { Key = key }));
        await WaitFor(() => link.Connected, "primeira conexão");
        await first!.SendSigned(new JsonObject { ["aviso"] = "live-comecou", ["origem"] = "streemu" }); await WaitFor(() => link.LiveOn == true, "live");
        first.Close();
        await WaitFor(() => !link.Connected && link.LiveOn == null, "queda do pipe: estado desconhecido, não 'sem live'");
        await WaitFor(() => link.Connected && hellos >= 2 && link.LiveOn == false, "reconectou sozinho e releu o estado");
        Check((await link.RequestAsync(new JsonObject { ["cmd"] = "estado" }, CancellationToken.None)).Ok, "a conexão nova responde (seq novo por conexão)");
        // Streemu fechado: sem laço apertado.
        server.Dispose(); first = null;
    }

    static async Task DisconnectedNotice() {
        var key = NewKey(); Conn? conn = null; var store = new MemoryStore { Key = key };
        using var server = new FakeStreemu(PairedServer(key, onHello: c => conn = c));
        using var bridge = NewBridge(server, store, []); bridge.Start();
        await WaitFor(() => bridge.Conectado, "canal"); Check(bridge.Pareado, "pareado");
        int changes = 0; bridge.PareamentoMudou += () => changes++;
        await conn!.SendSigned(new JsonObject { ["aviso"] = "desconectado" });
        await WaitFor(() => !bridge.Pareado && changes >= 1, "chave apagada e Central avisada");
        Check(store.Key == null && changes >= 1, "desconectado vindo do Streemu apaga a chave local e avisa a Central");
        await Task.Delay(300); Check(server.Connections == 1, "sem chave, não reconecta");
        var r = await bridge.Transmitir(1, 60, "pc", "aberta"); Check(!r.Ok && r.Code == "nao-pareado" && r.Message!.Contains("Conectar ao Streemu"), "sem pareamento nem tenta: " + r.Message);
        // Desconectar neste lado
        var key2 = NewKey(); store.Key = key2; using var server2 = new FakeStreemu(PairedServer(key2));
        using var b2 = NewBridge(server2, store, []); b2.Start(); await WaitFor(() => b2.Conectado, "canal 2");
        b2.Desconectar(); Check(!b2.Pareado && store.Key == null, "Desconectar apaga a chave");
        await WaitFor(() => !b2.Conectado, "o canal aberto com a chave apagada é fechado");
    }

    static async Task RevokedWhileAway() {
        var store = new MemoryStore { Key = NewKey() };
        using var server = new FakeStreemu(async c => { await c.Hello(false); await Task.Delay(500); });
        using var link = NewLink(server, new StreemuKeys(store));
        await WaitFor(() => store.Key == null, "desafio 'não pareado': a chave local é apagada");
        Check(!link.Connected, "e o canal não fica de pé");
    }

    static async Task OldDisconnectDoesNotEraseNewKey() {
        var oldKey = NewKey(); var store = new MemoryStore { Key = oldKey }; Conn? conn = null;
        using var server = new FakeStreemu(PairedServer(oldKey, onHello: c => conn = c));
        var keys = new StreemuKeys(store); using var link = NewLink(server, keys);
        await WaitFor(() => link.Connected, "canal com a chave velha");
        var newKey = NewKey(); keys.Set(newKey); // pareamento novo gravou a chave nova
        await conn!.SendSigned(new JsonObject { ["aviso"] = "desconectado" }); // o Streemu avisa a conexão velha (D5)
        await Task.Delay(300);
        Check(store.Key != null && store.Key.SequenceEqual(newKey), "o aviso da conexão velha não apaga a chave nova");
    }

    static async Task BridgeCommands() {
        var key = NewKey(); var seen = new List<JsonObject>();
        using var server = new FakeStreemu(PairedServer(key, async (c, msg) => {
            lock (seen) seen.Add(msg);
            var re = msg["id"]!.DeepClone();
            switch (msg["cmd"]!.GetValue<string>()) {
                case "capacidades": await c.SendSigned(new JsonObject { ["re"] = re, ["ok"] = true, ["fps"] = new JsonArray(30, 60), ["som"] = new JsonArray("pc", "so-app", "sem-som"), ["privacidade"] = new JsonArray("aberta"), ["ultimo_fps"] = 60, ["ultimo_som"] = "so-app" }); break;
                case "iniciar": await c.SendSigned(msg["processo"]!.GetValue<int>() == 99 ? new JsonObject { ["re"] = re, ["erro"] = "sem-janela", ["mensagem"] = "x" } : new JsonObject { ["re"] = re, ["ok"] = true }); break;
                case "parar": await c.SendSigned(new JsonObject { ["re"] = re, ["ok"] = true }); break;
                case "estado": await c.SendSigned(new JsonObject { ["re"] = re, ["ok"] = true, ["estado"] = "sem-live" }); break;
                default: await c.SendSigned(new JsonObject { ["re"] = re, ["erro"] = "nao-suportado", ["mensagem"] = "Esta versão do Streemu não entende esse comando." }); break;
            }
        }));
        using var bridge = NewBridge(server, new MemoryStore { Key = key }, []); bridge.Start();
        await WaitFor(() => bridge.Conectado, "canal");
        var caps = (await bridge.Capacidades()).Capabilities;
        Check(caps != null && caps.Fps.SequenceEqual([30, 60]) && caps.Sound.Contains("so-app") && caps.Privacy.SequenceEqual(["aberta"]) && caps.LastFps == 60 && caps.LastSound == "so-app", "capacidades lidas do Streemu (nada fixo no launcher)");
        var started = await bridge.Transmitir(4321, 60, "so-app", "aberta", 0);
        Check(started.Ok, "iniciar ok");
        var iniciar = seen.Last(m => m["cmd"]!.GetValue<string>() == "iniciar");
        Check(iniciar["processo"]!.GetValue<int>() == 4321 && iniciar["fps"]!.GetValue<int>() == 60 && iniciar["som"]!.GetValue<string>() == "so-app" && iniciar["privacidade"]!.GetValue<string>() == "aberta", "iniciar leva processo, fps, som e privacidade");
        Check(iniciar["altura"]!.GetValue<int>() == 0, "iniciar leva a resolução escolhida, inclusive Original (0)");
        var noWindow = await bridge.Transmitir(99, 60, "pc", "aberta");
        Check(!noWindow.Ok && noWindow.Code == "sem-janela" && noWindow.Message!.Contains("janela do jogo"), "erro do Streemu vira texto com motivo e ação: " + noWindow.Message);
        Check((await bridge.Encerrar()).Ok && seen.Any(m => m["cmd"]!.GetValue<string>() == "parar"), "parar");
        var unknown = await bridge.Conectado_Comando("comando-novo");
        Check(!unknown.Ok && unknown.Code == "nao-suportado" && unknown.Message!.Contains("Atualize o Streemu"), "comando não suportado: " + unknown.Message);
        // Streemu sem resposta: o pedido não trava para sempre.
        using var mute = new FakeStreemu(PairedServer(key, (c, m) => Task.CompletedTask));
        using var b2 = NewBridge(mute, new MemoryStore { Key = key }, [], new StreemuTimings { RetryMin = TimeSpan.FromMilliseconds(30), CommandWait = TimeSpan.FromMilliseconds(300) }); b2.Start();
        await WaitFor(() => b2.Conectado, "canal mudo");
        var late = await b2.Encerrar(); Check(!late.Ok && late.Code == "sem-resposta" && late.Message!.Contains("tente de novo"), "sem resposta: " + late.Message);
        // Sem canal (Streemu fechado): erro claro, sem exceção.
        var closed = new StreemuBridge(new StreemuNames("teste-" + Guid.NewGuid().ToString("N")), () => "x", () => [], _ => false, new FakeProcesses(), _ => { }, TimeSpan.FromHours(1), new MemoryStore { Key = key }, Fast, _ => { });
        var nocanal = await closed.Encerrar(); Check(!nocanal.Ok && nocanal.Code == "sem-canal" && nocanal.Message!.Contains("Abra o Streemu"), "sem canal: " + nocanal.Message);
    }

    // Comando que o Streemu desconhece, pelo mesmo caminho dos outros (o campo do canal é privado de propósito).
    static Task<StreemuResult> Conectado_Comando(this StreemuBridge bridge, string cmd) {
        var link = (StreemuLink)typeof(StreemuBridge).GetField("link", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(bridge)!;
        return link.RequestAsync(new JsonObject { ["cmd"] = cmd }, CancellationToken.None);
    }

    sealed class RecordingEnv : IGameEnvironment {
        public readonly List<string> Events;
        public RecordingEnv(List<string> events) => Events = events;
        public bool Active { get; set; } = true;
        public object Status => new { };
        public DisplayControls DisplayControls => new(true, true);
        public void Prepare(string mode = "cable") { }
        public void Tick() { }
        public void Restore() { lock (Events) Events.Add("restore"); Active = false; }
        public void ManualAudio(string id) { }
        public void SetMonitors(bool enabled) { }
    }

    static async Task StopBeforeRestore() {
        // Ponta a ponta: o jogo fecha com live do launcher; o Streemu só vê "parar" e manda live-terminou; o Restore só roda depois.
        var key = NewKey(); var events = new List<string>(); Conn? conn = null;
        using var server = new FakeStreemu(PairedServer(key, async (c, msg) => {
            var re = msg["id"]!.DeepClone();
            switch (msg["cmd"]!.GetValue<string>()) {
                case "parar":
                    lock (events) events.Add("parar");
                    await c.SendSigned(new JsonObject { ["re"] = re, ["ok"] = true });
                    await Task.Delay(100); lock (events) events.Add("live-terminou");
                    await c.SendSigned(new JsonObject { ["aviso"] = "live-terminou", ["motivo"] = "launcher" }); break;
                default: await c.SendSigned(new JsonObject { ["re"] = re, ["ok"] = true, ["estado"] = "ao-vivo", ["origem"] = "launcher" }); break;
            }
        }, onHello: c => conn = c, liveState: "ao-vivo"));
        using var bridge = NewBridge(server, new MemoryStore { Key = key }, []); bridge.Start();
        await WaitFor(() => bridge.LauncherOwnsLive, "live do launcher conhecida pelo canal");
        Check(bridge.EstadoLive == EstadoLive.NoAr && bridge.OrigemLive == "launcher", "EstadoLive vem do canal");
        var env = new RecordingEnv(events); var log = new List<string>();
        var guarded = new LiveAwareEnvironment(env, bridge.Guard, log.Add, controller: bridge);
        guarded.Restore();
        lock (events) Check(events.SequenceEqual(["parar", "live-terminou", "restore"]), "ordem: parar, live-terminou, Restore (" + string.Join(",", events) + ")");
        Check(log.Count == 2 && log[0].Contains("enviando parar") && log[1].Contains("live-terminou recebido") && log.All(l => l.StartsWith("20")), "ordem registrada com horário: " + string.Join(" | ", log));
        Check(!guarded.RestorePending, "nada pendente");

        // Live do Streemu: o launcher não manda parar; o Restore fica adiado como na P2.
        var events2 = new List<string>(); var env2 = new RecordingEnv(events2); var fakeOwner = new FakeController { Owns = false };
        var live = new FakeLive(); live.Set(true);
        var g2 = new LiveAwareEnvironment(env2, live, _ => { }, controller: fakeOwner);
        g2.Restore(); Check(fakeOwner.Stops == 0 && g2.RestorePending && events2.Count == 0, "live do Streemu: não manda parar, Restore adiado");
        // Parar que não termina em 5 s: adia e não repete a cada Tick.
        var stuck = new FakeController { Owns = true, Ends = false }; var env3 = new RecordingEnv([]);
        var live3 = new FakeLive(); live3.Set(true);
        var g3 = new LiveAwareEnvironment(env3, live3, _ => { }, controller: stuck);
        g3.Restore(); g3.Restore(); g3.Restore();
        Check(stuck.Stops == 1 && g3.RestorePending && env3.Events.Count == 0, "parar sem fim: tenta uma vez e deixa o Restore adiado");
        live3.Set(false); Check(env3.Events.SequenceEqual(["restore"]) && !g3.RestorePending, "quando a live acaba, o Restore adiado roda");
        // O canal caiu (o parar diz "acabou"), mas a live continua: o Restore espera o fim de verdade.
        var dropped = new FakeController { Owns = true, Ends = true }; var env4 = new RecordingEnv([]);
        var live4 = new FakeLive(); live4.Set(true);
        var g4 = new LiveAwareEnvironment(env4, live4, _ => { }, controller: dropped);
        g4.Restore(); Check(dropped.Stops == 1 && g4.RestorePending && env4.Events.Count == 0, "live ainda no ar depois do parar: Restore pendente");
        live4.Late(); Check(g4.RestorePending && env4.Events.Count == 0, "aviso de fim atrasado com outra live no ar não restaura");
        live4.Set(false); Check(env4.Events.SequenceEqual(["restore"]) && !g4.RestorePending, "fim de verdade: Restore roda uma vez");
    }

    sealed class FakeController : ILiveController {
        public bool Owns, Ends = true; public int Stops;
        public bool LauncherOwnsLive => Owns;
        public bool StopLauncherLive(TimeSpan wait) { Stops++; return Ends; }
    }
    sealed class FakeLive : ILiveState {
        public bool LiveOn { get; private set; }
        public event Action<bool>? LiveChanged;
        public void Set(bool on) { LiveOn = on; LiveChanged?.Invoke(on); }
        public void Late() => LiveChanged?.Invoke(false); // aviso antigo: o estado atual continua "no ar"
    }

    static void GuardUsesChannel() {
        bool? channel = null; var table = new List<ProcessEntry>();
        var guard = new LiveGuard(() => true, new Procs(() => table.ToArray()), offConfirmations: 3, channelLive: () => channel);
        var events = new List<bool>(); guard.LiveChanged += events.Add;
        channel = true; guard.Poll(); Check(guard.LiveOn && events.SequenceEqual([true]), "canal diz que há live: vale na hora, sem ffmpeg");
        channel = false; guard.Poll(); Check(!guard.LiveOn && events.SequenceEqual([true, false]), "canal diz que acabou: vale na hora, sem esperar 3 leituras");
        table.AddRange([new(10, 1, "Streemu.exe"), new(11, 10, "ffmpeg.exe")]);
        channel = null; guard.Poll(); Check(guard.LiveOn, "canal fora do ar: volta para o ffmpeg filho do Streemu (reserva)");
        channel = false; guard.Poll(); Check(!guard.LiveOn, "canal de pé manda mais que o ffmpeg");
    }
    sealed class Procs(Func<IReadOnlyList<ProcessEntry>> source) : IProcessSource { public IReadOnlyList<ProcessEntry> Snapshot() => source(); }
}
