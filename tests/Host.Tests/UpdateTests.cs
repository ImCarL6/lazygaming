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
        public Action? BeforeAction;
        public static Rig Create(string data, TestPackage? package, string current = "0.28.5", bool portable = false, Func<bool>? auto = null, TimeSpan? manualCooldown = null) {
            var rig = new Rig { Data = data };
            if (package != null) rig.Server.Serve(package);
            var install = Path.Combine(data, "Programs", "StreemuPlay");
            rig.Service = new UpdateService(new UpdateOptions {
                DataDirectory = data, Current = Version.Parse(current), Source = rig.Server.Source(), AutoEnabled = auto ?? (() => rig.Auto),
                InstallDirectory = install, RunningDirectory = portable ? Path.Combine(data, "Portatil") : install,
                Clock = () => rig.Now, Jitter = () => 0, MaxJitter = TimeSpan.FromMinutes(10), ManualCooldown = manualCooldown ?? TimeSpan.Zero,
                Exclusive = action => { rig.BeforeAction?.Invoke(); action(); return Task.CompletedTask; },
                Shutdown = () => rig.Shutdowns++, Starter = new Recorder(rig.Started), Pid = 4242,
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
        } finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        Console.WriteLine("PASS: atualização automática (busca, conferência, ociosidade, falhas, desligado e cópia portátil).");
    }

    static Task Versions() {
        Check(AppVersion.TryParse("v1.2.3", out var v) && v == new Version(1, 2, 3), "tag v1.2.3");
        Check(AppVersion.TryParse("0.28.5", out _), "versão sem v");
        foreach (var bad in new[] { "1.2", "1.2.3.4", "v1.2.3-beta", "1.2.3+x", "", "x", "v1.2.3 ", "1.2.-3", "99999.0.0" }) Check(!AppVersion.TryParse(bad, out _), "recusa " + bad);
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
            var ua = rig.Server.Headers[0]["User-Agent"] ?? "";
            Check(ua.StartsWith("StreemuPlay-Updater/") && rig.Server.Headers.All(h => h["Authorization"] == null && h["Cookie"] == null), "só User-Agent do app, sem credencial nem cookie");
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
}
