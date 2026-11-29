using StreemuPlay;

// Ações extras da interface (1002 a 1007) para os três adaptadores, botões reservados, troca confirmar/voltar e repetição.
static class NavigationActionTests
{
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }

    // Relatórios sintéticos: nenhum byte vem de hardware real.
    static byte[] DualSense(byte face = 0, byte shoulders = 0) {
        var r = new byte[64]; r[0] = 1;
        for (int i = 1; i <= 4; i++) r[i] = 128;
        r[8] = (byte)(8 | face); r[9] = shoulders; r[33] = r[37] = 0x80;
        return r;
    }
    static byte[] XInput(ushort buttons = 0, byte left = 0, byte right = 0) {
        var r = new byte[12]; r[0] = (byte)buttons; r[1] = (byte)(buttons >> 8); r[2] = left; r[3] = right; return r;
    }
    static byte[] SwitchPro(byte right = 0, byte shared = 0, byte left = 0) {
        var r = new byte[49]; r[0] = 0x30; r[3] = right; r[4] = shared; r[5] = left; r[7] = r[10] = 8; r[8] = r[11] = 128; return r;
    }

    sealed record Pad(string Name, IControllerAdapter Adapter, byte[] Neutral, Func<byte[]> West, Func<byte[]> LeftShoulder, Func<byte[]> RightShoulder,
        Func<byte[]> LeftTrigger, Func<byte[]> RightTrigger, Func<byte[]> Menu, Func<byte[]> South, Func<byte[]> East, Func<byte[]> North);

    static Pad[] Pads() => [
        new("DualSense", new DualSenseAdapter(), DualSense(), () => DualSense(0x10), () => DualSense(0, 1), () => DualSense(0, 2),
            () => DualSense(0, 4), () => DualSense(0, 8), () => DualSense(0, 0x20), () => DualSense(0x20), () => DualSense(0x40), () => DualSense(0x80)),
        new("Xbox/XInput", new XInputAdapter(), XInput(), () => XInput(0x4000), () => XInput(0x100), () => XInput(0x200),
            () => XInput(0, 200), () => XInput(0, 0, 200), () => XInput(0x10), () => XInput(0x1000), () => XInput(0x2000), () => XInput(0x8000)),
        new("Switch Pro", new SwitchProAdapter(), SwitchPro(), () => SwitchPro(1), () => SwitchPro(0, 0, 64), () => SwitchPro(64),
            () => SwitchPro(0, 0, 128), () => SwitchPro(128), () => SwitchPro(0, 2), () => SwitchPro(4), () => SwitchPro(8), () => SwitchPro(2))];

    // O atalho padrão do launcher (Select+Start) reserva o Start; os testes gerais usam um atalho que não toca nos botões das ações.
    static readonly ControllerOptions Free = new(Launcher: new ShortcutBinding(PadButtons.Select | PadButtons.Microphone));
    // Controle conectado e solto por 80 ms, com o launcher em foco: só então o processador entrega teclas.
    static ControllerProcessor Armed(Pad pad, ControllerOptions? options = null) {
        options ??= Free;
        var processor = new ControllerProcessor();
        processor.Process(pad.Adapter.Decode(pad.Neutral), 0, true, true, options);
        processor.Process(pad.Adapter.Decode(pad.Neutral), 80, true, true, options);
        return processor;
    }
    static IReadOnlyList<NavigationInput> Press(ControllerProcessor processor, Pad pad, byte[] report, long now, ControllerOptions? options = null, bool focused = true) =>
        processor.Process(pad.Adapter.Decode(report), now, true, focused, options ?? Free).Navigation;
    static void Release(ControllerProcessor processor, Pad pad, long now, ControllerOptions? options = null) => processor.Process(pad.Adapter.Decode(pad.Neutral), now, true, true, options ?? Free);

    public static void Run() {
        Check(NativeNavigation.VolumeKey == 1001 && NativeNavigation.Action1Key == 1002 && NativeNavigation.ShoulderLeftKey == 1003 && NativeNavigation.ShoulderRightKey == 1004
            && NativeNavigation.TriggerLeftKey == 1005 && NativeNavigation.TriggerRightKey == 1006 && NativeNavigation.MenuKey == 1007, "códigos semânticos a partir de 1002");
        foreach (var pad in Pads()) {
            var actions = new (string Name, Func<byte[]> Report, int Key, bool Repeats)[] {
                ("ação 1 (oeste)", pad.West, 1002, true), ("L1", pad.LeftShoulder, 1003, true), ("R1", pad.RightShoulder, 1004, true),
                ("L2", pad.LeftTrigger, 1005, false), ("R2", pad.RightTrigger, 1006, false), ("Menu", pad.Menu, 1007, false) };
            foreach (var (name, report, key, repeats) in actions) {
                var processor = Armed(pad);
                var first = Press(processor, pad, report(), 100);
                Check(first.Count == 1 && first[0] == new NavigationInput(key, false), pad.Name + ": " + name + " chega como " + key);
                var held = new List<NavigationInput>();
                for (long t = 150; t <= 2000; t += 50) held.AddRange(Press(processor, pad, report(), t));
                if (repeats) {
                    Check(held.Count >= 10 && held.All(i => i == new NavigationInput(key, true)), pad.Name + ": " + name + " repete como repetição ao segurar");
                } else Check(held.Count == 0, pad.Name + ": " + name + " nunca repete ao segurar");
                Release(processor, pad, 2100);
                Check(Press(processor, pad, report(), 2200).Single() == new NavigationInput(key, false), pad.Name + ": soltar e apertar de novo é toque novo");
            }
            // Confirmar, voltar e o volume seguem iguais, e as direções repetem como antes.
            var basic = Armed(pad);
            Check(Press(basic, pad, pad.South(), 100).Single() == new NavigationInput(13, false), pad.Name + ": confirmar");
            Check(Press(basic, pad, pad.South(), 1000).Count == 0, pad.Name + ": confirmar não repete");
            Release(basic, pad, 1100);
            Check(Press(basic, pad, pad.East(), 1200).Single() == new NavigationInput(10009, false), pad.Name + ": voltar");
            Check(Press(basic, pad, pad.East(), 2200).Count == 0, pad.Name + ": voltar não repete");
            Release(basic, pad, 2300);
            Check(Press(basic, pad, pad.North(), 2400).Single() == new NavigationInput(NativeNavigation.VolumeKey, false), pad.Name + ": botão superior continua sendo o volume");
            Check(Press(basic, pad, pad.North(), 3400).Count == 0, pad.Name + ": volume não repete");

            // Troca confirmar/voltar: só os dois botões de baixo e da direita trocam; a ação 1 continua no oeste.
            var swap = new ControllerOptions(SwapConfirmBack: true);
            var swapped = Armed(pad, swap);
            Check(Press(swapped, pad, pad.South(), 100, swap).Single().Key == 10009, pad.Name + ": troca faz o botão inferior voltar");
            Release(swapped, pad, 200, swap);
            Check(Press(swapped, pad, pad.East(), 300, swap).Single().Key == 13, pad.Name + ": troca faz o botão direito confirmar");
            Release(swapped, pad, 400, swap);
            Check(Press(swapped, pad, pad.West(), 500, swap).Single().Key == 1002, pad.Name + ": ação 1 não troca de lugar");

            // Atalho configurado reserva o botão: ele nunca vira ação da interface.
            ControllerOptions Reserve(PadButtons buttons) => new(Launcher: new ShortcutBinding(buttons), Mouse: new ShortcutBinding(PadButtons.LeftStick | PadButtons.RightStick));
            var reservations = new (string Name, PadButtons Button, Func<byte[]> Report)[] {
                ("oeste", PadButtons.West, pad.West), ("L1", PadButtons.LeftShoulder, pad.LeftShoulder), ("R1", PadButtons.RightShoulder, pad.RightShoulder),
                ("L2", PadButtons.LeftTrigger, pad.LeftTrigger), ("R2", PadButtons.RightTrigger, pad.RightTrigger), ("Menu", PadButtons.Start, pad.Menu) };
            foreach (var (name, button, report) in reservations) {
                var options = Reserve(button);
                var reserved = Armed(pad, options);
                Check(Press(reserved, pad, report(), 100, options).Count == 0, pad.Name + ": " + name + " reservado pelo atalho do launcher não vira ação");
                var others = reservations.Where(r => r.Button != button).ToArray();
                Release(reserved, pad, 200, options);
                Check(Press(reserved, pad, others[0].Report(), 300, options).Count == 1, pad.Name + ": reservar " + name + " não afeta os outros botões");
                var mouseReserved = new ControllerOptions(Launcher: new ShortcutBinding(PadButtons.LeftStick | PadButtons.RightStick), Mouse: new ShortcutBinding(button, "double-tap"));
                var byMouse = Armed(pad, mouseReserved);
                Check(Press(byMouse, pad, report(), 100, mouseReserved).Count == 0, pad.Name + ": " + name + " reservado pelo atalho do mouse não vira ação");
            }
            // Sem foco do launcher nada chega, e a soltura inicial continua obrigatória.
            var unfocused = Armed(pad);
            Check(Press(unfocused, pad, pad.West(), 100, null, false).Count == 0, pad.Name + ": sem foco do launcher não há ações");
            var heldAtConnect = new ControllerProcessor();
            Check(heldAtConnect.Process(pad.Adapter.Decode(pad.Menu()), 0, true, true, Free).Navigation.Count == 0
                && heldAtConnect.Process(pad.Adapter.Decode(pad.Menu()), 500, true, true, Free).Navigation.Count == 0, pad.Name + ": botão segurado ao conectar não gera ação");
            // Duas teclas juntas: cada uma com o próprio código, sem repetição trocada.
            var chordProcessor = Armed(pad);
            var west = pad.Adapter.Decode(pad.West())!; var shoulder = pad.Adapter.Decode(pad.RightShoulder())!;
            var both = west with { Buttons = west.Buttons | shoulder.Buttons, RawButtons = west.RawButtons | shoulder.RawButtons, Neutral = false };
            var keys = chordProcessor.Process(both, 100, true, true, Free).Navigation.Select(i => i.Key).Order().ToArray();
            Check(keys.SequenceEqual([1002, 1004]), pad.Name + ": dois botões chegam juntos");
        }

        // Mouse ligado em sessão: L1/R1 são os cliques e saem da interface (R1 esquerdo, L1 direito por padrão).
        var session = new ControllerProcessor(); var dual = Pads()[0];
        var noMic = new ControllerOptions(LegacyMicrophone: false, Mouse: new ShortcutBinding(PadButtons.LeftStick | PadButtons.RightStick, "hold", 500));
        session.Process(dual.Adapter.Decode(dual.Neutral), 0, true, true, noMic); session.Process(dual.Adapter.Decode(dual.Neutral), 80, true, true, noMic);
        var sticks = dual.Adapter.Decode(dual.Neutral)! with { Neutral = false, RawButtons = PadButtons.LeftStick | PadButtons.RightStick };
        session.Process(sticks, 100, true, true, noMic); session.Process(sticks, 700, true, true, noMic);
        Check(session.Enabled, "mouse ligado na sessão");
        session.Process(dual.Adapter.Decode(dual.Neutral), 800, true, true, noMic);
        Check(Press(session, dual, dual.RightShoulder(), 900, noMic).Count == 0, "R1 é clique esquerdo com o mouse ligado e não vira ação");
        Release(session, dual, 1000, noMic);
        Check(Press(session, dual, dual.West(), 1100, noMic).Single().Key == 1002, "com o mouse ligado, a ação 1 continua valendo");

        // Padrão: Create+Options abrem o launcher, então Options não conclui nada por esse caminho; o botão Concluir da tela continua valendo.
        var stock = new ControllerOptions(); var defaults = Armed(dual, stock);
        Check(Press(defaults, dual, dual.Menu(), 100, stock).Count == 0, "Options fica reservado enquanto fizer parte do atalho padrão");

        // Adaptador artificial (sem botões físicos) não ganha ações extras.
        var example = new ControllerProcessor(); var plain = new ControllerState(ControllerButtons.None, true, null, null, false, false);
        example.Process(plain, 0, true, true, Free); example.Process(plain, 80, true, true, Free);
        Check(example.Process(plain with { Neutral = false, Buttons = ControllerButtons.Action1 }, 100, true, true, Free).Navigation.Single().Key == 1002, "contrato aceita a ação semântica direto do adaptador");

        // A repetição é só de direções, L1/R1 e ação 1.
        Check(new[] { 37, 38, 39, 40, 1002, 1003, 1004 }.All(NativeNavigation.Repeats), "teclas que repetem");
        Check(new[] { 13, 10009, 1001, 1005, 1006, 1007 }.All(k => !NativeNavigation.Repeats(k)), "teclas que nunca repetem");
        Console.WriteLine("PASS: ações 1002 a 1007 nos três adaptadores, reservas por atalho, troca confirmar/voltar e repetição só onde deve.");
    }
}
