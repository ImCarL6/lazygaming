namespace StreemuPlay;

// Resultado de um pedido ao Streemu. Message sempre vem em pt-BR curto, com o motivo provável e a próxima ação (para a UI mostrar como está).
public sealed record StreemuResult(bool Ok, string? Code = null, string? Message = null, System.Text.Json.Nodes.JsonObject? Data = null)
{
    // Só o resultado de "capacidades" traz isto.
    public StreemuCapabilities? Capabilities => Ok ? StreemuCapabilities.From(Data) : null;
    public static StreemuResult Success(System.Text.Json.Nodes.JsonObject? data = null) => new(true, null, null, data);
    public static StreemuResult Failure(string code, string? serverMessage = null) => new(false, code, StreemuMessages.For(code, serverMessage));
}

// Códigos de erro do Streemu (Protocolo.cs, PonteProtocolo.Erro) e os locais deste lado, em texto para a pessoa.
public static class StreemuMessages
{
    // Códigos só do launcher (nunca vêm do Streemu).
    public const string NotConnected = "sem-canal", Timeout = "sem-resposta", Closed = "canal-fechado", Cancelled = "cancelado", NotInstalled = "nao-instalado", Unreadable = "resposta-ilegivel";

    public static string For(string code, string? serverMessage = null) => code switch {
        "nao-pareado" => "O launcher não está conectado ao Streemu. Use Conectar ao Streemu na Central.",
        "exe-diferente" => "O launcher mudou de lugar neste PC. Conecte-o ao Streemu de novo na Central.",
        "mac-invalido" or "seq-invalido" or "id-repetido" => "O Streemu recusou a mensagem do launcher. Conecte o launcher ao Streemu de novo se isso se repetir.",
        "mensagem-invalida" or "parametro" => "O Streemu não entendeu o pedido. Atualize o launcher e o Streemu e tente de novo.",
        "nao-suportado" => "Esta versão do Streemu não oferece isso. Atualize o Streemu e tente de novo.",
        "ja-ao-vivo" => "Já há uma live no ar. Encerre a live atual antes de começar outra.",
        "sem-live" => "Não há live do launcher para encerrar.",
        "nao-e-do-launcher" => "A live no ar foi iniciada no Streemu. Encerre por lá.",
        "sem-janela" => "O Streemu não achou a janela do jogo. Espere o jogo abrir e tente de novo.",
        "sem-conta" => "Entre na sua conta no Streemu e tente de novo.",
        "ocupado" => "Já existe um pedido aberto no Streemu. Responda a ele no Streemu e tente de novo.",
        "recusado" => "A conexão foi recusada no Streemu. Use Conectar ao Streemu para tentar de novo.",
        "sem-pedido" => "O Streemu não recebeu o pedido. Use Conectar ao Streemu para tentar de novo.",
        "falhou" => Clean(serverMessage) ?? "O Streemu não conseguiu concluir. Tente de novo; se repetir, abra o Streemu e veja o aviso por lá.",
        Timeout => "O Streemu não respondeu a tempo. Confira se ele está aberto e tente de novo.",
        NotConnected => "O launcher ainda não falou com o Streemu. Abra o Streemu e espere alguns segundos.",
        Closed => "A conexão com o Streemu caiu. Abra o Streemu e tente de novo.",
        Cancelled => "Pedido cancelado.",
        NotInstalled => "Streemu não instalado neste PC. Instale o Streemu e tente de novo.",
        Unreadable => "O Streemu respondeu algo que o launcher não entende. Atualize os dois e tente de novo.",
        _ => Clean(serverMessage) ?? "O Streemu devolveu um erro desconhecido. Atualize o launcher e o Streemu e tente de novo."
    };

    // Texto do Streemu só entra limpo e curto (já vem em pt-BR com a próxima ação); nunca controle nem texto longo.
    static string? Clean(string? text) {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        return text.Length <= 200 && !text.Any(char.IsControl) ? text : null;
    }
}
