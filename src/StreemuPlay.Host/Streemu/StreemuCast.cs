using System.Text.Json;

namespace StreemuPlay;

// Lado do servidor da tela de transmissão (P5). A TV e a janela do PC falam só com isto: estado, preparar o Streemu (D3),
// capacidades, transmitir e encerrar. O pid do jogo vem da sessão do launcher (gamePid), nunca do corpo do pedido.
public sealed class StreemuCast(IStreemuBridge? bridge, Func<int?> gamePid, TimeSpan? openWait = null, TimeSpan? poll = null)
{
    // Sobe o Streemu na bandeja, sem janela (não tira o foco do jogo na TV); com o Streemu já aberto não faz nada. Nunca o streemu:// puro, que traz a janela para a frente.
    public const string OpenLink = "streemu://ponte";
    public const string OpenFailed = "Abra o Streemu no PC e tente de novo.";

    readonly TimeSpan wait = openWait ?? TimeSpan.FromSeconds(30), interval = poll ?? TimeSpan.FromMilliseconds(250);
    readonly object gate = new();
    bool opening;
    string? openError;

    public Task? Preparing { get; private set; }

    // "live": nenhuma | launcher | streemu | desconhecida (Streemu aberto mas canal ainda fora).
    public object State() {
        if (bridge == null) return new { disponivel = false };
        bool connected = bridge.Conectado, paired = bridge.Pareado;
        string live = connected ? bridge.OrigemLive is { } origin ? origin == "launcher" ? "launcher" : "streemu" : "nenhuma"
            : bridge.EstadoLive == EstadoLive.NoAr ? "streemu" : "nenhuma";
        bool isOpening; string? error;
        lock (gate) { isOpening = opening; error = openError; }
        return new {
            disponivel = true, nome = StreemuWire.LauncherName, instalado = bridge.Instalado, pareado = paired, conectado = connected,
            aberto = bridge.Aberto, abrindo = isOpening, erroAbrir = error, live, jogo = gamePid() != null
        };
    }

    // D3: Streemu fechado → abre pelo protocolo e espera o canal (até 30 s). Roda em segundo plano; a tela consulta o estado.
    public bool Prepare() {
        lock (gate) {
            if (bridge == null || !bridge.Pareado) return false;
            if (opening) return true;
            openError = null;
            if (bridge.Conectado) return true;
            opening = true;
            Preparing = Task.Run(PrepareAsync);
        }
        return true;
    }

    async Task PrepareAsync() {
        string? failure = null;
        try {
            if (!bridge!.Instalado) failure = StreemuMessages.For(StreemuMessages.NotInstalled);
            else {
                if (!bridge.Aberto) {
                    try { bridge.Abrir(OpenLink); }
                    catch (Exception e) when (e is System.ComponentModel.Win32Exception or ArgumentException or InvalidOperationException) { failure = StreemuMessages.For(StreemuMessages.NotInstalled); }
                }
                var until = DateTime.UtcNow + wait;
                while (failure == null && !bridge.Conectado) {
                    if (!bridge.Pareado) { failure = StreemuMessages.For("nao-pareado"); break; }
                    if (DateTime.UtcNow >= until) { failure = OpenFailed; break; }
                    await Task.Delay(interval);
                }
            }
        } catch (Exception e) { RuntimeDiagnostics.Report("streemu", "preparar-falhou", e); failure = OpenFailed; }
        lock (gate) { opening = false; openError = failure; }
    }

    public async Task<StreemuResult> Capabilities(CancellationToken ct) =>
        bridge == null ? StreemuResult.Failure(StreemuMessages.NotInstalled) : await bridge.Capacidades(ct);

    // Parâmetros chegam da interface; o processo, não. Valores que a interface não sabe escolher ficam com o Streemu (ele valida contra as próprias capacidades).
    public async Task<StreemuResult> Transmit(JsonElement body, CancellationToken ct) {
        if (bridge == null) return StreemuResult.Failure(StreemuMessages.NotInstalled);
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("fps", out var fps) || fps.ValueKind != JsonValueKind.Number || !fps.TryGetInt32(out var fpsValue) || fpsValue <= 0
            || !body.TryGetProperty("som", out var sound) || sound.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(sound.GetString())
            || !body.TryGetProperty("privacidade", out var privacy) || privacy.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(privacy.GetString()))
            return StreemuResult.Failure("parametro");
        int? height = null; // opcional; 0 = Original
        if (body.TryGetProperty("altura", out var h)) {
            if (h.ValueKind != JsonValueKind.Number || !h.TryGetInt32(out var heightValue) || heightValue < 0) return StreemuResult.Failure("parametro");
            height = heightValue;
        }
        if (bridge.Conectado && bridge.OrigemLive != null) return StreemuResult.Failure("ja-ao-vivo");
        // Sem processo identificado (jogo aberto por atalho, iniciador que sai): o Streemu transmite a tela inteira onde está a janela do launcher (spec 039).
        return await bridge.Transmitir(gamePid() ?? 0, fpsValue, sound.GetString()!, privacy.GetString()!, height, ct);
    }

    public async Task<StreemuResult> Stop(CancellationToken ct) =>
        bridge == null ? StreemuResult.Failure(StreemuMessages.NotInstalled) : await bridge.Encerrar(ct);

    // Forma que a interface recebe: sempre 200 com ok/erro, para não confundir recusa do Streemu com falha de conexão com o PC.
    public static object Reply(StreemuResult result) => result.Ok
        ? new { ok = true, capacidades = result.Capabilities is { } c ? new { fps = c.Fps, som = c.Sound, privacidade = c.Privacy, ultimoFps = c.LastFps, ultimoSom = c.LastSound, alturas = c.Heights, ultimaAltura = c.LastHeight } : null }
        : new { ok = false, codigo = result.Code, error = result.Message };
}
