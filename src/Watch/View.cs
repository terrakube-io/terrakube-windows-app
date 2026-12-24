using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using System.IO;
using static System.Windows.HorizontalAlignment;

namespace Terrakube;

internal sealed partial class Panel
{
    Brush Ink => Paint(settings.Dark ? "#F4F6FF" : "#182235");
    Brush Soft => Paint(settings.Dark ? "#B7C5DC" : "#52637B");
    Brush Sheet => Paint(settings.Dark ? "#192336" : "#EFF4FB");
    Brush Card => Paint(settings.Dark ? "#263349" : "#FFFFFF");
    Brush Accent => Paint(settings.Dark ? "#90CEFF" : "#075AA6");
    static SolidColorBrush Paint(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
    Brush Tone(string status) => status switch
    {
        "Failed" or "Policy" or "Non-compliant" or "FAILED" => Paint(settings.Dark ? "#FF939C" : "#B32240"),
        "Paused" or "Awaiting approval" or "WARNING" => Paint(settings.Dark ? "#FFCF80" : "#925400"),
        "Completed" or "No changes" or "Compliant" or "PASSED" => Paint(settings.Dark ? "#75DEAC" : "#08714D"),
        "Running" or "Queued" => Accent,
        "Drifted" => Paint(settings.Dark ? "#D9AFFF" : "#7544B0"),
        _ => Soft
    };
    static StackPanel Stack(params UIElement[] controls)
    {
        var panel = new StackPanel();
        foreach (var c in controls) panel.Children.Add(c);
        return panel;
    }
    static Grid Pair(UIElement left, UIElement right)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new());
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Grid.SetColumn(right, 1);
        grid.Children.Add(left); grid.Children.Add(right);
        return grid;
    }
    static UniformGrid Columns(params UIElement[] controls)
    {
        var grid = new UniformGrid { Rows = 1, Columns = controls.Length };
        foreach (var c in controls) grid.Children.Add(c);
        return grid;
    }
    TextBlock Text(string value, double size = 13, Brush? brush = null, bool bold = false, bool wrap = false) => new()
    {
        Text = value,
        FontSize = size,
        Foreground = brush ?? Ink,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Margin = new Thickness(2, 1, 2, 1),
        VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        TextTrimming = TextTrimming.CharacterEllipsis
    };
    TextBlock Hint(string text) => Text(text, 12, Soft);
    TextBlock Heading(string text)
    {
        var h = Text(text, 13, Ink, true); h.Margin = new Thickness(3, 10, 2, 5); return h;
    }
    Border Box(UIElement child, Brush? brush = null) => new()
    {
        Background = brush ?? Card,
        CornerRadius = new CornerRadius(7),
        Padding = new Thickness(9, 7, 9, 7),
        Margin = new Thickness(2),
        Child = child
    };
    Button Btn(UIElement child, string name, Action click, bool active = false)
    {
        var b = new Button
        {
            Content = child,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(2),
            Cursor = Cursors.Hand,
            ToolTip = name,
            Foreground = Ink,
            BorderThickness = new Thickness(1),
            BorderBrush = active ? Accent : Brushes.Transparent,
            Background = active ? Paint(settings.Dark ? "#224C72" : "#DAEBFF") : Card
        };
        AutomationProperties.SetName(b, name);
        b.Click += (_, _) => click();
        return b;
    }
    Button Btn(string title, Action click, bool active = false)
    {
        var text = Text(title, 13, active ? Accent : Ink, active); text.HorizontalAlignment = Center;
        return Btn(text, title, click, active);
    }
    Button Tool(string glyph, string name, Action action, bool active = false)
    {
        var text = Text(glyph, 15, active ? Accent : Ink);
        text.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        return Btn(text, name, action, active);
    }
    TextBlock Badge(string status)
    {
        var mark = status switch
        {
            "Completed" or "Compliant" or "PASSED" => "✓ ",
            "Failed" => "× ",
            "Drifted" => "⇄ ",
            "Paused" => "Ⅱ ",
            "Queued" => "◷ ",
            "Running" => "● ",
            "Awaiting approval" => "◷ ",
            _ => ""
        };
        return Text(mark + status, 12, Tone(status), true);
    }
    void Home(string target)
    {
        detail?.Cancel(); tab = target; project = null; run = null; filter = scope = ""; page = 0; Draw();
    }
    void Back()
    {
        if (editing)
        {
            if (operation != null) { operation.Cancel(); return; }
            if (!Connected) { Hide(); return; }
            editing = false; Save(); Home("Projects"); Schedule();
            if (dirty || updated == null) { dirty = false; snapshot = new([], []); updated = null; _ = Refresh(); }
        }
        else if (run != null) { detail?.Cancel(); run = null; Draw(); }
        else if (filter != "") { filter = ""; page = 0; Draw(); }
        else if (project != null) { project = null; page = returnPage; Draw(); }
        else Hide();
    }
    int returnPage;
    void Draw()
    {
        if (exiting) return;
        UpdateTray();
        Background = Sheet;
        Foreground = Ink;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        var top = new StackPanel();
        bool back = editing || run != null || project != null;
        var title = editing ? "Settings" : run != null ? "Run details" : project?.Name ?? "Terrakube Watch";
        var org = project?.Org ?? (settings.Watch.Count == 0 ? "No projects selected" : settings.Watch.Select(p => p.OrgId).Distinct().Count() > 1 ? "Multiple organizations" : settings.Watch[0].Org);
        var logo = new System.Windows.Controls.Image
        {
            Width = 26,
            Height = 26,
            Margin = new Thickness(4, 0, 9, 0),
            Source = Imaging.CreateBitmapSourceFromHIcon(tray.Icon!.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions())
        };
        var bar = new DockPanel { Margin = new Thickness(0, 2, 0, 9) };
        logo.ToolTip = "Badge counts failed runs and pending approvals";
        AutomationProperties.SetName(logo, $"{badges} failed runs or pending approvals");
        bar.Children.Add(back ? Tool("\uE72B", "Back", Back) : logo);
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        tools.Children.Add(Tool("\uE718", pinned ? "Unpin" : "Pin above other windows", () => { pinned = !pinned; Draw(); }, pinned));
        if (!editing) tools.Children.Add(Tool("\uE713", "Settings", Edit));
        tools.Children.Add(Tool("\uE711", "Hide to tray", HidePanel));
        DockPanel.SetDock(tools, Dock.Right); bar.Children.Add(tools);
        bar.Children.Add(Stack(Text(title, 16, Ink, true), Hint(demo ? "Offline demo · sample data" : editing ? "Connection and monitoring" : org)));
        top.Children.Add(bar);
        if (!editing && Connected && settings.Watch.Count > 0 && !back)
            top.Children.Add(Columns(new[] { "Projects", "Attention", "Activity" }.Select(t => Btn(t, () => Home(t), t == tab)).ToArray()));
        if (note != "") top.Children.Add(Box(Text(note, 12, Tone("Paused"), false, true)));
        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);
        if (editing && Connected)
        {
            var done = Btn(operation == null ? "Done" : "Cancel request", Back, true);
            DockPanel.SetDock(done, Dock.Bottom);
            root.Children.Add(done);
        }
        if (!editing && Connected)
        {
            var refresh = Btn(operation != null ? "Checking…" : "↻  Refresh", () => _ = Refresh());
            refresh.IsEnabled = operation == null;
            var foot = Pair(Hint((updated == null ? "No update yet" : "Updated · " + updated.Value.ToString("T")) + (pinned ? "   ·   Pinned" : "")), refresh);
            foot.Margin = new Thickness(1, 8, 1, 0); DockPanel.SetDock(foot, Dock.Bottom); root.Children.Add(foot);
        }
        var body = new StackPanel { Margin = new Thickness(0, 5, 0, 0) };
        if (editing || !Connected) Preferences(body);
        else if (run != null) RunPage(body, run);
        else if (settings.Watch.Count == 0) body.Children.Add(Btn("Choose projects in Settings", Edit));
        else Overview(body);
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Content = new Border { Background = Sheet, Child = root };
    }

    static bool Matches(Run r, string key) => key switch
    {
        "Failed" => r.Failed,
        "Approval" => r.Waiting,
        "In progress" => r.Active,
        "Drift alerts" => r.DriftAlert,
        "Policy" => r.PolicyAlert,
        "Paused" => r.Paused,
        _ => true
    };
    void Toggle(string key) { page = 0; filter = filter == key ? "" : key; Draw(); }
    void Overview(StackPanel body)
    {
        var list = snapshot.Runs.AsEnumerable();
        if (project != null) list = list.Where(r => r.Project.Key == project.Key).OrderBy(r => r.Priority);
        else if (tab == "Activity")
        {
            var scopes = new Dictionary<string, string> { { "", "All watched projects" } };
            foreach (var p in settings.Watch)
            {
                scopes[p.OrgId] = p.Org + " / All projects";
                scopes[p.Key] = p.Org + " / " + p.Name;
            }
            var picker = Picker(scopes, scope, x => { scope = x; filter = ""; page = 0; Draw(); });
            AutomationProperties.SetName(picker, "Activity scope");
            body.Children.Add(picker);
            list = list.Where(r => r.Id != null && (scope == "" || r.Project.Key == scope || r.Project.OrgId == scope));
        }
        var rows = list.ToList();
        bool attention = tab == "Attention";
        string[] keys = ["Failed", "Approval", attention || project != null && rows.Any(r => r.DriftAlert) ? "Drift alerts" : "In progress"];
        body.Children.Add(Columns(keys.Select(key =>
        {
            var color = Tone(key switch { "Approval" => "Awaiting approval", "In progress" => "Running", "Drift alerts" => "Drifted", _ => key });
            var count = rows.Count(r => Matches(r, key));
            var active = filter == key;
            var label = active ? "Clear filter" : "Filter by";
            var indicator = Text(active ? "✓" : "›", 18, Accent, true);
            return Btn(Pair(Stack(Text(count.ToString(), 20, color, true), Text(key, 12, Ink, true)), indicator),
                $"{label} {key} · {count}", () => Toggle(key), active);
        }).ToArray()));
        if (keys.Contains("In progress") && rows.Any(r => r.Active))
            body.Children.Add(Hint($"In progress · {rows.Count(r => r.Status == "Running")} running · {rows.Count(r => r.Status == "Queued")} queued"));
        if (attention) body.Children.Add(Columns(new[] { "Policy", "Paused" }.Select(key => Btn(key + " · " + rows.Count(r => Matches(r, key)), () => Toggle(key), filter == key)).ToArray()));
        if (filter != "")
        {
            body.Children.Add(Pair(Heading(filter), Btn("Show all", () => Toggle(filter))));
            rows = rows.Where(r => Matches(r, filter)).ToList();
        }
        else if (project != null)
        {
            var pending = rows.Where(r => r.Waiting).ToList();
            if (pending.Count > 0)
            {
                body.Children.Add(Heading("Pending approvals"));
                if (pending.All(r => r.Plan != null)) body.Children.Add(Plan(new(pending.Sum(r => r.Plan!.Create), pending.Sum(r => r.Plan!.Update), pending.Sum(r => r.Plan!.Destroy))));
                else body.Children.Add(Hint("Incomplete plan data"));
            }
            body.Children.Add(Heading($"Workspaces · {rows.Count}"));
        }
        else if (tab == "Projects")
        {
            var visible = settings.Watch;
            if (hideEmpty && updated != null)
            {
                var withRuns = rows.Where(r => r.Id != null).Select(r => r.Project.Key).ToHashSet();
                visible = settings.Watch.Where(p => withRuns.Contains(p.Key) || snapshot.Problems.ContainsKey(p.Key)).ToList();
            }
            var total = hideEmpty ? $"{visible.Count} of {settings.Watch.Count}" : settings.Watch.Count.ToString();
            body.Children.Add(Pair(Heading("Projects · " + total),
                Check("Hide projects with no runs", hideEmpty, value => { hideEmpty = value; page = 0; Draw(); })));
            if (visible.Count == 0) body.Children.Add(Box(Hint("No runs yet. Clear the checkbox to see all projects.")));
            Paginate(body, visible, 7, p => ProjectButton(p, rows.Where(r => r.Project.Key == p.Key).ToList()));
            var recent = rows.Where(r => r.Id != null).Take(3).ToList();
            if (recent.Count > 0) body.Children.Add(Pair(Heading("Recent runs"), Btn("View all ›", () => Home("Activity"))));
            foreach (var r in recent) body.Children.Add(RunButton(r));
            return;
        }
        else if (attention)
        {
            rows = rows.Where(r => r.Attention).OrderBy(r => r.Priority).ToList();
            body.Children.Add(Heading("Needs attention · " + rows.Count));
        }
        else body.Children.Add(Heading("Latest run per workspace"));
        if (rows.Count == 0) body.Children.Add(Box(Hint("No matching workspaces.")));
        Paginate(body, rows, 6, RunButton);
    }
    void Paginate<T>(StackPanel body, List<T> list, int size, Func<T, UIElement> make)
    {
        int pages = (list.Count + size - 1) / size;
        page = Math.Clamp(page, 0, Math.Max(pages - 1, 0));
        foreach (var item in list.Skip(page * size).Take(size)) body.Children.Add(make(item));
        if (pages <= 1) return;
        var prev = Tool("\uE76B", "Previous page", () => { page--; Draw(); });
        var nextButton = Tool("\uE76C", "Next page", () => { page++; Draw(); });
        prev.IsEnabled = page > 0; nextButton.IsEnabled = page + 1 < pages;
        var pager = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = Center };
        pager.Children.Add(prev); pager.Children.Add(Hint($"  {page + 1} / {pages}  ")); pager.Children.Add(nextButton);
        body.Children.Add(pager);
    }
    UIElement ProjectButton(Project p, List<Run> list)
    {
        var unassigned = p.Id == "unassigned";
        var name = Stack(Text(unassigned ? p.Org : p.Name, 13, Ink, true));
        if (unassigned) name.Children.Add(Hint(p.Name));
        else if (settings.Watch.Any(x => x.OrgId != p.OrgId)) name.Children.Add(Hint(p.Org));
        if (snapshot.Problems.TryGetValue(p.Key, out var issue)) return Box(Pair(name, Text(issue, 12, Tone("Paused"))));
        var info = new StackPanel { Orientation = Orientation.Horizontal };
        if (list.Any(r => r.DriftAlert)) info.Children.Add(Badge(list.Any(r => r.Paused) ? "Paused" : "Drifted"));
        var meter = new Grid { Width = 62, Height = 6, Margin = new Thickness(6) };
        foreach (var g in list.GroupBy(r => r.Status).OrderBy(g => g.Min(r => r.Priority)))
        {
            var rect = new Rectangle { Fill = Tone(g.Key), RadiusX = 2, RadiusY = 2, Margin = new Thickness(1, 0, 1, 0) };
            Grid.SetColumn(rect, meter.ColumnDefinitions.Count);
            meter.ColumnDefinitions.Add(new() { Width = new GridLength(g.Count(), GridUnitType.Star) });
            meter.Children.Add(rect);
        }
        info.Children.Add(meter);
        var first = list.OrderBy(r => r.Id == null).ThenBy(r => r.Priority).FirstOrDefault()?.Status;
        var text = first switch { null => updated == null ? "Loading" : "Empty", "Never executed" => "No runs", "Awaiting approval" => "Waiting", _ => first };
        info.Children.Add(Text((first != null && first != "Never executed" ? list.Count(r => r.Status == first) + " " : "") + text + "  ›", 12, Tone(first ?? ""), true));
        return Btn(Pair(name, info), p.Org + " / " + p.Name, () => { project = p; returnPage = page; page = 0; Draw(); });
    }
    UIElement RunButton(Run r)
    {
        var title = Text(r.Workspace, 13, Ink, true);
        var status = tab == "Attention" ? r.Alert : r.Status;
        var meta = string.Join(" · ", new[] { r.Id == null ? "" : "#" + r.Id, project == null ? settings.Watch.Any(p => p.OrgId != r.Project.OrgId) ? r.Project.Org + " / " + r.Project.Name : r.Project.Name : "", status != r.Status ? r.Status : "" }.Where(t => t != ""));
        var row = Stack(Pair(title, Badge(status)), Pair(Hint(meta), Hint(r.Age)));
        if (r.Paused) row.Children.Add(Text(PauseReason(r), 12, Tone("Paused")));
        if (r.Drift == "drifted") row.Children.Add(Text("Drift detected  " + r.DriftChanges, 12, Tone("Drifted")));
        if (r.PolicyAlert) row.Children.Add(Text("Workspace non-compliant", 12, Tone("Failed")));
        if (!r.DriftAlert && !r.PolicyAlert && r.Plan != null && (project != null || tab == "Activity" || r.Waiting)) row.Children.Add(Hint(r.Plan.ToString()));
        return Btn(row, r.Project.Org + " / " + r.Workspace + " · " + status, () => _ = Inspect(r));
    }
    static string PauseReason(Run r) => "Checks paused" + (r.Failures > 0 ? $" · {r.Failures} consecutive failures" : "");
    UIElement Plan(Changes p) => Columns(Box(Stack(Text("+" + p.Create, 18, Tone("Completed"), true), Hint("Create"))),
        Box(Stack(Text("~" + p.Update, 18, Tone("Paused"), true), Hint("Update"))),
        Box(Stack(Text("−" + p.Destroy, 18, Tone("Failed"), true), Hint("Destroy"))));
    void RunPage(StackPanel body, Run r)
    {
        var c = body.Children;
        c.Add(Hint(r.Project.Org + " / " + r.Project.Name));
        c.Add(Text(r.Workspace, 18, Ink, true, true));
        c.Add(Pair(Hint((r.Id == null ? "" : "#" + r.Id + " · ") + r.Created?.LocalDateTime.ToString("g")), Badge(r.Status)));
        if (r.Paused) c.Add(Box(Text(PauseReason(r), 13, Tone("Paused"), true)));
        if (r.Drift == "drifted")
        {
            c.Add(Heading("Drift detected · changes to restore configuration"));
            if (r.DriftChanges != null) c.Add(Plan(r.DriftChanges));
        }
        else if (r.Drift != null) c.Add(Hint("Workspace drift · " + r.Drift.Replace('_', ' ')));
        if (r.Id != null && !(r.Drift == "drifted" && r.DriftChanges != null && r.DriftJob == r.Id && r.DriftChanges == r.Plan))
        {
            c.Add(Heading("Terraform plan"));
            c.Add(r.Plan != null ? Plan(r.Plan) : Hint(r.Status switch
            {
                "Queued" => "Waiting for execution",
                "Running" => "Waiting for plan results",
                _ => "Plan summary unavailable"
            }));
        }
        c.Add(Heading("Governance"));
        if (r.Id != null)
        {
            var policy = details?.Policy;
            if (r.Active && policy is null or "No result")
                policy = r.Status == "Queued" ? "Waiting for execution" : "Pending";
            c.Add(Box(Pair(Text("Run policy"), Badge(policy ?? "Loading…"))));
        }
        var compliance = r.Compliance.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ? "Not reported" : r.Compliance;
        c.Add(Box(Pair(Text("Workspace compliance"), Badge(compliance))));
        if (details?.Cost != null)
        {
            c.Add(Heading("Infracost · monthly estimate")); c.Add(Box(Text(details.Cost, 14, Ink, true, true)));
            if (details.Unpriced > 0) c.Add(Hint(details.Unpriced + " resources without pricing"));
        }
        if (r.Id != null)
        {
            var open = Btn(demo ? "Run links disabled in demo" : "Open run #" + r.Id + " in Terrakube  ↗", () => Open(r.Link(settings.Web)), true);
            open.IsEnabled = !demo; c.Add(open);
        }
    }
}
