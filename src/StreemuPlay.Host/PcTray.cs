using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace StreemuPlay;

// Own STA/message loop: no visible window, no ownership of game/controller focus.
public sealed class PcTray : IDisposable
{
    readonly Thread thread;
    Control? dispatcher;
    volatile bool disposed;
    // central: a Central dentro do launcher (cai na web se não abrir); hub: a Central no navegador, para recuperação.
    public PcTray(Func<bool> enabled, Action<bool> setEnabled, Func<Task> launcher, Func<Task> central, Action hub, Func<Task> quit) {
        thread = new Thread(() => {
            try {
            using var control = new Control(); _ = control.Handle; dispatcher = control;
            using var context = new ApplicationContext();
            // O mesmo ícone da marca do exe (barra de tarefas); pausado é a versão em cinza.
            using var activeIcon = BrandIcon(gray: false);
            using var pausedIcon = BrandIcon(gray: true);
            using var menu = new ContextMenuStrip();
            using var icon = new NotifyIcon { Icon = activeIcon, Text = Brand.Name + " · Ativo", ContextMenuStrip = menu };
            var notices = new NoticePolicy();
            async Task Execute(Func<Task> action) {
                try { await action(); }
                catch (Exception e) {
                    RuntimeDiagnostics.Report("tray", "action-failed", e);
                    var message = e is InvalidOperationException ? e.Message : "Não foi possível concluir. Tente novamente.";
                    if (!disposed && notices.Accept(message,Environment.TickCount64)) {
                        try { icon.ShowBalloonTip(NoticePolicy.ReadingDuration(message),Brand.Name,message,ToolTipIcon.Info); }
                        catch (System.ComponentModel.Win32Exception) { } catch (InvalidOperationException) { }
                    }
                }
            }
            menu.Items.Add("Abrir launcher",null,async (_,_) => await Execute(launcher));
            menu.Items.Add(CentralItem,null,async (_,_) => await Execute(central));
            menu.Items.Add(RecoveryItem,null,(_,_) => hub());
            var toggle = new ToolStripMenuItem();
            toggle.Click += async (_,_) => await Execute(() => { setEnabled(!enabled()); Refresh(); return Task.CompletedTask; });
            menu.Items.Add(toggle); menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Sair do " + Brand.Name,null,async (_,_) => await Execute(quit));
            icon.DoubleClick += async (_,_) => await Execute(central);
            void Refresh() {
                bool running = enabled(); toggle.Text = running ? "Pausar funcionamento" : "Ativar funcionamento";
                toggle.Checked = running; icon.Icon = running ? activeIcon : pausedIcon;
                icon.Text = running ? Brand.Name + " · Ativo" : Brand.Name + " · Pausado";
            }
            using var timer = new System.Windows.Forms.Timer { Interval = 1000 };
            // Uma falha passageira (ícone ocupado, Explorer reiniciando) não pode congelar o estado da bandeja: tenta de novo a cada segundo.
            // Só desiste depois de falhas seguidas (janela já destruída), registrando a primeira.
            int failures = 0;
            timer.Tick += (_,_) => {
                try { Refresh(); failures = 0; }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or System.Runtime.InteropServices.ExternalException) {
                    if (++failures == 1) RuntimeDiagnostics.Report("tray", "refresh-failed", e);
                    if (failures >= 30) timer.Stop();
                }
            }; timer.Start(); Refresh();
            icon.Visible = !disposed;
            try { if (!disposed) System.Windows.Forms.Application.Run(context); }
            finally { icon.Visible = false; dispatcher = null; }
            } catch (Exception e) when (e is System.Runtime.InteropServices.ExternalException or InvalidOperationException or ArgumentException or IOException) { dispatcher = null; }
        }) { IsBackground = true, Name = "StreemuPlay tray" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
    }
    // Itens do menu. O principal abre a Central no app; o de recuperação abre a versão web, que não depende do WebView2 nem do controle.
    public const string CentralItem = "Central de configurações";
    public const string RecoveryItem = "Central no navegador (recuperação)";
    static Icon BrandIcon(bool gray) {
        var size = SystemInformation.SmallIconSize;
        using var source = typeof(PcTray).Assembly.GetManifestResourceStream("StreemuPlay.Host.app.ico") is { } stream ? new Icon(stream, size) : null;
        using var bitmap = new Bitmap(size.Width, size.Height);
        using (var g = Graphics.FromImage(bitmap)) {
            g.Clear(Color.Transparent); g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            using var image = source?.ToBitmap();
            if (image == null) { using var fill = new SolidBrush(Color.FromArgb(180,173,214)); g.FillEllipse(fill,0,0,size.Width-1,size.Height-1); }
            else if (!gray) g.DrawImage(image, 0, 0, size.Width, size.Height);
            else {
                using var attributes = new System.Drawing.Imaging.ImageAttributes();
                attributes.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix([[.3f,.3f,.3f,0,0],[.59f,.59f,.59f,0,0],[.11f,.11f,.11f,0,0],[0,0,0,.7f,0],[0,0,0,0,1]]));
                g.DrawImage(image, new Rectangle(0,0,size.Width,size.Height), 0,0,image.Width,image.Height, GraphicsUnit.Pixel, attributes);
            }
        }
        var handle = bitmap.GetHicon();
        try { using var original = Icon.FromHandle(handle); return (Icon)original.Clone(); }
        finally { DestroyIcon(handle); }
    }
    public void Dispose() {
        disposed = true;
        var control = dispatcher;
        try { if (control is { IsDisposed: false }) control.BeginInvoke(() => System.Windows.Forms.Application.ExitThread()); }
        catch (InvalidOperationException) { }
    }
    [DllImport("user32.dll")] static extern bool DestroyIcon(nint handle);
}
