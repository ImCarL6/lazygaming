namespace StreemuPlay;

// Shared UI wire protocol. Repeat belongs to navigation, never Confirm or Back.
public sealed class NativeNavigation
{
    static readonly (ControllerButtons Button, int Key)[] mapping = [
        (ControllerButtons.Left, 37), (ControllerButtons.Right, 39),
        (ControllerButtons.Up, 38), (ControllerButtons.Down, 40),
        (ControllerButtons.Confirm, 13), (ControllerButtons.Back, 10009), (ControllerButtons.Volume, VolumeKey),
        (ControllerButtons.Action1, Action1Key), (ControllerButtons.ShoulderLeft, ShoulderLeftKey), (ControllerButtons.ShoulderRight, ShoulderRightKey),
        (ControllerButtons.TriggerLeft, TriggerLeftKey), (ControllerButtons.TriggerRight, TriggerRightKey), (ControllerButtons.Menu, MenuKey)];
    // Códigos fora da faixa de teclas reais. 1001: botão superior (△/Y/X Nintendo), volume rápido do launcher.
    // 1002 a 1007: ação 1 (botão oeste: □/X/Y Nintendo), L1/R1, L2/R2 e Menu (Options/Menu/+). Valem só no launcher do PC.
    public const int VolumeKey = 1001, Action1Key = 1002, ShoulderLeftKey = 1003, ShoulderRightKey = 1004, TriggerLeftKey = 1005, TriggerRightKey = 1006, MenuKey = 1007;
    // Só direções, L1/R1 e a ação 1 (apagar no teclado) repetem. Confirmar, voltar, concluir e os gatilhos nunca repetem.
    public static bool Repeats(int key) => key is >= 37 and <= 40 || key is Action1Key or ShoulderLeftKey or ShoulderRightKey;
    readonly Dictionary<int, long> held = new();
    public HashSet<int> Repeated { get; } = new();
    public List<int> Update(ReadOnlySpan<byte> report, long now, bool active) =>
        Update(new DualSenseAdapter().Decode(report), now, active);
    public List<int> Update(ControllerState? state, long now, bool active)
    {
        var result = new List<int>();
        Repeated.Clear();
        if (!active || state == null) { held.Clear(); return result; }
        foreach (var (button, key) in mapping) {
            if (!state.Buttons.HasFlag(button)) { held.Remove(key); continue; }
            bool first = !held.TryGetValue(key, out var next);
            if (first || (Repeats(key) && now >= next)) {
                result.Add(key); if (!first) Repeated.Add(key);
                held[key] = now + (first ? 300 : 140);
            }
        }
        return result;
    }
}
