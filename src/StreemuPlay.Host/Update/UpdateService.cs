using System.Diagnostics;
using System.Text.Json;

namespace StreemuPlay;

public interface IUpdateProcessStarter { void Start(ProcessStartInfo info); }
public sealed class SystemProcessStarter : IUpdateProcessStarter
{
    public void Start(ProcessStartInfo info) { using var process = Process.Start(info) ?? throw new InvalidOperationException("Não foi possível iniciar o instalador."); }
}

public sealed class UpdateOptions
{
    public required string DataDirectory { get; init; }
    public required Version Current { get; init; }
    public UpdateSource Source { get; init; } = UpdateSource.Production;
    public required Func<bool> AutoEnabled { get; init; }
    public required UpdateIdleSignals Signals { get; init; }
    // Pasta da instalação por usuário (%LOCALAPPDATA%\Programs\StreemuPlay) e pasta de onde este programa roda: diferentes = cópia portátil.
    public required string InstallDirectory { get; init; }
    public required string RunningDirectory { get; init; }
    // Executa a ação sob o portão do jogo (no host: games.Rescan), para que nada comece entre a última checagem e o instalador.
    public Func<Action, Task> Exclusive { get; init; } = action => { action(); return Task.CompletedTask; };
    public Action Shutdown { get; init; } = () => { };
    public int Pid { get; init; } = Environment.ProcessId;
    public IUpdateProcessStarter Starter { get; init; } = new SystemProcessStarter();
    public string Runtime { get; init; } = "win-x64";
    public HttpClient? Client { get; init; }
    public Func<DateTime> Clock { get; init; } = () => DateTime.UtcNow;
    public Func<double> Jitter { get; init; } = Random.Shared.NextDouble;
    public TimeSpan CheckInterval { get; init; } = TimeSpan.FromHours(6);
    public TimeSpan MaxJitter { get; init; } = TimeSpan.FromMinutes(60);
    public TimeSpan BackoffBase { get; init; } = TimeSpan.FromMinutes(30);
    public TimeSpan ManualCooldown { get; init; } = TimeSpan.FromSeconds(10);
    public int MaxFailures { get; init; } = 2;
    public string PowerShell { get; init; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
}

public sealed record UpdateStatus(bool Enabled, string Version, string State, string? Latest, string? Reason, string[] Blockers, bool Portable,
    DateTime? LastChecked, UpdateNotice? Notice, bool CanApply);

// Orquestra consulta, download, conferência e a entrega ao instalador novo. Nunca grava pc-settings.json, Run, atalhos ou dados do app:
// só escreve em updates/ e inicia o instalador da versão nova, que troca a pasta do programa.
public sealed class UpdateService : IDisposable
{
    readonly UpdateOptions o;
    readonly UpdateHttp http;
    readonly UpdateChecker checker;
    readonly SemaphoreSlim busy = new(1, 1);
    readonly object sync = new();
    readonly string updates;
    UpdateState state;
    UpdateOffer? offer;
    StagedUpdate? staged;
    string phase = "idle";
    string? reason;
    string[] blockers = [];
    UpdateNotice? notice;
    DateTime? nextDownloadUtc;
    DateTime? lastManualUtc;
    CancellationTokenSource? loopStop;

    public UpdateService(UpdateOptions options) {
        o = options; updates = Path.Combine(o.DataDirectory, "updates");
        http = new UpdateHttp(o.Source, o.Client); checker = new UpdateChecker(http, o.Runtime);
        Directory.CreateDirectory(updates);
        state = ReadState();
        ReadResultAtStart();
        UpdatePackage.Clean(updates, state.LatestVersion != null && AppVersion.TryParse(state.LatestVersion, out var kept) && kept > o.Current ? state.LatestVersion : null);
    }

    public string UpdatesDirectory => updates;
    public bool Portable => !SamePath(o.RunningDirectory, o.InstallDirectory);
    static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
    string StatePath => Path.Combine(updates, "state.json");
    public static string ResultPath(string dataDirectory) => Path.Combine(dataDirectory, "updates", "result.json");
    public static string HealthPath(string dataDirectory) => Path.Combine(dataDirectory, "updates", "health.json");

    UpdateState ReadState() {
        try { return LibraryJson.Read(StatePath, () => new UpdateState()); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new UpdateState(); }
    }
    void SaveState() {
        try { LibraryJson.Write(StatePath, state); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // O instalador novo grava o resultado em updates/result.json. Contar uma vez, mostrar uma vez.
    void ReadResultAtStart() {
        var path = ResultPath(o.DataDirectory);
        try {
            if (!File.Exists(path)) return;
            var result = JsonSerializer.Deserialize<UpdateResult>(File.ReadAllText(path), LibraryJson.Options);
            if (result == null || string.IsNullOrEmpty(result.Status)) return;
            if (!result.Counted) {
                var target = result.To ?? "";
                if (result.Status is "ok" or "ok-unconfirmed") state.Failures.Remove(target);
                else if (result.Status is "failed" or "rolledback") state.Failures[target] = state.Failures.GetValueOrDefault(target) + 1;
                result.Counted = true; SaveState(); LibraryJson.Write(path, result);
            }
            notice = result.Status is "ok" or "ok-unconfirmed"
                ? new UpdateNotice("updated", result.To, result.Status == "ok-unconfirmed" ? result.Reason : null)
                : new UpdateNotice("failed", result.To, result.Reason ?? "A atualização não foi concluída.");
        } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
    }
    // A pessoa viu o aviso: apaga o resultado para não repetir.
    public void AcknowledgeNotice() {
        lock (sync) notice = null;
        try { File.Delete(ResultPath(o.DataDirectory)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
    // Arquivo que o instalador espera ver depois de subir a versão nova.
    public static void WriteHealth(string dataDirectory, string version, int pid) {
        try { LibraryJson.Write(HealthPath(dataDirectory), new { version, pid, atUtc = DateTime.UtcNow }); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public int FailuresOf(string version) => state.Failures.GetValueOrDefault(version);

    public UpdateStatus Status() {
        lock (sync) {
            var latest = offer?.Text ?? (state.LatestVersion != null && AppVersion.TryParse(state.LatestVersion, out var l) && l > o.Current ? state.LatestVersion : null);
            var shown = phase;
            if (phase == "idle" && latest != null) shown = "available";
            return new(o.AutoEnabled(), AppVersion.Text(o.Current), shown, latest, reason, blockers, Portable, state.LastCheckedUtc, notice,
                offer != null && !Portable && phase is not ("checking" or "downloading" or "installing"));
        }
    }
    void Set(string newPhase, string? newReason = null, string[]? newBlockers = null) { lock (sync) { phase = newPhase; reason = newReason; blockers = newBlockers ?? []; } }

    TimeSpan Spread(TimeSpan baseInterval) => baseInterval + TimeSpan.FromTicks((long)(o.MaxJitter.Ticks * Math.Clamp(o.Jitter(), 0, 1)));

    // Consulta a release. Automática: só com a opção ligada e fora do intervalo. Manual (Procurar agora): sempre, com uma folga curta.
    public async Task<UpdateStatus> Check(bool manual, CancellationToken ct = default) {
        if (!manual && !o.AutoEnabled()) return Status();
        if (!await busy.WaitAsync(0, ct)) return Status();
        try {
            var now = o.Clock();
            if (!manual && state.NextCheckUtc is { } due && now < due) return Status();
            if (manual && lastManualUtc is { } last && now - last < o.ManualCooldown) return Status();
            if (manual) lastManualUtc = now;
            Set("checking");
            // Sem oferta guardada não adianta o ETag: um 304 não traria o pacote de volta.
            var newer = state.LatestVersion != null && AppVersion.TryParse(state.LatestVersion, out var known) && known > o.Current;
            var outcome = await checker.Check(o.Current, newer && offer == null ? null : state.Etag, ct);
            state.LastCheckedUtc = now;
            switch (outcome.Kind) {
                case CheckKind.Error:
                    state.ErrorStreak++; state.LastError = outcome.Reason;
                    state.NextCheckUtc = now + Spread(TimeSpan.FromTicks(Math.Min(TimeSpan.FromHours(24).Ticks, o.BackoffBase.Ticks << Math.Min(state.ErrorStreak - 1, 6))));
                    // Falha de uma consulta automática é silenciosa; só quem pediu vê o motivo.
                    if (manual) Set("failed", outcome.Reason); else Set("idle");
                    break;
                case CheckKind.NotModified:
                    state.ErrorStreak = 0; state.NextCheckUtc = now + Spread(o.CheckInterval); Set("idle"); break;
                case CheckKind.NoRelease:
                    state.ErrorStreak = 0; state.Etag = outcome.Etag; offer = null; state.NextCheckUtc = now + Spread(o.CheckInterval); Set("idle"); break;
                case CheckKind.UpToDate:
                    state.ErrorStreak = 0; state.Etag = outcome.Etag; state.LatestVersion = outcome.LatestVersion; offer = null; staged = null;
                    state.NextCheckUtc = now + Spread(o.CheckInterval); Set("idle"); break;
                case CheckKind.Available:
                    state.ErrorStreak = 0; state.Etag = outcome.Etag; state.LatestVersion = outcome.LatestVersion;
                    if (offer == null || offer.Version != outcome.Offer!.Version) staged = null;
                    offer = outcome.Offer; state.NextCheckUtc = now + Spread(o.CheckInterval); Set("idle"); break;
            }
            SaveState();
            return Status();
        } finally { busy.Release(); }
    }

    async Task<bool> Prepare(bool manual, CancellationToken ct) {
        if (offer == null) return false;
        if (staged != null) return true;
        var directory = Path.Combine(updates, offer.Text);
        Set("downloading");
        try {
            var zip = Path.Combine(directory, offer.Manifest.Zip.Name);
            var existing = new FileInfo(zip);
            // Download anterior ainda válido (o app reiniciou no meio): reaproveita em vez de baixar de novo.
            if (!(existing.Exists && existing.Length == offer.Manifest.Zip.Size && UpdatePackage.Sha256File(zip) == offer.Manifest.Zip.Sha256))
                zip = await UpdatePackage.Download(http, offer, directory, ct);
            staged = UpdatePackage.Stage(zip, offer, directory, o.Runtime);
            nextDownloadUtc = null; Set("ready");
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or InvalidOperationException or OperationCanceledException or UnauthorizedAccessException or JsonException or KeyNotFoundException) {
            if (ct.IsCancellationRequested) { Set("idle"); throw; }
            var version = offer.Text;
            state.Failures[version] = state.Failures.GetValueOrDefault(version) + 1; SaveState();
            nextDownloadUtc = o.Clock() + Spread(TimeSpan.FromTicks(Math.Min(TimeSpan.FromHours(12).Ticks, o.BackoffBase.Ticks << Math.Min(state.Failures[version] - 1, 5))));
            try { if (Directory.Exists(directory)) Directory.Delete(directory, true); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            Set("failed", e is InvalidDataException ? "O pacote baixado não passou na conferência. " + e.Message : "Não foi possível baixar a atualização agora.");
            return false;
        }
    }

    // Instala a oferta guardada. Automática: só com falhas abaixo do limite e fora de espera. Manual (Atualizar agora): tenta sempre e explica o que impede.
    public async Task<UpdateStatus> Apply(bool manual, CancellationToken ct = default) {
        if (!manual && !o.AutoEnabled()) return Status();
        if (offer == null) { if (manual) Set("idle", "Nenhuma atualização para instalar."); return Status(); }
        if (Portable) { Set("idle", "Esta é uma cópia portátil: baixe a nova versão e atualize manualmente."); return Status(); }
        if (!manual && (FailuresOf(offer.Text) >= o.MaxFailures || nextDownloadUtc is { } wait && o.Clock() < wait)) return Status();
        if (!await busy.WaitAsync(0, ct)) return Status();
        try {
            if (!await Prepare(manual, ct) || offer == null || staged == null) return Status();
            // Primeira olhada: sem trabalho jogado fora quando o app está ocupado.
            var first = UpdateGate.Blockers(o.Signals);
            if (first.Count > 0) { Set("ready", null, first.ToArray()); return Status(); }
            string[]? late = null; Exception? failure = null;
            try {
                await o.Exclusive(() => {
                    // Último instante, já sob o portão do jogo: reconferir ociosidade, hash e release.json e só então executar.
                    var now = UpdateGate.Blockers(o.Signals);
                    if (now.Count > 0) { late = now.ToArray(); return; }
                    UpdatePackage.Reverify(staged, offer, o.Runtime);
                    o.Starter.Start(BuildStart(staged));
                    Set("installing");
                    o.Shutdown();
                });
            } catch (InvalidOperationException e) when (e.Message.Contains("jogo", StringComparison.OrdinalIgnoreCase)) { late = [e.Message]; }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException) { failure = e; }
            if (late != null) { Set("ready", null, late); return Status(); }
            if (failure != null) {
                staged = null;
                Set("failed", failure is InvalidDataException ? "O pacote baixado mudou antes da instalação: " + failure.Message : "Não foi possível iniciar a atualização.");
            }
            return Status();
        } finally { busy.Release(); }
    }

    public ProcessStartInfo BuildStart(StagedUpdate package) {
        var info = new ProcessStartInfo { FileName = o.PowerShell, WorkingDirectory = package.HelperDirectory, UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        // Argumentos separados, nunca montados numa string de comando.
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", package.InstallScript,
            "-Quiet", "-Update", "-WaitPid", o.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture), "-TargetVersion", package.Version, "-Package", package.Zip })
            info.ArgumentList.Add(argument);
        return info;
    }

    // Passo do laço do host. Desligado = nenhuma consulta e nenhum download.
    public async Task Tick(CancellationToken ct) {
        if (!o.AutoEnabled()) return;
        await Check(false, ct);
        if (offer != null && !Portable) await Apply(false, ct);
    }

    // Laço do host: espera inicial para não pesar na abertura, depois um passo por minuto (o intervalo de consulta é decidido no estado).
    public void Start(TimeSpan initialDelay) {
        loopStop = new CancellationTokenSource(); var token = loopStop.Token;
        _ = Task.Run(async () => {
            try {
                await Task.Delay(initialDelay, token);
                while (!token.IsCancellationRequested) {
                    try { await Tick(token); } catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                    catch (Exception e) { RuntimeDiagnostics.Report("update", "tick-failed", e); }
                    await Task.Delay(TimeSpan.FromMinutes(1), token);
                }
            } catch (OperationCanceledException) { }
        });
    }
    public void Dispose() { loopStop?.Cancel(); loopStop?.Dispose(); busy.Dispose(); }
}
