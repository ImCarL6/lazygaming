using System.Security.Cryptography;
using System.Text;

namespace StreemuPlay;

// Nomes que o Streemu usa por usuário (mutex e pipe da instância única). A fórmula é a do
// SingleInstance.BaseName do Streemu (app/Streemu/Util/AppLink.cs): "streemu-" + 12 hex minúsculos do
// SHA-256 de "DOMÍNIO\usuário" em UTF-8. string.GetHashCode não serve: muda a cada processo.
// Se o Streemu mudar a fórmula, os dois lados precisam mudar juntos (spec 039 do Streemu).
public sealed record StreemuNames(string Hash)
{
    public string BaseName => "streemu-" + Hash;
    public string Mutex => @"Local\" + BaseName;
    public string InstancePipe => BaseName;
    // Pipe de controle da ponte (spec 039); ainda não existe no Streemu.
    public string ControlPipe => "streemu-controle-" + Hash;

    public static StreemuNames For(string domain, string user) =>
        new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(domain + "\\" + user)))[..12].ToLowerInvariant());
    public static StreemuNames Current() => For(Environment.UserDomainName, Environment.UserName);
}
