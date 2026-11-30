namespace StreemuPlay;

// Foreground e foco de entrada precisam ser confirmados juntos. Uma recusa
// inicial não encerra a tentativa antes de conectar a fila do jogo verificado.
public static class InputFocusHandoff
{
    public static bool Ready(bool visible, bool minimized, bool foreground, bool inputFocused) =>
        visible && !minimized && foreground && inputFocused;
    public static bool Try(Func<bool> ready, Func<bool> activate, Func<IDisposable> connect, Action assign)
    {
        if (ready()) return true;
        activate();
        if (ready()) return true;
        using (connect()) { assign(); }
        return ready();
    }
    // Entrega confirmada: o foco precisa aparecer em `stable` leituras seguidas (o jogo pode perdê-lo logo depois de abrir/mover a janela).
    // Cada tentativa que não confirma é refeita após `pause`; esgotadas as tentativas, devolve falso para quem chamou avisar a pessoa.
    public static bool Confirm(Func<bool> attempt, int attempts, Action pause, int stable = 2)
    {
        int streak = 0;
        for (int i = 0; i < attempts; i++) {
            streak = attempt() ? streak + 1 : 0;
            if (streak >= stable) return true;
            pause();
        }
        return false;
    }
}
