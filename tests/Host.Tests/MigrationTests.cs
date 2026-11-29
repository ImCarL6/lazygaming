using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using StreemuPlay;

// Migração do produto anterior (LazyGaming) para o StreemuPlay: dados, integrações do Windows, rede e nomes guardados.
// Tudo em pastas temporárias e numa subchave de teste de HKCU removida no fim; nada real é lido nem alterado.
static class MigrationTests
{
    sealed class Interrupted(string step) : Exception(step);
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    static readonly UTF8Encoding Utf8 = new(false);

    static string Temp(string kind) { var path = Path.Combine(Path.GetTempPath(), "sp-" + kind + "-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(path); return path; }
    static void Write(string path, string text, bool bom = false) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, (bom ? new UTF8Encoding(true).GetPreamble() : []).Concat(Utf8.GetBytes(text)).ToArray()); }
    static string Json(string path) => path.Replace(@"\", @"\\");
    static string Hash(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
    static Dictionary<string, string> Tree(string root) => Directory.Exists(root)
        ? Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Where(f => Path.GetFileName(f) != "host.lock").ToDictionary(f => Path.GetRelativePath(root, f), Hash) : [];
    static string Legacy(string root) => Path.Combine(root, LegacyNames.DataFolder);
    static string Current(string root) => Path.Combine(root, AppPaths.DataFolderName);

    // Dados como a versão 0.28.x deixaria: preferências, pareamento da TV, chave do Streemu, biblioteca com caminho absoluto, sessão pendente.
    static void SeedLegacy(string root, bool withSession = false) {
        var old = Legacy(root);
        Write(Path.Combine(old, "pc-settings.json"), "{\"ControllerSource\":\"xinput\",\"SetupCompleted\":true}");
        Write(Path.Combine(old, "library", "steam-111.json"), "{\"name\":\"Jogo\",\"cover\":\"" + Json(Path.Combine(old, "library", "steam-111-cover.jpg")) + "\"}", bom: true);
        File.WriteAllBytes(Path.Combine(old, "library", "steam-111-cover.jpg"), [0xFF, 0xD8, 0xFF, 0x00, 0x10]);
        Write(Path.Combine(old, "streaming", "config", "sunshine.conf"), "file_state = " + Path.Combine(old, "streaming", "config", "state.json") + "\r\nlog = " + old + "-backup\\x.log\r\n");
        Write(Path.Combine(old, "host.lock"), "");
        Write(Path.Combine(old, "diagnostics", "run-1", "events.jsonl"), "{\"path\":\"" + Json(old) + "\"}\n");
        var security = new Security(old); security.Pair(security.Code);
        new DpapiKeyStore(Path.Combine(old, "streemu-ponte.dat")).Save(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
        if (withSession) {
            Write(Path.Combine(old, "session.json"), "{\"displays\":[\"a\"],\"restore\":\"" + Json(Path.Combine(old, "backups", "x.json")) + "\"}");
            Write(Path.Combine(old, "display-verification.json"), "{\"pending\":true}");
        }
    }

    static void DataMigrationCases() {
        // 1. Migração normal, depois repetida.
        var root = Temp("migrate");
        try {
            SeedLegacy(root, withSession: true);
            var old = Legacy(root); var current = Current(root);
            var before = Tree(old);
            var oldPcSettings = new PcPreferenceStore(old).Current;
            var oldSecurity = new Security(old); var challenge = "abc";
            var oldProof = oldSecurity.Proof(challenge); var oldIdentity = oldSecurity.Identity;
            var result = DataMigration.Run(root);
            Check(result.Outcome == MigrationOutcome.Moved && result.PendingFiles.Length == 0, "migração normal");
            Check(!Directory.Exists(old) && Directory.Exists(current), "a pasta antiga some e a nova passa a existir");
            var after = Tree(current);
            foreach (var (name, hash) in before.Where(f => !f.Key.EndsWith(".json") && !f.Key.EndsWith(".conf") && !f.Key.StartsWith("diagnostics")))
                Check(after.TryGetValue(name, out var h) && h == hash, "arquivo preservado byte a byte: " + name);
            Check(new PcPreferenceStore(current).Current == oldPcSettings, "preferências iguais depois");
            var security = new Security(current);
            Check(security.Paired && security.Identity == oldIdentity && security.Proof(challenge) == oldProof, "pareamento da TV continua o mesmo");
            var ponte = new DpapiKeyStore(Path.Combine(current, "streemu-ponte.dat")).Read();
            Check(ponte != null && ponte.SequenceEqual(Enumerable.Range(1, 32).Select(i => (byte)i)), "streemu-ponte.dat abre com a mesma entropia e dá a mesma chave");
            Check(File.Exists(Path.Combine(current, "session.json")) && File.Exists(Path.Combine(current, "display-verification.json")), "sessão pendente e verificação de tela recuperáveis");
            using (var session = JsonDocument.Parse(File.ReadAllText(Path.Combine(current, "session.json"))))
                Check(session.RootElement.GetProperty("restore").GetString() == Path.Combine(current, "backups", "x.json"), "caminho absoluto da sessão reescrito e JSON válido");
            // Caminhos absolutos: reescritos em todas as grafias, BOM e quebras de linha preservados, vizinhos de nome parecido intactos.
            var libraryText = File.ReadAllBytes(Path.Combine(current, "library", "steam-111.json"));
            Check(libraryText.Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }), "BOM preservado");
            using (var doc = JsonDocument.Parse(libraryText.AsSpan(3).ToArray()))
                Check(doc.RootElement.GetProperty("cover").GetString() == Path.Combine(current, "library", "steam-111-cover.jpg"), "caminho com barras escapadas reescrito");
            var conf = File.ReadAllText(Path.Combine(current, "streaming", "config", "sunshine.conf"));
            Check(conf.Contains("file_state = " + Path.Combine(current, "streaming", "config", "state.json") + "\r\n") && conf.Contains(old + "-backup\\x.log"), "conf: prefixo trocado, CRLF mantido, pasta de nome parecido intocada");
            Check(Directory.EnumerateFiles(current, "*.migrando.tmp", SearchOption.AllDirectories).Count() == 0, "nenhum temporário da reescrita sobra");
            Check(File.Exists(Path.Combine(current, DataMigration.MarkerFile)), "marcador gravado");
            Check(result.RewrittenFiles.Length >= 3, "relatório diz o que foi reescrito");
            // Diagnósticos antigos não são reescritos (são histórico).
            Check(File.ReadAllText(Path.Combine(current, "diagnostics", "run-1", "events.jsonl")).Contains(Json(old)), "diagnósticos antigos ficam como estavam");
            var snapshot = Tree(current);
            var again = DataMigration.Run(root);
            Check(again.Outcome == MigrationOutcome.NotNeeded && again.RewrittenFiles.Length == 0, "repetir não faz nada");
            var afterAgain = Tree(current);
            Check(snapshot.Where(p => !p.Key.StartsWith("diagnostics")).All(p => afterAgain[p.Key] == p.Value), "repetir não altera nenhum arquivo");
        } finally { Directory.Delete(root, true); }

        // 2. Versão antiga aberta (host.lock preso): nada muda e o app não cria dados novos.
        root = Temp("migrate-lock");
        try {
            SeedLegacy(root);
            var old = Legacy(root);
            var before = Tree(old);
            using (new FileStream(Path.Combine(old, "host.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
                bool refused = false; try { DataMigration.Run(root); } catch (DataMigrationBlockedException) { refused = true; }
                Check(refused, "pasta antiga em uso bloqueia a migração");
                Check(!Directory.Exists(Current(root)), "não cria pasta nova no lugar");
                Check(Tree(old).Count == before.Count && Tree(old).All(p => before[p.Key] == p.Value), "origem intacta");
            }
            Check(DataMigration.Run(root).Outcome == MigrationOutcome.Moved, "depois de fechar o antigo, migra");
        } finally { Directory.Delete(root, true); }

        // 3. Os dois lados com estado real: mantém o novo, não apaga o antigo, registra o conflito uma vez.
        root = Temp("migrate-conflict");
        try {
            SeedLegacy(root);
            Write(Path.Combine(Current(root), "pc-settings.json"), "{\"ControllerSource\":\"novo\"}");
            var before = Tree(Legacy(root));
            var r = DataMigration.Run(root);
            Check(r.Outcome == MigrationOutcome.KeptNewState, "conflito mantém o estado novo");
            Check(Tree(Legacy(root)).Count == before.Count && Tree(Legacy(root)).All(p => before[p.Key] == p.Value), "a pasta antiga não é apagada nem alterada");
            Check(File.ReadAllText(Path.Combine(Current(root), "pc-settings.json")).Contains("novo"), "o estado novo não é sobrescrito");
            var log = Path.Combine(Current(root), "diagnostics", DataMigration.LogFile);
            DataMigration.Run(root);
            Check(File.Exists(log) && File.ReadAllLines(log).Count(l => l.Contains("conflict")) == 1, "conflito registrado uma única vez");
        } finally { Directory.Delete(root, true); }

        // 4. Destino só com diagnósticos/host.lock: guardado ao lado, dados antigos vêm, diagnósticos voltam.
        root = Temp("migrate-diag");
        try {
            SeedLegacy(root);
            Write(Path.Combine(Current(root), "diagnostics", "installer.jsonl"), "{\"result\":\"completed\"}\n");
            Write(Path.Combine(Current(root), "host.lock"), "");
            var r = DataMigration.Run(root);
            Check(r.Outcome == MigrationOutcome.Moved && File.Exists(Path.Combine(Current(root), "pc-settings.json")), "migrou apesar do destino com diagnósticos");
            Check(File.Exists(Path.Combine(Current(root), "diagnostics", "installer.jsonl")), "diagnósticos do destino voltaram");
            Check(File.Exists(Path.Combine(Current(root), "diagnostics", "run-1", "events.jsonl")), "diagnósticos antigos preservados");
            Check(!Directory.EnumerateDirectories(root, "StreemuPlay.pre-migracao-*").Any() && !Directory.Exists(Legacy(root)), "sem pasta de apoio nem pasta antiga");
        } finally { Directory.Delete(root, true); }

        // 5. Queda em cada passo: a execução seguinte conclui e o resultado é o mesmo da migração sem queda.
        foreach (var stop in new[] { "aside", "move", "merge", "rewrite", "marker" }) {
            root = Temp("migrate-" + stop);
            try {
                SeedLegacy(root, withSession: true);
                Write(Path.Combine(Current(root), "diagnostics", "installer.jsonl"), "{\"result\":\"completed\"}\n");
                bool crashed = false;
                try { DataMigration.Run(root, step => { if (step == stop) throw new Interrupted(step); }); } catch (Interrupted) { crashed = true; }
                Check(crashed, "queda simulada em " + stop);
                var recovered = DataMigration.Run(root);
                var current = Current(root);
                Check(!Directory.Exists(Legacy(root)) && Directory.Exists(current), stop + ": pasta antiga movida");
                Check(File.Exists(Path.Combine(current, "pc-settings.json")) && File.Exists(Path.Combine(current, "session.json")) && File.Exists(Path.Combine(current, "streemu-ponte.dat")), stop + ": dados presentes");
                Check(File.Exists(Path.Combine(current, "diagnostics", "installer.jsonl")), stop + ": diagnósticos do destino voltaram");
                Check(!Directory.EnumerateDirectories(root, "StreemuPlay.pre-migracao-*").Any(), stop + ": sem pasta de apoio");
                Check(File.Exists(Path.Combine(current, DataMigration.MarkerFile)), stop + ": marcador gravado");
                using (var cover = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(current, "library", "steam-111.json")).AsSpan(3).ToArray()))
                    Check(cover.RootElement.GetProperty("cover").GetString() == Path.Combine(current, "library", "steam-111-cover.jpg"), stop + ": caminhos reescritos");
                Check(DataMigration.Run(root).RewrittenFiles.Length == 0, stop + ": nova repetição não faz nada");
                _ = recovered;
            } finally { Directory.Delete(root, true); }
        }

        // 6. Destino que é link/junction é recusado e a origem fica intacta.
        root = Temp("migrate-link");
        var outside = Temp("migrate-outside");
        try {
            SeedLegacy(root);
            using (var mk = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Current(root)}\" \"{outside}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!) { mk.WaitForExit(); }
            if (Directory.Exists(Current(root))) {
                bool refused = false; try { DataMigration.Run(root); } catch (DataMigrationBlockedException) { refused = true; }
                Check(refused && Directory.Exists(Legacy(root)) && !Directory.EnumerateFileSystemEntries(outside).Any(), "destino link recusado sem tocar a origem nem o alvo do link");
                Directory.Delete(Current(root));
            }
        } finally { try { if (Directory.Exists(Current(root)) && (File.GetAttributes(Current(root)) & FileAttributes.ReparsePoint) != 0) Directory.Delete(Current(root)); } catch { } Directory.Delete(root, true); Directory.Delete(outside, true); }

        // 7. Sem nada antigo: não cria pasta nem marcador.
        root = Temp("migrate-none");
        try {
            var r = DataMigration.Run(root);
            Check(r.Outcome == MigrationOutcome.NotNeeded && !Directory.Exists(Current(root)) && !Directory.Exists(Legacy(root)), "instalação nova não cria dados");
        } finally { Directory.Delete(root, true); }

        // 8. AppPaths: migra uma vez, antes do primeiro uso, e devolve a pasta nova.
        root = Temp("migrate-apppaths");
        try {
            SeedLegacy(root);
            AppPaths.UseLocalAppData(root);
            Check(AppPaths.Data() == Current(root) && File.Exists(Path.Combine(Current(root), "pc-settings.json")), "AppPaths.Data migra antes do primeiro uso");
            Check(AppPaths.DataFolder == Current(root) && AppPaths.LegacyDataFolder == Legacy(root), "caminhos centrais");
        } finally { AppPaths.UseLocalAppData(null); Directory.Delete(root, true); }
    }

    static string Lnk(string path) => PcIntegration.LinkTarget(path) ?? "";

    static void IntegrationCases() {
        var temp = Temp("integration");
        var key = @"Software\StreemuPlayTest-" + Guid.NewGuid().ToString("N");
        try {
            var programs = Path.Combine(temp, "LocalAppData", "Programs");
            var env = new IntegrationEnvironment(key + @"\Run", key + @"\Uninstall", key + @"\Classes", Path.Combine(temp, "Desktop"), Path.Combine(temp, "Menu"),
                Path.Combine(programs, LegacyNames.ProgramFolder), Path.Combine(programs, "StreemuPlay", "StreemuPlay.Host.exe"));
            var legacyExe = Path.Combine(env.LegacyInstallDirectory, LegacyNames.HostExe);
            Directory.CreateDirectory(env.DesktopDirectory);
            Directory.CreateDirectory(Path.GetDirectoryName(env.Executable)!); Directory.CreateDirectory(env.LegacyInstallDirectory);
            File.WriteAllText(env.Executable, ""); File.WriteAllText(legacyExe, "");
            string Run(string name) { using var k = Registry.CurrentUser.OpenSubKey(env.RunKey); return (k?.GetValue(name) as string) ?? ""; }
            string Cmd(string scheme) { using var k = Registry.CurrentUser.OpenSubKey(env.ClassesPath + @"\" + scheme + @"\shell\open\command"); return (k?.GetValue("") as string) ?? ""; }
            var legacyDesktop = Path.Combine(env.DesktopDirectory, LegacyNames.DesktopLink); var newDesktop = Path.Combine(env.DesktopDirectory, PcIntegration.LauncherLinkName);
            var legacyMenu = Path.Combine(env.ProgramsDirectory, LegacyNames.MenuFolder);

            // A. Escolhas desligadas continuam desligadas: nada novo é criado.
            var none = LegacyIntegration.Migrate(env);
            Check(none.Done.Count == 0 && none.Left.Count == 0 && Run(PcIntegration.Name) == "" && !File.Exists(newDesktop), "sem integração antiga, nada é criado");

            // B. Tudo ligado na versão anterior.
            using (var run = Registry.CurrentUser.CreateSubKey(env.RunKey)) run.SetValue(LegacyNames.RunValue, $"\"{legacyExe}\" --startup");
            PcIntegration.CreateLink(legacyExe, legacyDesktop, "--open-launcher", "antigo");
            PcIntegration.CreateLink(legacyExe, Path.Combine(legacyMenu, LegacyNames.MenuLauncherLink), "--open-launcher", "antigo");
            PcIntegration.CreateLink(legacyExe, Path.Combine(legacyMenu, LegacyNames.MenuHubLink), "--open-hub", "antigo");
            Check(Lnk(legacyDesktop).EndsWith(LegacyNames.HostExe, StringComparison.OrdinalIgnoreCase), "atalho antigo criado para o teste");
            using (var protocol = Registry.CurrentUser.CreateSubKey(env.ClassesPath + @"\" + LegacyNames.ProtocolScheme)) {
                protocol.SetValue(LegacyNames.ProtocolOwnerValue, LegacyNames.ProtocolOwner);
                using var open = protocol.CreateSubKey(@"shell\open\command"); open.SetValue("", $"\"{legacyExe}\" --open-hub");
            }
            using (var apps = Registry.CurrentUser.CreateSubKey(env.UninstallRoot + @"\" + LegacyNames.UninstallKey)) apps.SetValue("InstallLocation", env.LegacyInstallDirectory);
            var first = LegacyIntegration.Migrate(env);
            Check(first.Left.Count == 0, "sem pendências: " + string.Join(";", first.Left));
            Check(Run(LegacyNames.RunValue) == "" && Run(PcIntegration.Name) == $"\"{env.Executable}\" --startup", "iniciar com o Windows migrou para o executável novo e a entrada antiga saiu");
            Check(!File.Exists(legacyDesktop) && Lnk(newDesktop).Equals(env.Executable, StringComparison.OrdinalIgnoreCase), "atalho antigo removido e o novo aponta para o executável novo");
            Check(!Directory.Exists(legacyMenu) && Lnk(Path.Combine(env.ProgramsDirectory, Brand.Name, PcIntegration.LauncherLinkName)).Equals(env.Executable, StringComparison.OrdinalIgnoreCase)
                && Lnk(Path.Combine(env.ProgramsDirectory, Brand.Name, PcIntegration.HubLinkName)).Equals(env.Executable, StringComparison.OrdinalIgnoreCase), "menu Iniciar migrado e pasta antiga removida");
            Check(Cmd(LegacyNames.ProtocolScheme) == DesktopReopen.Command(env.Executable) && Cmd(DesktopReopen.Scheme) == DesktopReopen.Command(env.Executable), "protocolo novo e alias antigo apontam para o executável novo");
            using (var apps = Registry.CurrentUser.OpenSubKey(env.UninstallRoot + @"\" + LegacyNames.UninstallKey)) Check(apps != null, "entrada antiga de Aplicativos fica enquanto a nova não existe");
            using (var apps = Registry.CurrentUser.CreateSubKey(env.UninstallRoot + @"\" + PcIntegration.Name)) apps.SetValue("InstallLocation", Path.GetDirectoryName(env.Executable)!);
            LegacyIntegration.Migrate(env);
            using (var apps = Registry.CurrentUser.OpenSubKey(env.UninstallRoot + @"\" + LegacyNames.UninstallKey)) Check(apps == null, "com a entrada nova presente, a antiga sai (nunca duas)");
            var again = LegacyIntegration.Migrate(env);
            Check(again.Done.Count == 0 && Run(PcIntegration.Name) == $"\"{env.Executable}\" --startup" && Lnk(newDesktop).Equals(env.Executable, StringComparison.OrdinalIgnoreCase), "repetir não muda nada");

            // C. Atalho com o nome antigo que não aponta para o produto anterior é do usuário: não é tocado.
            PcIntegration.CreateLink(env.Executable, legacyDesktop, "", "de outro");
            File.Delete(newDesktop);
            LegacyIntegration.Migrate(env);
            Check(File.Exists(legacyDesktop) && !File.Exists(newDesktop), "atalho que não é do produto anterior é preservado");
            File.Delete(legacyDesktop);

            // D. Entrada Run nova já existe: ela manda; a antiga some.
            using (var run = Registry.CurrentUser.CreateSubKey(env.RunKey)) { run.SetValue(LegacyNames.RunValue, $"\"{legacyExe}\" --startup"); run.SetValue(PcIntegration.Name, "\"novo\" --startup"); }
            LegacyIntegration.Migrate(env);
            Check(Run(PcIntegration.Name) == "\"novo\" --startup" && Run(LegacyNames.RunValue) == "", "entrada nova existente vence e a antiga é removida");
            // Entrada antiga que não é do produto: intocada.
            using (var run = Registry.CurrentUser.CreateSubKey(env.RunKey)) run.SetValue(LegacyNames.RunValue, "\"C:\\outro\\app.exe\"");
            LegacyIntegration.Migrate(env);
            Check(Run(LegacyNames.RunValue) == "\"C:\\outro\\app.exe\"", "valor Run de outro programa fica");

            // E. Alias do protocolo: de outro programa nunca é reapontado; ausente é criado.
            Registry.CurrentUser.DeleteSubKeyTree(env.ClassesPath + @"\" + LegacyNames.ProtocolScheme, false);
            using (var foreign = Registry.CurrentUser.CreateSubKey(env.ClassesPath + @"\" + LegacyNames.ProtocolScheme + @"\shell\open\command")) foreign.SetValue("", "\"C:\\outro\\app.exe\"");
            Registry.CurrentUser.DeleteSubKeyTree(env.ClassesPath + @"\" + DesktopReopen.Scheme, false);
            Check(DesktopReopen.Register(env.Executable, env.ClassesPath) && Cmd(LegacyNames.ProtocolScheme) == "\"C:\\outro\\app.exe\"", "alias de outro dono não é tocado");
            Registry.CurrentUser.DeleteSubKeyTree(env.ClassesPath + @"\" + LegacyNames.ProtocolScheme, false);
            Check(DesktopReopen.Register(env.Executable, env.ClassesPath) && Cmd(LegacyNames.ProtocolScheme) == DesktopReopen.Command(env.Executable), "alias ausente é criado para o app da TV antigo");
            DesktopReopen.Register(env.Executable, env.ClassesPath);
            using (var alias = Registry.CurrentUser.OpenSubKey(env.ClassesPath + @"\" + LegacyNames.ProtocolScheme)) Check((alias?.GetValue("") as string) == "URL:" + Brand.Name, "texto do protocolo usa o nome visível");
            Check(!DesktopReopen.Register(Path.Combine(temp, "Outro.exe"), env.ClassesPath), "só o executável do produto registra o protocolo");

            // F. Run do produto anterior: só o executável EXATO migra. Cópia portátil com o mesmo nome fica intacta, sem aviso.
            RunExecutableCases();
            void SetRun(string value, RegistryValueKind kind = RegistryValueKind.String) {
                using var run = Registry.CurrentUser.CreateSubKey(env.RunKey); run.DeleteValue(PcIntegration.Name, false); run.SetValue(LegacyNames.RunValue, value, kind);
            }
            var portableExe = Path.Combine(temp, "Portatil", LegacyNames.HostExe);
            SetRun($"\"{portableExe}\" --startup");
            var portable = LegacyIntegration.Migrate(env);
            Check(Run(LegacyNames.RunValue) == $"\"{portableExe}\" --startup" && Run(PcIntegration.Name) == "" && !portable.Done.Contains("Iniciar com o Windows") && portable.Left.Count == 0,
                "Run que aponta para cópia portátil com o nome do produto anterior fica intacto, sem aviso");
            var spacedEnv = env with { LegacyInstallDirectory = Path.Combine(temp, "pasta com espaço", "antigo") };
            var spacedExe = Path.Combine(spacedEnv.LegacyInstallDirectory, LegacyNames.HostExe);
            Environment.SetEnvironmentVariable("SP_TESTE_RUN", Path.Combine(temp, "pasta com espaço"));
            try {
                foreach (var (label, value, kind) in new[] {
                    ("entre aspas, com argumento", $"\"{spacedExe}\" --startup", RegistryValueKind.String),
                    ("sem aspas, com espaços e argumento", $"{spacedExe} --startup", RegistryValueKind.String),
                    ("sem aspas, sem argumento", spacedExe, RegistryValueKind.String),
                    ("com outra caixa de letras", $"\"{spacedExe.ToUpperInvariant()}\" --startup", RegistryValueKind.String),
                    ("REG_EXPAND_SZ com variável", $"\"%SP_TESTE_RUN%\\antigo\\{LegacyNames.HostExe}\" --startup", RegistryValueKind.ExpandString) }) {
                    SetRun(value, kind);
                    LegacyIntegration.Migrate(spacedEnv);
                    Check(Run(LegacyNames.RunValue) == "" && Run(PcIntegration.Name) == $"\"{env.Executable}\" --startup", "Run exato migra: " + label);
                }
            } finally { Environment.SetEnvironmentVariable("SP_TESTE_RUN", null); }
            // (b) Atualização portátil trocou o programa na própria pasta: o antigo já não existe lá, o Run é dele.
            var sameFolderOld = Path.Combine(Path.GetDirectoryName(env.Executable)!, LegacyNames.HostExe);
            SetRun($"\"{sameFolderOld}\" --startup"); File.WriteAllText(sameFolderOld, "");
            LegacyIntegration.Migrate(env);
            Check(Run(LegacyNames.RunValue) != "" && Run(PcIntegration.Name) == "", "mesmo nome na pasta de quem roda, mas o arquivo ainda existe: intacto");
            File.Delete(sameFolderOld); LegacyIntegration.Migrate(env);
            Check(Run(LegacyNames.RunValue) == "" && Run(PcIntegration.Name) == $"\"{env.Executable}\" --startup", "mesmo nome na pasta de quem roda e o arquivo já não existe: migra");
        } finally {
            try { Registry.CurrentUser.DeleteSubKeyTree(key, false); } catch { }
            Directory.Delete(temp, true);
        }
    }

    // Funções puras: extrair o executável do comando do Run e decidir se ele é do produto anterior.
    static void RunExecutableCases() {
        var temp = Temp("run-pure");
        try {
            string? X(string? command, bool expand = false) => LegacyIntegration.RunExecutable(command, expand);
            Check(X("\"C:\\a b\\x.exe\" --startup") == "C:\\a b\\x.exe" && X("\"C:\\a b\\x.exe\"") == "C:\\a b\\x.exe", "RunExecutable: entre aspas, com e sem argumento");
            Check(X("C:\\a b\\x.exe --startup") == "C:\\a b\\x.exe" && X("C:\\a b\\x.exe") == "C:\\a b\\x.exe" && X("  C:\\a\\x.EXE \"arg\"") == "C:\\a\\x.EXE", "RunExecutable: sem aspas, com espaços no caminho, argumentos e caixa diferente");
            Check(X(null) == null && X("") == null && X("rundll32 x,y") == null && X("x.exe --startup") == null && X("\"C:\\a b\\x.exe --startup") == null && X("C:\\a\\x.exe.bak --startup") == null, "RunExecutable: sem caminho absoluto, sem .exe ou com aspa aberta é null");
            Environment.SetEnvironmentVariable("SP_TESTE_PURA", "C:\\Programas Teste");
            try { Check(X("\"%SP_TESTE_PURA%\\x.exe\" --a", true) == "C:\\Programas Teste\\x.exe" && X("\"%SP_TESTE_PURA%\\x.exe\"", false) == null, "RunExecutable: expande variáveis só quando é REG_EXPAND_SZ"); }
            finally { Environment.SetEnvironmentVariable("SP_TESTE_PURA", null); }

            var legacyExe = Path.Combine(temp, "Programs", LegacyNames.ProgramFolder, LegacyNames.HostExe);
            var running = Path.Combine(temp, "Programs", "StreemuPlay", "StreemuPlay.Host.exe");
            bool Owned(string? command, Func<string, bool>? exists = null, bool expand = false) => LegacyIntegration.IsLegacyRun(command, expand, legacyExe, running, exists);
            Check(Owned($"\"{legacyExe}\" --startup") && Owned($"{legacyExe} --startup") && Owned(legacyExe.ToLowerInvariant()), "IsLegacyRun: o executável exato da instalação antiga é dela");
            Check(!Owned($"\"{Path.Combine(temp, "Portatil", LegacyNames.HostExe)}\" --startup", _ => false) && !Owned($"\"{Path.Combine(temp, "Programs", "Outra", LegacyNames.HostExe)}\"", _ => false), "IsLegacyRun: mesmo nome de arquivo em outra pasta não é");
            var sameFolderOld = Path.Combine(Path.GetDirectoryName(running)!, LegacyNames.HostExe);
            Check(Owned($"\"{sameFolderOld}\" --startup", _ => false) && !Owned($"\"{sameFolderOld}\" --startup", _ => true), "IsLegacyRun: o nome antigo na pasta de quem roda é dele só se o arquivo já não existe");
            Check(!Owned($"\"{Path.Combine(Path.GetDirectoryName(running)!, "Outro.exe")}\"", _ => false) && !Owned(null) && !Owned("\"C:\\outro\\app.exe\""), "IsLegacyRun: outro executável, vazio ou de outro programa não é");
        } finally { Directory.Delete(temp, true); }
    }

    static void WireCases() {
        var sp = new Dictionary<string, string> { ["X-SP-Time"] = "1", ["X-SP-Nonce"] = "n", ["X-SP-Signature"] = "s", ["X-SP-Client"] = "c" };
        var lg = new Dictionary<string, string> { ["X-" + "LG-Time"] = "2", ["X-" + "LG-Nonce"] = "m", ["X-" + "LG-Signature"] = "t", ["X-" + "LG-Client"] = "d" };
        string Read(Dictionary<string, string> d, string name) => d.TryGetValue(name, out var v) ? v : "";
        Check(WireHeaders.Signed(n => Read(sp, n)) == new SignedHeaders("1", "n", "s"), "X-SP-* aceito");
        Check(WireHeaders.Signed(n => Read(lg, n)) == new SignedHeaders("2", "m", "t"), "X-LG-* do app da TV antigo aceito");
        var both = sp.Concat(lg).ToDictionary(p => p.Key, p => p.Value);
        Check(WireHeaders.Signed(n => Read(both, n)) == new SignedHeaders("1", "n", "s"), "com os dois prefixos vale o novo");
        var mixed = new Dictionary<string, string>(lg) { ["X-SP-Time"] = "9" };
        Check(WireHeaders.Signed(n => Read(mixed, n)) == new SignedHeaders("9", "", ""), "um prefixo só: nunca mistura X-SP com X-LG");
        Check(WireHeaders.Client(n => Read(sp, n)) == "c" && WireHeaders.Client(n => Read(lg, n)) == "d" && WireHeaders.Client(n => Read(both, n)) == "c", "cliente da janela do PC: novo, senão antigo");
        Check(WireHeaders.Signed(_ => "") == new SignedHeaders("", "", ""), "sem cabeçalhos");
        var allowed = WireHeaders.AllowedHeaders.Split(',');
        foreach (var name in sp.Keys.Concat(lg.Keys).Where(k => !k.EndsWith("Client"))) Check(allowed.Contains(name), "CORS permite " + name);
        // Assinatura real: o PC verifica o mesmo HMAC vindo com qualquer um dos prefixos.
        var dir = Temp("wire");
        try {
            var security = new Security(dir); security.Pair(security.Code);
            using var stored = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "pairing.json")));
            var key = Convert.FromHexString(stored.RootElement.GetProperty("Key").GetString()!);
            foreach (var prefix in new[] { "X-SP-", "X-" + "LG-" }) {
                var time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(); var nonce = Guid.NewGuid().ToString("N");
                var signature = Security.Sign($"POST\n/api/x\n{time}\n{nonce}\n{{}}", key);
                var headers = new Dictionary<string, string> { [prefix + "Time"] = time, [prefix + "Nonce"] = nonce, [prefix + "Signature"] = signature };
                var signed = WireHeaders.Signed(n => Read(headers, n));
                Check(security.Verify("POST", "/api/x", "{}", signed.Time, signed.Nonce, signed.Signature), "assinatura com " + prefix + " verificada");
            }
        } finally { Directory.Delete(dir, true); }
    }

    static void NameCases() {
        // Variáveis de ambiente: a nova vale; a antiga é reserva.
        var env = new Dictionary<string, string?> { ["LAZYGAMING_PORT"] = "1111" };
        Check(LegacyNames.EnvironmentVariable("STREEMUPLAY_PORT", n => env.GetValueOrDefault(n)) == "1111", "LAZYGAMING_* continua valendo como reserva");
        env["STREEMUPLAY_PORT"] = "2222";
        Check(LegacyNames.EnvironmentVariable("STREEMUPLAY_PORT", n => env.GetValueOrDefault(n)) == "2222", "STREEMUPLAY_* tem preferência");
        env["STREEMUPLAY_PORT"] = "";
        Check(LegacyNames.EnvironmentVariable("STREEMUPLAY_PORT", n => env.GetValueOrDefault(n)) == "1111", "valor novo vazio cai na reserva");
        Check(LegacyNames.EnvironmentVariable("STREEMUPLAY_OUTRA", n => env.GetValueOrDefault(n)) == null, "ausente nas duas");
        bool refused = false; try { LegacyNames.EnvironmentVariable("PATH"); } catch (ArgumentException) { refused = true; }
        Check(refused, "só aceita nomes STREEMUPLAY_*");
        Check(LegacyNames.IsHostProcess("StreemuPlay.Host") && LegacyNames.IsHostProcess("LazyGaming.Host") && !LegacyNames.IsHostProcess("explorer"), "os dois processos são do produto");
        // Cliente integrado do Sunshine: os dois nomes valem (o pareamento antigo não se refaz).
        Check(SunshineHost.IsIntegratedClientName("StreemuPlay integrado") && SunshineHost.IsIntegratedClientName(LegacyNames.IntegratedClient) && !SunshineHost.IsIntegratedClientName("Outro"), "nome do cliente integrado");
        // Certificado Samsung: pasta e perfil do produto anterior continuam valendo, sem mover.
        var home = Temp("home");
        try {
            var certs = Path.Combine(home, "SamsungCertificate");
            Check(SamsungCertificates.DefaultFolder(home) == Path.Combine(certs, SamsungCertificates.Profile), "sem nada antigo: pasta nova");
            var legacy = Path.Combine(certs, LegacyNames.TizenProfile); Directory.CreateDirectory(legacy);
            Check(SamsungCertificates.DefaultFolder(home) == Path.Combine(certs, SamsungCertificates.Profile), "pasta antiga sem o certificado de autor não conta");
            File.WriteAllBytes(Path.Combine(legacy, "author.p12"), [1, 2, 3]);
            Check(SamsungCertificates.DefaultFolder(home) == legacy, "certificado de autor antigo continua em uso, no mesmo lugar");
            Directory.CreateDirectory(Path.Combine(certs, SamsungCertificates.Profile));
            Check(SamsungCertificates.DefaultFolder(home) == Path.Combine(certs, SamsungCertificates.Profile), "pasta nova existente tem preferência");
            Check(File.ReadAllBytes(Path.Combine(legacy, "author.p12")).SequenceEqual(new byte[] { 1, 2, 3 }), "o certificado antigo nunca é movido nem apagado");
        } finally { Directory.Delete(home, true); }
        string Profiles(params string[] names) => "<profiles active=\"" + names.Last() + "\">" + string.Concat(names.Select(n => "<profile name=\"" + n + "\"/>")) + "</profiles>";
        Check(TvInstaller.ActiveProfile(Profiles(LegacyNames.TizenProfile, "Outro")) == LegacyNames.TizenProfile, "perfil do produto anterior é usado quando é o do app");
        Check(TvInstaller.ActiveProfile(Profiles(LegacyNames.TizenProfile, SamsungCertificates.Profile, "Outro")) == SamsungCertificates.Profile, "perfil novo tem preferência");
        Check(TvInstaller.ActiveProfile(Profiles("Outro")) == "Outro", "sem perfil do app, vale o ativo do usuário");
        // Backups e temporários do produto anterior.
        var back = Temp("backup");
        try {
            Check(LegacyNames.ReframeworkBackup.EndsWith(".txt") && LegacyNames.SteamBackupSuffix.EndsWith(".bak") && LegacyNames.TemporarySuffix.EndsWith(".tmp"), "nomes antigos de apoio");
            var game = new Game("wilds", "Wilds", "steam", Path.Combine(back, "game", "MonsterHunterWilds.exe"));
            Directory.CreateDirectory(Path.GetDirectoryName(game.ProcessPath)!);
            Write(Path.Combine(back, "game", "re2_fw_config.txt"), "REFrameworkConfig_MenuOpen=true\n");
            Directory.CreateDirectory(Path.Combine(back, "data", "backups"));
            Write(Path.Combine(back, "data", "backups", LegacyNames.ReframeworkBackup), "original antigo");
            GameDisplaySettings.PrepareReframework(game, Path.Combine(back, "data"));
            Check(!File.Exists(Path.Combine(back, "data", "backups", "reframework-before-streemuplay.txt")) && File.ReadAllText(Path.Combine(back, "data", "backups", LegacyNames.ReframeworkBackup)) == "original antigo",
                "backup antigo do REFramework é o original e não é duplicado nem sobrescrito");
        } finally { Directory.Delete(back, true); }
    }

    public static void Run() {
        DataMigrationCases();
        IntegrationCases();
        WireCases();
        NameCases();
        Console.WriteLine("PASS: migração de dados (normal, repetida, interrompida em cada passo, antigo em uso, conflito, destino com diagnósticos, links), integrações do Windows em chave isolada, cabeçalhos X-SP/X-LG, variáveis, certificado e nomes do produto anterior.");
    }
}
