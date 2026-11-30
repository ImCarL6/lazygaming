using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace StreemuPlay;

// DWM mantém a superfície do jogo na GPU; o navegador desenha somente o menu
// transparente por cima. Nenhuma captura/JPEG/HTTP/decodificação por quadro.
public sealed class NativeDesktop(string directory, Uri origin, Func<nint> gameWindow) : IDisposable
{
    readonly TaskCompletionSource<nint> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    GlassWindow? form;
    Action? focusContent;
    Action? announceShown;
    Action? announceHidden;
    Action? announceCommand;
    Action? applyZoom;
    Action<string>? navigate;
    // A página avisa quando abriu sem conseguir a sessão do PC; o host reabre com token novo.
    public Action? SessionLost { get; set; }
    // Fechar toca no host: a página oculta pode ter tarefas adiadas pelo navegador.
    readonly System.Media.SoundPlayer? closeSound = LoadSound("launcher-close.wav");
    volatile bool live;
    object dimensions = new { };
    object scale = new { };
    string? issue;
    public object Status => new { engine = "webview2-dwm", live, dimensions, scale, issue };
    public Task<nint> Open(string url) {
        var ui = new Thread(() => {
            try {
                using var dpi = WindowFocus.PhysicalCoordinates();
                using var window = new GlassWindow(); form = window;
                using var surface = new GameSurface();
                using var web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.Transparent };
                focusContent = () => { if (WindowFocus.IsForeground(window.Handle)) web.Focus(); };
                // A página toca o som no primeiro quadro desenhado depois de visível (requestAnimationFrame).
                announceShown = () => { try { web.CoreWebView2?.PostWebMessageAsJson("{\"type\":\"launcher-shown\"}"); } catch (InvalidOperationException) { } };
                // Há um pedido do host para a página (abrir a Central): ela o busca em /api/launcher/command.
                announceCommand = () => { try { web.CoreWebView2?.PostWebMessageAsJson("{\"type\":\"launcher-command\"}"); } catch (InvalidOperationException) { } };
                announceHidden = () => { try { web.CoreWebView2?.PostWebMessageAsJson("{\"type\":\"launcher-hidden\"}"); } catch (InvalidOperationException) { } };
                window.Controls.Add(web); window.Owner = surface;
                window.Activated += (_, _) => web.Focus();
                using var timer = new System.Windows.Forms.Timer { Interval = 500 };
                bool desired = false;
                bool readingScale = false;
                string lastScale = "";
                async void RefreshScale() {
                    if (web.CoreWebView2 == null || readingScale) return;
                    var key = $"{window.Bounds}:{window.DeviceDpi}:{web.ClientSize}:{web.ZoomFactor}";
                    if (key == lastScale) return;
                    readingScale = true;
                    try {
                        var browser = await web.CoreWebView2.ExecuteScriptAsync("JSON.stringify({width:innerWidth,height:innerHeight,dpr:devicePixelRatio,viewportScale:visualViewport?visualViewport.scale:1})");
                        var decoded = JsonSerializer.Deserialize<string>(browser);
                        scale = new { dpi = WindowFocus.WindowDpi(window.Handle), managedDpi = window.DeviceDpi, awareness = WindowFocus.DpiAwareness(window.Handle),
                            formWidth = window.Width, formHeight = window.Height, webWidth = web.Width, webHeight = web.Height,
                            zoom = web.ZoomFactor, browser = decoded == null ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(decoded) };
                        lastScale = key;
                    } catch (Exception e) when (e is InvalidOperationException or JsonException or COMException) { }
                    finally { readingScale = false; }
                }
                void RefreshSurface() {
                    bool active = false;
                    try { active = desired && window.Visible && window.WindowState != FormWindowState.Minimized && surface.Present(gameWindow(), window.Bounds); }
                    catch (Exception e) { RuntimeDiagnostics.Report("launcher", "background-failed", e); issue = e.GetType().Name + ":" + e.HResult; }
                    if (!active) surface.Clear(); else dimensions = surface.Dimensions;
                    if (live == active) return;
                    live = active;
                    // O navegador pode estar fechando ou ter caído: avisar a página nunca derruba a thread da interface.
                    try { web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "background", active })); }
                    catch (Exception e) when (e is InvalidOperationException or COMException or ObjectDisposedException) { RuntimeDiagnostics.Report("launcher", "background-notify-failed", e); }
                }
                // Escala independente do display: área lógica de ~1080 de altura (limitada pela largura)
                // em 1080p, 1440p, 4K e ultrawide, qualquer DPI do Windows; recalcula ao mover/redimensionar.
                void ApplyZoom() {
                    if (web.CoreWebView2 == null || !window.Visible || window.WindowState == FormWindowState.Minimized) return;
                    var zoom = LauncherZoom(web.ClientSize.Width, web.ClientSize.Height, window.DeviceDpi);
                    if (zoom > 0 && Math.Abs(web.ZoomFactor - zoom) > 0.005) web.ZoomFactor = zoom;
                }
                applyZoom = ApplyZoom;
                // DPI/SizeChanged podem ocorrer no meio do layout do Form. Medir somente
                // depois desse ciclo; nunca usar o tamanho inicial da janela oculta.
                bool zoomQueued = false;
                void QueueZoom() {
                    if (!window.Visible || zoomQueued) return;
                    zoomQueued = true;
                    window.BeginInvoke(() => { zoomQueued = false; ApplyZoom(); });
                }
                web.SizeChanged += (_, _) => QueueZoom();
                window.DpiChanged += (_, _) => QueueZoom();
                window.VisibleChanged += (_, _) => RefreshSurface();
                window.LocationChanged += (_, _) => RefreshSurface();
                window.SizeChanged += (_, _) => RefreshSurface();
                window.FormClosed += (_, _) => Application.ExitThread();
                timer.Tick += (_, _) => { RefreshSurface(); RefreshScale(); };
                _ = window.Handle;
                window.BeginInvoke(async () => {
                    try {
                        var options = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required");
                        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(directory, "desktop-webview"), options);
                        await web.EnsureCoreWebView2Async(env);
                        var core = web.CoreWebView2;
                        core.Settings.AreDevToolsEnabled = false;
                        core.Settings.AreDefaultContextMenusEnabled = false;
                        core.Settings.AreHostObjectsAllowed = false;
                        core.Settings.IsStatusBarEnabled = false;
                        core.Settings.IsZoomControlEnabled = false;
                        // Página que caiu: a superfície do jogo é solta e a sessão é reaberta pelo host (token novo).
                        // Navegador que caiu não aceita mais navegar, e página que cai sem parar não pode recarregar para sempre:
                        // nesses casos a janela fecha e o próximo atalho cria outra do zero.
                        // Sem resposta por um tempo não é queda: o navegador costuma se recuperar sozinho; só fica registrado.
                        var crashes = new Queue<long>();
                        core.ProcessFailed += (_, e) => {
                            RuntimeDiagnostics.Report("launcher", "webview-process-failed", detail: new { kind = e.ProcessFailedKind.ToString(), reason = e.Reason.ToString(), exit = e.ExitCode });
                            if (e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)) return;
                            live = false; try { surface.Clear(); } catch (Exception clear) { RuntimeDiagnostics.Report("launcher", "background-failed", clear); }
                            long now = Environment.TickCount64; crashes.Enqueue(now);
                            while (now - crashes.Peek() > 120_000) crashes.Dequeue();
                            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited || crashes.Count > DesktopLauncher.MaxSessionRecoveries) {
                                ready.TrySetException(new InvalidOperationException("O painel do PC parou. Abra de novo."));
                                // Fora do evento: o controle não pode ser descartado enquanto avisa a queda.
                                try { window.BeginInvoke(window.Close); } catch (InvalidOperationException) { }
                                return;
                            }
                            try { SessionLost?.Invoke(); } catch (Exception lost) when (lost is InvalidOperationException or ObjectDisposedException) { }
                        };
                        core.NewWindowRequested += (_, e) => e.Handled = true;
                        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
                        core.NavigationStarting += (_, e) => { if (!SameOrigin(e.Uri, origin)) e.Cancel = true; };
                        core.WebMessageReceived += (_, e) => {
                            if (!SameOrigin(e.Source, origin)) return;
                            try {
                                using var message = JsonDocument.Parse(e.WebMessageAsJson);
                                var type = message.RootElement.GetProperty("type").GetString();
                                if (type == "session-lost") { SessionLost?.Invoke(); return; }
                                if (type != "background") return;
                                desired = message.RootElement.GetProperty("enabled").GetBoolean(); RefreshSurface();
                                // Confirmar mesmo se o estado não mudou (página reiniciada).
                                core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "background", active = live }));
                            } catch (Exception e2) when (e2 is JsonException or InvalidOperationException or KeyNotFoundException) { }
                        };
                        await core.AddScriptToExecuteOnDocumentCreatedAsync("if(window===window.top&&location.origin===" + JsonSerializer.Serialize(origin.GetLeftPart(UriPartial.Authority)) + "){Object.defineProperty(window,'SPNativeDesktop',{value:Object.freeze({background:function(enabled){chrome.webview.postMessage({type:'background',enabled:!!enabled});},sessionLost:function(){chrome.webview.postMessage({type:'session-lost'});}})});}");
                        core.NavigationCompleted += (_, e) => {
                            QueueZoom();
                            if (e.IsSuccess) { timer.Start(); ready.TrySetResult(window.Handle); }
                            else ready.TrySetException(new InvalidOperationException("Não foi possível carregar o painel do PC."));
                        };
                        navigate = core.Navigate;
                        core.Navigate(url);
                    } catch (Exception e) { RuntimeDiagnostics.Report("launcher", "prepare-failed", e); ready.TrySetException(new InvalidOperationException("Não foi possível preparar o painel nativo do PC.", e)); window.Close(); }
                });
                Application.Run();
            } catch (Exception e) { RuntimeDiagnostics.Report("launcher", "open-failed", e); ready.TrySetException(e); }
            finally { live = false; focusContent = null; announceShown = null; announceCommand = null; applyZoom = null; navigate = null; form = null; }
        }) { IsBackground = true, Name = "StreemuPlay desktop" };
        ui.SetApartmentState(ApartmentState.STA); ui.Start();
        return ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }
    // Fator de zoom do WebView2 para a área lógica de referência (1080 de altura; 1440 de largura mínima).
    public static double LauncherZoom(int width, int height, int dpi) {
        if (width < 640 || height < 360 || dpi <= 0) return 0;
        double scale = dpi / 96.0, zoom = Math.Min(height / 1080.0, width / 1440.0) / scale;
        return Math.Clamp(Math.Round(zoom, 3), 0.25, 5);
    }
    public static bool SameOrigin(string supplied, Uri expected) => Uri.TryCreate(supplied, UriKind.Absolute, out var uri) &&
        uri.Scheme == expected.Scheme && uri.Host == expected.Host && uri.Port == expected.Port && uri.UserInfo.Length == 0;
    public Task Show(Rectangle? bounds = null) => Dispatch(() => {
        var window = form!;
        window.WindowState = FormWindowState.Normal;
        if (bounds.HasValue) Place(window, bounds.Value);
        bool hidden = !window.Visible;
        window.Show();
        // Show pode atualizar o DPI/layout e restaurar os bounds gerenciados.
        // Reaplicar o destino na mesma thread antes de anunciar o primeiro quadro.
        if (bounds.HasValue) Place(window, bounds.Value);
        window.PerformLayout(); applyZoom?.Invoke();
        window.BringToFront(); focusContent?.Invoke();
        if (hidden) announceShown?.Invoke();
    });
    // Navegação completa (o host muda a query para não ser só troca de fragmento), sempre na origem do launcher.
    public Task Navigate(string url) => Dispatch(() => {
        if (!SameOrigin(url, origin)) throw new InvalidOperationException("Endereço fora da origem do launcher.");
        (navigate ?? throw new InvalidOperationException("O painel do PC ainda não carregou."))(url);
    });
    public Task NotifyCommand() => Dispatch(() => announceCommand?.Invoke());
    public Task FocusInput() => Dispatch(() => focusContent?.Invoke());
    public Task Align(Rectangle bounds) => Dispatch(() => { form!.WindowState = FormWindowState.Normal; Place(form, bounds); form.PerformLayout(); applyZoom?.Invoke(); });
    static void Place(Form window, Rectangle bounds) {
        // Mudar primeiro de monitor conclui WM_DPICHANGED antes de definir o tamanho.
        // Um único Bounds atravessando DPIs pode ter a largura sobrescrita pelo Form.
        window.Location = bounds.Location;
        window.Bounds = bounds;
    }
    public Task Hide() => Dispatch(() => {
        bool visible = form!.Visible; announceHidden?.Invoke(); form.Hide();
        // Nunca antes de sumir: aguarda a composição DWM que já não contém a janela.
        if (visible && closeSound != null) _ = Task.Run(() => { try { DwmFlush(); closeSound.Play(); } catch { } });
    });
    static System.Media.SoundPlayer? LoadSound(string name) {
        try { var player = new System.Media.SoundPlayer(Path.Combine(AppContext.BaseDirectory, "wwwroot", "assets", "audio", name)); player.Load(); return player; }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException) { return null; }
    }
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    Task Dispatch(Action action) {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = form;
        if (window == null || window.IsDisposed) return Task.FromException(new InvalidOperationException("O painel do PC foi fechado."));
        try { window.BeginInvoke(() => { try { action(); done.TrySetResult(); } catch (Exception e) { done.TrySetException(e); } }); }
        catch (InvalidOperationException e) { done.TrySetException(e); }
        return done.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }
    public void Dispose() { closeSound?.Dispose(); var window = form; try { if (window is { IsDisposed: false }) window.BeginInvoke(window.Close); } catch (InvalidOperationException) { } }

    sealed class GlassWindow : Form {
        public GlassWindow() { Text = Brand.Name + " — PC"; FormBorderStyle = FormBorderStyle.None; BackColor = Color.Black; StartPosition = FormStartPosition.Manual; TopMost = true; AutoScaleMode = AutoScaleMode.None; }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 }; Marshal.ThrowExceptionForHR(DwmExtendFrameIntoClientArea(Handle, ref margins)); }
        [StructLayout(LayoutKind.Sequential)] struct Margins { public int Left, Right, Top, Bottom; }
        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(nint window, ref Margins margins);
    }
    sealed class GameSurface : Form {
        nint thumbnail, source;
        public object Dimensions { get; private set; } = new { };
        public GameSurface() { Text = "StreemuPlay game surface"; FormBorderStyle = FormBorderStyle.None; BackColor = Color.Black; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; TopMost = true; Enabled = false; AutoScaleMode = AutoScaleMode.None; }
        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000080; return p; } }
        public bool Present(nint target, Rectangle bounds) {
            if (target == 0 || !IsWindow(target) || IsIconic(target)) return false;
            if (source != target) { Clear(); Marshal.ThrowExceptionForHR(DwmRegisterThumbnail(Handle, target, out thumbnail)); source = target; }
            Bounds = bounds;
            if (!GetClientRect(target, out var rect)) return false;
            var fit = Fit(rect.Right, rect.Bottom, bounds.Width, bounds.Height);
            Dimensions = new { sourceWidth = rect.Right, sourceHeight = rect.Bottom, renderedWidth = fit.Width, renderedHeight = fit.Height };
            if (fit.Width == 0 || fit.Height == 0) return false;
            var properties = new ThumbnailProperties { Flags = 1 | 4 | 8 | 16, Destination = new() { Left = fit.X, Top = fit.Y, Right = fit.Right, Bottom = fit.Bottom }, Opacity = 255, Visible = true, ClientOnly = true };
            Marshal.ThrowExceptionForHR(DwmUpdateThumbnailProperties(thumbnail, ref properties));
            if (!Visible) Show();
            return true;
        }
        public void Clear() { if (Visible) Hide(); if (thumbnail != 0) DwmUnregisterThumbnail(thumbnail); thumbnail = source = 0; }
        protected override void Dispose(bool disposing) { Clear(); base.Dispose(disposing); }
        [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct ThumbnailProperties { public uint Flags; public Rect Destination, Source; public byte Opacity; [MarshalAs(UnmanagedType.Bool)] public bool Visible; [MarshalAs(UnmanagedType.Bool)] public bool ClientOnly; }
        [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(nint destination, nint source, out nint thumbnail);
        [DllImport("dwmapi.dll")] static extern int DwmUpdateThumbnailProperties(nint thumbnail, ref ThumbnailProperties properties);
        [DllImport("dwmapi.dll")] static extern int DwmUnregisterThumbnail(nint thumbnail);
        [DllImport("user32.dll")] static extern bool GetClientRect(nint window, out Rect rect);
        [DllImport("user32.dll")] static extern bool IsWindow(nint window);
        [DllImport("user32.dll")] static extern bool IsIconic(nint window);
    }
    public static Rectangle Fit(int width, int height, int viewportWidth, int viewportHeight) {
        if (width <= 0 || height <= 0 || viewportWidth <= 0 || viewportHeight <= 0) return Rectangle.Empty;
        double scale = Math.Min(viewportWidth / (double)width, viewportHeight / (double)height);
        int w = (int)Math.Round(width * scale), h = (int)Math.Round(height * scale);
        return new((viewportWidth - w) / 2, (viewportHeight - h) / 2, w, h);
    }
}
