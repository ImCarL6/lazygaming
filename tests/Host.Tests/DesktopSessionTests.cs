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
        Console.WriteLine("PASS: sessão da janela do PC aceita token uma vez e recupera com token e endereço novos.");
    }
}
