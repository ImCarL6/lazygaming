using StreemuPlay;

// Ponte com o Streemu, etapas P1 e P2. Nada aqui toca registro, pipes, processos, monitores ou áudio reais.
static class StreemuBridgeTests
{
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }

    sealed class FakeProcesses(Func<IReadOnlyList<ProcessEntry>> source) : IProcessSource { public IReadOnlyList<ProcessEntry> Snapshot() => source(); }
    sealed class FakeLive : ILiveState {
        public bool LiveOn { get; private set; }
        public event Action<bool>? LiveChanged;
        public void Set(bool on) { LiveOn = on; LiveChanged?.Invoke(on); }
    }
    sealed class RecordingEnvironment : IGameEnvironment {
        public int Prepares, Restores, Ticks, Audio, Monitors;
        public bool Active { get; set; }
        public object Status => new { active = Active };
        public DisplayControls DisplayControls => new(Active, true);
        public void Prepare(string mode = "cable") { Prepares++; Active = true; }
        public void Tick() => Ticks++;
        public void Restore() { Restores++; Active = false; }
        public void ManualAudio(string id) => Audio++;
        public void SetMonitors(bool enabled) => Monitors++;
    }

    static ProcessEntry P(int pid, int parent, string name) => new(pid, parent, name);

    public static void Run()
    {
        // Mesma fórmula do SingleInstance.BaseName do Streemu: SHA-256 de DOMÍNIO\usuário, 12 hex minúsculos.
        var names = StreemuNames.For("CASA", "carlos");
        Check(names.Hash == "6ba76adb0f05", "hash por usuário igual ao do Streemu");
        Check(names.InstancePipe == "streemu-6ba76adb0f05" && names.Mutex == @"Local\streemu-6ba76adb0f05" && names.ControlPipe == "streemu-controle-6ba76adb0f05", "nomes do mutex e dos pipes");
        Check(StreemuNames.For("OUTRA", "carlos").Hash != names.Hash, "outro domínio muda o hash");

        // Instalado: lê o comando do protocolo; ausência, vazio ou acesso negado = não instalado.
        Check(new StreemuBridge(names, () => "\"C:\\Streemu\\Streemu.exe\" \"%1\"", () => [], _ => false).Instalado, "comando registrado = instalado");
        Check(!new StreemuBridge(names, () => null, () => [], _ => false).Instalado, "sem chave = não instalado");
        Check(!new StreemuBridge(names, () => "  ", () => [], _ => false).Instalado, "comando vazio = não instalado");
        Check(!new StreemuBridge(names, () => throw new UnauthorizedAccessException(), () => [], _ => false).Instalado, "registro negado não derruba");

        // Aberto: lista de pipes (sem conectar) e mutex por usuário.
        bool Open(IEnumerable<string> pipes, bool mutex = false) => new StreemuBridge(names, () => null, () => pipes, _ => mutex).Aberto;
        Check(Open([@"\\.\pipe\" + names.InstancePipe]), "pipe da instância única = aberto");
        Check(Open([names.InstancePipe.ToUpperInvariant()]), "nome do pipe sem caminho e sem diferenciar maiúsculas");
        Check(Open(["lsass", names.ControlPipe]), "pipe de controle = aberto");
        Check(!Open(["lsass", "streemu-000000000000", "streemu-controle-000000000000"]), "pipes de outro usuário não contam");
        Check(Open([], mutex: true), "mutex do usuário = aberto mesmo sem pipe (entre duas voltas do servidor)");
        Check(!new StreemuBridge(names, () => null, () => throw new IOException(), _ => false).Aberto, "falha ao listar pipes = fechado");
        string? mutexAsked = null;
        new StreemuBridge(names, () => null, () => [], n => { mutexAsked = n; return false; }).Aberto.ToString();
        Check(mutexAsked == names.Mutex, "mutex consultado pelo nome por usuário");

        // Abrir: só streemu://, sempre pelo delegate de protocolo.
        var opened = new List<string>();
        var bridge = new StreemuBridge(names, () => "x", () => [], _ => false, openLink: opened.Add);
        bridge.Abrir("streemu://conectar?v=1&pedido=abc");
        Check(opened.SequenceEqual(["streemu://conectar?v=1&pedido=abc"]), "link streemu:// entregue ao protocolo");
        foreach (var bad in new[] { "https://exemplo.com", @"C:\Streemu\Streemu.exe", "streemu:/x", "streemu://a\r\nb", "" }) {
            bool refused = false;
            try { bridge.Abrir(bad); } catch (ArgumentException) { refused = true; }
            Check(refused, "recusa abrir " + bad.Replace("\r\n", " "));
        }
        Check(opened.Count == 1, "nada recusado chegou ao Windows");

        // LiveGuard: ffmpeg.exe cujo pai é o Streemu.exe.
        Check(LiveGuard.HasLive([P(10, 1, "Streemu.exe"), P(11, 10, "ffmpeg.exe")]), "ffmpeg filho do Streemu = live");
        Check(LiveGuard.HasLive([P(10, 1, "streemu.EXE"), P(11, 10, "FFMPEG.exe")]), "nomes sem diferenciar maiúsculas");
        Check(!LiveGuard.HasLive([P(10, 1, "Streemu.exe"), P(11, 1, "ffmpeg.exe")]), "ffmpeg de outro programa não conta");
        Check(!LiveGuard.HasLive([P(11, 10, "ffmpeg.exe")]), "pai fora da lista (processo já morto) não conta");
        Check(!LiveGuard.HasLive([P(10, 1, "Streemu.exe"), P(11, 10, "ffplay.exe")]), "ffplay (assistir) não é live");
        Check(!LiveGuard.HasLive([P(10, 1, "Streemu.exe")]), "Streemu sem ffmpeg");
        Check(!LiveGuard.HasLive([P(11, 11, "ffmpeg.exe")]), "processo que é pai de si mesmo");

        var table = new List<ProcessEntry>(); bool streemuOpen = true; bool failing = false;
        var guard = new LiveGuard(() => streemuOpen, new FakeProcesses(() => failing ? throw new InvalidOperationException() : table.ToArray()), offConfirmations: 3);
        var events = new List<bool>(); guard.LiveChanged += events.Add;
        guard.Poll(); Check(!guard.LiveOn && events.Count == 0, "sem live no começo");
        table.AddRange([P(10, 1, "Streemu.exe"), P(11, 10, "ffmpeg.exe")]);
        guard.Poll(); Check(guard.LiveOn && events.SequenceEqual([true]), "live detectada uma vez");
        guard.Poll(); Check(events.Count == 1, "sem evento repetido");
        table.RemoveAt(1);
        guard.Poll(); guard.Poll(); Check(guard.LiveOn && events.Count == 1, "lacuna curta (ffmpeg reiniciando) não encerra a live");
        table.Add(P(12, 10, "ffmpeg.exe")); guard.Poll(); table.RemoveAt(1);
        guard.Poll(); guard.Poll(); Check(guard.LiveOn, "ffmpeg que volta zera a contagem");
        guard.Poll(); Check(!guard.LiveOn && events.SequenceEqual([true, false]), "três leituras sem ffmpeg encerram a live");
        table.Add(P(13, 10, "ffmpeg.exe")); guard.Poll(); Check(guard.LiveOn, "nova live depois da anterior");
        failing = true; guard.Poll(); guard.Poll(); guard.Poll(); guard.Poll(); Check(guard.LiveOn, "falha ao ler processos mantém o estado");
        failing = false; streemuOpen = false; guard.Poll(); Check(!guard.LiveOn && events[^1] == false, "Streemu fechado encerra a live na hora");
        int snapshots = 0; var idle = new LiveGuard(() => false, new FakeProcesses(() => { snapshots++; return []; }));
        idle.Poll(); Check(snapshots == 0, "Streemu fechado: não lista processos");

        // EstadoLive e LiveMudou da ponte.
        var processes = new List<ProcessEntry>(); bool mutex = false;
        var live = new StreemuBridge(names, () => "x", () => [], _ => mutex, new FakeProcesses(() => processes.ToArray()));
        var states = new List<EstadoLive>(); live.LiveMudou += states.Add;
        Check(live.EstadoLive == EstadoLive.Fechado, "Streemu fechado");
        mutex = true; Check(live.EstadoLive == EstadoLive.SemLive, "Streemu aberto sem live");
        processes.AddRange([P(10, 1, "Streemu.exe"), P(11, 10, "ffmpeg.exe")]); live.Poll();
        Check(live.EstadoLive == EstadoLive.NoAr && states.SequenceEqual([EstadoLive.NoAr]), "live no ar notifica LiveMudou");
        mutex = false; live.Poll();
        Check(live.EstadoLive == EstadoLive.Fechado && states.Count == 2 && states[1] == EstadoLive.Fechado, "Streemu fechou: live acabou e LiveMudou avisa");

        // LiveAwareEnvironment: com live no ar, Prepare/Restore/áudio não chegam ao ambiente real.
        {
            var inner = new RecordingEnvironment(); var fake = new FakeLive(); var log = new List<string>();
            var env = new LiveAwareEnvironment(inner, fake, log.Add, () => new DateTime(2026, 11, 28, 21, 30, 5));
            env.Prepare(); Check(inner.Prepares == 1 && env.Active, "sem live, Prepare passa");
            env.Restore(); Check(inner.Restores == 1 && !env.RestorePending, "sem live, Restore passa");
            env.Tick(); Check(inner.Ticks == 1, "sem live, Tick passa");

            fake.Set(true);
            env.Prepare(); Check(inner.Prepares == 1 && !env.Active, "com live, Prepare é adiado e a tela não muda");
            Check(log.Count == 1 && log[0].Contains("Prepare") && log[0].Contains("2026-11-28 21:30:05") && log[0].Contains("adiado"), "adiamento registrado com horário");
            env.Tick(); Check(inner.Ticks == 1, "com live, o laço de áudio não roda");
            env.Restore(); Check(inner.Restores == 1 && !env.RestorePending, "sem sessão ativa não há o que restaurar");

            fake.Set(false);
            env.Prepare(); inner.Active = true; // sessão ativa antes da live
            fake.Set(true);
            env.Restore(); env.Restore(); env.Restore();
            Check(inner.Restores == 1 && env.RestorePending, "com live, Restore fica pendente");
            Check(log.Count(l => l.Contains("Restore adiado")) == 1, "Restore adiado registrado uma vez, mesmo com Tick repetindo");
            Check(env.Active, "a sessão continua ativa enquanto a live durar");
            fake.Set(false);
            Check(inner.Restores == 2 && !env.RestorePending && !env.Active, "o Restore pendente roda quando a live termina");
            Check(log.Any(l => l.Contains("terminou")), "execução do Restore adiado registrada");
            fake.Set(true); fake.Set(false); Check(inner.Restores == 2, "nada pendente: fim de outra live não restaura");

            inner.Active = true; fake.Set(true); env.Restore();
            env.Prepare(); Check(!env.RestorePending, "novo Prepare durante a live cancela o Restore pendente");
            fake.Set(false); Check(inner.Restores == 2, "live terminou sem Restore porque há jogo de novo");

            fake.Set(true);
            bool audio = false, monitors = false;
            try { env.ManualAudio("x"); } catch (InvalidOperationException) { audio = true; }
            try { env.SetMonitors(false); } catch (InvalidOperationException) { monitors = true; }
            Check(audio && monitors && inner.Audio == 0 && inner.Monitors == 0, "com live e sessão ativa, áudio e monitores manuais são recusados");
            fake.Set(false); env.ManualAudio("x"); env.SetMonitors(true);
            Check(inner.Audio == 1 && inner.Monitors == 1, "sem live, passam");
        }
        {
            // Sem sessão ativa, escolher monitores só grava a preferência: nada para adiar.
            var inner = new RecordingEnvironment(); var fake = new FakeLive(); fake.Set(true);
            new LiveAwareEnvironment(inner, fake, _ => { }).SetMonitors(false);
            Check(inner.Monitors == 1, "preferência de monitores sem sessão passa durante a live");
        }
        {
            // Com o ambiente simulado do próprio projeto: a live segura o Prepare.
            var inner = new SimulatedEnvironment(); var fake = new FakeLive(); fake.Set(true);
            var env = new LiveAwareEnvironment(inner, fake, _ => { });
            env.Prepare(); Check(inner.Preparations == 0 && !inner.Active, "SimulatedEnvironment não é preparado durante a live");
            fake.Set(false); env.Prepare(); Check(inner.Preparations == 1, "sem live volta a preparar");
        }
        Console.WriteLine("PASS: ponte com o Streemu (detecção, LiveGuard) e adiamento de Prepare/Restore durante a live.");
    }
}
