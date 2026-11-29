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
    // O app foi aberto com --lan: o instalador o reabre com o mesmo argumento (a TV continua com acesso mesmo com a integração desligada).
    public bool Lan { get; init; }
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

// Working = há trabalho em andamento (consulta, download ou entrega ao instalador); UpToDate = a última consulta deu certo e não achou versão nova.
// Os dois campos finais são compatíveis: quem não os lê continua igual.
public sealed record UpdateStatus(bool Enabled, string Version, string State, string? Latest, string? Reason, string[] Blockers, bool Portable,
    DateTime? LastChecked, UpdateNotice? Notice, bool CanApply, bool Working = false, bool UpToDate = false);

// Orquestra consulta, download, conferência e a entrega ao instalador novo. Nunca grava pc-settings.json, Run, atalhos ou dados do app:
// só escreve em updates/ e inicia o instalador da versão nova, que troca a pasta do programa.
public sealed class UpdateService : IDisposable
{
    // Por que uma tentativa de baixar/instalar falhou. Só Integrity entra em state.Failures (persistido).
    enum Fault { Integrity, Network, Disk, Other }

    readonly UpdateOptions o;
    readonly UpdateHttp http;
    readonly UpdateChecker checker;
    readonly object sync = new();
    readonly string updates;
    readonly CancellationTokenSource life = new();   // cancelado no Dispose; nunca descartado (pode estar em uso por trabalho em curso)
    UpdateState state;
    UpdateOffer? offer;
    StagedUpdate? staged;
    string phase = "idle";
    string? reason;
    string[] blockers = [];
    UpdateNotice? notice;
    DateTime? nextDownloadUtc;
    DateTime? lastManualUtc;
    DateTime? installingUtc;
    string? installingVersion;
    CancellationTokenSource? loopStop;
    bool working, disposed;
    // Falhas que não contam (rede, disco, processo): só em memória, para a espera crescer; zeram no sucesso ou em versão nova.
    int softFailures; string? softVersion;
    Task job = Task.CompletedTask;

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
    // Termina quando o trabalho em segundo plano de StartApply acaba (para testes e para quem quer esperar).
    public Task Idle => job;
    static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
    string StatePath => Path.Combine(updates, "state.json");
    public static string ResultPath(string dataDirectory) => Path.Combine(dataDirectory, "updates", "result.json");
    public static string HealthPath(string dataDirectory) => Path.Combine(dataDirectory, "updates", "health.json");

    UpdateState ReadState() {
        try { return Normalize(LibraryJson.Read(StatePath, () => new UpdateState())); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new UpdateState(); }
    }
    // state.json é texto editável: null e valores absurdos viram valores seguros (nada que trave a atualização para sempre).
    UpdateState Normalize(UpdateState s) {
        var failures = new Dictionary<string, int>();
        foreach (var (version, count) in s.Failures ?? []) if (version != null) failures[version] = Math.Clamp(count, 0, 1000);
        s.Failures = failures; s.ErrorStreak = Math.Clamp(s.ErrorStreak, 0, 1000);
        var now = o.Clock();
        if (s.NextCheckUtc is { } next && next > now.AddDays(2)) s.NextCheckUtc = null;
        if (s.LastCheckedUtc is { } last && last > now.AddDays(1)) s.LastCheckedUtc = null;
        return s;
    }
    void SaveState() {
        try { LibraryJson.Write(StatePath, state); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // O instalador novo grava o resultado em updates/result.json. Contar uma vez, mostrar uma vez.
    void ReadResultAtStart() {
        var path = ResultPath(o.DataDirectory);
        try {
            // Só o .bak sobrando (aviso já visto) nunca traz o aviso de volta: some junto.
            if (!File.Exists(path)) { if (File.Exists(path + ".bak")) File.Delete(path + ".bak"); return; }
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
    // A pessoa viu o aviso: apaga o resultado (e a cópia .bak que a gravação deixa) para não repetir.
    public void AcknowledgeNotice() {
        lock (sync) notice = null;
        DeleteResult();
    }
    void DeleteResult() {
        var path = ResultPath(o.DataDirectory);
        foreach (var file in new[] { path, path + ".bak" })
            try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
    // Arquivo que o instalador espera ver depois de subir a versão nova.
    public static void WriteHealth(string dataDirectory, string version, int pid) {
        try { LibraryJson.Write(HealthPath(dataDirectory), new { version, pid, atUtc = DateTime.UtcNow }); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public int FailuresOf(string version) { lock (sync) return state.Failures.GetValueOrDefault(version); }

    public UpdateStatus Status() {
        RecoverInstalling();
        lock (sync) {
            var known = state.LatestVersion != null && AppVersion.TryParse(state.LatestVersion, out var l) ? l : null;
            var latest = offer?.Text ?? (known != null && known > o.Current ? state.LatestVersion : null);
            var shown = phase;
            if (phase == "idle" && latest != null) shown = "available";
            var canApply = !disposed && !Portable && !working && phase != "installing" && (offer != null || latest != null);
            // "Mais recente" só com consulta bem-sucedida e nenhuma versão nova; sem release (404) ou com erro, não há prova.
            var upToDate = latest == null && known != null && known <= o.Current && state.LastCheckedUtc != null && state.ErrorStreak == 0;
            return new(o.AutoEnabled(), AppVersion.Text(o.Current), shown, latest, reason, blockers, Portable, state.LastCheckedUtc, notice, canApply, working, upToDate);
        }
    }
    void Set(string newPhase, string? newReason = null, string[]? newBlockers = null) { lock (sync) { phase = newPhase; reason = newReason; blockers = newBlockers ?? []; } }
    (string Phase, string? Reason, string[] Blockers) Snapshot() { lock (sync) return (phase, reason, blockers); }

    // Reserva síncrona do trabalho: uma consulta/download/instalação por vez, e nada com o instalador já entregue.
    bool TryEnter() { lock (sync) { if (disposed || working || phase == "installing") return false; working = true; return true; } }
    void Leave() { lock (sync) working = false; }

    TimeSpan Spread(TimeSpan baseInterval) => baseInterval + TimeSpan.FromTicks((long)(o.MaxJitter.Ticks * Math.Clamp(o.Jitter(), 0, 1)));

    // Se o instalador desistiu sem trocar nada (result.json "aborted" deste mesmo envio) e o host segue aberto, sai de "installing".
    // Só "aborted": ali o instalador não mexeu em nada e só reabre o app depois que este sai, então não há risco de dois instaladores.
    void RecoverInstalling() {
        DateTime since; string? version;
        lock (sync) { if (phase != "installing" || installingUtc == null) return; since = installingUtc.Value; version = installingVersion; }
        try {
            var path = ResultPath(o.DataDirectory);
            if (!File.Exists(path)) return;
            var result = JsonSerializer.Deserialize<UpdateResult>(File.ReadAllText(path), LibraryJson.Options);
            if (result is not { Status: "aborted" } || result.To != version || result.AtUtc?.ToUniversalTime() < since) return;
            DeleteResult();
            lock (sync) {
                if (phase != "installing") return;
                installingUtc = null; Set("failed", result.Reason ?? "O instalador desistiu sem alterar nada.");
            }
            if (version != null) Backoff(version, false);
        } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
    }

    // Consulta a release. Automática: só com a opção ligada e fora do intervalo. Manual (Procurar agora): sempre, com uma folga curta.
    public async Task<UpdateStatus> Check(bool manual, CancellationToken ct = default) {
        if (!manual && !o.AutoEnabled()) return Status();
        ct.ThrowIfCancellationRequested();
        if (!TryEnter()) return Status();
        try {
            var now = o.Clock();
            if (!manual && state.NextCheckUtc is { } due && now < due) { }
            else if (manual && lastManualUtc is { } last && now - last < o.ManualCooldown) { }
            else {
                if (manual) lastManualUtc = now;
                await CheckCore(now, manual, ct, null);
            }
        } finally { Leave(); }
        return Status();
    }

    // Com a reserva já feita. Cancelamento ou qualquer exceção devolve a fase de antes (nada fica preso em "checking").
    async Task CheckCore(DateTime now, bool manual, CancellationToken ct, (string Phase, string? Reason, string[] Blockers)? previous) {
        var before = previous ?? Snapshot();
        Set("checking");
        try {
            string? etag;
            lock (sync) {
                // Sem oferta guardada não adianta o ETag: um 304 não traria o pacote de volta.
                var newer = state.LatestVersion != null && AppVersion.TryParse(state.LatestVersion, out var known) && known > o.Current;
                etag = newer && offer == null ? null : state.Etag;
            }
            var outcome = await checker.Check(o.Current, etag, ct);
            lock (sync) {
                state.LastCheckedUtc = now;
                switch (outcome.Kind) {
                    case CheckKind.Error:
                        state.ErrorStreak = Math.Min(state.ErrorStreak + 1, 1000); state.LastError = outcome.Reason;
                        state.NextCheckUtc = now + Spread(TimeSpan.FromTicks(Math.Min(TimeSpan.FromHours(24).Ticks, o.BackoffBase.Ticks << Math.Min(state.ErrorStreak - 1, 6))));
                        // Falha de uma consulta automática é silenciosa; só quem pediu vê o motivo.
                        if (manual) Set("failed", outcome.Reason); else Set("idle");
                        break;
                    case CheckKind.NotModified:
                        state.ErrorStreak = 0; state.NextCheckUtc = now + Spread(o.CheckInterval); Set("idle"); break;
                    case CheckKind.NoRelease:
                        // Sem release: nada de versão conhecida, oferta nem pacote guardado (o ETag, se veio, vale para esta mesma resposta).
                        state.ErrorStreak = 0; state.Etag = outcome.Etag; state.LatestVersion = null; offer = null; staged = null;
                        state.NextCheckUtc = now + Spread(o.CheckInterval); Set("idle"); break;
                    case CheckKind.UpToDate:
                        state.ErrorStreak = 0; state.Etag = outcome.Etag; state.LatestVersion = outcome.LatestVersion; offer = null; staged = null;
                        state.NextCheckUtc = now + Spread(o.CheckInterval); Set("idle"); break;
                    case CheckKind.Available:
                        state.ErrorStreak = 0; state.Etag = outcome.Etag; state.LatestVersion = outcome.LatestVersion;
                        if (offer == null || offer.Version != outcome.Offer!.Version) { staged = null; softFailures = 0; softVersion = null; nextDownloadUtc = null; }
                        offer = outcome.Offer; state.NextCheckUtc = now + Spread(o.CheckInterval); Set("idle"); break;
                }
            }
            SaveState();
        } catch {
            lock (sync) { if (phase == "checking") { phase = before.Phase; reason = before.Reason; blockers = before.Blockers; } }
            throw;
        }
    }

    static Fault Classify(Exception e) => e switch {
        InvalidDataException or JsonException or KeyNotFoundException or FormatException => Fault.Integrity,
        HttpRequestException or System.Security.Authentication.AuthenticationException or System.Net.Sockets.SocketException or OperationCanceledException => Fault.Network,
        IOException or UnauthorizedAccessException => Fault.Disk,
        _ => Fault.Other };

    // Registra a falha de uma versão e calcula a espera. Integridade entra em state.Failures (persistido, e 2 param o automático);
    // o resto só cresce o contador em memória.
    void Backoff(string version, bool counted) {
        int n;
        lock (sync) {
            if (counted) { n = state.Failures[version] = Math.Min(state.Failures.GetValueOrDefault(version) + 1, 1000); }
            else { if (softVersion != version) { softVersion = version; softFailures = 0; } n = softFailures = Math.Min(softFailures + 1, 1000); }
            nextDownloadUtc = o.Clock() + Spread(TimeSpan.FromTicks(Math.Min(TimeSpan.FromHours(12).Ticks, o.BackoffBase.Ticks << Math.Min(n - 1, 5))));
        }
        if (counted) SaveState();
    }

    static string FaultMessage(Fault fault, Exception e, string whenInstalling) => fault switch {
        Fault.Integrity => whenInstalling + e.Message,
        Fault.Network => "Sem conexão para baixar a atualização agora. Tentaremos de novo mais tarde.",
        Fault.Disk => "Não foi possível gravar ou ler a atualização no disco (confira o espaço livre e a permissão da pasta de dados).",
        _ => "Não foi possível baixar a atualização agora." };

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
            var package = UpdatePackage.Stage(zip, offer, directory, o.Runtime);
            lock (sync) { staged = package; nextDownloadUtc = null; softFailures = 0; softVersion = null; }
            Set("ready");
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { Set("idle"); throw; }
        catch (Exception e) when (e is not OutOfMemoryException) {
            var fault = Classify(e); var version = offer.Text;
            if (fault == Fault.Other) RuntimeDiagnostics.Report("update", "prepare-failed", e);
            Backoff(version, fault == Fault.Integrity);
            // Pacote ruim some; em falha de rede ou disco o que já estava baixado e válido fica.
            if (fault is Fault.Integrity or Fault.Other) try { if (Directory.Exists(directory)) Directory.Delete(directory, true); } catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            Set("failed", FaultMessage(fault, e, "O pacote baixado não passou na conferência. "));
            return false;
        }
    }

    // Instala a oferta guardada. Automática: só com falhas abaixo do limite e fora de espera. Manual (Atualizar agora): tenta sempre e explica o que impede.
    // Espera o trabalho terminar (o endpoint da Central usa StartApply, que responde na hora).
    public async Task<UpdateStatus> Apply(bool manual, CancellationToken ct = default) {
        if (!manual && !o.AutoEnabled()) return Status();
        ct.ThrowIfCancellationRequested();
        if (!TryEnter()) return Status();
        try { await Guard(() => ApplyCore(manual, ct, null), ct, true); }
        finally { Leave(); }
        return Status();
    }

    // Atualizar agora, em segundo plano: a reserva é feita antes de responder (dois cliques ou clique junto com o laço nunca geram
    // dois downloads), a resposta já mostra o trabalho e o resto segue com o token da vida do app, não o do pedido HTTP.
    public UpdateStatus StartApply(CancellationToken lifetime) {
        if (!TryEnter()) return Status();
        var launched = false;
        try {
            if (Portable) Set("idle", "Esta é uma cópia portátil: baixe a nova versão e atualize manualmente.");
            else {
                var previous = Snapshot(); var needCheck = offer == null;
                if (needCheck) Set("checking"); else if (staged == null) Set("downloading");
                job = Task.Run(() => RunJob(needCheck ? previous : null, lifetime));
                launched = true;
            }
        } finally { if (!launched) Leave(); }
        return Status();
    }
    async Task RunJob((string Phase, string? Reason, string[] Blockers)? check, CancellationToken lifetime) {
        try {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime, life.Token);
            await Guard(() => ApplyCore(true, cts.Token, check), cts.Token, false);
        } catch (Exception e) when (e is not OutOfMemoryException) {
            RuntimeDiagnostics.Report("update", "apply-job-failed", e);
            lock (sync) { if (phase != "installing") Set("failed", "Não foi possível concluir a atualização."); }
        } finally { Leave(); }
    }

    // Nenhuma exceção em segundo plano some: cancelamento sai da fase transitória; o resto é reportado e vira "failed".
    // Depois que o instalador foi entregue, a fase "installing" nunca é trocada.
    async Task Guard(Func<Task> work, CancellationToken ct, bool rethrowCancel) {
        try { await work(); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) {
            lock (sync) { if (phase is "checking" or "downloading") Set("idle"); }
            if (rethrowCancel) throw;
        }
        catch (Exception e) when (e is not OutOfMemoryException) {
            RuntimeDiagnostics.Report("update", "apply-failed", e);
            lock (sync) { if (phase != "installing") Set("failed", "Não foi possível concluir a atualização."); }
        }
    }

    // Com a reserva já feita. Sem oferta (app reaberto), a atualização manual consulta antes e segue no mesmo trabalho.
    async Task ApplyCore(bool manual, CancellationToken ct, (string Phase, string? Reason, string[] Blockers)? previousForCheck) {
        if (Portable) { Set("idle", "Esta é uma cópia portátil: baixe a nova versão e atualize manualmente."); return; }
        if (offer == null) {
            if (!manual) return;
            await CheckCore(o.Clock(), true, ct, previousForCheck);
            if (offer == null) {
                // Consulta que falhou já mostra o motivo; sem falha, explica que não há o que instalar.
                if (Snapshot().Phase != "failed") Set("idle", "Nenhuma atualização para instalar.");
                return;
            }
        }
        if (!manual && (FailuresOf(offer.Text) >= o.MaxFailures || nextDownloadUtc is { } wait && o.Clock() < wait)) return;
        // Automático ocupado não baixa 110 MB à toa: o manual baixa mesmo assim.
        if (!manual && staged == null && UpdateGate.Blockers(o.Signals).Count > 0) return;
        if (!await Prepare(manual, ct) || offer == null || staged == null) return;
        // Primeira olhada: sem trabalho jogado fora quando o app está ocupado.
        var first = UpdateGate.Blockers(o.Signals);
        if (first.Count > 0) { Set("ready", null, first.ToArray()); return; }
        var package = staged; var chosen = offer;
        string[]? late = null; Exception? failure = null; var started = false;
        try {
            await o.Exclusive(() => {
                // Último instante, já sob o portão do jogo: reconferir ociosidade, hash e release.json e só então executar.
                var now = UpdateGate.Blockers(o.Signals);
                if (now.Count > 0) { late = now.ToArray(); return; }
                UpdatePackage.Reverify(package, chosen, o.Runtime);
                o.Starter.Start(BuildStart(package));
                // Daqui em diante o instalador existe: nenhum erro muda mais a fase.
                started = true;
                lock (sync) { installingUtc = o.Clock(); installingVersion = package.Version; Set("installing"); }
                o.Shutdown();
            });
        }
        catch (Exception e) when (started) { RuntimeDiagnostics.Report("update", "after-installer-start", e); return; }
        catch (InvalidOperationException e) when (e.Message.Contains("jogo", StringComparison.OrdinalIgnoreCase)) { late = [e.Message]; }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException)) { failure = e; }
        if (started) return;
        if (late != null) { Set("ready", null, late); return; }
        lock (sync) staged = null;
        var fault = failure == null ? Fault.Other : Classify(failure);
        if (failure != null && fault == Fault.Other && failure is not (System.ComponentModel.Win32Exception or InvalidOperationException)) RuntimeDiagnostics.Report("update", "install-failed", failure);
        // Integridade conta; falha ao iniciar o processo ou ler o disco espera, sem contar, para o automático não repetir a cada minuto.
        Backoff(chosen.Text, fault == Fault.Integrity);
        Set("failed", fault == Fault.Integrity ? "O pacote baixado mudou antes da instalação: " + failure!.Message : "Não foi possível iniciar a atualização.");
    }

    public ProcessStartInfo BuildStart(StagedUpdate package) {
        var info = new ProcessStartInfo { FileName = o.PowerShell, WorkingDirectory = package.HelperDirectory, UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        // Argumentos separados, nunca montados numa string de comando.
        // O script é sempre o da versão NOVA (UpdatePackage.Stage o extrai do pacote), que conhece -Lan.
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", package.InstallScript,
            "-Quiet", "-Update", "-WaitPid", o.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture), "-TargetVersion", package.Version, "-Package", package.Zip })
            info.ArgumentList.Add(argument);
        if (o.Lan) info.ArgumentList.Add("-Lan");
        return info;
    }

    // Passo do laço do host. Desligado = nenhuma consulta e nenhum download.
    public async Task Tick(CancellationToken ct) {
        if (!o.AutoEnabled()) return;
        RecoverInstalling();
        await Check(false, ct);
        if (offer != null && !Portable) await Apply(false, ct);
    }

    // Laço do host: espera inicial para não pesar na abertura, depois um passo por minuto (o intervalo de consulta é decidido no estado).
    public void Start(TimeSpan initialDelay) {
        var stop = new CancellationTokenSource();
        lock (sync) { if (disposed || loopStop != null) { stop.Dispose(); return; } loopStop = stop; }
        var token = stop.Token;
        _ = Task.Run(async () => {
            try {
                await Task.Delay(initialDelay, token);
                while (!token.IsCancellationRequested) {
                    try { await Tick(token); } catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                    catch (Exception e) { RuntimeDiagnostics.Report("update", "tick-failed", e); }
                    await Task.Delay(TimeSpan.FromMinutes(1), token);
                }
            } catch (OperationCanceledException) { }
            finally { stop.Dispose(); }
        });
    }

    // Idempotente e seguro com trabalho em curso (inclusive chamado de dentro do Shutdown, na pilha do próprio instalador): só cancela;
    // nada que o trabalho em andamento use é descartado.
    public void Dispose() {
        CancellationTokenSource? stop;
        lock (sync) { if (disposed) return; disposed = true; stop = loopStop; loopStop = null; }
        try { stop?.Cancel(); } catch (ObjectDisposedException) { }
        try { life.Cancel(); } catch (ObjectDisposedException) { }
    }
}
