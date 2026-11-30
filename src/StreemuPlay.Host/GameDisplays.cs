using System.Drawing;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace StreemuPlay;

// Tela física ativa onde um jogo pode ficar. Id é estável (derivado do caminho do dispositivo), não o nome GDI, que muda ao reconectar.
public sealed record GameScreen(string Id, string GdiName, string DevicePath, Rectangle Bounds, bool Primary, bool Tv);
public sealed record GameDisplayOption(string Id, string Label, bool Primary, bool Tv, bool Current);
public sealed record GameDisplayList(IReadOnlyList<GameDisplayOption> Displays, string? Running);

// Lógica pura da escolha de tela para o jogo: sem janelas nem consulta ao Windows (os testes cobrem isto).
public static class GameDisplays
{
    public static string StableId(string devicePath) =>
        "d-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(devicePath.Trim().ToLowerInvariant())))[..12];

    // "\\.\DISPLAY3" vira "Tela 3"; sem número no nome, usa a posição na lista.
    public static string Label(string gdiName, int index, int width, int height) {
        var match = Regex.Match(gdiName ?? "", @"(\d+)\s*$");
        var number = match.Success ? match.Groups[1].Value : (index + 1).ToString();
        return $"Tela {number} · {width}×{height}";
    }

    public static GameScreen[] Describe(IEnumerable<Displays.DesktopScreen> layout, string? tvDevicePath) =>
        layout.Select(s => new GameScreen(StableId(s.DevicePath), s.GdiName, s.DevicePath, s.Bounds,
            s.Bounds.X == 0 && s.Bounds.Y == 0,
            !string.IsNullOrEmpty(tvDevicePath) && string.Equals(s.DevicePath, tvDevicePath, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(s => s.Bounds.X).ThenBy(s => s.Bounds.Y).ToArray();

    // Tela onde a janela está: a de maior área em comum. Janela fora de todas (ou sem janela) não tem tela atual.
    public static GameScreen? Containing(IReadOnlyList<GameScreen> screens, Rectangle? window) {
        if (window is not { } rect) return null;
        GameScreen? best = null; long bestArea = 0;
        foreach (var screen in screens) {
            var common = Rectangle.Intersect(screen.Bounds, rect);
            long area = (long)Math.Max(0, common.Width) * Math.Max(0, common.Height);
            if (area > bestArea) { best = screen; bestArea = area; }
        }
        return best;
    }

    public static GameDisplayOption[] Options(IReadOnlyList<GameScreen> screens, Rectangle? window) {
        var current = Containing(screens, window);
        return screens.Select((s, i) => new GameDisplayOption(s.Id, Label(s.GdiName, i, s.Bounds.Width, s.Bounds.Height),
            s.Primary, s.Tv, current != null && current.Id == s.Id)).ToArray();
    }

    public static GameScreen Resolve(IReadOnlyList<GameScreen> screens, string? id) {
        if (string.IsNullOrWhiteSpace(id)) throw new InvalidOperationException("Escolha a tela de destino.");
        var matches = screens.Where(s => string.Equals(s.Id, id, StringComparison.Ordinal)).ToArray();
        if (matches.Length != 1) throw new InvalidOperationException("Essa tela não está mais disponível. Atualize a lista de telas e escolha de novo.");
        if (matches[0].Bounds.Width <= 0 || matches[0].Bounds.Height <= 0) throw new InvalidOperationException("Essa tela está sem imagem. Escolha outra tela.");
        return matches[0];
    }

    // Telas ativas lidas do Windows. A TV só é marcada se a tela de jogo estiver escolhida e identificável.
    public static GameScreen[] Current() {
        string? tv = null;
        try { tv = Displays.Tv().DevicePath; } catch (InvalidOperationException) { }
        return Describe(Displays.DesktopLayout(), tv);
    }
}
