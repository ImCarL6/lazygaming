using StreemuPlay;

// Sessão da janela do PC: o token é de uso único, então a janela que não o trocou por cookie
// precisa de um token novo e de um endereço que recarregue a página (não só o fragmento).
static class DesktopSessionTests {
    public static void Run() {
        static void Check(bool value, string message) { if (!value) throw new Exception(message); }
        var launcher = new DesktopLauncher(47831, Path.GetTempPath());
        Check(!launcher.SessionEstablished, "janela nova começa sem sessão");
        Check(launcher.Bootstrap("") == null, "sem token emitido nada é aceito");

        var first = launcher.NextSessionUrl();
        var firstToken = first[(first.IndexOf("#desktop=") + 9)..];
        Check(first.StartsWith("http://127.0.0.1:47831/?s=1#desktop="), "primeiro endereço recarrega a página (query) e leva o token");
        Check(launcher.Bootstrap("errado") == null && !launcher.SessionEstablished, "token errado não cria sessão");
        var cookie = launcher.Bootstrap(firstToken);
        Check(cookie != null && launcher.Authenticate(cookie) && launcher.SessionEstablished, "token certo troca por cookie e marca a sessão");
        Check(launcher.Bootstrap(firstToken) == null, "token é de uso único");

        var second = launcher.NextSessionUrl();
        var secondToken = second[(second.IndexOf("#desktop=") + 9)..];
        Check(secondToken != firstToken && second.Contains("?s=2#"), "reabrir gera token e query novos");
        Check(!launcher.SessionEstablished, "token novo zera a sessão até a página confirmar");
        Check(launcher.Bootstrap(firstToken) == null, "token antigo não vale depois do novo");
        Check(launcher.Authenticate(launcher.Bootstrap(secondToken) ?? ""), "cookie da janela não muda ao recuperar a sessão");

        // Página que aceita o token e falha logo depois: o limite não zera a cada token aceito e volta com o tempo.
        var looping = new DesktopLauncher(47831, Path.GetTempPath()); int reloads = 0;
        while (reloads < 20 && looping.TryStartRecovery(true, 1000 + reloads)) {
            reloads++; var url = looping.NextSessionUrl();
            Check(looping.Bootstrap(url[(url.IndexOf("#desktop=") + 9)..]) != null, "token da recuperação é aceito");
        }
        Check(reloads == DesktopLauncher.MaxSessionRecoveries, "recarrega no máximo " + DesktopLauncher.MaxSessionRecoveries + " vezes seguidas: " + reloads);
        Check(!looping.SessionEstablished, "recusada pelo limite, a janela fica sem sessão para tentar de novo ao reexibir");
        Check(looping.TryStartRecovery(true, 2000 + DesktopLauncher.SessionRecoveryWindow), "depois do intervalo uma nova perda ainda é recuperada");
        Check(!launcher.TryStartRecovery(false), "com sessão confirmada o vigia não recarrega");
        Console.WriteLine("PASS: sessão da janela do PC aceita token uma vez e recupera com token e endereço novos.");
    }
}
