namespace StreemuPlay;

public enum EstadoLive { Fechado, SemLive, NoAr }

// Superfície do launcher para o Streemu (plano da ponte). O resto do launcher só conhece isto;
// pareamento, canal e comandos ficam atrás desta interface, em Streemu/.
public interface IStreemuBridge
{
    bool Instalado { get; }
    bool Aberto { get; }
    EstadoLive EstadoLive { get; }
    event Action<EstadoLive>? LiveMudou;
    // Abre o Streemu só pelo protocolo registrado (streemu://...). Nunca pelo caminho do exe: um segundo
    // Streemu.exe fecharia a instância que já está aberta.
    void Abrir(string uri);

    // P3: pareamento. Pareado = há chave guardada (o Streemu pode tê-la revogado; o canal apaga a chave ao saber).
    bool Pareado { get; }
    StreemuPairingInfo Pareamento { get; }
    event Action? PareamentoMudou;
    // Abre o pedido (link + código). Falso se já há um em andamento.
    bool IniciarPareamento();
    void CancelarPareamento();
    // Esquece a chave neste lado. O Streemu continua com o pareamento dele até alguém desconectar por lá ou conectar de novo (o canal não tem comando para isso).
    void Desconectar();

    // P4: canal e comandos. Conectado = canal autenticado de pé. OrigemLive: "launcher", "streemu" ou nulo (sem live ou desconhecido).
    bool Conectado { get; }
    string? OrigemLive { get; }
    Task<StreemuResult> Capacidades(CancellationToken ct = default);
    Task<StreemuResult> Transmitir(int processo, int fps, string som, string privacidade, int? altura = null, CancellationToken ct = default);
    Task<StreemuResult> Encerrar(CancellationToken ct = default);
}

// Para o LiveAwareEnvironment: encerrar a live que o próprio launcher iniciou antes de devolver tela e áudio.
public interface ILiveController
{
    bool LauncherOwnsLive { get; }
    // Pede o parar e espera o fim da live por até "wait". Verdadeiro se ela terminou.
    bool StopLauncherLive(TimeSpan wait);
}
