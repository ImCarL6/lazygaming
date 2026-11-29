using System.Security.Cryptography;
using System.Text;

namespace StreemuPlay;

// Pasta de dados do app (%LOCALAPPDATA%\StreemuPlay). Todo ponto que antes montava LocalApplicationData + nome da pasta usa
// daqui. Data() migra a pasta da versão anterior (%LOCALAPPDATA%\LazyGaming) antes do primeiro uso; DataFolder só devolve o
// caminho e serve a quem roda depois que o host já migrou. A raiz é injetável nos testes.
public static class AppPaths
{
    public const string DataFolderName = "StreemuPlay";
    static readonly object gate = new();
    static string? localAppDataOverride, ready;

    public static string LocalAppData => localAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static string DataFolder => Path.Combine(LocalAppData, DataFolderName);
    public static string LegacyDataFolder => Path.Combine(LocalAppData, LegacyNames.DataFolder);

    // Só para testes: troca a raiz (%LOCALAPPDATA%) e esquece a migração já feita. null volta ao Windows.
    public static void UseLocalAppData(string? path) { lock (gate) { localAppDataOverride = path; ready = null; } }

    // Garante a migração (uma vez por processo) e devolve a pasta de dados. Lança DataMigrationBlockedException quando a
    // pasta antiga não pode ser migrada agora; nunca devolve uma pasta vazia no lugar dos dados antigos.
    public static string Data() {
        lock (gate) {
            var root = LocalAppData;
            if (ready != null && ready.Equals(root, StringComparison.OrdinalIgnoreCase)) return DataFolder;
            DataMigration.Run(root);
            ready = root;
            return DataFolder;
        }
    }

    // Para o executável: a mesma coisa, mas um bloqueio vira mensagem clara e saída, sem criar dados novos.
    public static string DataOrExit() {
        try { return Data(); }
        catch (DataMigrationBlockedException e) {
            Console.Error.WriteLine(e.Message);
            try { if (!Console.IsErrorRedirected && Environment.UserInteractive) System.Windows.Forms.MessageBox.Show(e.Message, Brand.Name); } catch { }
            Environment.Exit(1); throw;
        }
    }

    public static string HashOf(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToLowerInvariant())))[..16];
}
