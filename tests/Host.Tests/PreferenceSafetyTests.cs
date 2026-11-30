using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using StreemuPlay;

// Nenhum caminho que salva PcPreferences pode perder o que a tela não enviou, e nenhum campo novo pode ficar sem cobertura.
static class PreferenceSafetyTests
{
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    static readonly ConstructorInfo Constructor = typeof(PcPreferences).GetConstructors().Single();
    static readonly string[] Parameters = Constructor.GetParameters().Select(p => p.Name!).ToArray();

    // Perfil com TODOS os campos fora do padrão, montado por reflexão: bool invertido, texto preenchido, opcional preenchido.
    // Um campo futuro de tipo que este método não sabe preencher faz o teste falhar de propósito (cobertura obrigatória).
    public static PcPreferences FullProfile() {
        var args = Constructor.GetParameters().Select(p => {
            var fallback = p.DefaultValue;
            var type = Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType;
            if (type == typeof(bool)) return (object)(fallback is bool b ? !b : true);
            if (type == typeof(string)) return p.Name switch {
                "ControllerSource" => "xinput", "TvAddress" => "192.168.7.42",
                _ => "valor-" + p.Name };
            if (type == typeof(ControllerOptions)) return new ControllerOptions(Sensitivity: 1700);
            // Contador de revisão (fase 4): quem controla é o armazenamento, que o sobe a cada mudança de campo editável.
            if (type == typeof(int) && p.Name == "Revision") return 7;
            throw new Exception("Campo novo sem cobertura em FullProfile: " + p.Name + " (" + p.ParameterType.Name + "). Ensine o teste a preenchê-lo.");
        }).ToArray();
        var profile = (PcPreferences)Constructor.Invoke(args);
        profile.Validate();
        return profile;
    }
    static IEnumerable<PropertyInfo> Fields() => typeof(PcPreferences).GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => Parameters.Contains(p.Name));
    static void SameFields(PcPreferences expected, PcPreferences actual, string what, params string[] except) {
        foreach (var field in Fields()) {
            if (except.Contains(field.Name) || field.Name == "Revision") continue;   // a revisão é do armazenamento, não do que a tela mandou
            var a = JsonSerializer.Serialize(field.GetValue(expected)); var b = JsonSerializer.Serialize(field.GetValue(actual));
            Check(a == b, $"{what}: campo {field.Name} mudou ({a} -> {b})");
        }
    }
    static string Hash(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    public static void Run() {
        var root = Path.Combine(Path.GetTempPath(), "sp-pref-safety-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            var profile = FullProfile(); var defaults = new PcPreferences();
            // O perfil realmente difere do padrão em todos os campos (inclusive AutoUpdate=false e Controller preenchido).
            foreach (var field in Fields())
                Check(JsonSerializer.Serialize(field.GetValue(profile)) != JsonSerializer.Serialize(field.GetValue(defaults)), "perfil completo igual ao padrão em " + field.Name);
            Check(!profile.AutoUpdate && profile.Controller != null && profile.RestoreTvState && !profile.Enabled, "perfil completo inverte booleanos");
            Check(Parameters.Contains("AutoUpdate") && defaults.AutoUpdate, "AutoUpdate existe e liga por padrão");

            // Ida e volta pelo disco, e cada caminho de salvamento: o que ninguém pediu para mudar continua igual.
            var store = new PcPreferenceStore(root);
            store.Save(profile);
            SameFields(profile, new PcPreferenceStore(root).Current, "ida e volta");
            Check(new PcPreferenceStore(root).Current == profile with { Revision = store.Current.Revision } && store.Current.Revision > 0, "igualdade do registro continua valendo");

            store.SetEnabled(true);
            SameFields(profile, store.Current, "SetEnabled", "Enabled"); Check(store.Current.Enabled, "SetEnabled liga");
            store.Save(profile);

            foreach (var (name, change) in new (string, Func<PcPreferences, PcPreferences>)[] {
                ("BlockSteamGuide", c => c with { BlockSteamGuide = true }), ("SamsungHintDismissed", c => c with { SamsungHintDismissed = false }),
                ("TizenToolsPath", c => c with { TizenToolsPath = null }), ("TvAddress", c => c with { TvAddress = "10.0.0.9" }),
                ("TvSetupResume", c => c with { TvSetupResume = false }), ("TvAutoInstall", c => c with { TvAutoInstall = false }),
                ("AutoUpdate", c => c with { AutoUpdate = true }) }) {
                store.Save(profile); store.Update(change);
                SameFields(profile, new PcPreferenceStore(root).Current, "Update(" + name + ")", name);
            }
            store.Save(profile);
            // Configuração inicial (PcSetup.Complete): só tela, controle, áudio e conclusão mudam.
            var screens = new[] { new Displays.Screen("Tela", "tela-1", 5, true, true, 1920, 1080, 60) };
            var setup = new InitialPcSetup("tela-1", "dualsense", "keep", false, null, new ControllerOptions(Sensitivity: 1200));
            store.Update(c => PcSetup.Complete(c, setup, screens, []));
            SameFields(profile, new PcPreferenceStore(root).Current, "configuração inicial", "DisplayPath", "ControllerSource", "AudioDeviceId", "SetupCompleted", "ConfirmBackOverride", "Controller");
            Check(store.Current.DisplayPath == "tela-1" && store.Current.SetupCompleted && !store.Current.AutoUpdate, "configuração inicial grava só o seu e mantém AutoUpdate desligado");
            store.Save(profile);

            // Endpoint pc-settings (Central e app da TV): só os campos enviados mudam; os demais, inclusive os de versões futuras, ficam.
            var editable = PcPreferenceMerge.EditableNames.ToHashSet();
            var protectedFields = Parameters.Where(p => !editable.Contains(p)).ToArray();
            Check(protectedFields.Contains("AutoUpdate") && protectedFields.Contains("Enabled") && protectedFields.Contains("SetupCompleted") && protectedFields.Contains("TvAutoInstall"), "campos protegidos incluem AutoUpdate");
            Check(editable.All(Parameters.Contains), "lista de campos editáveis só cita campos que existem");
            SameFields(profile, PcPreferenceMerge.Apply(profile, "{}"), "corpo vazio");
            SameFields(profile, PcPreferenceMerge.Apply(profile, JsonSerializer.Serialize(profile, new JsonSerializerOptions(JsonSerializerDefaults.Web))), "corpo da Central com o perfil inteiro");
            // A Central manda tudo, com os campos editáveis no padrão e autoUpdate=true: nada protegido pode ser tocado.
            var hostile = JsonSerializer.Serialize(defaults, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            var merged = PcPreferenceMerge.Apply(profile, hostile);
            SameFields(profile, merged, "corpo com tudo no padrão", editable.ToArray());
            Check(!merged.AutoUpdate && !merged.Enabled && merged.SetupCompleted && merged.TvAutoInstall && merged.TizenToolsPath == profile.TizenToolsPath, "pc-settings não toca AutoUpdate, Enabled, SetupCompleted, TvAutoInstall, TizenToolsPath");
            Check(merged.DisplayPath == defaults.DisplayPath && merged.ControllerSource == "auto", "campos editáveis enviados são aplicados");
            // App da TV 0.28.x: manda as preferências que conhecia (sem autoUpdate) e só quer mudar um campo.
            var node = JsonSerializer.SerializeToNode(profile, new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsObject();
            node.Remove("autoUpdate"); node["restoreTvState"] = false;
            var old = PcPreferenceMerge.Apply(profile, node.ToJsonString());
            SameFields(profile, old, "app da TV antigo", "RestoreTvState"); Check(!old.AutoUpdate && !old.RestoreTvState, "cliente antigo sem autoUpdate não religa a atualização");
            // Campo desconhecido no corpo é ignorado, e o inválido continua recusado.
            SameFields(profile, PcPreferenceMerge.Apply(profile, "{\"campoDoFuturo\":1}"), "campo desconhecido no corpo");
            try { PcPreferenceMerge.Apply(profile, "{\"controllerSource\":\"invalido\"}"); Check(false, "valor inválido aceito"); } catch (InvalidOperationException) { }

            // JSON gravado por versão mais nova: campos desconhecidos sobrevivem a qualquer salvamento (downgrade e volta).
            var file = Path.Combine(root, "pc-settings.json");
            var future = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            future["CampoDoFuturo"] = JsonNode.Parse("{\"a\":[1,2,3],\"b\":\"x\"}"); future["outroNovo"] = true;
            File.WriteAllText(file, future.ToJsonString());
            var reopened = new PcPreferenceStore(root);
            SameFields(profile, reopened.Current, "abrir arquivo com campos novos");
            reopened.SetEnabled(false); reopened.Update(c => c with { BlockSteamGuide = true }); reopened.Save(reopened.Current with { DisplayPath = "outra" });
            var after = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            Check(after["CampoDoFuturo"]?["b"]?.GetValue<string>() == "x" && after["CampoDoFuturo"]?["a"]?.AsArray().Count == 3 && after["outroNovo"]?.GetValue<bool>() == true, "campos desconhecidos continuam no arquivo");
            Check(JsonNode.Parse(File.ReadAllText(file + ".bak"))!.AsObject().ContainsKey("CampoDoFuturo"), "e na cópia de reserva");
            Check(new PcPreferenceStore(root).Current.DisplayPath == "outra", "e o que mudou foi gravado");

            // JSON de versão antiga, sem AutoUpdate: vale ligado. Valor salvo false: continua false.
            var legacy = JsonNode.Parse(File.ReadAllText(file))!.AsObject(); legacy.Remove("AutoUpdate"); legacy.Remove("autoUpdate");
            File.WriteAllText(file, legacy.ToJsonString());
            Check(new PcPreferenceStore(root).Current.AutoUpdate, "arquivo antigo sem AutoUpdate vale ligado");
            File.WriteAllText(file, "{\"ControllerSource\":\"auto\",\"AutoUpdate\":false}");
            Check(!new PcPreferenceStore(root).Current.AutoUpdate, "AutoUpdate=false salvo continua false");
            var offDisk = new PcPreferenceStore(root); offDisk.SetEnabled(true);
            Check(!new PcPreferenceStore(root).Current.AutoUpdate, "AutoUpdate=false sobrevive a salvar outra coisa");
            File.Delete(file); File.Delete(file + ".bak");
            Check(new PcPreferenceStore(root).Current.AutoUpdate, "instalação nova: atualização automática ligada por padrão");

            // Atualização simulada: nada fora de updates/ é tocado (pc-settings, biblioteca, capas, pareamento, chave da ponte, perfil do WebView2).
            var data = Path.Combine(root, "dados"); Directory.CreateDirectory(Path.Combine(data, "library", "covers")); Directory.CreateDirectory(Path.Combine(data, "webview-profile"));
            new PcPreferenceStore(data).Save(profile);
            File.WriteAllText(Path.Combine(data, "pairing.json"), "{\"Identity\":\"fixture\",\"Key\":\"00\"}");
            File.WriteAllBytes(Path.Combine(data, "streemu-ponte.dat"), [1, 2, 3, 4, 250, 251, 252]);
            File.WriteAllText(Path.Combine(data, "library", "settings.json"), "{\"Folders\":[]}");
            File.WriteAllBytes(Path.Combine(data, "library", "covers", "a.jpg"), [9, 8, 7]);
            File.WriteAllText(Path.Combine(data, "webview-profile", "Local Storage"), "localStorage-fixture");
            File.WriteAllText(Path.Combine(data, "tv-pairing-fixture.txt"), "tv");
            string Snapshot() => string.Join("\n", Directory.GetFiles(data, "*", SearchOption.AllDirectories)
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "updates" + Path.DirectorySeparatorChar)).OrderBy(f => f).Select(f => Path.GetRelativePath(data, f) + "=" + Hash(f)));
            var before = Snapshot();
            var package = UpdateTests.BuildPackage(root, "99.0.0");
            int installerCalls;
            using (var rig = UpdateTests.Rig.Create(data, package)) {
                UpdateTests.SimulateUpdate(rig).GetAwaiter().GetResult();
                installerCalls = rig.Started.Count;
            }
            Check(installerCalls == 1, "a atualização simulada chegou a chamar o instalador");
            Check(Snapshot() == before, "atualização simulada não alterou pc-settings.json, biblioteca, capas, pareamento, ponte nem perfil do WebView2");
            SameFields(profile, new PcPreferenceStore(data).Current, "depois da atualização simulada");
        } finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        Console.WriteLine("PASS: preferências preservadas em todos os caminhos de salvamento, com campos desconhecidos e atualização simulada.");
    }
}
