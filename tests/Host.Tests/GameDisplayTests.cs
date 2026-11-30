using StreemuPlay;
using System.Drawing;

// Escolha de tela para o jogo, mover para qualquer monitor e devolução confirmada do foco. Tudo com SimulatedGames: sem janelas reais.
static class GameDisplayTests
{
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    static async Task<string?> Failure(Func<Task> action) {
        try { await action(); return null; } catch (InvalidOperationException e) { return e.Message; }
    }
    public static async Task Run()
    {
        // Rótulo, ids e tela atual: lógica pura.
        Check(GameDisplays.Label(@"\\.\DISPLAY3", 0, 1920, 1080) == "Tela 3 · 1920×1080", "rótulo usa o número do monitor e a resolução");
        Check(GameDisplays.Label("", 1, 3840, 2160) == "Tela 2 · 3840×2160", "sem número no nome, o rótulo usa a posição na lista");
        Check(GameDisplays.StableId(@"\\?\DISPLAY#SAM#1") == GameDisplays.StableId(@"\\?\display#sam#1 ") && GameDisplays.StableId("a") != GameDisplays.StableId("b"),
            "id estável vem do caminho do dispositivo, sem diferença de caixa ou espaço");
        var layout = new[] {
            new Displays.DesktopScreen("tv-path", @"\\.\DISPLAY2", new(1920, 0, 3840, 2160)),
            new Displays.DesktopScreen("pc-path", @"\\.\DISPLAY1", new(0, 0, 1920, 1080)) };
        var screens = GameDisplays.Describe(layout, "TV-PATH");
        Check(screens.Length == 2 && screens[0].GdiName == @"\\.\DISPLAY1" && screens[0].Primary && !screens[0].Tv, "telas em ordem de posição; a da origem é a principal");
        Check(screens[1].Tv && !screens[1].Primary, "só a tela de jogo escolhida é marcada como TV");
        Check(!GameDisplays.Describe(layout, null).Any(s => s.Tv), "sem tela de jogo escolhida nenhuma é TV");
        Check(GameDisplays.Containing(screens, new Rectangle(1920, 0, 3840, 2160))?.Tv == true, "janela cobrindo a TV está na TV");
        Check(GameDisplays.Containing(screens, new Rectangle(1500, 100, 600, 300))?.Primary == true, "janela entre duas telas fica na que tem mais área");
        Check(GameDisplays.Containing(screens, new Rectangle(-32000, -32000, 160, 28)) == null && GameDisplays.Containing(screens, null) == null, "janela minimizada ou ausente não tem tela atual");
        var options = GameDisplays.Options(screens, new Rectangle(0, 0, 1920, 1080));
        Check(options.Count(o => o.Current) == 1 && options[0].Current && options[0].Primary && options[1].Tv && options[0].Label == "Tela 1 · 1920×1080", "opções marcam principal, TV e atual");
        Check(GameDisplays.Resolve(screens, screens[1].Id).Tv, "resolve a tela pelo id");
        foreach (var bad in new string?[] { null, "", "  ", "d-inexistente", @"\\.\DISPLAY9" }) {
            bool refused = false; string message = "";
            try { GameDisplays.Resolve(screens, bad); } catch (InvalidOperationException e) { refused = true; message = e.Message; }
            Check(refused && message.Length > 0, "tela vazia ou desconhecida é recusada com mensagem: " + (bad ?? "nulo"));
        }
        Check(await Failure(async () => { await Task.Yield(); GameDisplays.Resolve(screens, "x"); }) == "Essa tela não está mais disponível. Atualize a lista de telas e escolha de novo.", "mensagem de tela sumida diz o que fazer");
        Check(await Failure(async () => { await Task.Yield(); GameDisplays.Resolve([screens[0] with { Bounds = default }], screens[0].Id); }) != null, "tela sem imagem é recusada");

        // Serviço: lista, mover, foco confirmado.
        var folder = Path.Combine(Path.GetTempPath(), "streemuplay-display-" + Guid.NewGuid().ToString("N"));
        try {
            var library = new GameLibrary(folder, true);
            var game = library.Games[0];
            var platform = new SimulatedGames();
            var environment = new SimulatedEnvironment();
            var service = new GameService(library, platform, environment);
            var empty = await service.ListDisplays();
            Check(empty.Running == null && empty.Displays.Count == 2 && !empty.Displays.Any(d => d.Current), "sem jogo em execução a lista não marca tela atual");
            platform.Active.Add(new(42, game.ProcessPath));
            var listed = await service.ListDisplays();
            Check(listed.Running == game.Id && listed.Displays.Single(d => d.Current).Tv, "jogo em execução: tela atual é a da janela dele");
            var json = System.Text.Json.JsonSerializer.Serialize(listed, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
            Check(json.Contains("\"displays\":[{\"id\":\"d-tv\"") && json.Contains("\"primary\":") && json.Contains("\"tv\":true") && json.Contains("\"current\":true") && json.Contains("\"running\":\"" + game.Id + "\""), "contrato JSON da lista de telas");

            Check(await Failure(() => service.MoveToDisplay("unknown", "d-pc")) != null, "jogo desconhecido é recusado");
            Check(await Failure(() => service.MoveToDisplay(game.Id, "d-inexistente")) == "Essa tela não está mais disponível. Atualize a lista de telas e escolha de novo.", "tela desconhecida recusada antes de mover");
            Check(platform.MovedToDisplay.Count == 0 && platform.Focused.Count == 0, "recusa não move nem foca");

            GameScreen? announced = null; int announcements = 0;
            service.DisplayMoved = screen => { announced = screen; announcements++; };
            var order = new List<string>();
            await service.MoveToDisplay(game.Id, "d-pc", () => { order.Add("menu"); return Task.CompletedTask; });
            Check(platform.MovedToDisplay.Single().Target.Id == "d-pc" && platform.MovedToDisplay.Single().Process.Pid == 42, "move só o processo identificado para a tela escolhida");
            Check(!environment.Active, "mover para a tela do PC não prepara sessão, telas nem áudio da TV");
            Check(announced?.Id == "d-pc" && announcements == 1, "o launcher é avisado da tela escolhida para abrir nela");
            Check(platform.Focused.SequenceEqual([42]) && order.SequenceEqual(["menu"]), "o foco volta ao jogo depois de esconder o painel");
            Check((await service.ListDisplays()).Displays.Single(d => d.Current).Id == "d-pc", "a lista passa a mostrar a nova tela atual");

            await service.MoveToDisplay(game.Id, "d-tv");
            Check(environment.Active && announced == null && announcements == 2, "voltar à TV prepara a sessão e libera o painel para a tela padrão");
            Check(platform.Focused.Count == 2, "foco entregue de novo ao jogo");

            platform.FocusAccepted = false;
            var focusFailure = await Failure(() => service.MoveToDisplay(game.Id, "d-pc"));
            Check(focusFailure != null && focusFailure.Contains("Continuar"), "foco não confirmado vira erro que diz o que fazer, nunca sucesso");
            platform.FocusAccepted = true;

            platform.MoveAccepted = false;
            var before = platform.Focused.Count;
            Check(await Failure(() => service.MoveToDisplay(game.Id, "d-pc")) != null, "janela não confirmada na tela informa falha");
            Check(platform.Focused.Count == before, "sem janela movida não há entrega de foco");
            platform.MoveAccepted = true;

            // Jogo com processo auxiliar sem janela: tenta quem tem janela, e o foco vai para ele.
            platform.Active.Add(new(43, game.ProcessPath));
            platform.Windowless.Add(42);
            platform.MovedToDisplay.Clear(); platform.Focused.Clear();
            await service.MoveToDisplay(game.Id, "d-pc");
            Check(platform.MovedToDisplay.Select(m => m.Process.Pid).SequenceEqual([43]) && platform.Focused.SequenceEqual([43]), "com dois processos, move e foca o que tem janela");
            platform.Windowless.Clear(); platform.Active.Clear();
            Check(await Failure(() => service.MoveToDisplay(game.Id, "d-pc")) != null, "jogo fechado não é movido");
        } finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }

        // Confirmação de foco: precisa de leituras seguidas e tenta de novo, sem esperar para sempre.
        int calls = 0, pauses = 0;
        Check(InputFocusHandoff.Confirm(() => ++calls >= 3, 10, () => pauses++, 2) && calls == 4 && pauses == 3, "foco confirma só com leituras seguidas, repetindo após pausa");
        calls = 0; pauses = 0;
        Check(!InputFocusHandoff.Confirm(() => { calls++; return false; }, 5, () => pauses++) && calls == 5 && pauses == 5, "tentativas esgotadas devolvem falso");
        bool lost = false; calls = 0;
        Check(InputFocusHandoff.Confirm(() => { calls++; if (calls == 2 && !lost) { lost = true; return false; } return true; }, 10, () => { }, 2) && calls == 4, "foco perdido entre leituras zera a contagem");
        Console.WriteLine("PASS: escolha de tela, mover o jogo para qualquer tela e foco confirmado de volta ao jogo.");
    }
}
