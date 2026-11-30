using StreemuPlay;
using System.Drawing;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// Durabilidade de preferências, sessão, ajustes de jogos, pareamento, comando local e catálogo.
// Tudo em pastas temporárias com caminhos de jogo falsos; arquivos "em uso" são simulados com FileShare.None e o handle é sempre fechado.
static class DurabilityTests
{
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    static string Temp() { var d = Path.Combine(Path.GetTempPath(), "sp-durability-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); return d; }
    static void Clean(string d) { try { Directory.Delete(d, true); } catch (IOException) { } }
    static FileStream Hold(string path) => new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    static string[] Aside(string dir, string name, string tag = "invalido") => Directory.GetFiles(dir, name + "." + tag + "-*");
    static bool Throws<T>(Action action) where T : Exception { try { action(); } catch (T) { return true; } return false; }
    // Letra de unidade que não existe nesta máquina: o caminho de jogo nela representa um disco desconectado.
    static string MissingDrive() { foreach (var c in "ZYXWVUTSRQPONM") if (!Directory.Exists(c + ":\\")) return c + ":"; throw new Exception("sem letra de unidade livre para o teste"); }
    static readonly string Options = "DisplayMode = Borderless\r\nMonitor = 1\r\nResolution = 800x600\r\nWindowPosition = {\"x\":-1920,\"y\":0}\r\nWindowMaximized = false\r\nShadows = 3\r\n";
    static readonly Rectangle Tv = new(0, 0, 3840, 2160);

    public static async Task Run()
    {
        Preferences(); LibraryWrite(); Windowed(); Balatro(); Session(); MissingAudio(); Wilds(); Pairing(); Commands(); await Catalog();
    }

    // ---------- A6: preferências
    static void Preferences()
    {
        var d = Temp(); var file = Path.Combine(d, "pc-settings.json"); var bak = file + ".bak";
        try {
            // Campo inválido: os demais, os desconhecidos e AutoUpdate=false sobrevivem; o ruim vira o padrão.
            var original = "{\"ControllerSource\":\"lixo\",\"DisplayPath\":\"tela-x\",\"AutoUpdate\":false,\"Enabled\":false,\"TvAddress\":\"1.2.3.4\",\"CampoNovo\":{\"a\":1},\"Controller\":{\"Sensitivity\":1700,\"Deadzone\":9}}";
            File.WriteAllText(file, original);
            var store = new PcPreferenceStore(d); var c = store.Current;
            Check(c.ControllerSource == "auto" && c.DisplayPath == "tela-x" && !c.AutoUpdate && !c.Enabled && c.TvAddress == "1.2.3.4", "campo inválido preserva os demais campos");
            Check(c.Controller is { Sensitivity: 1700 } && c.Controller.Deadzone == .18, "Controller parcial aproveita campo a campo");
            Check(File.ReadAllText(file) == original && Aside(d, "pc-settings.json").Length == 0, "só ler não grava nem copia");
            store.SetEnabled(true);
            var copies = Aside(d, "pc-settings.json");
            Check(copies.Length == 1 && File.ReadAllText(copies[0]) == original, "cópia do original ruim existe antes da primeira gravação");
            using (var json = JsonDocument.Parse(File.ReadAllText(file))) Check(json.RootElement.TryGetProperty("CampoNovo", out _) && !json.RootElement.GetProperty("AutoUpdate").GetBoolean(), "campo desconhecido e AutoUpdate=false gravados de volta");
            var again = new PcPreferenceStore(d).Current;
            Check(again.Enabled && again.DisplayPath == "tela-x" && !again.AutoUpdate && again.ControllerSource == "auto", "segunda abertura lê o arquivo reparado");
            store.SetEnabled(false); Check(Aside(d, "pc-settings.json").Length == 1, "arquivo já reparado não gera nova cópia");

            // Campo ruim com valor válido na cópia .bak: usa o valor da cópia.
            File.Delete(file); foreach (var f in Aside(d, "pc-settings.json")) File.Delete(f);
            File.WriteAllText(bak, "{\"ControllerSource\":\"xinput\",\"AutoUpdate\":true}");
            File.WriteAllText(file, "{\"ControllerSource\":\"lixo\",\"AutoUpdate\":false}");
            var fromBackup = new PcPreferenceStore(d).Current;
            Check(fromBackup.ControllerSource == "xinput" && !fromBackup.AutoUpdate, "campo ruim usa o valor do .bak e campo bom do principal vale");

            // Ilegível sem .bak: padrões seguros (AutoUpdate=false); a cópia nasce antes de gravar.
            File.Delete(bak); File.WriteAllText(file, "{");
            store = new PcPreferenceStore(d);
            Check(!store.Current.AutoUpdate && store.Current.SetupCompleted && store.Current.RestoreTvState && File.ReadAllText(file) == "{" && Aside(d, "pc-settings.json").Length == 0, "ilegível sem .bak: padrões seguros e nada tocado ao ler");
            store.SetEnabled(false);
            Check(Aside(d, "pc-settings.json") is { Length: 1 } one && File.ReadAllText(one[0]) == "{" && !new PcPreferenceStore(d).Current.Enabled, "ilegível sem .bak: cópia guardada antes da gravação");
            // Ilegível com .bak válido: usa o .bak.
            foreach (var f in Aside(d, "pc-settings.json")) File.Delete(f);
            File.WriteAllText(bak, "{\"AutoUpdate\":true,\"ControllerSource\":\"xinput\"}"); File.WriteAllText(file, "{");
            store = new PcPreferenceStore(d);
            Check(store.Current.AutoUpdate && store.Current.ControllerSource == "xinput", "ilegível com .bak válido usa o .bak");
            store.SetEnabled(false);
            Check(Aside(d, "pc-settings.json").Length == 1 && new PcPreferenceStore(d).Current is { AutoUpdate: true, Enabled: false }, "ilegível com .bak: cópia e escolha preservada na gravação");
        } finally { Clean(d); }

        // Só as 5 cópias mais recentes ficam; nome fora do padrão exato nunca é apagado.
        d = Temp(); file = Path.Combine(d, "pc-settings.json");
        try {
            File.WriteAllText(file + ".invalido-manual", "meu");
            for (int i = 0; i < 7; i++) { File.WriteAllText(file, "{"); new PcPreferenceStore(d).SetEnabled(i % 2 == 0); }
            Check(Aside(d, "pc-settings.json").Count(f => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), @"\.invalido-\d{8}-\d{6}(-\d{2})?$")) == 5 && File.Exists(file + ".invalido-manual"), "mantém só as 5 cópias mais recentes pelo padrão exato");
        } finally { Clean(d); }

        // Arquivo bloqueado nunca equivale a ausente.
        d = Temp(); file = Path.Combine(d, "pc-settings.json"); bak = file + ".bak";
        try {
            var good = "{\"DisplayPath\":\"tela-y\",\"Enabled\":false,\"AutoUpdate\":true,\"ControllerSource\":\"xinput\",\"CampoNovo\":7}";
            File.WriteAllText(file, good); File.WriteAllText(bak, "{\"Enabled\":false,\"AutoUpdate\":true,\"ControllerSource\":\"xinput\"}");
            PcPreferenceStore store;
            using (Hold(file)) store = new PcPreferenceStore(d);
            Check(store.Current is { Enabled: false, AutoUpdate: true, ControllerSource: "xinput" }, "bloqueado na abertura usa o .bak em memória");
            store.Update(c => c with { DisplayPath = "tela-z" });
            using (var json = JsonDocument.Parse(File.ReadAllText(file)))
                Check(json.RootElement.GetProperty("DisplayPath").GetString() == "tela-z" && json.RootElement.TryGetProperty("CampoNovo", out _) && json.RootElement.GetProperty("AutoUpdate").GetBoolean(), "liberado antes da gravação: relê o disco e aplica a mudança por cima");

            // Sem .bak: em memória AutoUpdate=false, mas o disco continua mandando e o valor provisório não vira escolha.
            File.Delete(bak); File.WriteAllText(file, good);
            using (Hold(file)) store = new PcPreferenceStore(d);
            Check(!store.Current.AutoUpdate, "bloqueado sem .bak: AutoUpdate=false só em memória");
            store.SetEnabled(true);
            Check(new PcPreferenceStore(d).Current is { AutoUpdate: true, DisplayPath: "tela-y", Enabled: true }, "bloqueado sem .bak: gravação parte do disco, sem gravar o provisório");

            // Ainda bloqueado na gravação: falha em português e não muda um byte do arquivo nem do .bak.
            File.WriteAllText(file, good); File.WriteAllText(bak, good + " ");
            byte[] mainBytes = File.ReadAllBytes(file), bakBytes = File.ReadAllBytes(bak);
            string message = "";
            using (Hold(file)) {
                store = new PcPreferenceStore(d);
                try { store.SetEnabled(true); } catch (IOException e) { message = e.Message; }
            }
            Check(message.Contains("em uso") && File.ReadAllBytes(file).SequenceEqual(mainBytes) && File.ReadAllBytes(bak).SequenceEqual(bakBytes), "ainda bloqueado na gravação: falha clara e nada sobrescrito");
            Check(Directory.GetFiles(d).All(f => !f.EndsWith(".tmp")), "sem temporários esquecidos");
            Console.WriteLine("PASS: preferências preservam campos, cópia antes de gravar, .bak, bloqueio na abertura e na gravação.");
        } finally { Clean(d); }
    }

    // ---------- LibraryJson.Write não destrói a cópia boa
    static void LibraryWrite()
    {
        var d = Temp(); var file = Path.Combine(d, "x.json");
        try {
            LibraryJson.Write(file, new { A = 1 }); LibraryJson.Write(file, new { A = 2 });
            var bakBytes = File.ReadAllBytes(file + ".bak");
            using (Hold(file)) Check(Throws<SystemException>(() => LibraryJson.Write(file, new { A = 3 })), "gravação com principal em uso falha");
            Check(File.ReadAllBytes(file + ".bak").SequenceEqual(bakBytes) && Directory.GetFiles(d).All(f => !f.EndsWith(".tmp")), "falha ao gravar o principal não destrói o .bak nem deixa temporários");
            LibraryJson.Write(file, new { A = 4 });
            Check(File.ReadAllText(file).Contains("4") && File.ReadAllText(file + ".bak").Contains("4"), "gravação normal atualiza principal e .bak");
        } finally { Clean(d); }
    }

    // ---------- D1+G5: ajustes de jogos
    static (Game Game, string Options) WindowedGame(string root, string name)
    {
        var folder = Path.Combine(root, name); Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "SDL3.dll"), "fixture"); File.WriteAllText(Path.Combine(folder, "options.ini"), Options);
        return (new Game(name, name, "unused", Path.Combine(folder, name + ".exe")), Path.Combine(folder, "options.ini"));
    }
    static string WindowedEntry(string exe) => JsonSerializer.Serialize(new[] { new WindowedOptionsProfile.Backup(exe, new() { ["DisplayMode"] = "Borderless", ["Resolution"] = "800x600", ["WindowPosition"] = "{\"x\":0,\"y\":0}", ["WindowMaximized"] = "false" }) });

    static void Windowed()
    {
        var root = Temp(); var data = Path.Combine(root, "data"); Directory.CreateDirectory(data);
        try {
            var (a, optionsA) = WindowedGame(root, "A"); var (b, optionsB) = WindowedGame(root, "B");
            WindowedOptionsProfile.Prepare(a, data, () => Tv); WindowedOptionsProfile.Prepare(b, data, () => Tv);
            Check(File.ReadAllText(optionsA).Contains("Windowed") && File.ReadAllText(optionsB).Contains("Windowed"), "preparo alterou os dois jogos");
            // Preparar de novo com a entrada antiga pendente não sobrescreve o backup original.
            File.WriteAllText(optionsA, Options.Replace("Shadows = 3", "Shadows = 1"));
            using (Hold(Path.Combine(data, WindowedOptionsProfile.Journal))) WindowedOptionsProfile.Prepare(a, data, () => Tv);
            Check(File.ReadAllText(optionsA) == Options.Replace("Shadows = 3", "Shadows = 1"), "registro em uso não impede abrir nem muda o jogo");
            WindowedOptionsProfile.Prepare(a, data, () => Tv);
            Check(File.ReadAllText(Path.Combine(data, WindowedOptionsProfile.Journal)).Contains("Borderless"), "nova preparação mantém o backup original");
            // Jogo A desinstalado (pasta some, unidade presente): só a entrada de A é descartada; B volta ao original.
            Directory.Delete(Path.GetDirectoryName(optionsA)!, true);
            Check(WindowedOptionsProfile.Restore(data) == 0, "jogo sumido não deixa pendência");
            Check(File.ReadAllText(optionsB) == Options && !File.Exists(Path.Combine(data, WindowedOptionsProfile.Journal)), "descarta só a entrada do jogo sumido e restaura o resto");
            Check(Aside(data, WindowedOptionsProfile.Journal, "descartado").Length == 1, "registro guardado de lado antes de perder a entrada");

            // Erro real (arquivo em uso) fica pendente só para aquele jogo; o outro é restaurado.
            Directory.Delete(data, true); Directory.CreateDirectory(data);
            (a, optionsA) = WindowedGame(root, "A2"); (b, optionsB) = WindowedGame(root, "B2");
            WindowedOptionsProfile.Prepare(a, data, () => Tv); WindowedOptionsProfile.Prepare(b, data, () => Tv);
            using (Hold(optionsA)) Check(WindowedOptionsProfile.Restore(data) == 1, "erro real deixa 1 pendente");
            Check(File.ReadAllText(optionsB) == Options, "o resto é restaurado mesmo com um jogo falhando");
            var journal = File.ReadAllText(Path.Combine(data, WindowedOptionsProfile.Journal));
            Check(journal.Contains("A2") && !journal.Contains("B2"), "o registro guarda só a pendência");
            Check(WindowedOptionsProfile.Restore(data) == 0 && File.ReadAllText(optionsA) == Options && !File.Exists(Path.Combine(data, WindowedOptionsProfile.Journal)), "liberado, a pendência é tentada de novo e concluída");

            // Unidade desconectada continua pendente (nada é descartado).
            var offline = MissingDrive() + @"\Jogos\Falso\Falso.exe";
            File.WriteAllText(Path.Combine(data, WindowedOptionsProfile.Journal), WindowedEntry(offline));
            Check(WindowedOptionsProfile.Restore(data) == 1 && File.ReadAllText(Path.Combine(data, WindowedOptionsProfile.Journal)).Contains("Falso"), "unidade ausente continua pendente");
            // Registro do próprio app ilegível: posto de lado, não trava.
            File.WriteAllText(Path.Combine(data, WindowedOptionsProfile.Journal), "[[[");
            Check(WindowedOptionsProfile.Restore(data) == 0 && Aside(data, WindowedOptionsProfile.Journal).Length == 1 && !File.Exists(Path.Combine(data, WindowedOptionsProfile.Journal)), "registro ilegível vai de lado e não trava");
            Console.WriteLine("PASS: ajustes de janela descartam só o jogo sumido, mantêm erro real e unidade ausente pendentes e isolam registro ilegível.");
        } finally { Clean(root); }
    }

    static string BalatroEntry(string file) => JsonSerializer.Serialize(new BalatroDisplayProfile.Backup(file, new[] { "WINDOW.screenmode", "WINDOW.selected_display", "screen_res", "QUEUED_CHANGE.screenres", "QUEUED_CHANGE.selected_display", "QUEUED_CHANGE.screenmode" }.ToDictionary(k => k, k => (string?)null)));
    static void Balatro()
    {
        var root = Temp(); var journal = Path.Combine(root, BalatroDisplayProfile.Journal);
        try {
            File.WriteAllText(journal, BalatroEntry(MissingDrive() + @"\Jogos\settings.jkr"));
            var before = File.ReadAllBytes(journal);
            Check(BalatroDisplayProfile.Restore(root) == 1 && File.ReadAllBytes(journal).SequenceEqual(before), "Balatro: unidade ausente continua pendente com o registro intacto");
            File.WriteAllText(journal, BalatroEntry(Path.Combine(root, "sumiu", "settings.jkr")));
            Check(BalatroDisplayProfile.Restore(root) == 0 && !File.Exists(journal) && Aside(root, BalatroDisplayProfile.Journal, "descartado").Length == 1, "Balatro: arquivo sumido com a unidade presente é descartado, com cópia");
            File.WriteAllText(journal, "{");
            Check(BalatroDisplayProfile.Restore(root) == 0 && !File.Exists(journal) && Aside(root, BalatroDisplayProfile.Journal).Length == 1, "Balatro: registro ilegível vai de lado e não trava");
            Console.WriteLine("PASS: Balatro separa unidade ausente, jogo sumido e registro ilegível.");
        } finally { Clean(root); }
    }

    // Saída original sumiu: conclui e avisa. Outra falha: continua pendente. Saída que reaparece: volta sem aviso.
    static void MissingAudio()
    {
        var root = Path.Combine(Path.GetTempPath(), "sp-audio-" + Guid.NewGuid().ToString("N"));
        (TvSession Session, FakeOutput Output, string Data) Start(string name) {
            var data = Path.Combine(root, name); Directory.CreateDirectory(data);
            var (session, output) = NewSession(data); session.Prepare(); return (session, output, data);
        }
        static string Note(TvSession s) => JsonSerializer.SerializeToElement(s.Status).GetProperty("note").GetString() ?? "";
        static AudioDevice Device(string id) => new(id, id, false);
        try {
            var (session, output, data) = Start("sumiu");
            output.AudioRestoring = () => throw new InvalidOperationException("sem saída"); output.CurrentDefaults = ["x", "x", "x"];
            session.Restore();
            Check(!session.Active && output.Restored && !File.Exists(Path.Combine(data, "session.json")) && Note(session).Contains("áudio original"), "saída original sumiu: conclui e avisa");
            output.AudioRestoring = null; output.CurrentDefaults = ["console", "media", "communications"];
            session.Prepare("stream"); Check(Note(session) == "", "o aviso não passa para a próxima sessão"); session.Restore();

            (session, output, data) = Start("existe");
            output.Audio = [Device("console"), Device("media"), Device("communications")];
            output.AudioRestoring = () => throw new InvalidOperationException("recusado");
            session.Restore();
            Check(session.Active && File.Exists(Path.Combine(data, "session.json")), "saída existe mas recusou: continua pendente");

            (session, output, data) = Start("parcial");
            output.Audio = [Device("console")]; output.CurrentDefaults = ["outra", "x", "x"];
            output.AudioRestoring = () => throw new InvalidOperationException("recusado");
            session.Restore();
            Check(session.Active && File.Exists(Path.Combine(data, "session.json")), "papel com saída presente que não voltou: continua pendente");

            (session, output, data) = Start("volta"); int tries = 0;
            output.AudioReturnWait = TimeSpan.FromSeconds(10);
            output.AudioRestoring = () => { if (++tries < 3) throw new InvalidOperationException("ainda não"); };
            session.Restore();
            Check(!session.Active && output.AudioRestored && tries == 3 && Note(session) == "", "saída que reaparece volta sem aviso");
        } finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    static (TvSession Session, FakeOutput Output) NewSession(string data, Action<string>? delete = null) { var o = new FakeOutput(); return (new TvSession(data, o, delete), o); }
    static void Session()
    {
        var root = Temp();
        try {
            // Sessão conclui; jogo desinstalado é descartado, jogo em uso fica pendente e é tentado depois.
            var data = Path.Combine(root, "d1"); Directory.CreateDirectory(data);
            var (a, optionsA) = WindowedGame(root, "SA"); var (b, optionsB) = WindowedGame(root, "SB");
            WindowedOptionsProfile.Prepare(a, data, () => Tv); WindowedOptionsProfile.Prepare(b, data, () => Tv);
            var (session, output) = NewSession(data); session.Prepare();
            Check(session.Active && File.Exists(Path.Combine(data, "session.json")), "sessão aberta");
            Directory.Delete(Path.GetDirectoryName(optionsA)!, true);
            session.Restore();
            Check(!session.Active && output.Restored && output.AudioRestored && !File.Exists(Path.Combine(data, "session.json")), "sessão conclui apesar do jogo sumido");
            Check(File.ReadAllText(optionsB) == Options && !GameDisplaySettings.HasPending(data), "jogo sumido descartado, o outro restaurado");

            data = Path.Combine(root, "d2"); Directory.CreateDirectory(data);
            (a, optionsA) = WindowedGame(root, "SC"); (b, optionsB) = WindowedGame(root, "SD");
            WindowedOptionsProfile.Prepare(a, data, () => Tv); WindowedOptionsProfile.Prepare(b, data, () => Tv);
            (session, output) = NewSession(data); session.Prepare();
            using (Hold(optionsA)) session.Restore();
            Check(!session.Active && !File.Exists(Path.Combine(data, "session.json")) && File.ReadAllText(optionsB) == Options, "erro real: sessão conclui e o outro jogo é restaurado");
            Check(GameDisplaySettings.HasPending(data) && File.ReadAllText(Path.Combine(data, WindowedOptionsProfile.Journal)).Contains("SC"), "a pendência do jogo fica guardada no registro");
            Check(GameDisplaySettings.Restore(data).Pending == 0 && File.ReadAllText(optionsA) == Options, "pendência é concluída numa nova tentativa");

            // Unidade ausente: pendente, sessão conclui.
            data = Path.Combine(root, "d3"); Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, WindowedOptionsProfile.Journal), WindowedEntry(MissingDrive() + @"\Jogos\Falso\Falso.exe"));
            (session, output) = NewSession(data); session.Prepare(); session.Restore();
            Check(!session.Active && GameDisplaySettings.Restore(data).Pending == 1, "unidade ausente continua pendente depois da sessão");

            // Registros inválidos do próprio app não travam a sessão.
            data = Path.Combine(root, "d4"); Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, WindowedOptionsProfile.Journal), "[[["); File.WriteAllText(Path.Combine(data, BalatroDisplayProfile.Journal), "{");
            (session, output) = NewSession(data); session.Prepare(); session.Restore();
            Check(!session.Active && !GameDisplaySettings.HasPending(data) && Aside(data, WindowedOptionsProfile.Journal).Length == 1 && Aside(data, BalatroDisplayProfile.Journal).Length == 1, "registros inválidos vão de lado e não travam");

            // Falha ao apagar session.json: marca como concluída; a próxima abertura não restaura de novo.
            data = Path.Combine(root, "d5"); Directory.CreateDirectory(data);
            (session, output) = NewSession(data, _ => throw new IOException("em uso")); session.Prepare(); session.Restore();
            Check(!session.Active && output.Restored && File.ReadAllText(Path.Combine(data, "session.json")).Contains("\"Completed\":true"), "falha ao apagar: registro marcado como concluído");
            var (next, nextOutput) = NewSession(data);
            Check(!next.Active && !nextOutput.Restored && !File.Exists(Path.Combine(data, "session.json")), "próxima abertura não restaura de novo e limpa a sobra");
            next.Prepare(); Check(next.Active && nextOutput.Prepared, "nova sessão abre normalmente depois da sobra");

            // session.json ilegível: guarda de lado, abre sem restaurar sozinho, avisa e não trava.
            data = Path.Combine(root, "d6"); Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, "session.json"), "{nao e json");
            (session, output) = NewSession(data);
            var status = JsonSerializer.SerializeToElement(session.Status);
            Check(!session.Active && !output.Restored && !File.Exists(Path.Combine(data, "session.json")) && Aside(data, "session.json") is { Length: 1 } one && File.ReadAllText(one[0]) == "{nao e json", "ilegível: cópia sob nome único, sem restaurar sozinho");
            Check(status.GetProperty("note").GetString()!.Contains("registro da sessão"), "avisa a pessoa por note");
            session.Prepare(); Check(session.Active, "ilegível não impede abrir sessão nova");

            // session.json em uso: continua pendente, nada é aberto por cima.
            data = Path.Combine(root, "d7"); Directory.CreateDirectory(data);
            (session, output) = NewSession(data); session.Prepare(); session.ManualAudio("speaker"); // marca a sessão pendente para distingui-la de uma nova
            var bytes = File.ReadAllBytes(Path.Combine(data, "session.json"));
            TvSession locked; FakeOutput lockedOutput;
            using (Hold(Path.Combine(data, "session.json"))) {
                (locked, lockedOutput) = NewSession(data);
                Check(Throws<InvalidOperationException>(() => locked.Prepare()) && !lockedOutput.Prepared, "em uso: não abre sessão nova por cima");
                locked.Tick();
            }
            Check(File.ReadAllBytes(Path.Combine(data, "session.json")).SequenceEqual(bytes) && !Aside(data, "session.json").Any(), "em uso: arquivo intacto e sem cópia");
            locked.Prepare(); Check(locked.Active, "liberado: retoma a sessão pendente (ativa)"); Check(File.ReadAllText(Path.Combine(data, "session.json")).Contains("\"ManualAudio\":true"), "liberado: retoma a sessão pendente, não uma nova");
            Console.WriteLine("PASS: sessão conclui com ajustes de jogos pendentes, isola registros inválidos, não restaura duas vezes e não abre por cima de registro em uso.");
        } finally { Clean(root); }
    }

    // ---------- D2: Wilds (caminhos falsos; o caminho fixo real nunca é usado)
    const string Ini = "[Display]\r\nDeviceInstanceName=X\r\nDisplayName=SAM\r\nNormalWindowResolution=(1,1)\r\nWindowMode=Fullscreen\r\nFullScreenMode=true\r\nOutro=1\r\n";
    // Nega criar arquivos só na pasta falsa do teste e desfaz a permissão ao terminar.
    static void WithoutCreating(string folder, Action action)
    {
        var info = new DirectoryInfo(folder); using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
        var rule = new System.Security.AccessControl.FileSystemAccessRule(me.User!, System.Security.AccessControl.FileSystemRights.CreateFiles, System.Security.AccessControl.AccessControlType.Deny);
        var access = info.GetAccessControl(System.Security.AccessControl.AccessControlSections.Access); access.AddAccessRule(rule); info.SetAccessControl(access);
        try {
            Check(Throws<UnauthorizedAccessException>(() => File.WriteAllText(Path.Combine(folder, "novo.tmp"), "")), "a pasta do teste recusa arquivo novo");
            action();
        } finally { access = info.GetAccessControl(System.Security.AccessControl.AccessControlSections.Access); access.RemoveAccessRule(rule); info.SetAccessControl(access); }
    }
    static void Wilds()
    {
        var root = Temp(); var data = Path.Combine(root, "data"); Directory.CreateDirectory(data);
        var fixedFake = Path.Combine(root, "padrao-inexistente", "config.ini");
        string Cfg(string name, Encoding? encoding = null) { var f = Path.Combine(root, name); Directory.CreateDirectory(f); var p = Path.Combine(f, "config.ini"); File.WriteAllText(p, Ini, encoding ?? new UTF8Encoding(false)); return p; }
        string Backup() => Path.Combine(data, "wilds-display-before.ini"); string Record() => Path.Combine(data, "wilds-display-before.path.json");
        try {
            // Caminho real vai junto do backup, antes de alterar o config.ini, e é usado ao restaurar (o padrão nem existe).
            var cfg = Cfg("W1", new UTF8Encoding(true));
            Check(GameDisplaySettings.BackupWilds(cfg, data, fixedFake) && File.Exists(Backup()) && File.ReadAllText(Record()).Contains("W1"), "backup e caminho real gravados antes de alterar");
            File.WriteAllText(cfg, GameDisplaySettings.ConfigureWilds(Ini, "tela", 3840, 2160), new UTF8Encoding(true));
            Check(GameDisplaySettings.Restore(data, fixedFake).Pending == 0 && File.ReadAllText(cfg) == Ini && File.ReadAllBytes(cfg).Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }), "restaura no caminho real, com finais de linha e BOM preservados");
            Check(!File.Exists(Backup()) && !File.Exists(Record()), "backup e registro de caminho removidos depois de restaurar");

            // Pasta que deixa alterar o config.ini, mas não criar arquivo novo: a restauração ainda conclui.
            var locked = Cfg("W1-sem-criar"); GameDisplaySettings.BackupWilds(locked, data, fixedFake);
            // Registro em uso: não altera o jogo e não derruba a abertura.
            using (Hold(Record())) Check(!GameDisplaySettings.BackupWilds(locked, data, fixedFake), "registro em uso: segue sem o ajuste");
            File.WriteAllText(locked, GameDisplaySettings.ConfigureWilds(Ini, "tela", 3840, 2160));
            WithoutCreating(Path.GetDirectoryName(locked)!, () =>
                Check(GameDisplaySettings.Restore(data, fixedFake).Pending == 0 && File.ReadAllText(locked) == Ini && !File.Exists(Backup()), "restaura em pasta que não aceita arquivo novo"));

            // Backup antigo (sem caminho) continua com o caminho padrão; sem arquivo no padrão nada é descartado.
            cfg = Cfg("W2");
            GameDisplaySettings.BackupWilds(cfg, data, fixedFake); File.Delete(Record());
            File.WriteAllText(cfg, GameDisplaySettings.ConfigureWilds(Ini, "tela", 3840, 2160));
            Check(GameDisplaySettings.Restore(data, fixedFake).Pending == 0 && File.Exists(Backup()) && File.ReadAllText(cfg).Contains("Borderless"), "backup antigo sem caminho e sem arquivo no padrão: nada é descartado nem alterado");
            Check(GameDisplaySettings.Restore(data, cfg).Pending == 0 && File.ReadAllText(cfg) == Ini && !File.Exists(Backup()), "backup antigo usa o caminho padrão quando ele existe");

            // Jogo que mudou de pasta: o backup original nunca é sobrescrito.
            var oldCfg = Cfg("W3"); var newCfg = Cfg("W4");
            var offline = MissingDrive() + @"\Jogos\Wilds\config.ini";
            File.WriteAllText(Backup(), "ORIGINAL-ANTIGO"); File.WriteAllText(Record(), JsonSerializer.Serialize(new { ConfigPath = offline }));
            Check(!GameDisplaySettings.BackupWilds(newCfg, data, fixedFake) && File.ReadAllText(Backup()) == "ORIGINAL-ANTIGO" && File.ReadAllText(newCfg) == Ini, "backup pendente de outro caminho não é sobrescrito");
            // O mesmo caminho reaproveita o backup sem regravar.
            File.WriteAllText(Record(), JsonSerializer.Serialize(new { ConfigPath = newCfg }));
            Check(GameDisplaySettings.BackupWilds(newCfg, data, fixedFake) && File.ReadAllText(Backup()) == "ORIGINAL-ANTIGO", "mesmo caminho mantém o backup original");
            File.Delete(Backup()); File.Delete(Record());

            // Jogo desinstalado (caminho gravado, pasta presente): backup guardado de lado, sem pendência.
            File.WriteAllText(Backup(), Ini); File.WriteAllText(Record(), JsonSerializer.Serialize(new { ConfigPath = Path.Combine(root, "W5", "config.ini") }));
            Check(GameDisplaySettings.Restore(data, fixedFake).Pending == 0 && !File.Exists(Backup()) && Aside(data, "wilds-display-before.ini", "descartado").Length == 1, "jogo desinstalado: descartado com cópia");
            // Unidade ausente com caminho gravado: continua pendente.
            File.WriteAllText(Backup(), Ini); File.WriteAllText(Record(), JsonSerializer.Serialize(new { ConfigPath = offline }));
            Check(GameDisplaySettings.Restore(data, fixedFake).Pending == 1 && File.Exists(Backup()), "unidade ausente continua pendente");
            // Caminho gravado inválido: registro posto de lado e vale o caminho padrão.
            cfg = Cfg("W6"); File.WriteAllText(cfg, GameDisplaySettings.ConfigureWilds(Ini, "tela", 3840, 2160)); File.WriteAllText(Record(), "{\"ConfigPath\":\"..\\\\x.txt\"}");
            Check(GameDisplaySettings.Restore(data, cfg).Pending == 0 && File.ReadAllText(cfg) == Ini && Aside(data, "wilds-display-before.path.json").Length == 1, "caminho gravado inválido é recusado e vai de lado");
            Console.WriteLine("PASS: Wilds usa o caminho real, aceita backup antigo, não sobrescreve backup pendente e separa desinstalado de unidade ausente.");
        } finally { Clean(root); }
    }

    // ---------- A7: pareamento e comando local
    static void Pairing()
    {
        var d = Temp(); var file = Path.Combine(d, "pairing.json");
        try {
            File.WriteAllText(file, "{");
            var security = new Security(d);
            Check(!security.Paired && !security.Verify("POST", "/x", "{}", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(), new string('a', 32), "00") && File.ReadAllText(file) == "{", "pareamento corrompido: não pareado (falha fechada) e nada tocado");
            Check(security.Proof("c") == "", "sem pareamento não há prova");
            security.Pair(security.Code);
            Check(security.Paired && Aside(d, "pairing.json") is { Length: 1 } one && File.ReadAllText(one[0]) == "{", "novo pareamento guarda cópia do corrompido antes de substituir");
            Check(new Security(d).Paired, "pareamento novo persiste");
            File.WriteAllText(file, "{\"Identity\":\"x\",\"Key\":\"zz\"}");
            Check(!new Security(d).Paired, "chave inválida não pareia");

            // Bloqueado: nunca substituído.
            File.Delete(file); foreach (var f in Aside(d, "pairing.json")) File.Delete(f);
            var first = new Security(d); first.Pair(first.Code);
            var bytes = File.ReadAllBytes(file);
            using (Hold(file)) {
                var blocked = new Security(d);
                Check(!blocked.Paired && Throws<InvalidOperationException>(() => blocked.Pair(blocked.Code)), "bloqueado: não pareia nem emite chave nova");
                Check(Throws<InvalidOperationException>(() => blocked.RecoverPairing()), "bloqueado: recuperação também espera");
            }
            Check(File.ReadAllBytes(file).SequenceEqual(bytes) && !Aside(d, "pairing.json").Any(), "bloqueado: arquivo intacto e sem cópia");
            // Convite da TV: pareamento bloqueado não gasta o convite; liberado, vale uma única vez. Convite em uso também só espera.
            var token = first.IssueInvite(TimeSpan.FromHours(1)); var inviteFile = Path.Combine(d, "install-invite.json");
            string Invited(Security s) { try { s.PairInvite(token); return "ok"; } catch (InvalidOperationException e) { return e.Message; } }
            Security inviting;
            using (Hold(file)) {
                inviting = new Security(d);
                for (int i = 0; i < 12; i++) Check(Invited(inviting).Contains("em uso") && File.Exists(inviteFile), "pareamento em uso: o convite continua valendo");
            }
            using (Hold(inviteFile)) Check(Invited(inviting).Contains("em uso"), "convite em uso: espera, não recusa");
            Check(Invited(inviting) == "ok" && inviting.Paired && !File.Exists(inviteFile) && !File.Exists(inviteFile + ".usado"), "liberado: o mesmo convite pareia");
            Check(Invited(inviting).Contains("inválido") && Invited(new Security(d)).Contains("inválido"), "convite usado não serve de novo, nem depois de reabrir");
            Console.WriteLine("PASS: pareamento corrompido abre sem parear, com cópia; bloqueado nunca é substituído.");
        } finally { Clean(d); }
    }

    static bool Accepts(LocalCommands commands, byte[] key, string route = "/api/hub/open")
    {
        var time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(); var nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        return commands.Verify("POST", route, "{}", time, nonce, Security.Sign($"POST\n{route}\n{time}\n{nonce}\n{{}}", key));
    }
    static void Commands()
    {
        var d = Temp(); var file = Path.Combine(d, "pc-command.json");
        try {
            var created = new LocalCommands(d);
            var key = Convert.FromHexString(JsonDocument.Parse(File.ReadAllText(file)).RootElement.GetProperty("Key").GetString()!);
            Check(Accepts(created, key), "comando local assinado é aceito");
            // Atalho, protocolo e bandeja abrem a Central interna por esta rota; outras rotas continuam fora da lista.
            Check(Accepts(created, key, "/api/launcher/central") && Accepts(created, key, "/api/launcher/toggle"), "a Central interna e o launcher aceitam o comando local");
            Check(!Accepts(created, key, "/api/launcher/hide") && !Accepts(created, key, "/api/launcher/command") && !Accepts(created, key, "/api/hub/launch"), "só as rotas de abrir aceitam o comando local");
            // Parcial/ilegível: nunca vira comando; cópia e chave nova.
            foreach (var bad in new[] { "{", "{\"Key\":\"abcd\"}", "{\"Key\":\"zz\"}", "[]" }) {
                File.WriteAllText(file, bad);
                var commands = new LocalCommands(d);
                var fresh = Convert.FromHexString(JsonDocument.Parse(File.ReadAllText(file)).RootElement.GetProperty("Key").GetString()!);
                Check(fresh.Length == 32 && Accepts(commands, fresh) && !Accepts(commands, Convert.FromHexString("abcd")), "comando ilegível/parcial é posto de lado e nunca executado: " + bad);
            }
            Check(Aside(d, "pc-command.json").Length == 4, "cada registro ruim ganhou cópia");
            // Em uso: não substitui; nenhum comando é aceito por ora.
            var bytes = File.ReadAllBytes(file); var current = Convert.FromHexString(JsonDocument.Parse(bytes).RootElement.GetProperty("Key").GetString()!);
            using (Hold(file)) { var blocked = new LocalCommands(d); Check(!Accepts(blocked, current), "em uso: nenhum comando aceito"); }
            Check(File.ReadAllBytes(file).SequenceEqual(bytes), "em uso: arquivo intacto");
            Console.WriteLine("PASS: pc-command.json ilegível é posto de lado sem executar comando parcial; em uso não é substituído.");
        } finally { Clean(d); }
    }

    // ---------- M1+C3: catálogo
    sealed class MetaHandler : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var id = request.RequestUri!.Query.Contains("999") ? "999" : "123";
            if (id == "999") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string('x', 2_100_000)) }); // grande demais: InvalidDataException
            var json = JsonSerializer.Serialize(new Dictionary<string, object> { [id] = new { success = true, data = new { type = "game", name = "Bom", developers = new[] { "S" }, genres = new[] { new { description = "A" } }, release_date = new { coming_soon = false, date = "10 Oct, 2021" } } } });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }
    static async Task Catalog()
    {
        var root = Temp(); var library = Path.Combine(root, "library"); Directory.CreateDirectory(library);
        var file = Path.Combine(library, "catalog.json");
        var good = new Game("good", "Bom", "unused", Path.Combine(root, "good", "Bom.exe"), ArtworkId: "123");
        var bad = new Game("bad", "Ruim", "unused", Path.Combine(root, "bad", "Ruim.exe"), ArtworkId: "999");
        var saved = new Game("g1", "Um", "unused", Path.Combine(root, "g1", "Um.exe"));
        try {
            var handler = new MetaHandler(); using var client = new HttpClient(handler);
            var original = "{\"g1\":{\"Name\":\"Meu Nome\",\"Metadata\":null,\"Manual\":false,\"AttemptedAt\":\"2026-01-01T00:00:00Z\"}}";
            File.WriteAllText(file, original);
            // Em uso: não vira lista vazia nem grava; depois de liberado, a escolha continua lá.
            GameMetadataStore store;
            using (Hold(file)) {
                store = new GameMetadataStore(root, client);
                await store.EnsureAll([good]);
                Check(handler.Calls == 0, "catálogo em uso: EnsureAll não consulta nem grava");
                Check(Throws<IOException>(() => store.Rename(good, "x")), "catálogo em uso: gravação falha em vez de sobrescrever");
            }
            Check(File.ReadAllText(file) == original && !Aside(library, "catalog.json").Any(), "catálogo em uso: arquivo intacto");
            await store.EnsureAll([good]);
            Check(store.For(good)?.StoreId == "123" && store.Customization(saved).Name == "Meu Nome" && new GameMetadataStore(root, client).Customization(saved).Name == "Meu Nome", "liberado: lê o catálogo e grava sem apagar escolhas");

            // Um jogo com InvalidDataException não interrompe os demais.
            File.WriteAllText(file, original);
            store = new GameMetadataStore(root, client);
            await store.EnsureAll([bad, good]);
            Check(store.For(good)?.StoreId == "123" && store.For(bad) == null && store.Customization(saved).Name == "Meu Nome", "um jogo com erro de dados não para os demais");

            // Ilegível sem .bak: cópia única antes da primeira gravação, nada apagado às cegas.
            File.Delete(file); File.WriteAllText(file, "{oops"); if (File.Exists(file + ".bak")) File.Delete(file + ".bak");
            store = new GameMetadataStore(root, client);
            Check(File.ReadAllText(file) == "{oops" && !Aside(library, "catalog.json").Any(), "ilegível: ler não grava nem copia");
            await store.EnsureAll([good]);
            Check(Aside(library, "catalog.json") is { Length: 1 } one && File.ReadAllText(one[0]) == "{oops" && store.For(good) != null, "ilegível sem .bak: cópia única e segue");
            // Ilegível com .bak válido: as escolhas vêm do .bak.
            foreach (var f in Aside(library, "catalog.json")) File.Delete(f);
            File.WriteAllText(file + ".bak", original); File.WriteAllText(file, "{oops");
            store = new GameMetadataStore(root, client);
            Check(store.Customization(saved).Name == "Meu Nome", "ilegível com .bak válido: usa o .bak");
            await store.EnsureAll([good]);
            Check(Aside(library, "catalog.json").Length == 1 && new GameMetadataStore(root, client).Customization(saved).Name == "Meu Nome", "ilegível com .bak: gravação preserva escolhas e guarda o original");
            Console.WriteLine("PASS: catálogo ilegível ou em uso não apaga escolhas e um jogo com erro não interrompe os outros.");
        } finally { Clean(root); }
    }
}
