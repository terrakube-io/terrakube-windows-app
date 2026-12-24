using System.Windows;
using System.IO;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using System.Diagnostics;

namespace Terrakube;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        bool smoke = args.Contains("--smoke-test"), demo = smoke || args.Contains("--demo");
        using var mutex = new Mutex(true, @"Local\TerrakubeWatch" + (smoke ? ".smoke" : demo ? ".demo" : ""), out var first);
        if (!first)
        {
            MessageBox.Show("Terrakube Watch is already running. Look for the purple cube in the notification area.");
            return 0;
        }
        try
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var panel = new Panel(demo);
            app.Startup += async (_, _) =>
            {
                try
                {
                    await panel.Start(args.Contains("--background"));
                    if (smoke) { await Dispatcher.Yield(DispatcherPriority.ApplicationIdle); panel.Smoke(); panel.Exit(); }
                }
                catch (Exception e)
                {
                    if (smoke) { File.WriteAllText("smoke-error.txt", e.ToString()); panel.Exit(1); }
                    else { MessageBox.Show(Problem.Explain(e)); panel.Exit(1); }
                }
            };
            return app.Run();
        }
        catch (Exception e)
        {
            if (smoke) File.WriteAllText("smoke-error.txt", e.ToString());
            else MessageBox.Show("Terrakube Watch could not start. " + Problem.Explain(e));
            return 1;
        }
    }
}

internal sealed partial class Panel : Window
{
    readonly Forms.NotifyIcon tray = new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly bool demo;
    Settings settings;
    Session? session;
    Api? api;
    List<Project> catalog = [];
    Snapshot snapshot = new([], []);
    DateTimeOffset? updated;
    DateTimeOffset next = DateTimeOffset.MaxValue;
    CancellationTokenSource? operation, detail;
    bool pinned, editing, exiting, dirty, signingIn;
    string note = "", tab = "Projects", filter = "", search = "", organization = "", scope = "";
    bool only, hideEmpty;
    string? draftAddress, draftWeb;
    int page;
    Project? project;
    Run? run;
    Details? details;
    bool Connected => demo || session != null;
    int badges = -1;
    bool denied;

    public Panel(bool offline)
    {
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Controls.xaml", UriKind.Absolute)
        });
        demo = offline;
        settings = demo ? new Settings { Watch = Sample.Projects.Take(7).ToList() } : Settings.Load();
        Title = demo ? "Terrakube Watch · Demo" : "Terrakube Watch";
        WindowStyle = WindowStyle.None;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Width = 458;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SizeChanged += (_, _) => Position();
        Deactivated += (_, _) => { if (!pinned && !editing) Hide(); };
        Closing += (_, e) => { if (!exiting) { e.Cancel = true; HidePanel(); } };
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { Back(); e.Handled = true; } };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Show dashboard", null, (_, _) => ShowPanel());
        menu.Items.Add("Refresh", null, async (_, _) => await Refresh());
        menu.Items.Add("Settings", null, (_, _) => { ShowPanel(); Edit(); });
        if (!demo) menu.Items.Add("Sign out", null, (_, _) => SignOut("Signed out."));
        menu.Items.Add("Exit", null, (_, _) => Exit());
        tray.ContextMenuStrip = menu;
        tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) { if (IsVisible) HidePanel(); else ShowPanel(); } };
        tray.MouseDoubleClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left && !demo && Connected) Open(settings.Web); };
        tray.BalloonTipClicked += (_, _) => { Home("Attention"); ShowPanel(); };
        timer.Tick += async (_, _) =>
        {
            if (session?.Expires <= DateTimeOffset.UtcNow) { SignOut("Session expired. Sign in again.", true); return; }
            if (DateTimeOffset.UtcNow >= next && operation == null && !editing) await Refresh();
        };
    }

    async Task StartCore()
    {
        if (!demo && settings.Endpoint != "")
        {
            session = Vault.Load(settings.Endpoint);
            if (session != null)
            {
                if (session.Expires <= DateTimeOffset.UtcNow) SignOut("Session expired. Sign in again.", true);
                else api = new Api(settings.Endpoint, session.Token);
            }
        }
        if (demo) catalog = Sample.Projects.ToList();
        Draw(); tray.Visible = true; timer.Start();
        if (!Connected) Edit();
        if (Connected && settings.Watch.Count == 0) Edit();
        if (Connected && !editing) await Refresh();
    }
    public async Task Start(bool background)
    {
        var init = StartCore();
        if (!background) ShowPanel();
        await init;
    }
    void HidePanel()
    {
        // A hidden preferences page must not suspend the configured refresh timer.
        if (editing && Connected)
        {
            operation?.Cancel();
            operation = null;
            Back();
        }
        Hide();
    }
    void ShowPanel()
    {
        if (!editing) Draw();
        Position(); Show(); Position(); Activate();
    }
    void Position()
    {
        var screen = Forms.Screen.FromPoint(Forms.Cursor.Position);
        var area = screen.WorkingArea;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        MaxHeight = Math.Max(260, Math.Min(812, area.Height / dpi.DpiScaleY - 24));
        Left = area.Right / dpi.DpiScaleX - Width - 12;
        Top = Math.Max(area.Top / dpi.DpiScaleY + 8, area.Bottom / dpi.DpiScaleY - ActualHeight - 12);
    }
    public void Exit(int code = 0)
    {
        exiting = true; timer.Stop(); operation?.Cancel(); detail?.Cancel();
        api?.Dispose(); tray.Visible = false; tray.Icon?.Dispose(); tray.ContextMenuStrip?.Dispose(); tray.Dispose();
        Application.Current.Shutdown(code);
    }
    void Open(string uri)
    {
        try { Process.Start(new ProcessStartInfo(Api.Endpoint(uri)) { UseShellExecute = true }); }
        catch { Notify("Unable to open the default browser."); }
    }
    void Notify(string text) => tray.ShowBalloonTip(5000, "Terrakube Watch", text, Forms.ToolTipIcon.Info);
    void UpdateTray()
    {
        int count = snapshot.Runs.Count(r => r.Failed || r.Waiting);
        if (badges != count)
        {
            var old = tray.Icon; tray.Icon = TrayArt.Make(count); old?.Dispose(); badges = count;
        }
        tray.Text = Title + (!Connected ? " · Sign in" : $" · {count} failed or awaiting approval");
    }
    void Save()
    {
        if (demo) return;
        try { settings.Save(); }
        catch { note = "Could not save settings in LocalAppData."; }
    }
    void SignOut(string reason, bool notify = false)
    {
        if (demo) return;
        operation?.Cancel(); operation = null; detail?.Cancel(); detail = null;
        signingIn = false; api?.Dispose(); api = null; session = null;
        if (settings.Endpoint != "")
        {
            try { Vault.Clear(settings.Endpoint); } catch (Problem p) { reason = p.Message; }
        }
        snapshot = new([], []); catalog = []; updated = null; next = DateTimeOffset.MaxValue;
        draftAddress = draftWeb = null;
        note = reason; dirty = false; editing = true; Home("Projects");
        if (notify) Notify(note);
    }

    async Task SignIn(string address, string web)
    {
        if (operation != null) return;
        draftAddress = address;
        draftWeb = web;
        using var task = operation = new CancellationTokenSource();
        try
        {
            var endpoint = Api.Endpoint(address.Trim());
            var ui = Api.Web(endpoint, web.Trim());
            signingIn = true; note = "Finish sign-in in your browser."; Draw();
            var grant = await Login.Start(endpoint, href => Process.Start(new ProcessStartInfo(href) { UseShellExecute = true }), task.Token);
            if (task.IsCancellationRequested) return;
            Vault.Store(endpoint, grant);
            if (settings.Endpoint != endpoint) settings.Watch.Clear();
            settings.Endpoint = endpoint; settings.Web = ui;
            draftAddress = draftWeb = null;
            session = grant; api = new Api(endpoint, grant.Token); note = ""; Save();
        }
        catch (Exception e) { if (operation == task) note = Problem.Explain(e, address.Trim()); }
        finally { if (operation == task) { operation = null; signingIn = false; if (!exiting) Draw(); } }
        if (Connected && !exiting) { dirty = true; ShowPanel(); await LoadCatalog(); }
    }

    void Edit()
    {
        if (editing) return;
        if (operation != null) { operation.Cancel(); operation = null; dirty = true; }
        editing = true; search = organization = ""; only = false;
        detail?.Cancel(); run = null; project = null; scope = filter = ""; page = 0;
        Draw();
        if (Connected && !demo && catalog.Count == 0 && operation == null) _ = LoadCatalog();
    }
    async Task LoadCatalog()
    {
        if (api == null || operation != null) return;
        using var task = operation = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            note = "Loading organizations…"; Draw();
            var result = await api.Projects(task.Token);
            if (task.IsCancellationRequested) return;
            catalog = result.Projects;
            note = result.Partial ? "Some organizations denied access (403)." : catalog.Count == 0 ? "No visible projects." : "";
            if (result.Partial) Notify(note);
            organization = "";
        }
        catch (Problem p) when (p.Code == 401 && operation == task) { SignOut(p.Message, true); }
        catch (Exception e) { if (operation == task) note = Problem.Explain(e, settings.Endpoint); }
        finally { if (operation == task) { operation = null; if (!exiting) Draw(); } }
    }

    async Task Refresh()
    {
        if (operation != null || !Connected || editing || exiting) return;
        using var task = operation = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            note = ""; Draw();
            var fresh = demo ? Sample.Snapshot() : await api!.Read(settings.Watch.ToArray(), task.Token);
            if (operation != task || task.IsCancellationRequested || exiting) return;
            if (demo) fresh.Runs.RemoveAll(r => !settings.Watch.Contains(r.Project));
            if (settings.Notify && updated != null && fresh.Runs.Any(r => (r.Failed || r.Waiting) &&
                !snapshot.Runs.Any(x => x.WorkspaceId == r.WorkspaceId && x.Id == r.Id && x.Status == r.Status)))
                Notify("A workspace needs attention.");
            if (fresh.Problems.Count > 0)
            {
                note = "Some projects are unavailable. Review the watchlist.";
                if (!denied && fresh.Problems.Values.Any(x => x.Contains("403"))) Notify("Access denied (403). Check permissions.");
            }
            denied = fresh.Problems.Values.Any(x => x.Contains("403"));
            snapshot = fresh; updated = DateTimeOffset.Now;
            if (run != null)
            {
                var current = snapshot.Runs.FirstOrDefault(r => r.WorkspaceId == run.WorkspaceId && r.Project.Key == run.Project.Key && r.Id == run.Id);
                if (current == null) { detail?.Cancel(); run = null; }
                else _ = Inspect(current);
            }
        }
        catch (Problem p) when (p.Code == 401 && operation == task) { SignOut(p.Message, true); }
        catch (Exception e) { if (operation == task) note = Problem.Explain(e, settings.Endpoint); }
        finally
        {
            if (operation == task)
            {
                operation = null; Schedule();
                if (!exiting) { if (!editing) Draw(); else UpdateTray(); }
            }
        }
    }
    void Schedule()
    {
        int seconds = settings.Interval;
        if (settings.Live && note == "" && snapshot.Runs.Any(r => r.Active)) seconds = Math.Min(seconds, 15);
        next = seconds == 0 || settings.Watch.Count == 0 ? DateTimeOffset.MaxValue : DateTimeOffset.Now.AddSeconds(seconds);
    }
    async Task Inspect(Run item)
    {
        detail?.Cancel(); run = item; details = null; Draw();
        if (item.Id == null) return;
        using var task = detail = new CancellationTokenSource();
        try
        {
            var data = demo ? Sample.Context(item) : await api!.Context(item.Id, task.Token);
            if (!task.IsCancellationRequested) details = data;
        }
        catch (Problem p) when (p.Code == 401 && !task.IsCancellationRequested) { SignOut(p.Message, true); }
        catch (Exception e)
        {
            if (!task.IsCancellationRequested)
            {
                details = new(e switch
                {
                    Problem { Code: 403 } => "Access denied (403)",
                    Problem { Code: 404 } when item.Active => "No result",
                    _ => "Unavailable"
                });
                if (e is Problem { Code: 403 }) Notify("Run details denied (403).");
            }
        }
        finally { if (detail == task) { detail = null; if (!task.IsCancellationRequested && !exiting) Draw(); } }
    }
}
