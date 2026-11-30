namespace StreemuPlay;

// Conferência limitada ao início; após receber entrada do usuário, não disputa foco.
// argument: conteúdo do runtime/emulador quando o jogo é um deles; sem ele vale só o caminho do executável.
public sealed class GameWindowTarget(string path, DateTime deadline, Func<uint>? inputStamp = null, string? argument = null)
{
    int stable;
    volatile bool done;
    DateTime? stableSince;
    uint? inputAtFocus;
    bool confirmed;
    public string Phase => done ? (Error == null ? "finished" : "failed") : confirmed ? "watching" : "preparing";
    public string? Error { get; private set; }
    public bool CanAutomate(DateTime now) => !done && now < deadline &&
        (inputAtFocus == null || inputStamp?.Invoke() == inputAtFocus);
    public void Cancel(string processPath) {
        if (!string.Equals(processPath, path, StringComparison.OrdinalIgnoreCase)) return;
        done = true; Error = null;
    }
    public void Update(IReadOnlyList<Running> processes, DateTime now, Func<Running, bool> place)
    {
        if (done) return;
        if (inputAtFocus is uint stamp && inputStamp?.Invoke() is uint current && current != stamp) { done = true; Error = null; return; }
        if (now >= deadline) { done = true; if (!confirmed || stable == 0) Error = "Não foi possível confirmar a posição e o foco do jogo. Use Continuar para tentar novamente."; return; }
        var matches = processes.Where(p => string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase)
            // Argumento nulo no processo = não identificado (outro jogo sem conteúdo usa o mesmo exe): vale só o caminho, como antes.
            && (argument == null || p.Argument == null || string.Equals(p.Argument, argument, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (matches.Length == 0) { stable = 0; stableSince = null; return; }
        // Um jogo pode ter mais de um processo com o mesmo executável (ex.: o launcher dele reabre o próprio exe). Antes, dois
        // processos zeravam a conferência para sempre e o jogo ficava sem foco até o prazo de 90 s. Todos já têm a imagem verificada;
        // quem tem janela é que posiciona e foca (o outro devolve falso). Uma exceção de um não impede tentar o outro.
        bool placed = false;
        foreach (var candidate in matches) {
            try { if (place(candidate)) { placed = true; break; } }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        stable = placed ? stable + 1 : 0;
        if (stable == 0) stableSince = null;
        else {
            stableSince ??= now;
            if (inputAtFocus == null && inputStamp?.Invoke() is uint stampAtFocus && stampAtFocus != uint.MaxValue) inputAtFocus = stampAtFocus;
        }
        if (stable >= 5 && now - stableSince >= TimeSpan.FromSeconds(12)) {
            confirmed = true;
            // Sem amostra confiável de entrada, manter o comportamento curto.
            // Com ela, observar o restante do prazo de abertura; um clique/tecla
            // do usuário encerra a conferência antes de qualquer nova ativação.
            if (inputAtFocus == null) done = true;
        }
    }
}
