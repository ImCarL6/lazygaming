namespace LazyGaming;

public enum EstadoLive { Fechado, SemLive, NoAr }

// Superfície mínima do launcher para o Streemu (plano da ponte). O resto do launcher só conhece isto;
// pareamento, canal e comandos (Transmitir/Encerrar) entram nas etapas P3/P4, atrás desta mesma interface.
public interface IStreemuBridge
{
    bool Instalado { get; }
    bool Aberto { get; }
    EstadoLive EstadoLive { get; }
    event Action<EstadoLive>? LiveMudou;
    // Abre o Streemu só pelo protocolo registrado (streemu://...). Nunca pelo caminho do exe: um segundo
    // Streemu.exe fecharia a instância que já está aberta.
    void Abrir(string uri);
}
