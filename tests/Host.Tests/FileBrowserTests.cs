using System.Drawing;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using StreemuPlay;

// Segurança e comportamento do navegador de pastas e arquivos do controle (fase 2). Nada aqui abre janela, rede externa nem toca fora de uma pasta temporária.
static class FileBrowserTests
{
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    static async Task<FileBrowserException> Fails(Func<Task> action, string message)
    {
        try { await action(); } catch (FileBrowserException e) { return e; }
        throw new Exception(message + " (devia ter sido recusado)");
    }
    static FileBrowserException FailsSync(Action action, string message)
    {
        try { action(); } catch (FileBrowserException e) { return e; }
        throw new Exception(message + " (devia ter sido recusado)");
    }
    static string Names(FileListing listing) => string.Join("|", listing.Items.Select(i => i.Name));

    public static async Task Run()
    {
        PathRules();
        var root = Path.Combine(Path.GetTempPath(), "sp-files-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            var data = Path.Combine(root, "data"); var games = Path.Combine(root, "Games"); Directory.CreateDirectory(games);
            await Listing(root, data, games);
            await Drives(data);
            await Links(root, data, games);
            await Limits(root, data, games);
            await Recents(root, data, games);
            await Previews(root, data, games);
            await Routes(root, data, games);
        } finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        Console.WriteLine("PASS: navegador de arquivos recusa rede, caminhos especiais, atalhos que saem do PC e bloqueia chamada pendente; recentes e prévia ficam nos limites; rotas só atendem a janela do PC.");
    }

    // ---- Regra comum de caminho ------------------------------------------------------------------------------------------
    static void PathRules()
    {
        Check(FileBrowserPaths.Normalize(@"C:\Jogos") == @"C:\Jogos", "caminho local simples");
        Check(FileBrowserPaths.Normalize("c:/Jogos/") == @"c:\Jogos", "barra final e barras invertidas normalizadas");
        Check(FileBrowserPaths.Normalize(@"C:\") == @"C:\" && FileBrowserPaths.Normalize("C:/") == @"C:\", "raiz do disco mantém a barra");
        Check(FileBrowserPaths.Normalize(@"C:\a\..\b") == @"C:\b", ".. dentro do disco resolve");
        Check(FileBrowserPaths.Normalize(@"C:\a\..\..\..") == @"C:\", ".. além da raiz para na raiz, sem trocar de disco");
        Check(FileBrowserPaths.Normalize(@"C:\Jogos\Pokémon Ação") == @"C:\Jogos\Pokémon Ação", "acentos preservados");
        Check(FileBrowserPaths.Normalize(@"C:\console\auxiliar") == @"C:\console\auxiliar", "nome parecido com reservado não é recusado");
        foreach (var path in new[] { @"\\servidor\pasta", @"\\?\C:\Jogos", @"\\.\pipe\x", "//servidor/pasta", @"\\?\UNC\servidor\x", @"\\localhost\C$" })
            Check(FailsSync(() => FileBrowserPaths.Normalize(path), "rede e caminhos de dispositivo: " + path).Code == "network", "código de rede para " + path);
        foreach (var path in new[] { null, "", "   ", "Jogos", @"..\Jogos", @"\Jogos", "C:", "C:Jogos", @"1:\x", @"C:\a:fluxo", @"C:\arquivo.txt:oculto", @"C:\a\b::$DATA", "C:\\a\u0001b", "C:\\a\tb", "C:\\a\nb", "C:\\a\0b",
                     @"C:\CON", @"C:\a\nul", @"C:\a\NUL.txt", @"C:\COM1", @"C:\lpt9.log", @"C:\Aux", @"C:\x ", @"C:\x.", @"C:\a\...", @"C:\a<b", @"C:\a>b", @"C:\a|b", @"C:\a?b", @"C:\a*b", "C:\\a\"b", new string('a', 1100) })
            Check(FailsSync(() => FileBrowserPaths.Normalize(path), "caminho inválido: " + (path?.Length > 40 ? "(longo)" : path)).Status is 400 or 409, "recusado: " + (path?.Length > 40 ? "(longo)" : path));
        Check(!FileBrowserPaths.IsSafeLocal(@"\\servidor\x") && FileBrowserPaths.IsSafeLocal(@"D:\Jogos"), "IsSafeLocal acompanha Normalize");
    }

    // ---- Listagem real numa pasta temporária ----------------------------------------------------------------------------------
    static async Task Listing(string root, string data, string games)
    {
        foreach (var name in new[] { "Jogo 10", "Jogo 2", "jogo 1", "Beta", "alpha" }) Directory.CreateDirectory(Path.Combine(games, name));
        File.WriteAllText(Path.Combine(games, "game.exe"), "nunca executado"); File.WriteAllText(Path.Combine(games, "setup.exe"), "nunca executado");
        File.WriteAllText(Path.Combine(games, "capa.png"), "x"); File.WriteAllText(Path.Combine(games, "notas.txt"), "x"); File.WriteAllText(Path.Combine(games, "manifest.json"), "{}");
        var hidden = Path.Combine(games, "oculto.exe"); File.WriteAllText(hidden, "x"); File.SetAttributes(hidden, FileAttributes.Hidden);
        var hiddenFolder = Path.Combine(games, "PastaOculta"); Directory.CreateDirectory(hiddenFolder); File.SetAttributes(hiddenFolder, FileAttributes.Hidden | FileAttributes.Directory);
        var browser = new FileBrowser(data);

        var folders = await browser.List(games, "folder", null);
        Check(Names(folders) == "alpha|Beta|jogo 1|Jogo 2|Jogo 10", "pastas em ordem natural, sem arquivos e sem itens ocultos: " + Names(folders));
        Check(folders.Parent == root && folders.Path == games && folders.Root == Path.GetPathRoot(games), "pai e raiz do disco");
        var exe = await browser.List(games + @"\", "executable", null);
        Check(Names(exe) == "alpha|Beta|jogo 1|Jogo 2|Jogo 10|game.exe|setup.exe", "executáveis: pastas primeiro, só .exe, sem oculto: " + Names(exe));
        var setup = exe.Items.Single(i => i.Name == "setup.exe");
        Check(!setup.Disabled && setup.Reason != null, "instalador só ganha aviso, continua escolhível");
        Check(exe.Items.Single(i => i.Name == "game.exe").Size == 15 && exe.Items.Single(i => i.Name == "game.exe").Reason == null, "tamanho do arquivo informado");
        Check(Names(await browser.List(games, "image", null)).EndsWith("|capa.png") && !Names(await browser.List(games, "image", null)).Contains("notas"), "imagens");
        Check(Names(await browser.List(games, "manifest", null)).EndsWith("|manifest.json"), "manifesto .json");
        Check((await browser.List(games, "folder", null)).Items.All(i => i.Type == "folder"), "no modo pasta, só pastas");

        // Erros: o motivo vem sem o caminho (nada de caminho em mensagem que pode parar em log).
        var missing = await Fails(() => browser.List(Path.Combine(games, "nao-existe"), "folder", null), "pasta que não existe");
        Check(missing.Code == "missing" && missing.Status == 404 && !missing.Message.Contains(games), "pasta ausente: " + missing.Message);
        var asFile = await Fails(() => browser.List(Path.Combine(games, "game.exe"), "folder", null), "arquivo no lugar de pasta");
        Check(asFile.Code == "invalid" && !asFile.Message.Contains(games), "arquivo não é pasta");
        Check((await Fails(() => browser.List(games, "tudo", null), "tipo desconhecido")).Status == 400, "tipo desconhecido");
        Check((await Fails(() => browser.List(games, "folder", "!!não-é-base64"), "página inválida")).Status == 400, "cursor inválido");
        Check((await Fails(() => browser.List(@"\\servidor\x", "folder", null), "rede")).Code == "network", "UNC recusado no navegador");

        // Páginas de 200: sem repetir nem perder, e a última não tem "next".
        var many = Path.Combine(root, "Many"); Directory.CreateDirectory(many);
        for (int i = 1; i <= 450; i++) Directory.CreateDirectory(Path.Combine(many, "Pasta " + i));
        var seen = new List<string>(); string? cursor = null; int pages = 0;
        do { var page = await browser.List(many, "folder", cursor); pages++; Check(page.Items.Count <= FileBrowser.PageSize, "página com no máximo 200"); seen.AddRange(page.Items.Select(i => i.Name)); cursor = page.Next; } while (cursor != null);
        Check(pages == 3 && seen.Count == 450 && seen.Distinct().Count() == 450, "450 pastas em 3 páginas sem repetir: " + pages + "/" + seen.Count);
        Check(seen[0] == "Pasta 1" && seen[1] == "Pasta 2" && seen[9] == "Pasta 10" && seen[^1] == "Pasta 450", "ordem natural entre as páginas");
        // Limite de itens lidos: avisa que a lista foi cortada.
        var cut = await new FileBrowser(data, hooks: new FileBrowserHooks { MaxEntries = 10 }).List(many, "folder", null);
        Check(cut.Truncated && cut.Items.Count == 10, "lista cortada avisa");
    }

    // ---- Discos: rede, óptico, desconectado e não pronto ---------------------------------------------------------------------------
    static async Task Drives(string data)
    {
        var fake = new FileBrowserHooks { Drives = () => [
            new DriveEntry(@"C:\", "Sistema", DriveType.Fixed, true), new DriveEntry(@"E:\", "Externo", DriveType.Removable, false), new DriveEntry(@"N:\", "Rede", DriveType.Network, true),
            new DriveEntry(@"R:\", "CD", DriveType.CDRom, true), new DriveEntry(@"F:\", "Pendrive", DriveType.Removable, true)] };
        var browser = new FileBrowser(data, hooks: fake);
        Check((await Fails(() => browser.List(@"N:\Jogos", "folder", null), "unidade de rede mapeada")).Code == "network", "unidade de rede mapeada recusada");
        Check((await Fails(() => browser.List(@"R:\", "folder", null), "CD")).Code == "network", "unidade óptica recusada");
        Check((await Fails(() => browser.List(@"E:\", "folder", null), "disco não pronto")).Code == "notready", "disco removível não pronto");
        Check((await Fails(() => browser.List(@"Y:\x", "folder", null), "disco que não existe")).Code == "notready", "letra sem disco");
        var places = await browser.Places();
        var drives = places.Places.Where(p => p.Group == "drive").Select(p => p.Path).ToArray();
        Check(drives.SequenceEqual([@"C:\", @"F:\"]), "Locais lista só disco fixo/removível pronto: " + string.Join(",", drives));
        Check(places.Places.Where(p => p.Group == "drive").All(p => p.Label.Contains('(')), "discos com rótulo e letra");
    }

    // ---- Atalhos (junções e links) ----------------------------------------------------------------------------------------------------
    static async Task Links(string root, string data, string games)
    {
        var outside = new FileBrowserHooks { LinkTarget = path => Path.GetFileName(path) == "paraRede" ? @"\\servidor\pasta" : Path.GetFileName(path) == "ciclo" ? throw new IOException("ciclo") : Path.GetFileName(path) == "paraDisco" ? games : null };
        var browser = new FileBrowser(data, hooks: outside);
        var link = Path.Combine(games, "paraRede"); Directory.CreateDirectory(link);
        Check((await Fails(() => browser.List(link, "folder", null), "atalho para a rede")).Code == "network", "atalho para a rede recusado");
        Check((await Fails(() => browser.List(Path.Combine(link, "dentro"), "folder", null), "dentro de atalho para a rede")).Code == "network", "um atalho no meio do caminho vale pelo destino");
        var loop = Path.Combine(games, "ciclo"); Directory.CreateDirectory(loop);
        Check((await Fails(() => browser.List(loop, "folder", null), "atalho em ciclo")).Code == "loop", "ciclo de atalhos recusado");
        var local = Path.Combine(games, "paraDisco"); Directory.CreateDirectory(local);
        Check((await browser.List(local, "folder", null)).Path == local, "atalho para pasta local abre");

        // Itens da listagem que são junções de verdade: o destino que sai do PC aparece desligado, com o motivo.
        var real = Path.Combine(root, "Junctions"); Directory.CreateDirectory(real);
        var target = Path.Combine(root, "Alvo"); Directory.CreateDirectory(target);
        MakeJunction(Path.Combine(real, "paraRede"), target); MakeJunction(Path.Combine(real, "ciclo"), target); MakeJunction(Path.Combine(real, "bom"), target);
        var listing = await new FileBrowser(data, hooks: outside).List(real, "folder", null);
        var network = listing.Items.Single(i => i.Name == "paraRede"); var cycle = listing.Items.Single(i => i.Name == "ciclo"); var good = listing.Items.Single(i => i.Name == "bom");
        Check(network.Disabled && network.Reason!.Contains("sai deste PC"), "junção para a rede aparece desligada");
        Check(cycle.Disabled && cycle.Reason!.Contains("volta para si"), "junção em ciclo aparece desligada");
        Check(!good.Disabled, "junção local aparece normal");
        Check((await Fails(() => new FileBrowser(data, hooks: outside).List(Path.Combine(real, "paraRede"), "folder", null), "entrar na junção para a rede")).Code == "network", "e não se entra nela");
        // Junção se remove como atalho (sem recursão), senão a limpeza tentaria entrar nela.
        foreach (var name in new[] { "paraRede", "ciclo", "bom" }) Directory.Delete(Path.Combine(real, name), false);
    }
    static void MakeJunction(string link, string target)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        process.WaitForExit(15000);
        Check(Directory.Exists(link), "junção de teste criada");
    }

    // ---- Tempo e chamadas ao mesmo tempo ------------------------------------------------------------------------------------------------------
    static IEnumerable<FileSystemInfo> Blocked(ManualResetEventSlim gate) { gate.Wait(); yield break; }
    static async Task Limits(string root, string data, string games)
    {
        var release = new ManualResetEventSlim(false);
        var browser = new FileBrowser(data, hooks: new FileBrowserHooks { Timeout = TimeSpan.FromMilliseconds(300), MaxConcurrent = 1, Enumerate = (path, token) => Blocked(release) });
        var started = DateTime.UtcNow;
        var timeout = await Fails(() => browser.List(games, "folder", null), "leitura travada");
        Check(timeout.Code == "timeout" && timeout.Status == 504 && !timeout.Message.Contains(games), "passou do prazo: mensagem sem caminho, com a próxima ação");
        Check(DateTime.UtcNow - started < TimeSpan.FromSeconds(5), "o prazo vale mesmo com o disco travado");
        var busy = await Fails(() => browser.List(games, "folder", null), "chamada travada ainda segura a vaga");
        Check(busy.Code == "busy" && busy.Status == 429, "com a vaga presa pela chamada travada, a seguinte espera: " + busy.Code);
        release.Set();
        FileListing? after = null;
        for (int i = 0; i < 100 && after == null; i++) { try { after = await browser.List(games, "folder", null); } catch (FileBrowserException e) when (e.Code is "busy" or "timeout") { await Task.Delay(50); } }
        Check(after != null, "terminada a chamada travada, a vaga volta");
        // Cancelamento da requisição não deixa vaga presa.
        var open = new FileBrowser(data, hooks: new FileBrowserHooks { MaxConcurrent = 1 });
        using (var cancel = new CancellationTokenSource()) { cancel.Cancel(); try { await open.List(games, "folder", null, cancel.Token); } catch (OperationCanceledException) { } }
        Check((await open.List(games, "folder", null)).Items.Count > 0, "cancelar não prende a vaga");
        // Vários ao mesmo tempo: nunca mais que o limite roda junto.
        int running = 0, peak = 0;
        var parallel = new FileBrowser(data, hooks: new FileBrowserHooks { MaxConcurrent = 2, Timeout = TimeSpan.FromSeconds(5), Enumerate = (path, token) => Counted(() => { var now = Interlocked.Increment(ref running); lock (typeof(FileBrowserTests)) peak = Math.Max(peak, now); Thread.Sleep(150); Interlocked.Decrement(ref running); }) });
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ => { try { await parallel.List(games, "folder", null); return "ok"; } catch (FileBrowserException e) { return e.Code; } }));
        Check(peak <= 2 && results.Contains("busy"), "no máximo 2 leituras juntas, o excedente recebe 'busy': pico " + peak + " " + string.Join(",", results));
        // Lembrar a pasta escolhida não disputa as vagas das leituras: com todas presas por leituras lentas, ele ainda grava (antes: 429 e o
        // último local e os recentes se perdiam em silêncio).
        var held = new ManualResetEventSlim(false); var stateDir = Path.Combine(root, "remember-busy"); Directory.CreateDirectory(stateDir);
        var slow = new FileBrowser(stateDir, hooks: new FileBrowserHooks { Timeout = TimeSpan.FromSeconds(3), MaxConcurrent = 1, Enumerate = (path, token) => Blocked(held) });
        var hang = Task.Run(async () => { try { await slow.List(games, "folder", null); } catch (FileBrowserException) { } });   // leitura lenta segurando a única vaga
        await Task.Delay(150);
        var meanwhile = await Fails(() => slow.List(games, "folder", null), "com a vaga presa, outra leitura recebe busy");
        Check(meanwhile.Code == "busy", "a vaga das leituras está mesmo presa");
        await slow.Remember(games, "folder");
        Check((await new FileBrowser(stateDir).Places()).Places.Any(p => p.Group == "recent"), "lembrar a pasta grava mesmo com as vagas de leitura presas");
        held.Set(); await hang;
    }
    static IEnumerable<FileSystemInfo> Counted(Action work) { work(); yield break; }

    // ---- Recentes e último local ------------------------------------------------------------------------------------------------------------------
    static async Task Recents(string root, string data, string games)
    {
        var steam = Path.Combine(root, "Steam"); Directory.CreateDirectory(Path.Combine(steam, "steamapps", "common"));
        var downloads = Path.Combine(root, "Downloads"); Directory.CreateDirectory(downloads);
        var desktop = Path.Combine(root, "Desktop"); Directory.CreateDirectory(desktop);
        var state = Path.Combine(root, "state"); var browser = new FileBrowser(state, () => [games, Path.Combine(root, "SumiuDoDisco")], () => steam, new FileBrowserHooks { Downloads = downloads, Desktop = desktop });
        var first = await browser.Places();
        var groups = first.Places.Select(p => p.Group).ToArray();
        Check(groups[0] == "games" && groups.Contains("steam") && groups.Contains("downloads") && groups.Contains("desktop") && groups.Contains("drive") && !groups.Contains("recent"), "Locais: jogos, Steam, Downloads, área de trabalho e discos; pasta que sumiu não aparece: " + string.Join(",", groups));
        Check(first.Places.Single(p => p.Group == "steam").Path == Path.Combine(steam, "steamapps", "common"), "Steam abre em steamapps\\common");
        Check(!first.HasRecent && first.Last.Count == 0, "sem recentes de início");
        Check(!File.Exists(Path.Combine(state, "library", "file-browser.json")), "só ler os Locais não grava nada");

        var folders = new List<string>();
        for (int i = 1; i <= 10; i++) { var dir = Path.Combine(root, "Recente" + i); Directory.CreateDirectory(dir); folders.Add(dir); await browser.Remember(dir, "folder"); }
        var places = await browser.Places();
        var recent = places.Places.Where(p => p.Group == "recent").Select(p => p.Path).ToArray();
        Check(recent.Length == FileBrowser.MaxRecent && recent[0] == folders[9] && recent[^1] == folders[2], "só os 8 mais recentes, o último escolhido primeiro");
        Check(places.HasRecent && places.Places[0].Group == "recent", "recentes vêm primeiro");
        Check(places.Last["folder"] == folders[9], "último local do tipo");
        await browser.Remember(folders[5].ToUpperInvariant(), "folder");
        Check((await browser.Places()).Places.Count(p => p.Group == "recent") == 8, "o mesmo local não repete (sem diferenciar maiúsculas)");
        // Arquivo escolhido: guarda a pasta dele, por tipo.
        var exeFile = Path.Combine(games, "game.exe"); await browser.Remember(exeFile, "executable");
        var afterFile = await browser.Places();
        Check(afterFile.Last["executable"] == games && afterFile.Last["folder"] == folders[5].ToUpperInvariant(), "último local por tipo: " + string.Join(";", afterFile.Last));
        // O estado mora só nos dados do launcher.
        var stateFile = Path.Combine(state, "library", "file-browser.json");
        Check(File.Exists(stateFile) && Directory.GetFiles(state, "*", SearchOption.AllDirectories).All(f => f.StartsWith(Path.Combine(state, "library"))), "a única gravação é o arquivo de recentes, dentro dos dados");
        Check(!Directory.GetFiles(games).Any(f => f.EndsWith(".json") && f.Contains("file-browser")), "nada é gravado nas pastas navegadas");
        // Local que sumiu deixa de aparecer; recusas.
        Directory.Delete(folders[9]);
        Check(!(await browser.Places()).Places.Any(p => p.Path == folders[9]) && !(await browser.Places()).Last.Values.Contains(folders[9]), "recente que sumiu não aparece");
        Check((await Fails(() => browser.Remember(Path.Combine(root, "naoExiste"), "folder"), "lembrar o que não existe")).Code == "missing", "não grava caminho inexistente");
        Check((await Fails(() => browser.Remember(@"\\servidor\x", "folder"), "lembrar rede")).Code == "network", "não grava rede");
        Check((await Fails(() => browser.Remember(games, "tudo"), "tipo inválido")).Status == 400, "tipo inválido");
        Check((await Fails(() => browser.Remember(games, "executable"), "pasta no lugar de arquivo")).Code == "missing", "tipo arquivo com pasta não grava");
        // Limpar.
        browser.ClearRecent();
        var cleared = await browser.Places();
        Check(!cleared.HasRecent && cleared.Last.Count == 0 && !cleared.Places.Any(p => p.Group == "recent"), "limpar recentes apaga recentes e últimos locais");
        // Arquivo de estado corrompido não derruba os Locais.
        File.WriteAllText(stateFile, "{ isto não é json"); if (File.Exists(stateFile + ".bak")) File.Delete(stateFile + ".bak");
        Check((await browser.Places()).Places.Count > 0, "estado corrompido é ignorado");
        await browser.Remember(games, "folder"); Check((await browser.Places()).HasRecent, "e volta a gravar normalmente");
    }

    // ---- Prévia de imagem --------------------------------------------------------------------------------------------------------------------------------
    static async Task Previews(string root, string data, string games)
    {
        var dir = Path.Combine(root, "Imagens"); Directory.CreateDirectory(dir);
        var png = Path.Combine(dir, "capa.png");
        using (var bitmap = new Bitmap(1600, 900)) { using (var g = Graphics.FromImage(bitmap)) g.Clear(Color.DarkSlateBlue); bitmap.Save(png, System.Drawing.Imaging.ImageFormat.Png); }
        var browser = new FileBrowser(data);
        var preview = await browser.Preview(png);
        var bytes = Convert.FromBase64String(preview.Data);
        Check(preview.Type == "image/jpeg" && preview.Width <= 480 && preview.Height <= 270 && preview.Width == 480 && bytes.Length > 100 && bytes[0] == 0xFF && bytes[1] == 0xD8, "miniatura JPEG reduzida, mantendo a proporção");
        File.WriteAllText(Path.Combine(dir, "falsa.png"), "isto não é uma imagem");
        Check((await Fails(() => browser.Preview(Path.Combine(dir, "falsa.png")), "imagem corrompida")).Status == 415, "imagem corrompida não derruba");
        File.WriteAllText(Path.Combine(dir, "texto.txt"), "x");
        Check((await Fails(() => browser.Preview(Path.Combine(dir, "texto.txt")), "não é imagem")).Code == "unsupported", "só imagem tem prévia");
        File.WriteAllText(Path.Combine(dir, "foto.webp"), "x");
        Check((await Fails(() => browser.Preview(Path.Combine(dir, "foto.webp")), "webp")).Message.Contains("ainda pode escolher"), "WebP: sem prévia, mas escolhível");
        Check((await Fails(() => browser.Preview(Path.Combine(dir, "sumiu.png")), "arquivo ausente")).Code == "missing", "arquivo ausente");
        Check((await Fails(() => browser.Preview(@"\\servidor\x.png"), "rede")).Code == "network", "prévia não lê da rede");
        var small = new FileBrowser(data, hooks: new FileBrowserHooks { MaxPreviewBytes = 100 });
        Check((await Fails(() => small.Preview(png), "arquivo grande")).Code == "toolarge", "arquivo grande demais");
        var pixels = new FileBrowser(data, hooks: new FileBrowserHooks { MaxPreviewPixels = 1000 });
        Check((await Fails(() => pixels.Preview(png), "muitos pixels")).Code == "toolarge", "dimensões grandes demais");
    }

    // ---- Rotas HTTP: só a janela do PC -------------------------------------------------------------------------------------------------------------------------
    static async Task Routes(string root, string data, string games)
    {
        var ip = IPAddress.Parse("127.0.0.1"); var lan = IPAddress.Parse("192.168.1.20");
        Check(FileBrowserRoutes.Allowed(ip, "127.0.0.1", "GET", null, 47831, true), "GET da janela do PC");
        Check(FileBrowserRoutes.Allowed(ip, "127.0.0.1", "POST", "http://127.0.0.1:47831", 47831, true), "POST com a origem da janela");
        Check(!FileBrowserRoutes.Allowed(ip, "127.0.0.1", "GET", null, 47831, false), "sem sessão da janela (chave da TV não conta)");
        Check(!FileBrowserRoutes.Allowed(ip, "127.0.0.1", "POST", null, 47831, true) && !FileBrowserRoutes.Allowed(ip, "127.0.0.1", "POST", "http://localhost:47831", 47831, true) && !FileBrowserRoutes.Allowed(ip, "127.0.0.1", "POST", "http://127.0.0.1:1", 47831, true), "POST sem a origem exata");
        Check(!FileBrowserRoutes.Allowed(lan, "127.0.0.1", "GET", null, 47831, true) && !FileBrowserRoutes.Allowed(null, "127.0.0.1", "GET", null, 47831, true), "só loopback");
        Check(!FileBrowserRoutes.Allowed(ip, "localhost", "GET", null, 47831, true) && !FileBrowserRoutes.Allowed(ip, "evil.example", "GET", null, 47831, true), "só o host 127.0.0.1 (nada de DNS rebinding)");

        var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start(); var port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
        var builder = WebApplication.CreateSlimBuilder(); builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:" + port);
        var app = builder.Build();
        var browser = new FileBrowser(Path.Combine(root, "routes-state"), () => [games]);
        FileBrowserRoutes.Map(app, browser, ctx => ctx.Request.Cookies["sp-desktop"] == "janela", port);
        await app.StartAsync();
        try {
            using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + port), Timeout = TimeSpan.FromSeconds(20) };
            string origin = "http://127.0.0.1:" + port;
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
            string json(object value) => JsonSerializer.Serialize(value);
            Check((await Send(HttpMethod.Get, "/api/files/places", cookie: false)).Status == 403, "sem cookie da janela: 403");
            var places = await Send(HttpMethod.Get, "/api/files/places");
            Check(places.Status == 200 && places.Body.Contains("\"places\"") && places.Body.Contains("\"hasRecent\""), "Locais para a janela do PC: " + places.Status);
            Check((await Send(HttpMethod.Get, "/api/files/places", host: "evil.example")).Status == 403, "host estranho: 403");
            var list = await Send(HttpMethod.Post, "/api/files/list", json(new { path = games, kind = "folder" }), from: origin);
            Check(list.Status == 200 && list.Body.Contains("\"items\"") && list.Body.Contains("Jogo 10"), "listagem: " + list.Status + " " + list.Body[..Math.Min(80, list.Body.Length)]);
            Check((await Send(HttpMethod.Post, "/api/files/list", json(new { path = games, kind = "folder" }))).Status == 403, "POST sem Origin: 403");
            Check((await Send(HttpMethod.Post, "/api/files/list", json(new { path = games, kind = "folder" }), from: "http://evil.example")).Status == 403, "POST com outra origem: 403");
            Check((await Send(HttpMethod.Post, "/api/files/list", json(new { path = games, kind = "folder" }), cookie: false, from: origin)).Status == 403, "POST sem cookie: 403");
            var unc = await Send(HttpMethod.Post, "/api/files/list", json(new { path = @"\\servidor\pasta", kind = "folder" }), from: origin);
            Check(unc.Status == 409 && unc.Body.Contains("\"code\":\"network\""), "UNC pela rota: " + unc.Status + " " + unc.Body);
            var traversal = await Send(HttpMethod.Post, "/api/files/list", json(new { path = @"..\..\Windows", kind = "folder" }), from: origin);
            Check(traversal.Status == 400, "caminho relativo pela rota: " + traversal.Status);
            var absent = await Send(HttpMethod.Post, "/api/files/list", json(new { path = Path.Combine(games, "nao-existe"), kind = "folder" }), from: origin);
            Check(absent.Status == 404 && !absent.Body.Contains(games.Replace("\\", "\\\\")) && !absent.Body.Contains("sp-files-"), "erro da rota não devolve o caminho: " + absent.Body);
            Check((await Send(HttpMethod.Post, "/api/files/list", "{ não é json", from: origin)).Status == 400, "JSON inválido");
            Check((await Send(HttpMethod.Post, "/api/files/list", "[1,2]", from: origin)).Status == 400, "JSON que não é objeto");
            Check((await Send(HttpMethod.Post, "/api/files/list", json(new { path = 5, kind = "folder" }), from: origin)).Status == 400, "campo com tipo errado");
            Check((await Send(HttpMethod.Post, "/api/files/list", json(new { path = games, kind = "tudo" }), from: origin)).Status == 400, "tipo desconhecido");
            Check((await Send(HttpMethod.Post, "/api/files/list", json(new { path = games, kind = "folder", pad = new string('x', 9000) }), from: origin)).Status == 413, "corpo grande demais: 413");
            Check((await Send(HttpMethod.Get, "/api/files/list")).Status == 405, "listar só aceita POST");
            Check((await Send(HttpMethod.Get, "/api/files/outra")).Status == 404, "rota que não existe");
            Check((await Send(HttpMethod.Post, "/api/files/preview", json(new { path = Path.Combine(games, "notas.txt") }), from: origin)).Status == 415, "prévia de arquivo comum: 415");
            var remember = await Send(HttpMethod.Post, "/api/files/remember", json(new { path = games, kind = "folder" }), from: origin);
            Check(remember.Status == 200 && (await Send(HttpMethod.Get, "/api/files/places")).Body.Contains("\"recent\""), "lembrar pela rota");
            Check((await Send(HttpMethod.Post, "/api/files/remember", json(new { path = games, kind = "folder" }))).Status == 403, "lembrar sem Origin: 403");
            Check((await Send(HttpMethod.Post, "/api/files/recent/clear", "{}", from: origin)).Status == 200 && !(await Send(HttpMethod.Get, "/api/files/places")).Body.Contains("\"recent\""), "limpar pela rota");
            Check((await Send(HttpMethod.Post, "/api/files/recent/clear", "{}", cookie: false, from: origin)).Status == 403, "limpar sem cookie: 403");
        } finally { await app.StopAsync(); await app.DisposeAsync(); }
    }
}
