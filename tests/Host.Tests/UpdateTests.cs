using System.Collections.Specialized;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StreemuPlay;

// Atualização automática contra um servidor HTTP falso em loopback (nenhum teste acessa a internet).
static class UpdateTests
{
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    public static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public sealed record TestPackage(string Version, string ZipName, byte[] Zip, byte[] Manifest);

    // Pacote igual ao de Distribuir-PC.ps1: tudo sob StreemuPlay/, release.json (com BOM, como o Windows PowerShell 5.1 grava) listando o resto.
    public static TestPackage BuildPackage(string root, string version, string runtime = "win-x64", bool corruptListedHash = false,
        (string Name, byte[] Data)[]? extraUnlisted = null, string product = "StreemuPlay", string? manifestSha = null, long? manifestSize = null,
        string releaseVersion = "", bool bom = true) {
        var files = new (string Name, byte[] Data)[] {
            ("StreemuPlay.Host.exe", Encoding.ASCII.GetBytes("fixture never executed " + version)),
            ("Instalar-StreemuPlay.ps1", Encoding.UTF8.GetBytes("# instalador de teste " + version)),
            ("Desinstalar-StreemuPlay.ps1", Encoding.UTF8.GetBytes("# desinstalador de teste")),
            ("LEIA-ME.md", Encoding.UTF8.GetBytes("leia-me")) };
        var listed = files.Select(f => new { path = f.Name, sha256 = corruptListedHash && f.Name == "LEIA-ME.md" ? new string('0', 64) : Sha(f.Data) }).ToArray();
        var release = JsonSerializer.Serialize(new { product, version = releaseVersion.Length > 0 ? releaseVersion : version, runtime, selfContained = true, files = listed });
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true)) {
            void Add(string name, byte[] data) { var e = zip.CreateEntry(name); using var s = e.Open(); s.Write(data); }
            foreach (var f in files) Add("StreemuPlay/" + f.Name, f.Data);
            Add("StreemuPlay/release.json", (bom ? new byte[] { 0xEF, 0xBB, 0xBF } : []).Concat(Encoding.UTF8.GetBytes(release)).ToArray());
            foreach (var extra in extraUnlisted ?? []) Add(extra.Name, extra.Data);
        }
        var bytes = stream.ToArray();
        var name = $"StreemuPlay-{version}-{runtime}.zip";
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, product = "StreemuPlay", version, runtime,
            zip = new { name, size = manifestSize ?? bytes.Length, sha256 = manifestSha ?? Sha(bytes) },
            setup = new { name = $"StreemuPlay-Setup-{version}.exe", size = 10, sha256 = new string('a', 64) } });
        return new(version, name, bytes, manifest);
    }

    public sealed class FakeServer : IDisposable
    {
        readonly HttpListener listener = new();
        public string Base { get; }
        public int Requests, ZipRequests, ManifestRequests;
        public readonly List<NameValueCollection> Headers = [];
        public Func<string, NameValueCollection, (int Status, byte[] Body, Dictionary<string, string>? Headers)> Handler = (_, _) => (404, [], null);
        public FakeServer() {
            var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start(); var port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
            Base = "http://127.0.0.1:" + port; listener.Prefixes.Add(Base + "/"); listener.Start();
            _ = Task.Run(async () => {
                while (listener.IsListening) {
                    HttpListenerContext ctx;
                    try { ctx = await listener.GetContextAsync(); } catch { return; }
                    _ = Task.Run(() => {
                        try {
                            Interlocked.Increment(ref Requests); var path = ctx.Request.Url!.AbsolutePath;
                            lock (Headers) Headers.Add(ctx.Request.Headers);
                            if (path.EndsWith(".zip")) Interlocked.Increment(ref ZipRequests);
                            if (path.EndsWith("versao.json")) Interlocked.Increment(ref ManifestRequests);
                            var (status, body, headers) = Handler(path, ctx.Request.Headers);
                            ctx.Response.StatusCode = status;
                            foreach (var (k, v) in headers ?? []) ctx.Response.AddHeader(k, v);
                            ctx.Response.OutputStream.Write(body); ctx.Response.Close();
                        } catch { try { ctx.Response.Abort(); } catch { } }
                    });
                }
            });
        }
        public void Serve(TestPackage package, bool prerelease = false, bool draft = false, string? tag = null, string etag = "\"etag-1\"") {
            Handler = (path, headers) => {
                if (path == "/latest") {
                    if (headers["If-None-Match"] == etag) return (304, [], null);
                    var json = JsonSerializer.Serialize(new { tag_name = tag ?? "v" + package.Version, draft, prerelease, assets = new object[] {
                        new { name = "versao.json", browser_download_url = Base + "/dl/versao.json" },
                        new { name = package.ZipName, browser_download_url = Base + "/dl/" + package.ZipName } } });
                    return (200, Encoding.UTF8.GetBytes(json), new() { ["ETag"] = etag });
                }
                if (path == "/dl/versao.json") return (200, package.Manifest, null);
                if (path == "/dl/" + package.ZipName) return (200, package.Zip, null);
                return (404, [], null);
            };
        }
        public UpdateSource Source(bool loopbackHttp = true) => new(new Uri(Base + "/latest"), Base + "/dl/", new HashSet<string> { "127.0.0.1" }, loopbackHttp);
        public void Dispose() { try { listener.Stop(); listener.Close(); } catch { } }
    }

    // Tudo o que o teste precisa para uma atualização: servidor, serviço, sinais de ociosidade e o "instalador" que só registra a chamada.
    public sealed class Rig : IDisposable
    {
        public FakeServer Server = new();
        public UpdateService Service = null!;
        public readonly List<System.Diagnostics.ProcessStartInfo> Started = [];
        public int Shutdowns;
        public bool Auto = true, Game, Session, DisplayVerification, Live, Launcher, Tv, Pairing, TvInstalling, Capturing;
        public DateTime Now = new(2030, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        public string Data = "";
        public Action? BeforeAction, OnShutdown;
        public Func<Action, Task>? ExclusiveOverride;
        public static Rig Create(string data, TestPackage? package, string current = "0.28.5", bool portable = false, Func<bool>? auto = null, TimeSpan? manualCooldown = null, bool lan = false) {
            var rig = new Rig { Data = data };
            if (package != null) rig.Server.Serve(package);
            var install = Path.Combine(data, "Programs", "StreemuPlay");
            rig.Service = new UpdateService(new UpdateOptions {
                DataDirectory = data, Current = Version.Parse(current), Source = rig.Server.Source(), AutoEnabled = auto ?? (() => rig.Auto),
                InstallDirectory = install, RunningDirectory = portable ? Path.Combine(data, "Portatil") : install, Lan = lan,
                Clock = () => rig.Now, Jitter = () => 0, MaxJitter = TimeSpan.FromMinutes(10), ManualCooldown = manualCooldown ?? TimeSpan.Zero,
                Exclusive = action => { rig.BeforeAction?.Invoke(); if (rig.ExclusiveOverride != null) return rig.ExclusiveOverride(action); action(); return Task.CompletedTask; },
                Shutdown = () => { rig.Shutdowns++; rig.OnShutdown?.Invoke(); }, Starter = new Recorder(rig.Started), Pid = 4242,
                Signals = new UpdateIdleSignals { GameRunning = () => rig.Game, SessionActive = () => rig.Session, DisplayVerification = () => rig.DisplayVerification,
                    LiveOn = () => rig.Live, LauncherOpen = () => rig.Launcher, TvClientActive = () => rig.Tv, Pairing = () => rig.Pairing,
                    TvInstalling = () => rig.TvInstalling, Capturing = () => rig.Capturing }
            });
            return rig;
        }
        public void Dispose() { Service.Dispose(); Server.Dispose(); }
    }
    sealed class Recorder(List<System.Diagnostics.ProcessStartInfo> list) : IUpdateProcessStarter { public void Start(System.Diagnostics.ProcessStartInfo info) => list.Add(info); }

    // Usado pelo teste de preferências: procura, baixa, confere e entrega ao instalador falso, como a atualização real faria.
    public static async Task SimulateUpdate(Rig rig) {
        var status = await rig.Service.Check(true);
        Check(status.Latest == "99.0.0", "atualização simulada achou a versão");
        status = await rig.Service.Apply(true);
        Check(status.State == "installing", "atualização simulada chegou a instalar: " + status.State + " " + status.Reason);
    }

    static string Temp() { var d = Path.Combine(Path.GetTempPath(), "sp-update-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); return d; }

    public static async Task Run() {
        var root = Temp();
        try {
            await Versions();
            await Discovery(root);
            await Downloads(root);
            await Gates(root);
            await Policy(root);
            await Results(root);
            await Background(root);
            await Shutdowns(root);
            await Faults(root);
            await Cancellation(root);
            await Truth(root);
            await Files(root);
        } finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        Console.WriteLine("PASS: atualização automática (busca, conferência, ociosidade, falhas, desligado e cópia portátil).");
    }

    static Task Versions() {
        Check(AppVersion.TryParse("v1.2.3", out var v) && v == new Version(1, 2, 3), "tag v1.2.3");
        Check(AppVersion.TryParse("0.28.5", out _), "versão sem v");
        foreach (var bad in new[] { "1.2", "1.2.3.4", "v1.2.3-beta", "1.2.3+x", "", "x", "v1.2.3 ", "1.2.3\n", "1.2.-3", "99999.0.0" }) Check(!AppVersion.TryParse(bad, out _), "recusa " + bad);
        Check(AppVersion.TryParse("0.28.10", out var ten) && ten > new Version(0, 28, 9), "comparação numérica, não textual");
        Check(UpdateManifest.Parse(BuildPackage(Path.GetTempPath(), "1.0.0").Manifest).Zip.Name == "StreemuPlay-1.0.0-win-x64.zip", "versao.json válido");
        foreach (var json in new[] { "{}", "[]", "{\"schema\":2}", "x" }) { try { UpdateManifest.Parse(Encoding.UTF8.GetBytes(json)); Check(false, "versao.json inválido aceito"); } catch (InvalidDataException) { } }
        try { UpdateManifest.Parse(Encoding.UTF8.GetBytes("{\"schema\":1,\"product\":\"StreemuPlay\",\"version\":\"1.0.0\",\"runtime\":\"win-x64\",\"zip\":{\"name\":\"../x.zip\",\"size\":1,\"sha256\":\"" + new string('a', 64) + "\"}}")); Check(false, "nome com .. aceito"); } catch (InvalidDataException) { }
        return Task.CompletedTask;
    }

    static async Task Discovery(string root) {
        // Versão nova: aparece e vai ao instalador; igual ou menor: nada a fazer.
        var data = Path.Combine(root, "novo"); using (var rig = Rig.Create(data, BuildPackage(root, "0.29.0"))) {
            var s = await rig.Service.Check(true);
            Check(s.Latest == "0.29.0" && s.State == "available" && s.CanApply, "versão nova aparece como disponível: " + s.State);
            Check(rig.Server.Requests == 2, "uma consulta de release e uma de versao.json (sem baixar o pacote ainda)");
            Check(rig.Server.ZipRequests == 0, "consultar não baixa o pacote");
            s = await rig.Service.Apply(true);
            Check(s.State == "installing" && rig.Started.Count == 1 && rig.Shutdowns == 1, "instala: instalador chamado uma vez e app pede para fechar. " + s.State + " " + s.Reason);
            var info = rig.Started[0];
            Check(Path.IsPathFullyQualified(info.FileName) && info.FileName.EndsWith("powershell.exe", StringComparison.OrdinalIgnoreCase), "PowerShell do sistema com caminho absoluto");
            Check(!info.UseShellExecute && info.CreateNoWindow, "oculto e sem shell");
            var args = info.ArgumentList.ToArray();
            Check(args.Contains("-Update") && args.Contains("-Quiet") && args[Array.IndexOf(args, "-WaitPid") + 1] == "4242", "modo de atualização com o pid do host");
            Check(args[Array.IndexOf(args, "-TargetVersion") + 1] == "0.29.0", "versão alvo");
            Check(args[Array.IndexOf(args, "-File") + 1].EndsWith("Instalar-StreemuPlay.ps1") && args[Array.IndexOf(args, "-Package") + 1].EndsWith(".zip"), "instalador da versão nova e pacote");
            Check(args.All(a => !a.Contains("-Update ") && !a.Contains("&")), "argumentos separados, nunca montados numa string");
            Check(File.Exists(args[Array.IndexOf(args, "-File") + 1]), "instalador separado do pacote existe");
            Check(!args.Contains("-Lan"), "app aberto sem --lan: o instalador não recebe -Lan");
            var ua = rig.Server.Headers[0]["User-Agent"] ?? "";
            Check(ua.StartsWith("StreemuPlay-Updater/") && rig.Server.Headers.All(h => h["Authorization"] == null && h["Cookie"] == null), "só User-Agent do app, sem credencial nem cookie");
        }
        // App aberto com --lan: o instalador recebe -Lan (sozinho, no fim, como argumento separado) para reabrir com o mesmo argumento.
        using (var rig = Rig.Create(Path.Combine(root, "lan"), BuildPackage(root, "0.29.0"), lan: true)) {
            await rig.Service.Check(true);
            await rig.Service.Apply(true);
            var args = rig.Started.Count == 1 ? rig.Started[0].ArgumentList.ToArray() : [];
            Check(args.Length > 0 && args[^1] == "-Lan" && args.Count(a => a == "-Lan") == 1 && args.Contains("-Update") && args[Array.IndexOf(args, "-WaitPid") + 1] == "4242", "BuildStart com Lan acrescenta -Lan no fim");
        }
        foreach (var current in new[] { "0.29.0", "0.30.1" }) {
            using var rig = Rig.Create(Path.Combine(root, "igual-" + current), BuildPackage(root, "0.29.0"), current);
            var s = await rig.Service.Check(true);
            Check(s.Latest == null && !s.CanApply && s.State == "idle", "igual ou menor não oferece nada (nunca downgrade): " + current);
            s = await rig.Service.Apply(true);
            Check(rig.Started.Count == 0 && rig.Server.ZipRequests == 0, "igual ou menor não reinstala nem baixa");
        }
        // Pré-lançamento e rascunho são ignorados.
        foreach (var (pre, draft) in new[] { (true, false), (false, true) }) {
            var package = BuildPackage(root, "0.29.0"); using var rig = Rig.Create(Path.Combine(root, $"pre-{pre}-{draft}"), null);
            rig.Server.Serve(package, prerelease: pre, draft: draft);
            var s = await rig.Service.Check(true);
            Check(s.Latest == null && !s.CanApply && s.Reason == null, "pré-lançamento/rascunho ignorado");
            Check(rig.Server.ManifestRequests == 0, "nem olha o pacote de pré-lançamento");
        }
        // Tag fora do padrão.
        using (var rig = Rig.Create(Path.Combine(root, "tag"), null)) {
            rig.Server.Serve(BuildPackage(root, "0.29.0"), tag: "v0.29.0-beta1");
            Check((await rig.Service.Check(true)).Latest == null, "tag com sufixo é ignorada");
        }
        // 404: silencioso e sem atrapalhar.
        using (var rig = Rig.Create(Path.Combine(root, "404"), null)) {
            var s = await rig.Service.Check(true);
            Check(s.State == "idle" && s.Reason == null && s.Latest == null, "404 é silencioso");
            await rig.Service.Tick(CancellationToken.None);
        }
        // Sem internet: porta fechada. Consulta automática silenciosa; manual explica; erro faz recuo.
        var closed = new TcpListener(IPAddress.Loopback, 0); closed.Start(); var deadPort = ((IPEndPoint)closed.LocalEndpoint).Port; closed.Stop();
        using (var rig = Rig.Create(Path.Combine(root, "offline"), null)) {
            rig.Service.Dispose();
            rig.Service = new UpdateService(new UpdateOptions { DataDirectory = rig.Data, Current = new Version(0, 28, 5), AutoEnabled = () => true, Signals = new UpdateIdleSignals(),
                Source = new UpdateSource(new Uri($"http://127.0.0.1:{deadPort}/latest"), $"http://127.0.0.1:{deadPort}/dl/", new HashSet<string> { "127.0.0.1" }, true),
                InstallDirectory = rig.Data, RunningDirectory = rig.Data, Clock = () => rig.Now, Jitter = () => 0, ManualCooldown = TimeSpan.Zero });
            var s = await rig.Service.Check(false);
            Check(s.State == "idle" && s.Reason == null, "sem internet: consulta automática silenciosa");
            var first = new UpdateStateReader(rig.Data).Next;
            Check(first > rig.Now, "erro agenda a próxima consulta mais tarde");
            await rig.Service.Check(false); Check(new UpdateStateReader(rig.Data).Streak == 1, "dentro do recuo não consulta de novo");
            rig.Now = first.AddSeconds(1); await rig.Service.Check(false);
            Check(new UpdateStateReader(rig.Data).Next - rig.Now > first - new DateTime(2030, 1, 1, 12, 0, 0, DateTimeKind.Utc), "recuo cresce a cada erro seguido");
            s = await rig.Service.Check(true);
            Check(s.State == "failed" && s.Reason!.Contains("conexão"), "consulta manual explica: " + s.Reason);
        }
    }

    sealed class UpdateStateReader {
        public readonly DateTime Next; public readonly int Streak;
        public UpdateStateReader(string data) {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(data, "updates", "state.json")));
            Next = doc.RootElement.GetProperty("NextCheckUtc").GetDateTime().ToUniversalTime(); Streak = doc.RootElement.GetProperty("ErrorStreak").GetInt32();
        }
    }

    static async Task Downloads(string root) {
        // Hash errado, tamanho errado: nada é executado, a falha é contada.
        foreach (var (name, sha, size) in new (string, string?, long?)[] { ("hash", new string('b', 64), null), ("tamanho-menor", null, 10), ("tamanho-maior", null, 1L << 25) }) {
            using var rig = Rig.Create(Path.Combine(root, "dl-" + name), BuildPackage(root, "0.29.0", manifestSha: sha, manifestSize: size));
            var s = await rig.Service.Check(true); Check(s.Latest == "0.29.0", "oferta existe: " + name);
            s = await rig.Service.Apply(true);
            Check(s.State == "failed" && rig.Started.Count == 0 && rig.Shutdowns == 0 && rig.Service.FailuresOf("0.29.0") == 1, "pacote com " + name + " errado é recusado e contado: " + s.State);
            Check(!Directory.EnumerateFiles(Path.Combine(rig.Data, "updates"), "*.zip", SearchOption.AllDirectories).Any() && !Directory.EnumerateFiles(Path.Combine(rig.Data, "updates"), "*.part", SearchOption.AllDirectories).Any(), "nada sobra do download recusado");
        }
        // ZIP malicioso (com hash coerente no versao.json: quem controla a release controla os dois).
        var evil = Path.Combine(root, "evil.txt");
        var cases = new (string, (string, byte[])[])[] {
            ("pontos", [("StreemuPlay/../evil.txt", [1])]), ("pontos-contrabarra", [("StreemuPlay\\..\\..\\evil.txt", [1])]),
            ("absoluto", [("/evil.txt", [1])]), ("unidade", [("C:\\evil.txt", [1])]), ("ads", [("StreemuPlay/LEIA-ME.md:oculto", [1])]),
            ("fora-da-pasta", [("OutraPasta/x.txt", [1])]), ("nao-listado", [("StreemuPlay/extra.dll", [1])]), ("nome-reservado", [("StreemuPlay/CON.txt", [1])]) };
        foreach (var (name, extra) in cases) {
            using var rig = Rig.Create(Path.Combine(root, "mal-" + name), BuildPackage(root, "0.29.0", extraUnlisted: extra));
            await rig.Service.Check(true); var s = await rig.Service.Apply(true);
            Check(s.State == "failed" && rig.Started.Count == 0, "zip malicioso recusado: " + name + " -> " + s.State);
            Check(!File.Exists(evil) && !File.Exists(Path.Combine(Path.GetDirectoryName(rig.Data)!, "evil.txt")), "nada escrito fora da pasta: " + name);
        }
        foreach (var (name, package) in new (string, TestPackage)[] { ("release-hash", BuildPackage(root, "0.29.0", corruptListedHash: true)), ("outra-plataforma", BuildPackage(root, "0.29.0", runtime: "win-arm64")),
            ("outro-produto", BuildPackage(root, "0.29.0", product: "Outro")), ("release-outra-versao", BuildPackage(root, "0.29.0", releaseVersion: "0.29.1")) }) {
            using var rig = Rig.Create(Path.Combine(root, "mal2-" + name), package);
            var check = await rig.Service.Check(true);
            var s = check.Latest == null || check.State == "failed" ? check : await rig.Service.Apply(true);
            Check(rig.Started.Count == 0 && (s.State == "failed" || !s.CanApply), "pacote incoerente recusado: " + name + " -> " + s.State);
        }
        // Redirecionamento: para host fora da lista é recusado; para host da lista funciona.
        using (var rig = Rig.Create(Path.Combine(root, "redir-fora"), null)) {
            var package = BuildPackage(root, "0.29.0"); rig.Server.Serve(package); var normal = rig.Server.Handler;
            rig.Server.Handler = (path, h) => path == "/dl/" + package.ZipName ? (302, [], new() { ["Location"] = rig.Server.Base.Replace("127.0.0.1", "localhost") + "/dl/" + package.ZipName }) : normal(path, h);
            await rig.Service.Check(true); var s = await rig.Service.Apply(true);
            Check(s.State == "failed" && rig.Started.Count == 0 && rig.Server.ZipRequests == 1, "redirecionamento para host fora da lista é recusado antes de seguir");
        }
        using (var rig = Rig.Create(Path.Combine(root, "redir-ok"), null)) {
            var package = BuildPackage(root, "0.29.0"); rig.Server.Serve(package); var normal = rig.Server.Handler;
            rig.Server.Handler = (path, h) => path == "/dl/" + package.ZipName ? (302, [], new() { ["Location"] = "/dl/real-" + package.ZipName }) : path == "/dl/real-" + package.ZipName ? (200, package.Zip, null) : normal(path, h);
            await rig.Service.Check(true); var s = await rig.Service.Apply(true);
            Check(s.State == "installing", "redirecionamento para host da lista funciona: " + s.State + " " + s.Reason);
        }
        using (var rig = Rig.Create(Path.Combine(root, "redir-versao"), null)) {
            var package = BuildPackage(root, "0.29.0"); rig.Server.Serve(package); var normal = rig.Server.Handler;
            rig.Server.Handler = (path, h) => path == "/dl/versao.json" ? (302, [], new() { ["Location"] = "http://example.invalid/versao.json" }) : normal(path, h);
            var s = await rig.Service.Check(true);
            Check(s.Latest == null && s.State == "failed", "versao.json redirecionado para fora não vira oferta");
        }
        // URL do asset fora do endereço fixo da release: ignorada.
        using (var rig = Rig.Create(Path.Combine(root, "asset-livre"), null)) {
            var package = BuildPackage(root, "0.29.0");
            rig.Server.Handler = (path, _) => path == "/latest"
                ? (200, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { tag_name = "v0.29.0", draft = false, prerelease = false, assets = new object[] {
                    new { name = "versao.json", browser_download_url = rig.Server.Base + "/outro/versao.json" } } })), null) : (404, [], null);
            var s = await rig.Service.Check(true);
            Check(s.Latest == null && rig.Server.ManifestRequests == 0, "URL fora do prefixo da release não é seguida");
        }
        // Limites de tamanho.
        using (var rig = Rig.Create(Path.Combine(root, "limite"), null)) {
            var package = BuildPackage(root, "0.29.0"); rig.Server.Serve(package); var normal = rig.Server.Handler;
            rig.Server.Handler = (path, h) => path == "/latest" ? (200, new byte[(1 << 20) + 10], null) : normal(path, h);
            var s = await rig.Service.Check(true); Check(s.Latest == null && s.State == "failed", "resposta de release grande demais é recusada");
            rig.Server.Handler = (path, h) => path == "/dl/versao.json" ? (200, new byte[(64 << 10) + 10], null) : normal(path, h);
            s = await rig.Service.Check(true); Check(s.Latest == null, "versao.json grande demais é recusado");
        }
        // Reaproveita download válido; ETag evita repetir a consulta inteira.
        var keep = Path.Combine(root, "reuso"); var shared = BuildPackage(root, "0.29.0");
        using (var rig = Rig.Create(keep, shared)) {
            await rig.Service.Check(true); var s = await rig.Service.Apply(true); Check(rig.Server.ZipRequests == 1, "primeiro download");
            Check(Directory.Exists(Path.Combine(keep, "updates", "0.29.0")), "versão guardada até a confirmação");
        }
        using (var rig = Rig.Create(keep, shared)) {
            await rig.Service.Check(true); await rig.Service.Apply(true);
            Check(rig.Server.ZipRequests == 0 && rig.Started.Count == 1, "reaberto no meio: reaproveita o pacote já conferido");
        }
        using (var rig = Rig.Create(Path.Combine(root, "etag"), shared)) {
            await rig.Service.Check(true); Check(rig.Server.Requests == 2, "primeira consulta");
            rig.Now = rig.Now.AddHours(30); await rig.Service.Check(false);
            Check(rig.Headers("If-None-Match") == "\"etag-1\"", "usa ETag na consulta seguinte");
            Check(rig.Service.Status().Latest == "0.29.0", "304 mantém a oferta");
        }
    }
    static string? Headers(this Rig rig, string name) { lock (rig.Server.Headers) return rig.Server.Headers.Select(h => h[name]).LastOrDefault(v => v != null); }

    static async Task Gates(string root) {
        var package = BuildPackage(root, "0.29.0");
        var gates = new (string, Action<Rig, bool>)[] { ("jogo", (r, v) => r.Game = v), ("sessão", (r, v) => r.Session = v), ("verificação de telas", (r, v) => r.DisplayVerification = v),
            ("live", (r, v) => r.Live = v), ("launcher", (r, v) => r.Launcher = v), ("TV", (r, v) => r.Tv = v), ("pareamento", (r, v) => r.Pairing = v),
            ("instalação na TV", (r, v) => r.TvInstalling = v), ("gravação", (r, v) => r.Capturing = v) };
        foreach (var (name, set) in gates) {
            using var rig = Rig.Create(Path.Combine(root, "gate-" + name), package);
            set(rig, true);
            await rig.Service.Check(true);
            var s = await rig.Service.Apply(true);
            Check(s.State == "ready" && s.Blockers.Length == 1 && rig.Started.Count == 0 && rig.Shutdowns == 0, "trava de ociosidade (" + name + ") impede e explica: " + s.State + " " + string.Join("|", s.Blockers));
            Check(s.Blockers[0].Length > 10, "motivo em português: " + s.Blockers[0]);
            await rig.Service.Tick(CancellationToken.None);
            Check(rig.Started.Count == 0, "automático também espera (" + name + ")");
            set(rig, false);
            s = await rig.Service.Apply(false);
            Check(s.State == "installing" && rig.Started.Count == 1, "livre de novo, instala (" + name + "): " + s.State);
        }
        // Reconferência no último instante: o sinal liga depois da primeira olhada e antes do instalador.
        foreach (var (name, set) in gates) {
            using var rig = Rig.Create(Path.Combine(root, "late-" + name), package);
            await rig.Service.Check(true);
            rig.BeforeAction = () => set(rig, true);
            var s = await rig.Service.Apply(true);
            Check(s.State == "ready" && rig.Started.Count == 0 && rig.Shutdowns == 0 && s.Blockers.Length == 1, "reconferência no último instante (" + name + "): " + s.State);
        }
        // Sinal que falha ao ser lido conta como ocupado; sem sinal configurado, livre.
        Check(UpdateGate.Blockers(new UpdateIdleSignals()).Count == 0, "sem sinal configurado, livre");
        Check(UpdateGate.Blockers(new UpdateIdleSignals { LiveOn = () => throw new InvalidOperationException() }).Count == 1, "sinal que falha conta como ocupado");
    }

    static async Task Policy(string root) {
        var package = BuildPackage(root, "0.29.0");
        // Desligado: nenhuma consulta sozinha, nem pelo laço, nem ao aplicar. Procurar agora funciona a pedido.
        using (var rig = Rig.Create(Path.Combine(root, "off"), package)) {
            rig.Auto = false;
            await rig.Service.Tick(CancellationToken.None); await rig.Service.Check(false); await rig.Service.Apply(false);
            Check(rig.Server.Requests == 0, "desligado: zero requisições");
            var s = await rig.Service.Check(true);
            Check(rig.Server.Requests == 2 && s.Latest == "0.29.0" && !s.Enabled, "Procurar agora funciona com o interruptor desligado");
            await rig.Service.Tick(CancellationToken.None); s = await rig.Service.Apply(false);
            Check(rig.Started.Count == 0 && rig.Server.ZipRequests == 0, "desligado não baixa nem instala sozinho");
            s = await rig.Service.Apply(true);
            Check(s.State == "installing" && rig.Started.Count == 1, "Atualizar agora funciona a pedido: " + s.State);
        }
        // Ligado: o laço procura, baixa e instala sozinho quando livre; não repete a consulta antes do intervalo.
        using (var rig = Rig.Create(Path.Combine(root, "auto"), package)) {
            await rig.Service.Tick(CancellationToken.None);
            Check(rig.Started.Count == 1 && rig.Shutdowns == 1, "ligado e livre: atualiza sozinho");
            var before = rig.Server.Requests; rig.Now = rig.Now.AddMinutes(30); await rig.Service.Check(false);
            Check(rig.Server.Requests == before, "não consulta de novo antes do intervalo");
        }
        // Cópia portátil: só avisa.
        using (var rig = Rig.Create(Path.Combine(root, "portatil"), package, portable: true)) {
            var s = await rig.Service.Check(true);
            Check(s.Portable && s.Latest == "0.29.0" && s.State == "available" && !s.CanApply, "portátil vê a versão nova");
            await rig.Service.Tick(CancellationToken.None); s = await rig.Service.Apply(true);
            Check(rig.Server.ZipRequests == 0 && rig.Started.Count == 0 && rig.Shutdowns == 0 && s.Reason!.Contains("portátil"), "portátil não baixa nem instala: " + s.Reason);
        }
        // Duas falhas seguidas: não tenta sozinho de novo; manual ainda pode.
        using (var rig = Rig.Create(Path.Combine(root, "duas"), BuildPackage(root, "0.29.0", manifestSha: new string('c', 64)))) {
            await rig.Service.Tick(CancellationToken.None); Check(rig.Service.FailuresOf("0.29.0") == 1 && rig.Server.ZipRequests == 1, "primeira falha");
            rig.Now = rig.Now.AddDays(2); await rig.Service.Tick(CancellationToken.None);
            Check(rig.Service.FailuresOf("0.29.0") == 2 && rig.Server.ZipRequests == 2, "segunda falha");
            rig.Now = rig.Now.AddDays(2); await rig.Service.Tick(CancellationToken.None);
            Check(rig.Server.ZipRequests == 2 && rig.Started.Count == 0, "depois de 2 falhas não tenta sozinho de novo");
            await rig.Service.Apply(true); Check(rig.Server.ZipRequests == 3, "Atualizar agora ainda tenta");
        }
        // Manual: folga curta entre duas consultas seguidas.
        using (var rig = Rig.Create(Path.Combine(root, "folga"), package, manualCooldown: TimeSpan.FromSeconds(30))) {
            await rig.Service.Check(true); var n = rig.Server.Requests; await rig.Service.Check(true);
            Check(rig.Server.Requests == n, "Procurar agora repetido dentro da folga não bate no servidor");
            rig.Now = rig.Now.AddMinutes(1); await rig.Service.Check(true); Check(rig.Server.Requests > n, "depois da folga consulta");
        }
        // Falha ao iniciar o instalador não derruba o app nem fecha nada.
        using (var rig = Rig.Create(Path.Combine(root, "sem-powershell"), package)) {
            rig.Service.Dispose();
            rig.Service = new UpdateService(new UpdateOptions { DataDirectory = rig.Data, Current = new Version(0, 28, 5), AutoEnabled = () => true, Signals = new UpdateIdleSignals(), Source = rig.Server.Source(),
                InstallDirectory = rig.Data, RunningDirectory = rig.Data, Shutdown = () => rig.Shutdowns++, Starter = new Exploding(), Clock = () => rig.Now });
            await rig.Service.Check(true); var s = await rig.Service.Apply(true);
            Check(s.State == "failed" && rig.Shutdowns == 0, "instalador que não inicia: falha sem fechar o app: " + s.State);
        }
    }
    sealed class Exploding : IUpdateProcessStarter { public void Start(System.Diagnostics.ProcessStartInfo info) => throw new System.ComponentModel.Win32Exception("falha de teste"); }

    static async Task Results(string root) {
        // O resultado do instalador novo é lido uma vez: "Atualizado" ou o motivo, e a falha entra na conta.
        var data = Path.Combine(root, "resultado"); Directory.CreateDirectory(Path.Combine(data, "updates"));
        void Write(string status, string? reason = null) => File.WriteAllText(UpdateService.ResultPath(data), JsonSerializer.Serialize(new { status, from = "0.28.5", to = "0.29.0", reason, atUtc = DateTime.UtcNow, counted = false }));
        Write("ok");
        using (var rig = Rig.Create(data, null)) {
            var n = rig.Service.Status().Notice; Check(n is { Kind: "updated", Version: "0.29.0" }, "avisa que atualizou");
            Check(rig.Service.FailuresOf("0.29.0") == 0, "sucesso não conta falha");
            rig.Service.AcknowledgeNotice(); Check(rig.Service.Status().Notice == null && !File.Exists(UpdateService.ResultPath(data)), "aviso mostrado uma vez");
        }
        Write("rolledback", "A versão nova não confirmou que abriu.");
        using (var rig = Rig.Create(data, null)) {
            var n = rig.Service.Status().Notice; Check(n is { Kind: "failed" } && n.Reason!.Contains("confirmou"), "avisa a falha com o motivo");
            Check(rig.Service.FailuresOf("0.29.0") == 1, "falha entra na conta");
        }
        using (var rig = Rig.Create(data, null)) Check(rig.Service.FailuresOf("0.29.0") == 1 && rig.Service.Status().Notice != null, "reabrir de novo não conta a mesma falha duas vezes");
        Write("failed", "O programa estava aberto.");
        using (var rig = Rig.Create(data, null)) Check(rig.Service.FailuresOf("0.29.0") == 2, "resultado novo soma uma falha: " + rig.Service.FailuresOf("0.29.0"));
        Write("failed", "de novo");
        using (var rig = Rig.Create(data, BuildPackage(root, "0.29.0"))) {
            Check(rig.Service.FailuresOf("0.29.0") == 3, "outra falha somada");
            await rig.Service.Tick(CancellationToken.None);
            Check(rig.Started.Count == 0 && rig.Server.ZipRequests == 0, "versão que falhou 2 ou mais vezes não é tentada sozinha depois de reabrir");
        }
        File.WriteAllText(UpdateService.ResultPath(data), JsonSerializer.Serialize(new { status = "aborted", from = "0.28.5", to = "0.30.0", reason = "O programa não fechou a tempo; nada foi alterado.", atUtc = DateTime.UtcNow, counted = false }));
        using (var rig = Rig.Create(data, null)) {
            Check(rig.Service.FailuresOf("0.30.0") == 0, "instalador que desistiu sem mudar nada não conta falha da versão");
            Check(rig.Service.Status().Notice is { Kind: "failed" } n && n.Reason!.Contains("nada foi alterado"), "mas a pessoa vê o motivo");
        }
        File.WriteAllText(UpdateService.ResultPath(data), "{ isto não é json");
        using (var rig = Rig.Create(data, null)) Check(rig.Service.Status().Notice == null, "resultado ilegível é ignorado");
        UpdateService.WriteHealth(data, "0.29.0", 77);
        using var health = JsonDocument.Parse(File.ReadAllText(UpdateService.HealthPath(data)));
        Check(health.RootElement.GetProperty("version").GetString() == "0.29.0" && health.RootElement.GetProperty("pid").GetInt32() == 77, "arquivo de saúde gravado pelo host");
    }

    // --- Atualização em segundo plano, encerramento, falhas que contam ou não, cancelamento, verdade do estado e arquivos ---
    static async Task Within(Task task) {
        if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(30))) != task) throw new Exception("tempo esgotado esperando o trabalho em segundo plano");
        await task;
    }
    static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    // Segura a resposta dos caminhos escolhidos até o teste liberar (sem sleeps: tudo por sinal).
    static void Hold(Rig rig, Func<string, bool> match, TaskCompletionSource entered, TaskCompletionSource release) {
        var normal = rig.Server.Handler;
        rig.Server.Handler = (path, headers) => { if (match(path)) { entered.TrySetResult(); release.Task.Wait(TimeSpan.FromSeconds(30)); } return normal(path, headers); };
    }
    static int StateFailures(string data) {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(data, "updates", "state.json")));
        return doc.RootElement.GetProperty("Failures").EnumerateObject().Sum(p => p.Value.GetInt32());
    }
    static void WriteResult(string data, string status, DateTime at, string to = "0.29.0", string? reason = "motivo de teste") =>
        File.WriteAllText(UpdateService.ResultPath(data), JsonSerializer.Serialize(new { status, from = "0.28.5", to, reason, atUtc = at, counted = false }));

    static async Task Background(string root) {
        var package = BuildPackage(root, "0.29.0");
        // Dois cliques e o laço com o download parado: um download, um instalador, resposta imediata mostrando o trabalho.
        using (var rig = Rig.Create(Path.Combine(root, "bg-um"), package)) {
            await rig.Service.Check(true);
            var entered = Signal(); var release = Signal(); Hold(rig, p => p.EndsWith(".zip"), entered, release);
            var first = rig.Service.StartApply(CancellationToken.None);
            Check(first.State == "downloading" && first.Working && !first.CanApply, "StartApply responde na hora com o download em andamento: " + first.State);
            await Within(entered.Task);
            var second = rig.Service.StartApply(CancellationToken.None);
            Check(second.State == "downloading" && second.Working, "segundo clique mostra o estado real: " + second.State);
            await rig.Service.Tick(CancellationToken.None);
            var manual = await rig.Service.Apply(true); var check = await rig.Service.Check(true);
            Check(manual.State == "downloading" && check.State == "downloading", "Apply e Check com tudo ocupado mostram o estado real");
            Check(rig.Server.ZipRequests == 1, "clique duplo e laço não geram segundo download");
            release.SetResult(); await Within(rig.Service.Idle);
            var s = rig.Service.Status();
            Check(rig.Server.ZipRequests == 1 && rig.Started.Count == 1 && rig.Shutdowns == 1 && s.State == "installing" && !s.CanApply, "um download, um instalador: " + s.State + " " + s.Reason);
        }
        // O token da vida do app cancela o download sem contar falha, e libera para um novo pedido.
        using (var rig = Rig.Create(Path.Combine(root, "bg-cancela"), package)) {
            await rig.Service.Check(true);
            var entered = Signal(); var release = Signal(); Hold(rig, p => p.EndsWith(".zip"), entered, release);
            using var life = new CancellationTokenSource();
            rig.Service.StartApply(life.Token); await Within(entered.Task);
            life.Cancel(); release.SetResult(); await Within(rig.Service.Idle);
            var s = rig.Service.Status();
            Check(s.State == "available" && !s.Working && rig.Service.FailuresOf("0.29.0") == 0 && rig.Started.Count == 0, "encerramento do app cancela sem falha: " + s.State);
            rig.Service.StartApply(CancellationToken.None); await Within(rig.Service.Idle);
            Check(rig.Started.Count == 1 && rig.Server.ZipRequests == 2, "depois do cancelamento, novo pedido baixa e instala");
        }
        // Exceção inesperada em segundo plano: failed com mensagem, nada preso, e o pedido seguinte funciona.
        using (var rig = Rig.Create(Path.Combine(root, "bg-erro"), package)) {
            await rig.Service.Check(true);
            rig.ExclusiveOverride = _ => throw new NotSupportedException("falha de teste");
            rig.Service.StartApply(CancellationToken.None); await Within(rig.Service.Idle);
            var s = rig.Service.Status();
            Check(s.State == "failed" && !string.IsNullOrEmpty(s.Reason) && !s.Working && rig.Started.Count == 0 && rig.Shutdowns == 0, "exceção inesperada vira failed: " + s.State);
            rig.ExclusiveOverride = null; rig.Service.StartApply(CancellationToken.None); await Within(rig.Service.Idle);
            Check(rig.Service.Status().State == "installing" && rig.Started.Count == 1, "depois da falha o trabalho foi liberado");
        }
        // Reiniciou: sem oferta em memória, "Atualizar agora" consulta antes e segue no mesmo trabalho.
        var data = Path.Combine(root, "bg-reinicio");
        using (var rig = Rig.Create(data, package)) await rig.Service.Check(true);
        using (var rig = Rig.Create(data, package)) {
            var s = rig.Service.Status();
            Check(s.Latest == "0.29.0" && s.State == "available" && s.CanApply, "depois de reiniciar a versão conhecida pode ser instalada: " + s.State);
            s = rig.Service.StartApply(CancellationToken.None);
            Check(s.State == "checking" && s.Working, "mostra que está consultando: " + s.State);
            await Within(rig.Service.Idle);
            Check(rig.Service.Status().State == "installing" && rig.Started.Count == 1 && rig.Server.ZipRequests == 1, "consultou, baixou e entregou ao instalador no mesmo trabalho");
        }
        // Consulta que falha mostra o motivo.
        using (var rig = Rig.Create(data, package)) {
            rig.Server.Handler = (_, _) => (500, [], null);
            rig.Service.StartApply(CancellationToken.None); await Within(rig.Service.Idle);
            var s = rig.Service.Status();
            Check(s.State == "failed" && s.Reason!.Contains("500") && rig.Started.Count == 0, "consulta que falha mostra o motivo: " + s.Reason);
        }
        // Cópia portátil: responde na hora, sem trabalho.
        using (var rig = Rig.Create(Path.Combine(root, "bg-portatil"), package, portable: true)) {
            await rig.Service.Check(true);
            var s = rig.Service.StartApply(CancellationToken.None);
            Check(!s.Working && s.Reason!.Contains("portátil") && rig.Server.ZipRequests == 0, "portátil não baixa");
            Check(rig.Service.Idle.IsCompleted, "portátil não inicia trabalho");
        }
        // O instalador desistiu sem trocar nada e o host seguiu aberto: sai de "installing", espera e só tenta de novo depois.
        using (var rig = Rig.Create(Path.Combine(root, "u4"), package)) {
            await rig.Service.Check(true); await rig.Service.Apply(true);
            Check(rig.Service.Status().State == "installing" && rig.Started.Count == 1, "instalador entregue");
            WriteResult(rig.Data, "aborted", rig.Now.AddMinutes(-1));
            Check(rig.Service.Status().State == "installing", "resultado antigo (de antes deste envio) é ignorado");
            WriteResult(rig.Data, "failed", rig.Now.AddSeconds(5));
            Check(rig.Service.Status().State == "installing", "só 'aborted' libera (nos outros o instalador mexeu na pasta ou reabriu o app)");
            WriteResult(rig.Data, "aborted", rig.Now.AddSeconds(5), reason: "O programa não fechou a tempo; nada foi alterado.");
            var s = rig.Service.Status();
            Check(s.State == "failed" && s.Reason!.Contains("nada foi alterado") && !File.Exists(UpdateService.ResultPath(rig.Data)), "aborted deste envio libera com o motivo: " + s.State);
            await rig.Service.Tick(CancellationToken.None);
            Check(rig.Started.Count == 1, "automático não repete na hora");
            rig.Now = rig.Now.AddMinutes(31); await rig.Service.Tick(CancellationToken.None);
            Check(rig.Started.Count == 2 && rig.Service.Status().State == "installing" && rig.Service.FailuresOf("0.29.0") == 0, "depois da espera tenta de novo, sem contar falha");
        }
    }

    static async Task Shutdowns(string root) {
        var package = BuildPackage(root, "0.29.0");
        // Shutdown chama Dispose na mesma pilha, com o trabalho em curso: termina sem exceção e fica installing.
        foreach (var background in new[] { false, true }) {
            using var rig = Rig.Create(Path.Combine(root, "sd-" + background), package);
            rig.OnShutdown = () => rig.Service.Dispose();
            await rig.Service.Check(true);
            if (background) { rig.Service.StartApply(CancellationToken.None); await Within(rig.Service.Idle); } else await rig.Service.Apply(true);
            var s = rig.Service.Status();
            Check(s.State == "installing" && rig.Started.Count == 1 && rig.Shutdowns == 1, "Shutdown = Dispose termina e fica installing: " + s.State + " " + s.Reason);
            rig.Service.Dispose();
            var before = rig.Server.Requests;
            await rig.Service.Check(true); await rig.Service.Apply(true); await rig.Service.Tick(CancellationToken.None); rig.Service.StartApply(CancellationToken.None);
            Check(rig.Server.Requests == before && rig.Started.Count == 1 && rig.Service.Status().State == "installing", "depois de descartado e instalando, nada novo começa");
            rig.Service.Start(TimeSpan.Zero);
        }
        using (var rig = Rig.Create(Path.Combine(root, "sd-laco"), package)) {
            rig.Service.Start(TimeSpan.FromHours(1)); rig.Service.Start(TimeSpan.FromHours(1));
            rig.Service.Dispose(); rig.Service.Dispose();
        }
        // Erro DEPOIS de o instalador iniciar (Exclusive, Shutdown ou tipo inesperado) nunca muda "installing" nem inicia outro.
        var late = new (string, Exception)[] { ("jogo", new InvalidOperationException("Encerre o jogo antes de atualizar a biblioteca.")), ("io", new IOException("falha de teste")), ("tipo", new NotSupportedException("falha de teste")) };
        foreach (var (name, error) in late) {
            using var rig = Rig.Create(Path.Combine(root, "depois-" + name), package);
            rig.ExclusiveOverride = async action => { action(); await Task.Yield(); throw error; };
            await rig.Service.Check(true); var s = await rig.Service.Apply(true);
            Check(s.State == "installing" && s.Reason == null && rig.Started.Count == 1 && rig.Shutdowns == 1, "erro depois da ação (" + name + ") não desfaz installing: " + s.State + " " + s.Reason);
            var before = rig.Server.Requests;
            await rig.Service.Check(true); await rig.Service.Apply(true); await rig.Service.Tick(CancellationToken.None); rig.Service.StartApply(CancellationToken.None);
            Check(rig.Started.Count == 1 && rig.Server.Requests == before && rig.Service.Status().State == "installing", "installing não inicia nada nem troca a fase (" + name + ")");
        }
        using (var rig = Rig.Create(Path.Combine(root, "depois-shutdown"), package)) {
            rig.OnShutdown = () => throw new InvalidOperationException("parar falhou");
            await rig.Service.Check(true); var s = await rig.Service.Apply(true);
            Check(s.State == "installing" && rig.Started.Count == 1, "Shutdown que lança não desfaz installing: " + s.State);
        }
        // Antes da ação o erro de "jogo" continua sendo trava: o instalador não foi iniciado.
        using (var rig = Rig.Create(Path.Combine(root, "antes-jogo"), package)) {
            rig.ExclusiveOverride = _ => throw new InvalidOperationException("Encerre o jogo antes de atualizar a biblioteca.");
            await rig.Service.Check(true); var s = await rig.Service.Apply(true);
            Check(s.State == "ready" && s.Blockers.Length == 1 && rig.Started.Count == 0, "erro de jogo antes da ação vira trava: " + s.State);
        }
    }

    sealed class CountingExploder : IUpdateProcessStarter { public int Calls; public void Start(System.Diagnostics.ProcessStartInfo info) { Calls++; throw new System.ComponentModel.Win32Exception("falha de teste"); } }

    static async Task Faults(string root) {
        var package = BuildPackage(root, "0.29.0");
        // Erro de rede repetido: não conta em Failures (nem no state.json), mas a espera cresce; manual ignora a espera.
        using (var rig = Rig.Create(Path.Combine(root, "rede"), package)) {
            var normal = rig.Server.Handler;
            rig.Server.Handler = (path, h) => path.EndsWith(".zip") ? (500, [], null) : normal(path, h);
            await rig.Service.Tick(CancellationToken.None);
            var s = rig.Service.Status();
            Check(s.State == "failed" && s.Reason!.Contains("conexão") && rig.Service.FailuresOf("0.29.0") == 0 && StateFailures(rig.Data) == 0 && rig.Server.ZipRequests == 1, "erro de rede não conta: " + s.Reason);
            await rig.Service.Tick(CancellationToken.None); Check(rig.Server.ZipRequests == 1, "respeita a espera");
            rig.Now = rig.Now.AddMinutes(31); await rig.Service.Tick(CancellationToken.None); Check(rig.Server.ZipRequests == 2, "depois da espera tenta de novo");
            rig.Now = rig.Now.AddMinutes(31); await rig.Service.Tick(CancellationToken.None); Check(rig.Server.ZipRequests == 2, "a espera cresceu");
            rig.Now = rig.Now.AddMinutes(30); await rig.Service.Tick(CancellationToken.None); Check(rig.Server.ZipRequests == 3 && rig.Service.FailuresOf("0.29.0") == 0, "terceira tentativa, ainda sem contar");
            await rig.Service.Apply(true); Check(rig.Server.ZipRequests == 4, "manual ignora a espera");
            rig.Server.Handler = normal; rig.Now = rig.Now.AddHours(5); await rig.Service.Tick(CancellationToken.None);
            Check(rig.Started.Count == 1 && rig.Service.Status().State == "installing", "voltou a rede: instala sozinho: " + rig.Service.Status().State);
        }
        // Queda no meio do download (conexão cortada com o tamanho prometido): rede, não integridade.
        using (var rig = Rig.Create(Path.Combine(root, "queda"), package)) {
            var drop = new TcpListener(IPAddress.Loopback, 0); drop.Start(); var port = ((IPEndPoint)drop.LocalEndpoint).Port;
            try {
                _ = Task.Run(async () => {
                    try {
                        while (true) {
                            using var client = await drop.AcceptTcpClientAsync(); var stream = client.GetStream();
                            await stream.ReadAtLeastAsync(new byte[4096], 1);
                            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {package.Zip.Length}\r\nConnection: close\r\n\r\n"));
                            await stream.WriteAsync(package.Zip.AsMemory(0, package.Zip.Length / 2));
                        }
                    } catch { }
                });
                var normal = rig.Server.Handler;
                rig.Server.Handler = (path, h) => path.EndsWith(".zip") ? (302, [], new() { ["Location"] = $"http://127.0.0.1:{port}/dl/" + package.ZipName }) : normal(path, h);
                await rig.Service.Check(true); var s = await rig.Service.Apply(true);
                Check(s.State == "failed" && s.Reason!.Contains("conexão") && rig.Service.FailuresOf("0.29.0") == 0, "queda de conexão é rede e não conta: " + s.State + " " + s.Reason);
            } finally { drop.Stop(); }
        }
        // Disco ou permissão: mensagem própria, não conta.
        using (var rig = Rig.Create(Path.Combine(root, "disco"), package)) {
            File.WriteAllText(Path.Combine(rig.Data, "updates", "0.29.0"), "ocupa o lugar da pasta");
            await rig.Service.Check(true); var s = await rig.Service.Apply(true);
            Check(s.State == "failed" && s.Reason!.Contains("disco") && rig.Service.FailuresOf("0.29.0") == 0, "disco tem mensagem própria e não conta: " + s.Reason);
        }
        // Hash errado conta.
        using (var rig = Rig.Create(Path.Combine(root, "hash"), BuildPackage(root, "0.29.0", manifestSha: new string('d', 64)))) {
            await rig.Service.Tick(CancellationToken.None);
            Check(rig.Service.FailuresOf("0.29.0") == 1 && StateFailures(rig.Data) == 1, "hash errado conta");
        }
        // Falha ao iniciar o instalador no automático: espera, sem contar e sem repetir a cada minuto.
        using (var rig = Rig.Create(Path.Combine(root, "starter"), package)) {
            rig.Service.Dispose(); var exploder = new CountingExploder();
            rig.Service = new UpdateService(new UpdateOptions { DataDirectory = rig.Data, Current = new Version(0, 28, 5), AutoEnabled = () => true, Signals = new UpdateIdleSignals(), Source = rig.Server.Source(),
                InstallDirectory = rig.Data, RunningDirectory = rig.Data, Starter = exploder, Clock = () => rig.Now, Jitter = () => 0, MaxJitter = TimeSpan.FromMinutes(10), ManualCooldown = TimeSpan.Zero });
            await rig.Service.Tick(CancellationToken.None); await rig.Service.Tick(CancellationToken.None);
            Check(exploder.Calls == 1 && rig.Service.Status().State == "failed" && rig.Service.FailuresOf("0.29.0") == 0, "falha ao iniciar espera em vez de repetir: " + exploder.Calls);
            rig.Now = rig.Now.AddMinutes(31); await rig.Service.Tick(CancellationToken.None);
            Check(exploder.Calls == 2, "depois da espera tenta de novo");
        }
        // Reverify que acusa mudança no pacote conta (integridade) e também espera no automático.
        using (var rig = Rig.Create(Path.Combine(root, "reverify"), package)) {
            var calls = 0;
            rig.BeforeAction = () => { if (calls++ == 0) File.AppendAllBytes(Path.Combine(rig.Data, "updates", "0.29.0", package.ZipName), [1, 2, 3]); };
            await rig.Service.Tick(CancellationToken.None); await rig.Service.Tick(CancellationToken.None);
            Check(calls == 1 && rig.Started.Count == 0 && rig.Service.FailuresOf("0.29.0") == 1, "Reverify falhando conta uma vez e espera: " + calls);
            rig.Now = rig.Now.AddMinutes(31); await rig.Service.Tick(CancellationToken.None);
            Check(rig.Started.Count == 1 && rig.Server.ZipRequests == 2, "depois da espera baixa de novo e instala");
        }
    }

    static async Task Cancellation(string root) {
        var package = BuildPackage(root, "0.29.0");
        // Cancelar a consulta manual sai de "checking".
        using (var rig = Rig.Create(Path.Combine(root, "cancela-consulta"), package)) {
            var entered = Signal(); var release = Signal(); Hold(rig, p => p == "/latest", entered, release);
            using var cts = new CancellationTokenSource();
            var pending = rig.Service.Check(true, cts.Token); await Within(entered.Task);
            var s = rig.Service.Status(); Check(s.State == "checking" && s.Working, "consultando");
            cts.Cancel(); release.SetResult();
            try { await Within(pending); Check(false, "consulta cancelada devia lançar"); } catch (OperationCanceledException) { }
            s = rig.Service.Status(); Check(s.State == "idle" && !s.Working && s.Reason == null, "cancelar sai de checking: " + s.State);
            Check((await rig.Service.Check(true)).Latest == "0.29.0", "nada ficou preso: consulta seguinte funciona");
        }
        // Um estado "pronto, esperando" útil não se perde por causa de uma consulta cancelada.
        using (var rig = Rig.Create(Path.Combine(root, "cancela-pronto"), package)) {
            await rig.Service.Check(true); rig.Game = true; var ready = await rig.Service.Apply(true);
            Check(ready.State == "ready" && ready.Blockers.Length == 1, "pronto e esperando o jogo");
            var entered = Signal(); var release = Signal(); Hold(rig, p => p == "/latest", entered, release);
            using var cts = new CancellationTokenSource();
            var pending = rig.Service.Check(true, cts.Token); await Within(entered.Task);
            cts.Cancel(); release.SetResult();
            try { await Within(pending); } catch (OperationCanceledException) { }
            var s = rig.Service.Status(); Check(s.State == "ready" && s.Blockers.Length == 1 && !s.Working, "cancelar devolve o estado de antes: " + s.State);
        }
    }

    static async Task Truth(string root) {
        var package = BuildPackage(root, "0.29.0");
        // "Versão mais recente" só com consulta bem-sucedida: antes da consulta, com 404 ou com erro não há prova.
        using (var rig = Rig.Create(Path.Combine(root, "verdade-igual"), package, "0.29.0")) {
            Check(!rig.Service.Status().UpToDate, "antes de consultar não afirma");
            var s = await rig.Service.Check(true); Check(s.UpToDate && s.Latest == null, "consulta bem-sucedida sem versão nova afirma");
            rig.Server.Handler = (_, _) => (500, [], null);
            rig.Now = rig.Now.AddHours(7); s = await rig.Service.Check(true);
            Check(!s.UpToDate && s.State == "failed", "depois de um erro deixa de afirmar");
        }
        using (var rig = Rig.Create(Path.Combine(root, "verdade-404"), null)) {
            var s = await rig.Service.Check(true); Check(!s.UpToDate && s.LastChecked != null, "404 não prova versão mais recente");
        }
        // NoRelease limpa versão conhecida, oferta e pacote.
        using (var rig = Rig.Create(Path.Combine(root, "sem-release"), package)) {
            await rig.Service.Check(true); rig.Game = true; await rig.Service.Apply(true);
            Check(rig.Service.Status().State == "ready", "pacote guardado");
            rig.Server.Handler = (_, _) => (404, [], null); rig.Game = false;
            var s = await rig.Service.Check(true);
            Check(s.Latest == null && s.State == "idle" && !s.CanApply && !s.UpToDate, "NoRelease limpa a versão conhecida: " + s.State + " " + s.Latest);
            using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(rig.Data, "updates", "state.json"))))
                Check(doc.RootElement.GetProperty("LatestVersion").ValueKind == JsonValueKind.Null, "state.json também limpou LatestVersion");
            s = await rig.Service.Apply(true);
            Check(rig.Started.Count == 0 && s.Reason == "Nenhuma atualização para instalar.", "sem oferta nem pacote guardado não instala: " + s.Reason);
        }
        // Automático ocupado não baixa; manual ocupado baixa.
        using (var rig = Rig.Create(Path.Combine(root, "auto-ocupado"), package)) {
            rig.Game = true;
            await rig.Service.Tick(CancellationToken.None);
            var s = rig.Service.Status();
            Check(rig.Server.ZipRequests == 0 && s.State == "available", "automático ocupado não baixa: " + s.State);
            await rig.Service.Apply(true); Check(rig.Server.ZipRequests == 1 && rig.Service.Status().State == "ready", "manual ocupado baixa");
            await rig.Service.Tick(CancellationToken.None); Check(rig.Started.Count == 0 && rig.Server.ZipRequests == 1, "automático segue esperando");
            rig.Game = false; await rig.Service.Tick(CancellationToken.None); Check(rig.Started.Count == 1, "livre, o automático instala o que já foi baixado");
        }
    }

    static async Task Files(string root) {
        var package = BuildPackage(root, "0.29.0");
        // state.json com null e valores absurdos não derruba nem trava.
        var data = Path.Combine(root, "estado-nulo"); Directory.CreateDirectory(Path.Combine(data, "updates"));
        File.WriteAllText(Path.Combine(data, "updates", "state.json"), "{\"Failures\":null,\"ErrorStreak\":-7,\"NextCheckUtc\":\"2099-01-01T00:00:00Z\",\"Etag\":null}");
        using (var rig = Rig.Create(data, package)) {
            Check(rig.Service.FailuresOf("0.29.0") == 0, "Failures null vira vazio");
            await rig.Service.Check(false); Check(rig.Server.Requests == 2, "consulta de novo mesmo com NextCheckUtc absurdo");
            await rig.Service.Apply(false); Check(rig.Started.Count == 1, "e atualiza");
        }
        data = Path.Combine(root, "estado-negativo"); Directory.CreateDirectory(Path.Combine(data, "updates"));
        File.WriteAllText(Path.Combine(data, "updates", "state.json"), "{\"Failures\":{\"0.29.0\":-3}}");
        using (var rig = Rig.Create(data, package)) Check(rig.Service.FailuresOf("0.29.0") == 0, "falhas negativas viram zero");
        // O aviso confirmado apaga o resultado e a cópia .bak; um .bak sozinho nunca traz o aviso de volta.
        data = Path.Combine(root, "bak"); Directory.CreateDirectory(Path.Combine(data, "updates"));
        WriteResult(data, "ok", DateTime.UtcNow);
        using (var rig = Rig.Create(data, null)) {
            Check(rig.Service.Status().Notice != null && File.Exists(UpdateService.ResultPath(data) + ".bak"), "a gravação do resultado deixa .bak");
            rig.Service.AcknowledgeNotice();
            Check(!File.Exists(UpdateService.ResultPath(data)) && !File.Exists(UpdateService.ResultPath(data) + ".bak"), "confirmar apaga o resultado e o .bak");
        }
        using (var rig = Rig.Create(data, null)) Check(rig.Service.Status().Notice == null, "reabrir não traz o aviso de volta");
        File.WriteAllText(UpdateService.ResultPath(data) + ".bak", JsonSerializer.Serialize(new { status = "failed", from = "0.28.5", to = "0.29.0", reason = "velho", atUtc = DateTime.UtcNow, counted = false }));
        using (var rig = Rig.Create(data, null)) {
            Check(rig.Service.Status().Notice == null && rig.Service.FailuresOf("0.29.0") == 0, ".bak sozinho não faz o aviso voltar nem conta falha");
            Check(!File.Exists(UpdateService.ResultPath(data) + ".bak"), ".bak sobrando é removido");
        }
    }
}
