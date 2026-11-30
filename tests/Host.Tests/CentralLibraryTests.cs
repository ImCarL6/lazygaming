using System.Text.Json;
using StreemuPlay;

// Fase 3 do controle: revisão das preferências da biblioteca (409 em vez de sobrescrever) e regra de caminho ao salvar um cadastro local.
// Nada aqui abre janela, executa jogo nem toca fora de uma pasta temporária.
static class CentralLibraryTests
{
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    static bool Throws<T>(Action action) where T : Exception { try { action(); return false; } catch (T) { return true; } }

    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "sp-central-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try { Revision(root); Race(root); Paths(root); }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        Console.WriteLine("PASS: revisão das preferências recusa tela velha sem apagar a alteração nova; cadastro novo recusa rede e caminho especial, e o antigo continua legível.");
    }

    static void Revision(string root)
    {
        var data = Path.Combine(root, "revision"); var games = Path.Combine(root, "jogos"); Directory.CreateDirectory(games);
        var settings = new LibrarySettings(data);
        Check(settings.Read().Revision == 0, "sem arquivo a revisão é 0");
        settings.Save(new LibraryPreferences([new(games)], Steam: false), 0);
        var first = settings.Read(); Check(first.Revision == 1, "primeira gravação vira revisão 1");
        // Duas telas leram a revisão 1; a primeira a salvar vence e a segunda é recusada com o motivo, sem apagar a alteração.
        settings.Save(first with { Steam = true }, first.Revision);
        Check(settings.Read() is { Steam: true, Revision: 2 }, "salvar a partir da revisão lida avança o contador");
        var refused = false;
        try { settings.Save(first with { Automatic = false }, first.Revision); } catch (StaleRevisionException e) { refused = e.Message.Contains("Nada foi alterado"); }
        Check(refused, "tela com revisão velha é recusada pelo motivo");
        Check(settings.Read() is { Steam: true, Automatic: true, Revision: 2 }, "a gravação recusada não altera nada");
        Check(RequestErrors.Code(new StaleRevisionException("x")) == "stale-revision" && RequestErrors.Map(new StaleRevisionException("x"), true, true)?.Status == 409, "a rota responde 409 com o código");
        settings.Save(settings.Read() with { Steam = false });
        Check(settings.Read().Revision == 3, "gravação interna (sem revisão esperada) também avança o contador");
        // Arquivo antigo, sem o campo: conta como 0 e a primeira gravação passa a 1.
        var old = Path.Combine(root, "old"); Directory.CreateDirectory(Path.Combine(old, "library"));
        File.WriteAllText(Path.Combine(old, "library", "settings.json"), "{\"Folders\":[],\"Steam\":false,\"Automatic\":false,\"IntervalMinutes\":5}");
        var legacy = new LibrarySettings(old); Check(legacy.Read().Revision == 0, "arquivo sem revisão vale 0");
        legacy.Save(legacy.Read(), 0); Check(legacy.Read().Revision == 1, "primeira gravação sobre arquivo antigo");
        Check(JsonDocument.Parse(File.ReadAllText(Path.Combine(old, "library", "settings.json"))).RootElement.TryGetProperty("Revision", out _), "revisão gravada no arquivo");
    }

    // Várias gravações com a MESMA revisão lida, ao mesmo tempo, na mesma instância e em instâncias diferentes: só uma pode vencer.
    // Ler, comparar a revisão e gravar acontecem sob um trinco só; sem ele duas passariam na comparação e uma apagaria a outra em silêncio.
    static void Race(string root)
    {
        var data = Path.Combine(root, "race"); var games = Path.Combine(root, "jogos-race"); Directory.CreateDirectory(games);
        var shared = new LibrarySettings(data);
        shared.Save(new LibraryPreferences([new(games)], Steam: false), 0);
        for (var round = 0; round < 20; round++) {
            var read = shared.Read(); var wins = 0; var stale = 0; var other = new List<string>();
            using var barrier = new Barrier(8);
            var threads = Enumerable.Range(0, 8).Select(i => new Thread(() => {
                var target = i % 2 == 0 ? shared : new LibrarySettings(data);   // instância própria: o trinco tem que valer entre elas
                barrier.SignalAndWait();
                try { target.Save(read with { IntervalMinutes = new[] { 1, 15, 30 }[i % 3] }, read.Revision); Interlocked.Increment(ref wins); }
                catch (StaleRevisionException) { Interlocked.Increment(ref stale); }
                catch (Exception e) { lock (other) other.Add(e.GetType().Name + ": " + e.Message); }
            })).ToArray();
            foreach (var t in threads) t.Start();
            foreach (var t in threads) t.Join();
            Check(other.Count == 0, "gravação concorrente falhou por outro motivo: " + string.Join("; ", other));
            Check(wins == 1 && stale == 7, "com a mesma revisão lida só uma gravação vence (venceram " + wins + ", recusadas " + stale + ")");
            Check(shared.Read().Revision == read.Revision + 1, "e a revisão avança uma vez só");
        }
    }

    static void Paths(string root)
    {
        var data = Path.Combine(root, "paths"); var folder = Path.Combine(root, "Instalado"); Directory.CreateDirectory(folder);
        var exe = Path.Combine(folder, "jogo.exe"); File.WriteAllText(exe, "never executed");
        var metadata = new GameMetadata(null, "Jogo de exemplo", null, [], [], "", DateTime.UtcNow, Source: "local", Artwork: new("", "", "", ""));
        string Manifest(LocalGameRegistration r) { var p = Path.Combine(root, Guid.NewGuid().ToString("N") + ".json"); File.WriteAllText(p, JsonSerializer.Serialize(r)); return p; }
        var store = new LocalGameStore(data);
        var id = store.Import(Manifest(new(exe, folder, metadata)));
        Check(id.StartsWith("local-"), "caminho local comum continua sendo aceito");
        // Rede e caminho especial são recusados ao salvar, antes de qualquer cópia ou gravação.
        var before = File.ReadAllBytes(Path.Combine(data, "library", "local-games.json"));
        foreach (var bad in new[] { @"\servidor\jogos\x.exe", @"\?\C:\jogos\x.exe", folder + @"\jogo.exe:fluxo" }) {
            Check(Throws<InvalidDataException>(() => store.Import(Manifest(new(bad, Path.GetDirectoryName(bad) ?? "", metadata)))), "recusa " + bad);
        }
        Check(Throws<InvalidDataException>(() => store.Import(Manifest(new(exe, folder, metadata, ContentPath: @"\servidor\x\main")))), "conteúdo de rede recusado");
        Check(before.SequenceEqual(File.ReadAllBytes(Path.Combine(data, "library", "local-games.json"))), "recusa não altera o cadastro");
        // Cadastro antigo com caminho de rede (gravado antes da regra) continua legível: aparece como indisponível, não some nem derruba a leitura.
        var legacyEntry = new LocalGameRegistration(@"\servidor\jogos\antigo.exe", @"\servidor\jogos", metadata with { Title = "Antigo" });
        var path = Path.Combine(data, "library", "local-games.json");
        var entries = JsonSerializer.Deserialize<List<LocalGameRegistration>>(File.ReadAllText(path))!; entries.Add(legacyEntry);
        File.WriteAllText(path, JsonSerializer.Serialize(entries));
        var listed = store.Inspect(); Check(listed.Length == 2, "cadastro antigo continua listado");
        var notes = new List<string>(); Check(store.Read(notes).Count() == 1, "só o disponível entra na biblioteca");
        Check(notes.Any(n => n.Contains("Antigo")), "o antigo é avisado como indisponível");
    }
}
