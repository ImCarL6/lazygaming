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
    bool AutoUpdate = true)
{
    public ControllerOptions Controls => Controller ?? new();
    public void Validate() {
        if (ControllerSource is not ("auto" or "dualsense" or "xinput" or "switch-pro") ||
            DisplayPath is { Length: > 512 } || AudioDeviceId is { Length: > 512 } || TizenToolsPath is { Length: > 512 } ||
            TvAddress != null && !System.Net.IPAddress.TryParse(TvAddress, out _))
            throw new InvalidOperationException("Configuração do PC inválida.");
        Controls.Validate();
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
    readonly string file;
    readonly object gate = new();
    PcPreferences current;
    Dictionary<string, JsonElement> unknown = new(StringComparer.OrdinalIgnoreCase);
    public PcPreferences Current => Volatile.Read(ref current);
    public PcPreferenceStore(string directory) {
        file = Path.Combine(directory, "pc-settings.json");
        // Existing installations keep the previous exact restoration behavior.
        bool existing = File.Exists(Path.Combine(directory, "display-profile.json")) || File.Exists(Path.Combine(directory, "pairing.json"));
        var loaded = Read(file, out var extra) ?? Read(file + ".bak", out extra);
        current = loaded ?? new(RestoreTvState: existing, SetupCompleted: existing);
        if (loaded != null) unknown = extra;
    }
    static PcPreferences? Read(string path, out Dictionary<string, JsonElement> extra) {
        extra = new(StringComparer.OrdinalIgnoreCase);
        try {
            var text = File.ReadAllText(path);
            var p = JsonSerializer.Deserialize<PcPreferences>(text, LibraryJson.Options); p?.Validate();
            using var json = JsonDocument.Parse(text);
            foreach (var property in json.RootElement.EnumerateObject()) if (!Known.Contains(property.Name)) extra[property.Name] = property.Value.Clone();
            // Upgrades of configured installations do not reopen first-run setup.
            return p != null && !json.RootElement.EnumerateObject().Any(v => v.Name.Equals("SetupCompleted",StringComparison.OrdinalIgnoreCase))
                ? p with { SetupCompleted = true } : p;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }
    public void Save(PcPreferences value) {
        lock (gate) SaveCore(value);
    }
    // Leitura, mudança e gravação sob o mesmo trinco: duas telas salvando campos diferentes nunca se atropelam.
    public PcPreferences Update(Func<PcPreferences, PcPreferences> change) {
        lock (gate) { var next = change(Current); SaveCore(next); return next; }
    }
    public void SetEnabled(bool enabled) { Update(c => c with { Enabled = enabled }); }
    void SaveCore(PcPreferences value) {
        value.Validate();
        using var held = new LibraryFileLock(file);
        var node = JsonSerializer.SerializeToNode(value, LibraryJson.Options)!.AsObject();
        foreach (var (name, element) in unknown) if (!node.Any(p => p.Key.Equals(name, StringComparison.OrdinalIgnoreCase))) node[name] = JsonNode.Parse(element.GetRawText());
        LibraryJson.Write(file, node);
        Volatile.Write(ref current, value);
    }
}
