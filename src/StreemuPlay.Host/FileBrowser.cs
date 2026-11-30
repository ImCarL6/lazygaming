using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StreemuPlay;

// Navegador de pastas e arquivos do launcher do PC (spec do controle, 3.5). Substitui o seletor do Windows, que tira o foco
// do launcher e deixa quem usa só o controle sem saída. Só LÊ nomes: não lê conteúdo (a exceção é a miniatura de imagem),
// não cria, move, apaga nem executa nada. Tudo que a pessoa vê aqui é nome de arquivo; nada disto vai para log.
public sealed class FileBrowserException(string code, string message, int status = 409) : Exception(message)
{
    public string Code => code;
    public int Status => status;
}

public sealed record DriveEntry(string Root, string Label, DriveType Type, bool Ready);
public sealed record FileItem(string Name, string Path, string Type, long? Size, bool Disabled, string? Reason);
public sealed record FileListing(string Path, string? Parent, string Root, string DriveLabel, IReadOnlyList<FileItem> Items, string? Next, bool Truncated, int Total);
public sealed record FilePlace(string Id, string Label, string Path, string Group);
public sealed record FilePlaces(IReadOnlyList<FilePlace> Places, IReadOnlyDictionary<string, string> Last, bool HasRecent);
public sealed record FilePreview(string Type, string Data, int Width, int Height);

// Ganchos só para teste (disco, atalho e enumeração falsos, prazo curto). O padrão é o comportamento real.
public sealed record FileBrowserHooks
{
    public Func<IReadOnlyList<DriveEntry>>? Drives { get; init; }
    public Func<string, string?>? LinkTarget { get; init; }
    public Func<string, CancellationToken, IEnumerable<FileSystemInfo>>? Enumerate { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(3);
    public int MaxConcurrent { get; init; } = 3;
    public int MaxEntries { get; init; } = FileBrowser.MaxEntries;
    public long MaxPreviewBytes { get; init; } = 25L * 1024 * 1024;
    public long MaxPreviewPixels { get; init; } = 25_000_000;
    public string? Downloads { get; init; }
    public string? Desktop { get; init; }
}

// Regra comum de caminho: só disco local, absoluto e sem forma especial do Windows. Serve ao navegador e, nas próximas fases,
// a quem salva o que o navegador escolheu (o arquivo pode mudar depois da escolha: quem salva valida de novo).
public static class FileBrowserPaths
{
    public const int MaxLength = 1024;
    static readonly Regex Reserved = new(@"^(con|prn|aux|nul|conin\$|conout\$|com[0-9¹²³]|lpt[0-9¹²³])(\..*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Devolve o caminho completo e sem barra final (a raiz do disco mantém "C:\"). Recusa rede (\\servidor), dispositivo (\\?\, \\.\),
    // fluxo alternativo (arquivo:fluxo), caractere de controle, nome reservado (CON, NUL...) e nome que o Windows apara (termina em espaço ou ponto).
    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > MaxLength) throw new FileBrowserException("invalid", "Caminho inválido. Escolha uma pasta pelo navegador.", 400);
        if (raw.Any(char.IsControl)) throw new FileBrowserException("invalid", "Caminho inválido. Escolha uma pasta pelo navegador.", 400);
        if (raw.StartsWith("\\\\", StringComparison.Ordinal) || raw.StartsWith("//", StringComparison.Ordinal))
            throw new FileBrowserException("network", "Pastas de rede e caminhos especiais não aparecem aqui. Escolha um disco deste PC.");
        if (raw.Length < 3 || !char.IsAsciiLetter(raw[0]) || raw[1] != ':' || raw[2] is not ('\\' or '/'))
            throw new FileBrowserException("invalid", "Caminho inválido. Escolha uma pasta pelo navegador.", 400);
        if (raw.IndexOf(':', 2) >= 0 || raw.IndexOfAny(['<', '>', '"', '|', '?', '*']) >= 0)
            throw new FileBrowserException("invalid", "Caminho inválido. Escolha uma pasta pelo navegador.", 400);
        foreach (var segment in raw[3..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries)) {
            if (segment is "." or "..") continue;
            if (segment.EndsWith(' ') || segment.EndsWith('.') || Reserved.IsMatch(segment))
                throw new FileBrowserException("invalid", "Esse nome não pode ser aberto aqui. Escolha outra pasta.", 400);
        }
        string full;
        try { full = Path.GetFullPath(raw); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        { throw new FileBrowserException("invalid", "Caminho inválido. Escolha uma pasta pelo navegador.", 400); }
        // Os pontos ".." podem ter levado a outro disco só se ele fosse citado; a letra tem que continuar a mesma.
        if (full.Length < 3 || !char.IsAsciiLetter(full[0]) || full[1] != ':' || full[2] != '\\' || char.ToUpperInvariant(full[0]) != char.ToUpperInvariant(raw[0]))
            throw new FileBrowserException("invalid", "Caminho inválido. Escolha uma pasta pelo navegador.", 400);
        return full.Length > 3 ? Path.TrimEndingDirectorySeparator(full) : full;
    }

    public static bool IsSafeLocal(string? raw)
    {
        try { Normalize(raw); return true; } catch (FileBrowserException) { return false; }
    }
}

public sealed class FileBrowser
{
    public const int PageSize = 200, MaxEntries = 20000, MaxRecent = 8;
    static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".webp"];
    static readonly string[] Kinds = ["folder", "executable", "image", "manifest", "content"];
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    readonly string stateFile;
    readonly Func<IEnumerable<string>> gameFolders;
    readonly Func<string?> steamPath;
    readonly FileBrowserHooks hooks;
    readonly Func<IReadOnlyList<DriveEntry>> drives;
    readonly Func<string, string?> linkTarget;
    readonly Func<string, CancellationToken, IEnumerable<FileSystemInfo>> enumerate;
    readonly SemaphoreSlim gate;
    // Fila só do "lembrar a pasta": uma de cada vez e com espera curta. Ela é pequena e roda depois que a pessoa escolheu; leituras lentas
    // das vagas acima não podem derrubá-la com 429 (o último local e os recentes se perderiam em silêncio).
    readonly SemaphoreSlim rememberGate = new(1, 1);
    readonly object stateLock = new();

    public FileBrowser(string dataDirectory, Func<IEnumerable<string>>? gameFolders = null, Func<string?>? steamPath = null, FileBrowserHooks? hooks = null)
    {
        this.hooks = hooks ?? new FileBrowserHooks();
        stateFile = Path.Combine(dataDirectory, "library", "file-browser.json");
        this.gameFolders = gameFolders ?? (() => []);
        this.steamPath = steamPath ?? (() => null);
        drives = this.hooks.Drives ?? DefaultDrives;
        linkTarget = this.hooks.LinkTarget ?? DefaultLinkTarget;
        enumerate = this.hooks.Enumerate ?? DefaultEnumerate;
        gate = new SemaphoreSlim(Math.Max(1, this.hooks.MaxConcurrent));
    }

    // ---- Discos, atalhos e enumeração reais ---------------------------------------------------------------------------
    static IReadOnlyList<DriveEntry> DefaultDrives()
    {
        var result = new List<DriveEntry>();
        DriveInfo[] all;
        try { all = DriveInfo.GetDrives(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return result; }
        foreach (var drive in all) {
            bool ready = false; string label = "";
            try { ready = drive.IsReady; if (ready) label = drive.VolumeLabel; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            result.Add(new DriveEntry(drive.Name, label, drive.DriveType, ready));
        }
        return result;
    }
    // null = não é atalho. Ciclo ou atalho quebrado lança IOException.
    static string? DefaultLinkTarget(string path)
    {
        var info = new DirectoryInfo(path);
        if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) == 0) return null;
        return info.ResolveLinkTarget(true)?.FullName;
    }
    static IEnumerable<FileSystemInfo> DefaultEnumerate(string path, CancellationToken token) =>
        new DirectoryInfo(path).EnumerateFileSystemInfos("*", new EnumerationOptions {
            IgnoreInaccessible = false, RecurseSubdirectories = false, ReturnSpecialDirectories = false,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System });

    static bool AcceptsDrive(DriveEntry drive) => drive.Type is DriveType.Fixed or DriveType.Removable;

    // O disco do caminho tem que existir, estar pronto e ser fixo ou removível. Rede e unidade óptica ficam de fora na primeira versão.
    DriveEntry DriveOf(string full)
    {
        var root = Path.GetPathRoot(full) ?? "";
        var drive = drives().FirstOrDefault(d => string.Equals(d.Root, root, StringComparison.OrdinalIgnoreCase));
        if (drive == null) throw new FileBrowserException("notready", "Esse disco não está conectado. Escolha outro local ou reconecte o disco.");
        if (!AcceptsDrive(drive)) throw new FileBrowserException("network", "Só discos deste PC aparecem aqui. Unidades de rede e de CD ainda não são abertas.");
        if (!drive.Ready) throw new FileBrowserException("notready", "O disco não está pronto. Aguarde, reconecte o disco ou escolha outro local.");
        return drive;
    }

    // Confere cada pedaço do caminho: atalho (junção ou link) vale pelo destino final, que tem que ser disco local; ciclo é recusado.
    void CheckLinks(string full)
    {
        var path = Path.GetPathRoot(full)!;
        var segments = full[path.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        int hops = 0;
        foreach (var segment in segments) {
            path = Path.Combine(path, segment);
            string? target;
            try { target = linkTarget(path); }
            catch (IOException) { throw new FileBrowserException("loop", "Essa pasta é um atalho que volta para si mesmo e não pode ser aberta."); }
            catch (UnauthorizedAccessException) { target = null; } // a negação aparece ao listar, com a mensagem própria
            if (target == null) continue;
            if (++hops > 16) throw new FileBrowserException("loop", "Essa pasta passa por atalhos demais e não pode ser aberta.");
            try { var resolved = FileBrowserPaths.Normalize(target); DriveOf(resolved); path = resolved; }
            catch (FileBrowserException) { throw new FileBrowserException("network", "Essa pasta é um atalho que sai deste PC e não pode ser aberta."); }
        }
    }

    // ---- Limite de tempo e de chamadas ao mesmo tempo -----------------------------------------------------------------
    // Uma chamada presa do Windows não para quando o prazo acaba; por isso ela continua segurando a sua vaga até terminar,
    // e só poucas rodam juntas. Passou do prazo, a pessoa recebe uma mensagem e pode voltar.
    async Task<T> Limited<T>(Func<CancellationToken, T> work, CancellationToken cancellation, SemaphoreSlim? slot = null, bool queue = false)
    {
        var semaphore = slot ?? gate;
        // Leituras: sem vaga, recusa na hora (429). Fila curta (queue): espera até o prazo antes de recusar.
        if (!(queue ? await semaphore.WaitAsync(hooks.Timeout, cancellation) : await semaphore.WaitAsync(0, cancellation))) throw new FileBrowserException("busy", "O PC ainda está lendo outra pasta. Aguarde um instante e tente de novo.", 429);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(hooks.Timeout);
        var token = limit.Token;
        var task = Task.Run(() => {
            try { return work(token); }
            finally { semaphore.Release(); }
        });
        var winner = await Task.WhenAny(task, Task.Delay(hooks.Timeout, cancellation));
        if (winner != task) {
            limit.Cancel();
            _ = task.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted); // erro tardio não derruba o processo
            cancellation.ThrowIfCancellationRequested();
            throw new FileBrowserException("timeout", "O disco demorou demais para responder. Volte e tente de novo, ou escolha outro local.", 504);
        }
        try { return await task; }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        { throw new FileBrowserException("timeout", "O disco demorou demais para responder. Volte e tente de novo, ou escolha outro local.", 504); }
    }

    // Erros do disco viram mensagens próprias (sem caminho dentro, para não vazar nada em log).
    static FileBrowserException Translate(Exception e) => e switch {
        FileBrowserException known => known,
        UnauthorizedAccessException => new FileBrowserException("denied", "O Windows não deixa abrir essa pasta (sem permissão). Volte e escolha outra."),
        DirectoryNotFoundException or FileNotFoundException => new FileBrowserException("missing", "Essa pasta não existe mais. Volte e escolha outra.", 404),
        PathTooLongException => new FileBrowserException("invalid", "O caminho é longo demais para abrir aqui.", 400),
        IOException io when (io.HResult & 0xFFFF) is 21 or 1117 or 1112 => new FileBrowserException("notready", "O disco não está pronto. Aguarde, reconecte o disco ou escolha outro local."),
        IOException => new FileBrowserException("unavailable", "Não foi possível ler essa pasta agora. Volte e tente de novo."),
        _ => throw e
    };

    static string Kind(string? kind)
    {
        if (kind == null || Array.IndexOf(Kinds, kind) < 0) throw new FileBrowserException("invalid", "Tipo de escolha desconhecido.", 400);
        return kind;
    }
    static bool Matches(string kind, string name)
    {
        var extension = Path.GetExtension(name);
        return kind switch {
            "executable" => extension.Equals(".exe", StringComparison.OrdinalIgnoreCase),
            "image" => ImageExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase),
            "manifest" => extension.Equals(".json", StringComparison.OrdinalIgnoreCase),
            "content" => extension.Equals(".nup", StringComparison.OrdinalIgnoreCase) || name.Equals("main", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    // ---- Listagem -----------------------------------------------------------------------------------------------------
    public Task<FileListing> List(string? path, string? kind, string? cursor, CancellationToken cancellation = default)
    {
        var full = FileBrowserPaths.Normalize(path); var wanted = Kind(kind);
        var start = ParseCursor(cursor);
        return Limited(token => {
            try { return ListSync(full, wanted, start, token); }
            catch (Exception e) when (e is not OperationCanceledException) { throw Translate(e); }
        }, cancellation);
    }

    FileListing ListSync(string full, string kind, (string Type, string Name)? after, CancellationToken token)
    {
        var drive = DriveOf(full);
        CheckLinks(full);
        if (!Directory.Exists(full)) throw File.Exists(full) ? new FileBrowserException("invalid", "Isso é um arquivo, não uma pasta.", 400) : new FileBrowserException("missing", "Essa pasta não existe mais. Volte e escolha outra.", 404);
        var items = new List<FileItem>(); bool truncated = false; int seen = 0;
        foreach (var info in enumerate(full, token)) {
            token.ThrowIfCancellationRequested();
            if (++seen > hooks.MaxEntries) { truncated = true; break; }
            var name = info.Name; var childPath = Path.Combine(full, name);
            if ((info.Attributes & FileAttributes.Directory) != 0) {
                bool disabled = false; string? reason = null;
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0) {
                    try {
                        var target = linkTarget(childPath);
                        if (target != null) DriveOf(FileBrowserPaths.Normalize(target));
                    } catch (IOException) { disabled = true; reason = "atalho que volta para si mesmo"; }
                    catch (FileBrowserException) { disabled = true; reason = "atalho que sai deste PC"; }
                    catch (UnauthorizedAccessException) { }
                }
                items.Add(new FileItem(name, childPath, "folder", null, disabled, reason));
            } else if (kind != "folder" && Matches(kind, name)) {
                long? size = null; try { size = (info as FileInfo)?.Length; } catch (IOException) { }
                // Instalador e auxiliar só levam um aviso: um jogo pode se chamar "Server" de verdade, então a escolha continua livre.
                var helper = kind == "executable" && GameLibrary.IsHelper(name);
                items.Add(new FileItem(name, childPath, "file", size, false, helper ? "parece instalador ou auxiliar" : null));
            }
        }
        items.Sort(Compare);
        int skip = 0;
        if (after is { } last) { while (skip < items.Count && CompareKey(items[skip], last) <= 0) skip++; }
        var page = items.Skip(skip).Take(PageSize).ToList();
        string? next = skip + page.Count < items.Count && page.Count > 0 ? MakeCursor(page[^1]) : null;
        var parent = Path.GetDirectoryName(full);
        var label = string.IsNullOrWhiteSpace(drive.Label) ? "Disco local" : drive.Label;
        return new FileListing(full, parent, drive.Root, label + " (" + drive.Root.TrimEnd('\\') + ")", page, next, truncated, items.Count);
    }

    // Pastas primeiro, depois arquivos; ordem natural ("Jogo 2" antes de "Jogo 10").
    static int Compare(FileItem a, FileItem b) { var t = string.CompareOrdinal(b.Type, a.Type); return t != 0 ? t : Natural.Compare(a.Name, b.Name); }
    static int CompareKey(FileItem item, (string Type, string Name) key) { var t = string.CompareOrdinal(key.Type, item.Type); return t != 0 ? t : Natural.Compare(item.Name, key.Name); }
    static string MakeCursor(FileItem item) => Convert.ToBase64String(Encoding.UTF8.GetBytes(item.Type + "|" + item.Name));
    static (string Type, string Name)? ParseCursor(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor)) return null;
        try {
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(cursor)); var bar = text.IndexOf('|');
            if (bar <= 0 || text[..bar] is not ("folder" or "file")) throw new FormatException();
            return (text[..bar], text[(bar + 1)..]);
        } catch (FormatException) { throw new FileBrowserException("invalid", "Página desconhecida. Abra a pasta de novo.", 400); }
    }

    // ---- Locais -------------------------------------------------------------------------------------------------------
    public Task<FilePlaces> Places(CancellationToken cancellation = default) => Limited(token => {
        try { return PlacesSync(token); }
        catch (Exception e) when (e is not OperationCanceledException) { throw Translate(e); }
    }, cancellation);

    bool UsableFolder(string path, out string full)
    {
        full = "";
        try {
            full = FileBrowserPaths.Normalize(path); DriveOf(full); CheckLinks(full);
            return Directory.Exists(full);
        } catch (FileBrowserException) { return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    FilePlaces PlacesSync(CancellationToken token)
    {
        var places = new List<FilePlace>(); var state = LoadState(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int index = 0;
        void Add(string idPrefix, string label, string? path, string group, bool dedupe = true) {
            token.ThrowIfCancellationRequested();
            if (path == null || !UsableFolder(path, out var full)) return;
            if (dedupe && !seen.Add(group + "|" + full)) return;
            places.Add(new FilePlace(idPrefix + (index++), label, full, group));
        }
        var recent = state.Recent.Take(MaxRecent).ToList(); bool hasRecent = false;
        foreach (var path in recent) { var before = places.Count; Add("recent:", Leaf(path), path, "recent"); hasRecent |= places.Count > before; }
        foreach (var folder in gameFolders()) Add("games:", Leaf(folder), folder, "games");
        var steam = steamPath();
        if (steam != null) { var common = Path.Combine(steam, "steamapps", "common"); Add("steam:", "Steam", Directory.Exists(common) ? common : steam, "steam"); }
        Add("downloads:", "Downloads", hooks.Downloads ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), "downloads");
        Add("desktop:", "Área de trabalho", hooks.Desktop ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "desktop");
        foreach (var drive in drives()) {
            token.ThrowIfCancellationRequested();
            if (!AcceptsDrive(drive) || !drive.Ready) continue;
            var letter = drive.Root.TrimEnd('\\');
            places.Add(new FilePlace("drive:" + (index++), (string.IsNullOrWhiteSpace(drive.Label) ? "Disco local" : drive.Label) + " (" + letter + ")", drive.Root, "drive"));
        }
        var last = new Dictionary<string, string>();
        foreach (var (kind, path) in state.Last) if (Array.IndexOf(Kinds, kind) >= 0 && UsableFolder(path, out var full)) last[kind] = full;
        return new FilePlaces(places, last, hasRecent);
    }
    static string Leaf(string path) { var trimmed = Path.TrimEndingDirectorySeparator(path); var name = Path.GetFileName(trimmed); return string.IsNullOrEmpty(name) ? path : name; }

    // ---- Recentes e último local por tipo (só no PC, dentro da pasta de dados do launcher) ----------------------------
    sealed class State { public List<string> Recent { get; set; } = []; public Dictionary<string, string> Last { get; set; } = []; }
    State LoadState()
    {
        lock (stateLock) {
            try {
                var state = LibraryJson.Read(stateFile, () => new State());
                state.Recent = (state.Recent ?? []).Where(p => p != null).Take(MaxRecent).ToList(); state.Last ??= [];
                return state;
            } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new State(); }
        }
    }
    void SaveState(State state)
    {
        try { LibraryJson.Write(stateFile, state); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // Guarda a pasta onde a pessoa acabou de escolher (a própria pasta, ou a pasta do arquivo). Não grava caminho que não existe.
    public Task Remember(string? path, string? kind, CancellationToken cancellation = default)
    {
        var full = FileBrowserPaths.Normalize(path); var wanted = Kind(kind);
        return Limited(_ => {
            try {
                DriveOf(full); CheckLinks(full);
                var folder = wanted == "folder" ? full : Path.GetDirectoryName(full)!;
                if (wanted == "folder" ? !Directory.Exists(full) : !File.Exists(full)) throw new FileBrowserException("missing", "Esse local não existe mais.", 404);
                lock (stateLock) {
                    var state = LoadState();
                    state.Recent.RemoveAll(p => string.Equals(p, folder, StringComparison.OrdinalIgnoreCase));
                    state.Recent.Insert(0, folder); if (state.Recent.Count > MaxRecent) state.Recent.RemoveRange(MaxRecent, state.Recent.Count - MaxRecent);
                    state.Last[wanted] = folder;
                    SaveState(state);
                }
                return true;
            } catch (Exception e) when (e is not OperationCanceledException) { throw Translate(e); }
        }, cancellation, rememberGate, queue: true);
    }

    public void ClearRecent()
    {
        lock (stateLock) { SaveState(new State()); }
    }

    // ---- Miniatura ----------------------------------------------------------------------------------------------------
    // A única leitura de conteúdo: uma imagem pequena, com limite de tamanho e de dimensões. WebP não tem prévia (o Windows não traz o decodificador).
    public Task<FilePreview> Preview(string? path, CancellationToken cancellation = default)
    {
        var full = FileBrowserPaths.Normalize(path);
        return Limited(token => {
            try { return PreviewSync(full, token); }
            catch (Exception e) when (e is not OperationCanceledException) { throw Translate(e); }
        }, cancellation);
    }

    FilePreview PreviewSync(string full, CancellationToken token)
    {
        var extension = Path.GetExtension(full);
        if (!ImageExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase)) throw new FileBrowserException("unsupported", "Só imagens têm prévia.", 415);
        if (extension.Equals(".webp", StringComparison.OrdinalIgnoreCase)) throw new FileBrowserException("unsupported", "Este formato não tem prévia aqui, mas você ainda pode escolher o arquivo.", 415);
        DriveOf(full); CheckLinks(Path.GetDirectoryName(full)!);
        var file = new FileInfo(full);
        if (!file.Exists) throw new FileBrowserException("missing", "O arquivo não existe mais.", 404);
        if (file.LinkTarget != null) { try { DriveOf(FileBrowserPaths.Normalize(file.ResolveLinkTarget(true)?.FullName)); } catch (FileBrowserException) { throw new FileBrowserException("network", "Esse arquivo é um atalho que sai deste PC."); } }
        if (file.Length > hooks.MaxPreviewBytes) throw new FileBrowserException("toolarge", "A imagem é grande demais para a prévia, mas você ainda pode escolhê-la.", 413);
        token.ThrowIfCancellationRequested();
        try {
            using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var image = Image.FromStream(stream, false, false);
            if ((long)image.Width * image.Height > hooks.MaxPreviewPixels) throw new FileBrowserException("toolarge", "A imagem é grande demais para a prévia, mas você ainda pode escolhê-la.", 413);
            double scale = Math.Min(1.0, Math.Min(480.0 / image.Width, 270.0 / image.Height));
            int width = Math.Max(1, (int)(image.Width * scale)), height = Math.Max(1, (int)(image.Height * scale));
            token.ThrowIfCancellationRequested();
            using var thumb = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(thumb)) {
                g.Clear(Color.Black); g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(image, 0, 0, width, height);
            }
            using var output = new MemoryStream();
            var encoder = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var quality = new EncoderParameters(1); quality.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 80L);
            thumb.Save(output, encoder, quality);
            return new FilePreview("image/jpeg", Convert.ToBase64String(output.ToArray()), width, height);
        } catch (Exception e) when (e is ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException or NotSupportedException)
        { throw new FileBrowserException("unsupported", "Não foi possível ler esta imagem, mas você ainda pode escolher o arquivo.", 415); }
    }

    // Ordem natural sem depender de ICU: sequências de dígitos comparam como número; o resto, sem diferenciar maiúscula.
    static class Natural
    {
        public static int Compare(string a, string b)
        {
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length) {
                if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j])) {
                    int si = i, sj = j;
                    while (i < a.Length && char.IsAsciiDigit(a[i])) i++;
                    while (j < b.Length && char.IsAsciiDigit(b[j])) j++;
                    var na = a[si..i].TrimStart('0'); var nb = b[sj..j].TrimStart('0');
                    if (na.Length != nb.Length) return na.Length.CompareTo(nb.Length);
                    var c = string.CompareOrdinal(na, nb); if (c != 0) return c;
                } else {
                    var c = string.Compare(a, i, b, j, 1, StringComparison.InvariantCultureIgnoreCase); if (c != 0) return c;
                    i++; j++;
                }
            }
            var rest = (a.Length - i).CompareTo(b.Length - j);
            return rest != 0 ? rest : string.CompareOrdinal(a, b);
        }
    }
}

// Rotas do navegador. Ficam fora de /api/hub de propósito: lá a sessão da Central web também entra. Aqui só vale o launcher do PC.
public static class FileBrowserRoutes
{
    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    const int MaxBody = 8192;

    // O middleware do host também aceita a chave da TV; sem esta checagem, uma chamada local assinada com ela passaria.
    public static bool Allowed(IPAddress? remote, string host, string method, string? origin, int port, bool desktopSession) =>
        remote != null && IPAddress.IsLoopback(remote) && host == "127.0.0.1" && desktopSession
        && (method == "GET" || origin == $"http://127.0.0.1:{port}");

    static async Task<JsonElement> Body(HttpContext ctx)
    {
        var text = ctx.Items["body"] as string;
        if (text == null) {
            using var reader = new StreamReader(ctx.Request.Body);
            var buffer = new char[MaxBody + 1]; int read = await reader.ReadBlockAsync(buffer, 0, buffer.Length);
            text = new string(buffer, 0, read);
        }
        if (text.Length > MaxBody) throw new FileBrowserException("invalid", "Pedido grande demais.", 413);
        try {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Object) throw new FileBrowserException("invalid", "Pedido inválido.", 400);
            return document.RootElement.Clone();
        } catch (JsonException) { throw new FileBrowserException("invalid", "Pedido inválido.", 400); }
    }
    static string? Text(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.String) throw new FileBrowserException("invalid", "Pedido inválido.", 400);
        return value.GetString();
    }

    public static void Map(WebApplication app, FileBrowser files, Func<HttpContext, bool> desktopSession, int port)
    {
        async Task<IResult> Guard(HttpContext ctx, Func<Task<IResult>> action)
        {
            if (!Allowed(ctx.Connection.RemoteIpAddress, ctx.Request.Host.Host, ctx.Request.Method, ctx.Request.Headers.Origin.ToString(), port, desktopSession(ctx)))
                return Results.Json(new { error = "Acesso negado." }, Web, statusCode: 403);
            try { return await action(); }
            catch (FileBrowserException e) { return Results.Json(new { error = e.Message, code = e.Code }, Web, statusCode: e.Status); }
        }
        // { return ...; } de propósito: com "=> Guard(...)" o C# escolhe RequestDelegate, descarta o resultado e responde 200 vazio.
        app.MapGet("/api/files/places", async (HttpContext ctx) => { return await Guard(ctx, async () => Results.Json(await files.Places(ctx.RequestAborted), Web)); });
        app.MapPost("/api/files/list", async (HttpContext ctx) => { return await Guard(ctx, async () => {
            var body = await Body(ctx);
            return Results.Json(await files.List(Text(body, "path"), Text(body, "kind"), Text(body, "cursor"), ctx.RequestAborted), Web);
        }); });
        app.MapPost("/api/files/preview", async (HttpContext ctx) => { return await Guard(ctx, async () => {
            var body = await Body(ctx);
            return Results.Json(await files.Preview(Text(body, "path"), ctx.RequestAborted), Web);
        }); });
        app.MapPost("/api/files/remember", async (HttpContext ctx) => { return await Guard(ctx, async () => {
            var body = await Body(ctx);
            await files.Remember(Text(body, "path"), Text(body, "kind"), ctx.RequestAborted);
            return Results.Json(new { saved = true }, Web);
        }); });
        app.MapPost("/api/files/recent/clear", async (HttpContext ctx) => { return await Guard(ctx, () => { files.ClearRecent(); return Task.FromResult(Results.Json(new { cleared = true }, Web)); }); });
    }
}
