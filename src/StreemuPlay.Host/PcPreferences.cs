using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace StreemuPlay;

public sealed record PcPreferences(string? DisplayPath = null, bool RestoreTvState = false,
    string ControllerSource = "auto", ControllerOptions? Controller = null, string? AudioDeviceId = null, bool Enabled = true,
    bool TvIntegrationEnabled = false, bool SetupCompleted = false, bool SamsungHintDismissed = false, bool? ConfirmBackOverride = null,
    bool DualSenseBluetoothFeatures = true, bool BlockSteamGuide = true,
    bool TvAutoInstall = false, string? TizenToolsPath = null, string? TvAddress = null, bool TvSetupResume = false,
    // Atualização automática: ligada por padrão; um false salvo continua false. Só /api/hub/update grava este campo.
    bool AutoUpdate = true,
    // Contador das mudanças nos campos editáveis (pc-settings). Quem grava nunca o escolhe: o registro conta sozinho em SaveCore.
    // Serve para a tela recusar (409) uma mudança feita em cima de uma leitura velha, sem tropeçar nas gravações de outros campos.
    int Revision = 0)
{
    public ControllerOptions Controls => Controller ?? new();
    public void Validate() {
        if (ControllerSource is not ("auto" or "dualsense" or "xinput" or "switch-pro") ||
            DisplayPath is { Length: > 512 } || AudioDeviceId is { Length: > 512 } || TizenToolsPath is { Length: > 512 } ||
            TvAddress != null && !System.Net.IPAddress.TryParse(TvAddress, out _))
            throw new InvalidOperationException("Configuração do PC inválida.");
        Controls.Validate();
    }
    // Quais campos o Validate recusaria: serve para aproveitar o resto de um arquivo com um campo ruim.
    public IReadOnlyList<string> InvalidFields() {
        var bad = new List<string>();
        if (ControllerSource is not ("auto" or "dualsense" or "xinput" or "switch-pro")) bad.Add(nameof(ControllerSource));
        if (DisplayPath is { Length: > 512 }) bad.Add(nameof(DisplayPath));
        if (AudioDeviceId is { Length: > 512 }) bad.Add(nameof(AudioDeviceId));
        if (TizenToolsPath is { Length: > 512 }) bad.Add(nameof(TizenToolsPath));
        if (TvAddress != null && !System.Net.IPAddress.TryParse(TvAddress, out _)) bad.Add(nameof(TvAddress));
        try { Controls.Validate(); } catch (InvalidOperationException) { bad.Add(nameof(Controller)); }
        return bad;
    }
}

// Campos que a tela de configuração do PC (e o app da TV) pode alterar pelo endpoint pc-settings.
// O resto (Enabled, SetupCompleted, AutoUpdate, TvAutoInstall...) tem endpoint próprio e nunca é tocado por ele.
public static class PcPreferenceMerge
{
    static readonly (string Name, Func<PcPreferences, PcPreferences, PcPreferences> Apply)[] Editable = [
        ("DisplayPath", (c, v) => c with { DisplayPath = v.DisplayPath }),
        ("RestoreTvState", (c, v) => c with { RestoreTvState = v.RestoreTvState }),
        ("ControllerSource", (c, v) => c with { ControllerSource = v.ControllerSource }),
        ("Controller", (c, v) => c with { Controller = v.Controller }),
        ("AudioDeviceId", (c, v) => c with { AudioDeviceId = v.AudioDeviceId }),
        ("TvIntegrationEnabled", (c, v) => c with { TvIntegrationEnabled = v.TvIntegrationEnabled }),
        ("ConfirmBackOverride", (c, v) => c with { ConfirmBackOverride = v.ConfirmBackOverride }),
        ("DualSenseBluetoothFeatures", (c, v) => c with { DualSenseBluetoothFeatures = v.DualSenseBluetoothFeatures }),
        ("BlockSteamGuide", (c, v) => c with { BlockSteamGuide = v.BlockSteamGuide })
    ];
    public static IEnumerable<string> EditableNames => Editable.Select(e => e.Name);
    // Algum campo editável difere? (O Controller é um registro: a igualdade é por valor.)
    public static bool EditableChanged(PcPreferences before, PcPreferences after) {
        var type = typeof(PcPreferences);
        return Editable.Any(e => !Equals(type.GetProperty(e.Name)!.GetValue(before), type.GetProperty(e.Name)!.GetValue(after)));
    }
    // Devolve só os campos `names` ao que eram em `previous` (volta do teste automático); qualquer outro campo, mesmo que tenha
    // mudado no meio tempo, fica como está.
    public static PcPreferences RestoreFields(PcPreferences current, PcPreferences previous, IEnumerable<string> names) {
        var next = current;
        foreach (var name in names) foreach (var (editable, apply) in Editable) if (editable.Equals(name, StringComparison.OrdinalIgnoreCase)) next = apply(next, previous);
        return next;
    }
    // Algum dos campos `names` seria mudado por este corpo? (Valor igual ao atual não conta.)
    public static bool ChangesFields(PcPreferences current, string json, IEnumerable<string> names) {
        var next = Apply(current, json); var type = typeof(PcPreferences);
        return names.Any(n => !Equals(type.GetProperty(n)!.GetValue(current), type.GetProperty(n)!.GetValue(next)));
    }
    // Revisão que o corpo traz (ausente = cliente antigo, que não sabe dela). Presente e diferente da atual: StaleRevisionException.
    public static void RequireFresh(PcPreferences current, string json) {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("Configuração inválida.");
        foreach (var property in doc.RootElement.EnumerateObject()) {
            if (!property.NameEquals("revision") && !property.Name.Equals("revision", StringComparison.OrdinalIgnoreCase)) continue;
            if (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetInt32(out var seen)) throw new InvalidOperationException("Configuração inválida.");
            if (seen != current.Revision) throw new StaleRevisionException("As configurações mudaram desde que esta tela foi aberta. Nada foi alterado; confira e tente de novo.");
        }
    }
    // Mescla só o que o JSON trouxe. Campo ausente mantém o valor atual (cliente antigo não sabe dos campos novos).
    public static PcPreferences Apply(PcPreferences current, string json) {
        var parsed = JsonSerializer.Deserialize<PcPreferences>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidOperationException("Configuração vazia.");
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("Configuração inválida.");
        var present = doc.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var next = current;
        foreach (var (name, apply) in Editable) if (present.Contains(name)) next = apply(next, parsed);
        next.Validate();
        return next;
    }
}

public sealed class PcPreferenceStore
{
    // Nomes que o registro conhece. O que sobrar no arquivo veio de uma versão mais nova e é devolvido ao salvar.
    static readonly HashSet<string> Known = typeof(PcPreferences).GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
    static readonly ConstructorInfo Builder = typeof(PcPreferences).GetConstructors().Single();
    static readonly ParameterInfo[] Parameters = Builder.GetParameters();
    // Escolha perdida (arquivo ilegível sem cópia, ou campo ruim sem valor na cópia): o app não age sem conhecer a escolha.
    // A atualização automática fica desligada; ela só chega ao disco numa gravação feita depois (a escolha anterior já se perdeu).
    static PcPreferences Lost() => new(RestoreTvState: true, SetupCompleted: true, AutoUpdate: false);
    readonly string file, backup;
    readonly bool existing;
    readonly object gate = new();
    PcPreferences current;
    Dictionary<string, JsonElement> unknown = new(StringComparer.OrdinalIgnoreCase);
    // unread: arquivo em uso na abertura; o que está em memória é provisório e nunca vira escolha gravada.
    // preserve: o original ilegível (ou com campo ruim) precisa de uma cópia de lado antes da primeira gravação.
    bool unread, preserve;
    public PcPreferences Current => Volatile.Read(ref current);
    public PcPreferenceStore(string directory) {
        file = Path.Combine(directory, "pc-settings.json"); backup = file + ".bak";
        // Existing installations keep the previous exact restoration behavior.
        existing = File.Exists(Path.Combine(directory, "display-profile.json")) || File.Exists(Path.Combine(directory, "pairing.json"));
        current = new(RestoreTvState: existing, SetupCompleted: existing);
        Reload(first: true);
    }
    sealed class Fields {
        public readonly Dictionary<string, object?> Valid = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Bad = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, JsonElement> Extra = new(StringComparer.OrdinalIgnoreCase);
        public bool Repaired;
    }
    // Campo a campo: o que tem o tipo certo e passa no Validate é aproveitado; o resto vai para Bad. Nulo = não é um objeto JSON.
    static Fields? ReadFields(string text) {
        JsonDocument document;
        try { document = JsonDocument.Parse(text); } catch (JsonException) { return null; }
        using (document) {
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            var fields = new Fields(); var byName = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in document.RootElement.EnumerateObject()) {
                if (Known.Contains(property.Name)) byName[property.Name] = property.Value.Clone(); else fields.Extra[property.Name] = property.Value.Clone();
            }
            foreach (var parameter in Parameters) {
                if (!byName.TryGetValue(parameter.Name!, out var element)) continue;
                if (TryValue(parameter, element, fields, out var value)) fields.Valid[parameter.Name!] = value; else fields.Bad.Add(parameter.Name!);
            }
            // Tipo certo mas recusado pelo Validate também conta como ruim.
            foreach (var name in Build(fields, null, new()).InvalidFields()) { fields.Valid.Remove(name); fields.Bad.Add(name); }
            if (fields.Bad.Count > 0) fields.Repaired = true;
            return fields;
        }
    }
    static bool TryValue(ParameterInfo parameter, JsonElement element, Fields fields, out object? value) {
        value = null;
        if (element.ValueKind == JsonValueKind.Null)
            return Nullable.GetUnderlyingType(parameter.ParameterType) != null ||
                !parameter.ParameterType.IsValueType && new NullabilityInfoContext().Create(parameter).WriteState != NullabilityState.NotNull;
        try {
            if (parameter.ParameterType == typeof(ControllerOptions)) {
                try { var whole = element.Deserialize<ControllerOptions>(LibraryJson.Options)!; whole.Validate(); value = whole; return true; }
                catch (Exception e) when (e is JsonException or InvalidOperationException or NotSupportedException) { }
                var repaired = RepairController(element); if (repaired == null) return false;
                value = repaired; fields.Repaired = true; return true;
            }
            value = element.Deserialize(parameter.ParameterType, LibraryJson.Options); return true;
        } catch (Exception e) when (e is JsonException or InvalidOperationException or NotSupportedException) { return false; }
    }
    // Controle com um campo ruim: aproveita os demais; o que não passar volta ao padrão, um de cada vez.
    static ControllerOptions? RepairController(JsonElement element) {
        if (element.ValueKind != JsonValueKind.Object) return null;
        var builder = typeof(ControllerOptions).GetConstructors().Single(); var parameters = builder.GetParameters();
        var byName = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in element.EnumerateObject()) byName[property.Name] = property.Value;
        var args = parameters.Select(p => {
            if (!byName.TryGetValue(p.Name!, out var v)) return p.DefaultValue;
            try { return v.Deserialize(p.ParameterType, LibraryJson.Options) ?? p.DefaultValue; } catch (Exception e) when (e is JsonException or NotSupportedException) { return p.DefaultValue; }
        }).ToArray();
        bool Valid(object?[] candidate) { try { ((ControllerOptions)builder.Invoke(candidate)).Validate(); return true; } catch (InvalidOperationException) { return false; } }
        if (Valid(args)) return (ControllerOptions)builder.Invoke(args);
        for (int i = 0; i < args.Length; i++) { var one = (object?[])args.Clone(); one[i] = parameters[i].DefaultValue; if (Valid(one)) return (ControllerOptions)builder.Invoke(one); }
        for (int i = 0; i < args.Length; i++) { args[i] = parameters[i].DefaultValue; if (Valid(args)) break; }
        return (ControllerOptions)builder.Invoke(args);
    }
    // Campo ausente = padrão do registro (arquivo antigo configurado não repete o primeiro uso). Campo ruim = valor da cópia, se válido, senão o padrão seguro.
    static PcPreferences Build(Fields fields, Fields? copy, PcPreferences fallback) =>
        (PcPreferences)Builder.Invoke(Parameters.Select(p => {
            var name = p.Name!;
            if (fields.Valid.TryGetValue(name, out var value)) return value;
            if (!fields.Bad.Contains(name)) return name == nameof(PcPreferences.SetupCompleted) ? true : p.DefaultValue;
            if (copy != null && copy.Valid.TryGetValue(name, out var old)) return old;
            return typeof(PcPreferences).GetProperty(name)!.GetValue(fallback);
        }).ToArray());
    Fields? ReadBackup() {
        try { return ReadFields(File.ReadAllText(backup)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
    (PcPreferences Value, Dictionary<string, JsonElement> Extra)? FromBackup() =>
        ReadBackup() is { } copy ? (Build(copy, null, Lost()), copy.Extra) : null;
    enum Kind { Missing, Ok, Unreadable, Locked }
    // Lê o principal do disco. Ausente, em uso e ilegível são casos diferentes: só o ilegível pode ser substituído.
    (Kind Kind, PcPreferences? Value, Dictionary<string, JsonElement>? Extra, bool Repaired) LoadMain() {
        string text;
        try { text = DurableJson.ReadText(file); }
        catch (Exception e) when (DurableJson.Missing(e)) { return (Kind.Missing, null, null, false); }
        catch (Exception e) when (DurableJson.Locked(e)) { return (Kind.Locked, null, null, false); }
        if (ReadFields(text) is not { } fields) return (Kind.Unreadable, null, null, false);
        return (Kind.Ok, Build(fields, fields.Bad.Count > 0 ? ReadBackup() : null, Lost()), fields.Extra, fields.Repaired);
    }
    void Adopt(PcPreferences value, Dictionary<string, JsonElement> extra) { Volatile.Write(ref current, value); unknown = extra; unread = false; }
    // Falso: o arquivo continua em uso e o estado provisório fica como está.
    bool Reload(bool first = false) {
        var (kind, value, extra, repaired) = LoadMain();
        switch (kind) {
            case Kind.Locked:
                if (first) {
                    var copy = FromBackup();
                    Adopt(copy?.Value ?? Lost(), copy?.Extra ?? new(StringComparer.OrdinalIgnoreCase)); unread = true;
                    RuntimeDiagnostics.Report("preferences", "settings-locked");
                }
                return false;
            case Kind.Ok:
                Adopt(value!, extra!); preserve = repaired;
                if (repaired) RuntimeDiagnostics.Report("preferences", "settings-repaired");
                return true;
            case Kind.Missing: {
                var copy = FromBackup();
                Adopt(copy?.Value ?? new(RestoreTvState: existing, SetupCompleted: existing), copy?.Extra ?? new(StringComparer.OrdinalIgnoreCase)); preserve = false;
                return true;
            }
            default: {
                var copy = FromBackup();
                Adopt(copy?.Value ?? Lost(), copy?.Extra ?? new(StringComparer.OrdinalIgnoreCase)); preserve = true;
                RuntimeDiagnostics.Report("preferences", copy == null ? "settings-unreadable-defaults" : "settings-unreadable-backup");
                return true;
            }
        }
    }
    // Antes de gravar, relê o disco (o que estava em uso ou ruim pode ter mudado) e aplica a mudança em cima dele.
    void EnsureLoaded() {
        if ((unread || preserve) && !Reload())
            throw new IOException("As preferências estão em uso por outro programa. Nada foi alterado; tente de novo em instantes.");
    }
    public void Save(PcPreferences value) {
        lock (gate) { EnsureLoaded(); SaveCore(value); }
    }
    // Leitura, mudança e gravação sob o mesmo trinco: duas telas salvando campos diferentes nunca se atropelam.
    public PcPreferences Update(Func<PcPreferences, PcPreferences> change) {
        lock (gate) { EnsureLoaded(); return SaveCore(change(Current)); }
    }
    public void SetEnabled(bool enabled) { Update(c => c with { Enabled = enabled }); }
    PcPreferences SaveCore(PcPreferences value) {
        value.Validate();
        // A revisão é do registro: sobe só quando um campo editável mudou (AutoUpdate, TvSetupResume e afins não derrubam a tela aberta).
        value = value with { Revision = Current.Revision + (PcPreferenceMerge.EditableChanged(Current, value) ? 1 : 0) };
        using var held = new LibraryFileLock(file);
        if (preserve) {
            // Sem cópia do original ruim, nada é gravado por cima dele.
            try { if (File.Exists(file)) DurableJson.SetAside(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new IOException("Não foi possível guardar uma cópia das preferências antigas; nada foi gravado.", e); }
            preserve = false;
        }
        var node = JsonSerializer.SerializeToNode(value, LibraryJson.Options)!.AsObject();
        foreach (var (name, element) in unknown) if (!node.Any(p => p.Key.Equals(name, StringComparison.OrdinalIgnoreCase))) node[name] = JsonNode.Parse(element.GetRawText());
        LibraryJson.Write(file, node);
        Volatile.Write(ref current, value);
        return value;
    }
}
