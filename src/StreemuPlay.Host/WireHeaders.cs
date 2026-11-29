using Microsoft.AspNetCore.Http;

namespace StreemuPlay;

// Cabeçalhos assinados do protocolo da TV/PC. Os clientes atuais enviam X-SP-*; o app da TV já instalado nas versões 0.28.x
// continua enviando X-LG-* e precisa falar com o PC novo. A leitura prefere o prefixo novo e usa o conjunto inteiro de UM
// só prefixo: se qualquer X-SP-* chegou, os X-LG-* são ignorados (misturar não vale).
public sealed record SignedHeaders(string Time, string Nonce, string Signature);

public static class WireHeaders
{
    const string Current = "X-SP-", Legacy = "X-LG-";
    static readonly string[] SignedNames = ["Time", "Nonce", "Signature"];

    public static string AllowedHeaders => "Content-Type," + string.Join(",", SignedNames.Select(n => Current + n)) + "," + string.Join(",", SignedNames.Select(n => Legacy + n));

    public static SignedHeaders Signed(IHeaderDictionary headers) => Signed(name => headers[name].ToString());
    public static SignedHeaders Signed(Func<string, string> read) {
        var prefix = SignedNames.Any(n => !string.IsNullOrEmpty(read(Current + n))) ? Current : Legacy;
        return new(read(prefix + "Time"), read(prefix + "Nonce"), read(prefix + "Signature"));
    }
    // Identificador do cliente de entrada da janela do PC (mesmo critério: o novo, senão o antigo).
    public static string Client(IHeaderDictionary headers) => Client(name => headers[name].ToString());
    public static string Client(Func<string, string> read) { var value = read(Current + "Client"); return string.IsNullOrEmpty(value) ? read(Legacy + "Client") : value; }
}
