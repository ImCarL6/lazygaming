namespace StreemuPlay;

// Sinais de "o app está livre". Cada um é consultado na hora (nada é guardado), porque a decisão é reconferida no último instante.
public sealed class UpdateIdleSignals
{
    public Func<bool> GameRunning { get; init; } = () => false;
    public Func<bool> SessionActive { get; init; } = () => false;         // session.json, sessão do launcher ou da TV
    public Func<bool> DisplayVerification { get; init; } = () => false;   // display-verification.json
    public Func<bool> LiveOn { get; init; } = () => false;                // live do Streemu
    public Func<bool> LauncherOpen { get; init; } = () => false;          // launcher visível ou em foco
    public Func<bool> TvClientActive { get; init; } = () => false;
    public Func<bool> Pairing { get; init; } = () => false;               // pareamento com a TV ou com o Streemu
    public Func<bool> TvInstalling { get; init; } = () => false;
    public Func<bool> Capturing { get; init; } = () => false;             // gravação de atalho do controle
}

public static class UpdateGate
{
    // Motivos em português, na ordem em que a pessoa mais provavelmente resolve. Lista vazia = livre.
    public static IReadOnlyList<string> Blockers(UpdateIdleSignals s) {
        var reasons = new List<string>();
        void Add(Func<bool> signal, string text) { try { if (signal()) reasons.Add(text); } catch (Exception e) when (e is not OutOfMemoryException) { reasons.Add(text); } }
        Add(s.GameRunning, "Há um jogo aberto.");
        Add(s.SessionActive, "Há uma sessão de jogo em andamento.");
        Add(s.DisplayVerification, "Uma verificação de telas está em andamento.");
        Add(s.LiveOn, "O Streemu está transmitindo ao vivo.");
        Add(s.LauncherOpen, "O launcher está aberto.");
        Add(s.TvClientActive, "A TV está conectada ao " + Brand.Name + ".");
        Add(s.Pairing, "Há um pareamento em andamento.");
        Add(s.TvInstalling, "A instalação do app na TV está em andamento.");
        Add(s.Capturing, "Há uma gravação de atalho do controle em andamento.");
        return reasons;
    }
}
