using StreemuPlay;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

// Arquivo ruim, em uso ou sem permissão não derruba biblioteca, catálogos, preferências nem leitura do controle.
// Tudo em pastas temporárias; "em uso" é simulado com FileShare.None e o handle é sempre fechado; mouse e HTTP são falsos.
static class ReliabilityTests
{
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    static string Temp() { var d = Path.Combine(Path.GetTempPath(), "sp-reliability-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); return d; }
    static void Clean(string d) { try { Directory.Delete(d, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    static FileStream Hold(string path) => new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    static string[] Aside(string dir, string name, string tag = "invalido") => Directory.GetFiles(dir, name + "." + tag + "-*");
    static bool Throws<T>(Action action) where T : Exception { try { action(); } catch (T) { return true; } return false; }

    public static async Task Run()
    {
        DisplayPreference(); LibrarySettingsAndJson(); LocalStore(); Emulator(); Library(); WallpaperChoices(); await Catalog(); await Artwork();
        Http(); await Mouse(); Hid(); AtomicText(); SteamGuide(); Pairing();
    }

    // ---------- DisplayPreferenceStore: em uso não é ausente nem corrompido
    static void DisplayPreference()
    {
        var d = Temp(); var file = Path.Combine(d, "display-profile.json");
        try {
            var store = new DisplayPreferenceStore(d); store.Save(false);
            using (Hold(file)) Check(!store.Load(), "arquivo em uso: vale a cópia reserva, não o padrão");
            Check(Aside(d, "display-profile.json").Length == 0, "em uso não é corrompido: nenhuma cópia de lado");
            File.WriteAllText(file, "{lixo");
            Check(!store.Load(), "corrompido: vale a cópia reserva");
            var copies = Aside(d, "display-profile.json");
            Check(copies.Length == 1 && File.ReadAllText(copies[0]) == "{lixo", "corrompido fica guardado de lado antes de qualquer troca");
            store.Save(true); Check(store.Load(), "Save troca o arquivo ruim por um válido");
            using (Hold(file)) using (Hold(file + ".bak")) Check(store.Load(), "nada legível: padrão, sem exceção");
        } finally { Clean(d); }
        Console.WriteLine("PASS: preferência de telas distingue em uso, ausente e corrompido, e guarda o arquivo ruim.");
    }

    // ---------- L1/K2 base: LibrarySettings e LibraryJson
    static void LibrarySettingsAndJson()
    {
        var d = Temp();
        try {
            var settings = new LibrarySettings(d); var folder = Path.Combine(d, "jogos"); Directory.CreateDirectory(folder);
            var file = Path.Combine(d, "library", "settings.json"); var library = Path.Combine(d, "library");
            settings.Save(new LibraryPreferences([new(folder)], Steam: false));
            Check(settings.Read() is { Steam: false } first && first.Folders.Length == 1, "preferências gravadas e lidas");
            using (Hold(file)) using (Hold(file + ".bak")) {
                Check(settings.Read() is { Steam: false } held && held.Folders.Length == 1, "em uso: vale o último valor lido, sem exceção");
                Check(new LibrarySettings(d).Read().Folders != null, "em uso e sem histórico: padrão, sem exceção");
            }
            File.Delete(file + ".bak"); File.WriteAllText(file, "{lixo");
            Check(new LibrarySettings(d).Read().Folders != null, "corrompido e sem cópia reserva: padrão, sem exceção");
            settings.Save(new LibraryPreferences([new(folder)], Steam: true));
            var copies = Aside(library, "settings.json");
            Check(copies.Length == 1 && File.ReadAllText(copies[0]) == "{lixo", "arquivo corrompido fica guardado antes de ser trocado");
            Check(new LibrarySettings(d).Read().Steam, "arquivo novo é válido");
            var other = Path.Combine(d, "x.json"); File.WriteAllText(other, "{lixo");
            using (Hold(other)) Check(Throws<Exception>(() => LibraryJson.WriteProtected(other, new[] { 1 })), "em uso: a troca falha em vez de sobrescrever");
            // Serviu o padrão porque o arquivo estava em uso: salvar a partir daquela tela não apaga as pastas reais.
            var real = Path.Combine(d, "reais"); new LibrarySettings(d).Save(new LibraryPreferences([new(real)]));
            var stale = new LibrarySettings(d); LibraryPreferences shown;
            using (Hold(file)) using (Hold(file + ".bak")) {
                shown = stale.Read();
                Check(Throws<InvalidOperationException>(() => stale.Save(shown with { Steam = false })), "em uso: Save recusa");
            }
            Check(Throws<InvalidOperationException>(() => stale.Save(shown with { Steam = false })), "liberado: a tela antiga ainda não pode salvar o padrão");
            Check(new LibrarySettings(d).Read().Folders.Single().Path == real, "as pastas reais continuam");
            stale.Save(stale.Read() with { Steam = false });
            Check(new LibrarySettings(d).Read() is { Steam: false } kept && kept.Folders.Single().Path == real, "depois de reler, salvar funciona e mantém as pastas");
            // JSON válido com formato errado também ganha cópia antes da troca.
            var shape = Path.Combine(d, "shape.json"); File.WriteAllText(shape, "{\"a\":1}");
            LibraryJson.WriteProtected(shape, new[] { 1 });
            Check(Aside(d, "shape.json") is [var shapeCopy] && File.ReadAllText(shapeCopy) == "{\"a\":1}", "formato errado fica guardado de lado");
            Check(File.ReadAllText(other) == "{lixo" && Aside(d, "x.json").Length == 0, "em uso não gera cópia nem altera o conteúdo");
        } finally { Clean(d); }
        Console.WriteLine("PASS: configuração da biblioteca sobrevive a arquivo em uso ou corrompido, sem perder o corrompido.");
    }

    // ---------- L2: cadastro local com entradas quebradas
    static void LocalStore()
    {
        var d = Temp();
        try {
            Directory.CreateDirectory(Path.Combine(d, "library"));
            File.WriteAllText(Path.Combine(d, "library", "local-games.json"),
                "[null,{\"Executable\":\"x\",\"WorkingDirectory\":null,\"Metadata\":null},{\"Executable\":\"C:\\\\nada-sp\\\\jogo.exe\",\"WorkingDirectory\":\"C:\\\\nada-sp\",\"Metadata\":{\"Title\":\"Quebrado\"}}]");
            var store = new LocalGameStore(d); var notes = new List<string>();
            Check(store.Read(notes).Count() == 0 && notes.Count == 3 && notes.Any(n => n.StartsWith("Quebrado")), "entradas nulas ou incompletas viram aviso, sem exceção");
            Check(store.Inspect().Length == 3, "Inspect também tolera as entradas quebradas");
        } finally { Clean(d); }
        Console.WriteLine("PASS: cadastro local tolera entrada nula ou sem ficha.");
    }

    // ---------- E1: emulador com título sem ASCII e arquivo sem permissão
    static void Emulator()
    {
        var root = Temp();
        try {
            var emu = Path.Combine(root, "eglantine.exe"); File.WriteAllText(emu, "");
            Directory.CreateDirectory(Path.Combine(root, "NUP"));
            foreach (var name in new[] { "ポケモン.nup", "マリオカート.nup", "Zelda.nup" }) File.WriteAllText(Path.Combine(root, "NUP", name), "");
            var found = EmulatorLibrary.Index(emu, root, _ => true);
            Check(found.Count == 3 && found.Select(g => g.Id).Distinct().Count() == 3, "títulos sem ASCII não viram um jogo só");
            var partial = EmulatorLibrary.Index(emu, root, f => f.Contains("Zelda") ? throw new UnauthorizedAccessException() : true);
            Check(partial.Count == 2, "arquivo sem permissão é ignorado, os demais seguem");
            File.WriteAllText(Path.Combine(root, "NUP", "ポケモン - capa.jpg"), "x");
            Check(EmulatorLibrary.Index(emu, root, _ => true).Single(g => g.Name == "ポケモン").LocalMetadata != null, "arte ao lado reconhece o título sem ASCII");
        } finally { Clean(root); }
        Console.WriteLine("PASS: emulador separa títulos sem ASCII e ignora arquivo sem permissão.");
    }

    // ---------- L1: busca de jogos com arquivo da Steam e app.info em uso
    static void Library()
    {
        var root = Temp();
        try {
            var steam = Path.Combine(root, "steam"); var apps = Path.Combine(steam, "steamapps"); Directory.CreateDirectory(apps);
            var vdf = Path.Combine(apps, "libraryfolders.vdf"); File.WriteAllText(vdf, "\"libraryfolders\"\n{\n}\n");
            var games = Path.Combine(root, "jogos"); var folder = Path.Combine(games, "Jogo Um"); Directory.CreateDirectory(Path.Combine(folder, "Jogo Um_Data"));
            File.WriteAllText(Path.Combine(folder, "Jogo Um.exe"), "x");
            var info = Path.Combine(folder, "Jogo Um_Data", "app.info"); File.WriteAllText(info, "Empresa\nTitulo Unity\n");
            var data = Path.Combine(root, "dados");
            // Sem pasta padrão do PC: a busca fica só na pasta de teste.
            new LibrarySettings(data).Save(new LibraryPreferences([]));
            GameLibrary library;
            using (Hold(vdf)) using (Hold(info)) {
                library = new GameLibrary(data, steamPath: steam, nonSteamFolders: [games], discoverChildren: true);
                Check(library.Notes.Any(n => n.Contains("libraryfolders.vdf")), "arquivo da Steam em uso vira aviso");
                Check(library.Games.Count == 1 && library.Games[0].Name == "Jogo Um", "jogo local continua na lista, com o nome da pasta");
            }
            library.Refresh();
            Check(library.Games.Count == 1 && library.Games[0].Name == "Titulo Unity" && !library.Notes.Any(n => n.Contains("libraryfolders.vdf")), "arquivos liberados: nome e aviso voltam ao normal");
            Check(Throws<Exception>(() => { using var h = Hold(info); GameLibrary.IdentifyLocalTitle(folder, Path.Combine(folder, "Jogo Um.exe")); }) == false, "IdentifyLocalTitle tolera app.info em uso");
        } finally { Clean(root); }
        Console.WriteLine("PASS: busca de jogos segue com arquivo da Steam ou app.info em uso.");
    }

    // ---------- K2: escolhas de fundo
    static void WallpaperChoices()
    {
        var d = Temp();
        try {
            var selection = new WallpaperSelection("wp-" + new string('a', 32), "selected/x.jpg", "T", "S", "https://x.invalid/", 1920, 1080, null, null);
            new WallpaperOverrides(d).Save("jogo-1", selection);
            var folder = Path.Combine(d, "library", "wallpapers"); var file = Path.Combine(folder, "choices.json");
            var instance = new WallpaperOverrides(d); WallpaperSelection? during;
            using (Hold(file)) using (Hold(file + ".bak")) during = instance.For("jogo-1");
            Check(during == null, "em uso: sem escolhas, sem exceção");
            Check(instance.For("jogo-1") != null, "arquivo liberado: as escolhas voltam sem reiniciar");
            File.Delete(file + ".bak"); File.WriteAllText(file, "{lixo");
            var broken = new WallpaperOverrides(d);
            Check(broken.For("jogo-1") == null, "corrompido: sem escolhas, sem exceção");
            broken.Save("jogo-2", selection);
            var copies = Aside(folder, "choices.json");
            Check(copies.Length == 1 && File.ReadAllText(copies[0]) == "{lixo" && broken.For("jogo-2") != null, "corrompido fica guardado antes de gravar a nova escolha");
        } finally { Clean(d); }
        Console.WriteLine("PASS: escolhas de fundo sobrevivem a arquivo em uso ou corrompido.");
    }

    // ---------- K1: cache do catálogo com arquivos em uso
    sealed class SteamOnlyHttp : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString(); string json;
            if (url.Contains("storesearch")) json = "{\"items\":[{\"type\":\"app\",\"id\":123,\"name\":\"Jogo Teste\",\"tiny_image\":\"https://shared.fastly.steamstatic.com/t.jpg\"}]}";
            else if (url.Contains("appdetails")) json = "{\"123\":{\"success\":true,\"data\":{\"type\":\"game\",\"name\":\"Jogo Teste\",\"short_description\":\"d\",\"developers\":[\"D\"],\"genres\":[{\"description\":\"Acao\"}],\"publishers\":[\"P\"],\"platforms\":{\"windows\":true},\"release_date\":{\"coming_soon\":false,\"date\":\"1 Jan, 2020\"}}}}";
            else if (url.Contains("wikipedia.org")) json = "{\"query\":{\"pages\":{}}}";
            else return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }
    static async Task Catalog()
    {
        var d = Temp();
        try {
            using var http = new HttpClient(new SteamOnlyHttp()); var catalog = new GameCatalog(d, http);
            Check((await catalog.Search("Jogo Teste")).Matches.Length == 1, "busca de referência funciona");
            var folder = Path.Combine(d, "library", "catalog-search");
            for (int i = 0; i < 170; i++) {
                var fill = Path.Combine(folder, $"search-v2-fill-{i:D3}.json"); File.WriteAllText(fill, "{}");
                File.SetLastWriteTimeUtc(fill, DateTime.UtcNow.AddDays(-100 + i / 10.0));
            }
            var oldest = Path.Combine(folder, "search-v2-fill-000.json");
            using (Hold(oldest)) using (Hold(Path.Combine(folder, "steam-123.json"))) {
                var again = await catalog.Search("Outro Jogo Teste");
                Check(again.Matches.Length == 1, "ficha e cache em uso não derrubam a busca");
            }
            Check(Directory.GetFiles(folder, "search-*.json*").Length < 172, "limpeza do cache continuou nos outros arquivos");
            Check(File.Exists(oldest), "arquivo em uso ficou para a próxima limpeza");
        } finally { Clean(d); }
        Console.WriteLine("PASS: catálogo não falha por cache em uso (gravação e limpeza).");
    }

    // ---------- R1: arte em cache corrompida é refeita
    sealed class FailingHttp : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => throw new HttpRequestException("offline de teste");
    }
    static async Task Artwork()
    {
        var root = Temp();
        try {
            var library = new GameLibrary(root, test: true); library.Games.Clear();
            library.Games.Add(new Game("steam-999", "Teste", "steam://rungameid/999", "", true, "999"));
            using var http = new HttpClient(new FailingHttp()); var store = new ArtworkStore(library, http);
            var folder = Path.Combine(store.Root, "999"); Directory.CreateDirectory(folder);
            var cover = Path.Combine(folder, "cover.jpg"); var backdrop = Path.Combine(folder, "backdrop.jpg");
            File.WriteAllText(cover, "isto não é uma imagem"); File.WriteAllText(backdrop, "nem isto");
            Check(!ArtworkStore.UsableFile(cover), "arquivo que não é imagem não serve");
            using (Hold(backdrop)) Check(ArtworkStore.UsableFile(backdrop), "em uso não é corrompido: não se apaga o que não deu para examinar");
            await store.EnsureAll();
            Check(!File.Exists(cover), "capa corrompida é descartada para ser refeita");
            Check(File.Exists(backdrop) == false, "fundo corrompido (e liberado) também");
        } finally { Clean(root); }
        Console.WriteLine("PASS: arte corrompida em cache é descartada em vez de travar a preparação.");
    }

    // ---------- P4: erro de pedido vira resposta com texto
    static void Http()
    {
        static string Describe((int Status, string Message)? m) => m == null ? "relança" : m.Value.Status.ToString();
        Check(Describe(RequestErrors.Map(new InvalidOperationException("Escolha um jogo."), false, true)) == "409" && RequestErrors.Map(new InvalidOperationException("Escolha um jogo."), false, true)!.Value.Message == "Escolha um jogo.", "regra de negócio: 409 com a mensagem de sempre");
        Check(Describe(RequestErrors.Map(new CloseRefusedException("x"), false, true)) == "409" && RequestErrors.Code(new CloseRefusedException("x")) == "close-refused"
            && RequestErrors.Code(new InvalidOperationException("x")) == null, "só a recusa do jogo leva o código que permite forçar");
        Check(Describe(RequestErrors.Map(new ArgumentException("x"), false, true)) == "409", "argumento inválido continua 409");
        Check(Describe(RequestErrors.Map(new IOException("em uso"), false, true)) == "409" && RequestErrors.Map(new IOException("em uso"), false, true)!.Value.Message.Contains("arquivos"), "arquivo em uso fora do /api/hub também é 409 com texto");
        Check(Describe(RequestErrors.Map(new UnauthorizedAccessException(), true, true)) == "409", "hub: sem permissão continua 409");
        Check(Describe(RequestErrors.Map(new InvalidDataException("ficha ruim"), true, true)) == "409" && RequestErrors.Map(new InvalidDataException("ficha ruim"), true, true)!.Value.Message == "ficha ruim", "hub: ficha inválida mantém a mensagem");
        Check(Describe(RequestErrors.Map(new JsonException("x"), true, true)) == "409", "hub: JSON inválido continua 409");
        Check(Describe(RequestErrors.Map(new JsonException("x"), false, true)) == "400" && Describe(RequestErrors.Map(new FormatException(), false, true)) == "400" && Describe(RequestErrors.Map(new KeyNotFoundException(), false, true)) == "400", "pedido malformado é 400");
        Exception fromJson = null!; try { JsonDocument.Parse("1").RootElement.GetString(); } catch (InvalidOperationException e) { fromJson = e; }
        Check(Describe(RequestErrors.Map(fromJson, false, true)) == "400", "InvalidOperation do System.Text.Json é 400 genérico, sem texto técnico");
        Check(Describe(RequestErrors.Map(new NullReferenceException(), false, true)) == "500" && RequestErrors.Map(new NullReferenceException(), false, true)!.Value.Message.Length > 10, "falha inesperada na /api é 500 com texto");
        Check(RequestErrors.Map(new OperationCanceledException(), false, true) == null && RequestErrors.Map(new TaskCanceledException(), true, true) == null, "cancelamento sobe como antes");
        Check(RequestErrors.Map(new Microsoft.AspNetCore.Http.BadHttpRequestException("corpo grande", 413), false, true) == null, "recusa do servidor (corpo grande) sobe como antes");
        Check(RequestErrors.Map(new NullReferenceException(), false, false) == null && RequestErrors.Map(new IOException(), false, false) == null, "fora da /api, só os erros de antes são tratados");
        Check(Describe(RequestErrors.Map(new InvalidOperationException("x"), false, false)) == "409", "fora da /api, regra de negócio continua 409");
        Console.WriteLine("PASS: erros de pedido viram JSON com texto (409 mantidos, 400 malformado, 500 inesperado).");
    }

    // ---------- B1: mouse nunca fica com o botão preso
    sealed class Pad { public volatile bool Mic, Press, Finger; public volatile int X = 500; }
    static byte[] Report(Pad pad)
    {
        var r = new byte[78]; r[0] = 0x31; for (int i = 2; i < 6; i++) r[i] = 128; r[9] = 8;
        r[11] = (byte)((pad.Mic ? 4 : 0) | (pad.Press ? 2 : 0));
        if (pad.Finger) { r[34] = 1; r[35] = (byte)(pad.X & 255); r[36] = (byte)((pad.X >> 8) & 15 | (300 & 15) << 4); r[37] = 300 >> 4; } else r[34] = 128;
        r[38] = 128; return r;
    }
    sealed class FlakyMouse : IMouseOutput
    {
        public readonly List<string> Actions = []; public int FailLeftUp;
        public void Send(MouseAction action) {
            lock (Actions) {
                if (action.Kind == "left-up" && FailLeftUp > 0) { FailLeftUp--; throw new System.ComponentModel.Win32Exception(5); }
                Actions.Add(action.Kind);
            }
        }
    }
    sealed class Source(Input input) : IControllerSource { public IControllerConnection Open() => input; }
    sealed class Input : Stream, IControllerConnection
    {
        readonly Channel<byte[]> reports = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest });
        public void Send(byte[] value) => reports.Writer.TryWrite(value);
        Stream IControllerConnection.Input => this; public int ReportLength => 78; public IControllerAdapter Adapter { get; } = new DualSenseAdapter();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellation = default) { var data = await reports.Reader.ReadAsync(cancellation); data.CopyTo(buffer); return data.Length; }
        public override bool CanRead => true; public override bool CanWrite => false; public override bool CanSeek => false; public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] b, int o, int c) => throw new NotSupportedException(); public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException(); public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }
    static async Task Mouse()
    {
        foreach (var scenario in new[] { "release-fails", "cancelled-while-dragging" }) {
            var pad = new Pad(); var input = new Input(); var mouse = new FlakyMouse { FailLeftUp = scenario == "release-fails" ? 1 : 0 }; var faults = new List<string>();
            var preferences = new PcPreferences(Controller: new(Launcher: new(PadButtons.Microphone, "double-tap"), Mouse: new(PadButtons.Microphone, "hold", 1500)));
            var reader = new TouchpadMouse(() => true, source: new Source(input), mouse: mouse, preferences: () => preferences, diagnostic: (kind, _) => { lock (faults) faults.Add(kind); });
            using var cancellation = new CancellationTokenSource(); var running = reader.Run(cancellation.Token);
            var pump = Task.Run(async () => { while (!cancellation.IsCancellationRequested) { input.Send(Report(pad)); await Task.Delay(4); } });
            try {
                await Task.Delay(300);
                pad.Mic = true; await Task.Delay(1700); pad.Mic = false; await Task.Delay(150);
                Check(reader.Enabled, $"{scenario}: segurar liga o mouse");
                pad.Finger = true; await Task.Delay(40); pad.Press = true; await Task.Delay(40);
                for (int i = 0; i < 20; i++) { pad.X += 8; await Task.Delay(8); }
                lock (mouse.Actions) Check(mouse.Actions.Contains("left-down"), $"{scenario}: arrastar aperta o botão");
                if (scenario == "release-fails") {
                    pad.Press = false; await Task.Delay(40); pad.Finger = false; await Task.Delay(500);
                    lock (mouse.Actions) Check(mouse.Actions.LastIndexOf("left-up") > mouse.Actions.IndexOf("left-down"), "soltar que falhou é refeito até conseguir");
                    lock (faults) Check(faults.Contains("mouse-output-failed"), "falha do emissor fica no diagnóstico");
                    Check(!running.IsCompleted, "leitura do controle continua viva depois da falha do emissor");
                } else {
                    cancellation.Cancel();
                    try { await running; } catch (OperationCanceledException) { }
                    lock (mouse.Actions) Check(mouse.Actions[^1] == "left-up", "encerrar durante o arrasto solta o botão");
                }
            } finally { cancellation.Cancel(); try { await running; } catch (OperationCanceledException) { } try { await pump; } catch (OperationCanceledException) { } }
        }
        Console.WriteLine("PASS: botão do mouse é solto mesmo se o emissor falhar ou a leitura for encerrada no arrasto.");
    }

    // ---------- DualSenseHid: tamanho de detalhe 0 não aloca bloco vazio
    static void Hid()
    {
        Check(!DualSenseHid.UsableDetailSize(0) && !DualSenseHid.UsableDetailSize(5) && DualSenseHid.UsableDetailSize(6) && DualSenseHid.UsableDetailSize(4096) && !DualSenseHid.UsableDetailSize(4097), "tamanho do detalhe HID: só valores plausíveis");
        Console.WriteLine("PASS: caminho HID ignora tamanho de detalhe inválido (0 ou absurdo).");
    }

    // ---------- T3: gravação de texto por inteiro
    static void AtomicText()
    {
        var d = Temp();
        try {
            var file = Path.Combine(d, "options.ini"); File.WriteAllText(file, "a=1\r\n");
            DurableJson.ReplaceText(file, "a=2\r\nb=ç\r\n", new UTF8Encoding(false));
            Check(File.ReadAllBytes(file).SequenceEqual(new UTF8Encoding(false).GetBytes("a=2\r\nb=ç\r\n")) && Directory.GetFiles(d, "*.tmp").Length == 0, "mesmos bytes (UTF-8 sem BOM, fim de linha original) e sem sobras");
            using (Hold(file)) Check(Throws<Exception>(() => DurableJson.ReplaceText(file, "a=3", new UTF8Encoding(false))), "em uso: a troca falha");
            Check(File.ReadAllText(file) == "a=2\r\nb=ç\r\n" && Directory.GetFiles(d, "*.tmp").Length == 0, "em uso: nada gravado pela metade e nenhum temporário");
            var fresh = Path.Combine(d, "novo.ini"); DurableJson.ReplaceText(fresh, "x=1", new UTF8Encoding(false)); Check(File.ReadAllText(fresh) == "x=1", "arquivo novo também é criado");
        } finally { Clean(d); }
        Console.WriteLine("PASS: gravação de arquivos de jogo/Steam é por inteiro e não deixa arquivo pela metade.");
    }

    // ---------- T3: localconfig.vdf por conta; uma conta em uso não impede as outras
    static void SteamGuide()
    {
        if (System.Diagnostics.Process.GetProcessesByName("steam").Length > 0) { Console.WriteLine("SKIP: Steam aberta nesta máquina; a opção só é gravada com ela fechada."); return; }
        var d = Temp();
        try {
            string Account(string id) { var f = Path.Combine(d, "userdata", id, "config", "localconfig.vdf"); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, "\"UserLocalConfigStore\"\n{\n}\n"); return f; }
            var one = Account("1"); var two = Account("2");
            var guard = new SteamGuideGuard(() => d);
            using (Hold(two)) guard.Tick(true, false);
            Check(File.ReadAllText(one).Contains("\"Controller_CheckGuideButton\"") && File.Exists(one + ".streemuplay.bak"), "conta livre recebe a opção, com cópia");
            Check(File.ReadAllText(two) == "\"UserLocalConfigStore\"\n{\n}\n" && guard.ConfigNote?.Contains("indispon") == true, "conta em uso fica intacta e vira aviso");
            Check(Directory.GetFiles(d, "*.tmp", SearchOption.AllDirectories).Length == 0, "nenhum temporário sobra");
        } finally { Clean(d); }
        Console.WriteLine("PASS: opção do Steam é gravada por conta, por inteiro, sem parar nas contas em uso.");
    }

    // ---------- PairingRecovery: credencial em uso ou corrompida
    static string IdOf(object value) => JsonSerializer.SerializeToElement(value).GetProperty("id").GetString()!;
    static void Pairing()
    {
        var d = Temp();
        try {
            var id = IdOf(new PairingRecovery(d).Enroll(null)); var file = Path.Combine(d, "tv-recovery.json");
            PairingRecovery locked;
            using (Hold(file)) {
                locked = new PairingRecovery(d);
                Check(Throws<IOException>(() => locked.Enroll(id)), "em uso: não troca a credencial que não conseguiu ler");
            }
            Check(System.Text.Json.JsonSerializer.Serialize(locked.Discover(id, new string('a', 32), "pc")).Contains("\"available\":true"), "liberado: Discover relê a credencial sem precisar de Enroll");
            Check(IdOf(locked.Enroll(id)) == id, "arquivo liberado: a mesma credencial é reconhecida");
            Check(IdOf(new PairingRecovery(d).Enroll(id)) == id, "credencial persistida continua a mesma");
            File.WriteAllText(file, "{lixo");
            var broken = new PairingRecovery(d); var copies = Aside(d, "tv-recovery.json");
            Check(copies.Length == 1 && File.ReadAllText(copies[0]) == "{lixo", "corrompido fica guardado de lado");
            var next = IdOf(broken.Enroll(null)); Check(next != id && IdOf(new PairingRecovery(d).Enroll(next)) == next, "nova credencial é gravada por inteiro e válida");
            Check(Directory.GetFiles(d, "*.tmp").Length == 0, "nenhum temporário sobra");
        } finally { Clean(d); }
        Console.WriteLine("PASS: vínculo de recuperação da TV tolera arquivo em uso ou corrompido sem perder a credencial.");
    }
}
