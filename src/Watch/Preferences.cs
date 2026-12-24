using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;

namespace Terrakube;

internal sealed partial class Panel
{
    ComboBox Picker(Dictionary<string, string> items, string current, Action<string> changed)
    {
        var box = new ComboBox
        {
            ItemsSource = items,
            DisplayMemberPath = "Value",
            SelectedValuePath = "Key",
            SelectedValue = current,
            Margin = new Thickness(2, 3, 2, 5),
            Padding = new Thickness(6),
            FontSize = 13
        };
        box.SelectionChanged += (_, _) => { if (box.SelectedValue is string value) changed(value); };
        return box;
    }
    CheckBox Check(string title, bool on, Action<bool> changed)
    {
        var c = new CheckBox
        {
            Content = title,
            Margin = new Thickness(4, 5, 2, 5),
            Foreground = Ink,
            IsChecked = on,
            VerticalContentAlignment = VerticalAlignment.Center,
            FontSize = 13
        };
        c.Click += (_, _) => changed(c.IsChecked == true);
        return c;
    }
    static TextBox Input(string value) => new() { Text = value, Margin = new Thickness(2, 3, 2, 5), Padding = new Thickness(7), FontSize = 13 };
    void Preferences(StackPanel body)
    {
        var c = body.Children;
        if (!Connected)
        {
            c.Add(Heading("Connect to Terrakube"));
            c.Add(Text("Sign in with your browser using the Terraform / OpenTofu CLI login. Choose a short lifetime. The token may carry your full account permissions.", 13, Soft, false, true));
            var address = Input(draftAddress ?? settings.Endpoint);
            var ui = Input(draftWeb ?? settings.Web);
            AutomationProperties.SetName(address, "HTTPS API base");
            AutomationProperties.SetName(ui, "HTTPS web UI base");
            address.IsEnabled = ui.IsEnabled = !signingIn;
            c.Add(Heading("HTTPS API base · include /api on shared hosts")); c.Add(address);
            c.Add(Heading("HTTPS web UI base · optional on shared hosts")); c.Add(ui);
            if (signingIn) c.Add(Btn("Cancel sign-in", () => operation?.Cancel()));
            else c.Add(Btn(draftAddress == null ? "Sign in with browser  ↗" : "Retry sign-in  ↗", () => _ = SignIn(address.Text, ui.Text), true));
            c.Add(Text("The token stays in Windows Credential Manager for this logon session.", 12, Soft, false, true));
            if (!signingIn) c.Add(Btn("Open offline demo", () =>
            {
                try { System.Diagnostics.Process.Start(Environment.ProcessPath!, "--demo"); Hide(); }
                catch { Notify("Start TerrakubeWatch.exe --demo to open the offline example."); }
            }));
            return;
        }
        if (!demo)
        {
            c.Add(Pair(Stack(Hint(settings.Endpoint), Hint("Expires " + session!.Expires.LocalDateTime.ToString("g"))), Btn("Sign out", () => SignOut("Signed out."))));
        }
        c.Add(Heading("Monitoring"));
        c.Add(Picker(new() { ["0"] = "Manual only", ["15"] = "Every 15 seconds", ["30"] = "Every 30 seconds", ["60"] = "Every minute", ["300"] = "Every 5 minutes", ["900"] = "Every 15 minutes" },
            settings.Interval.ToString(), s => { settings.Interval = int.Parse(s); Save(); }));
        c.Add(Check("Refresh every 15 seconds during active runs", settings.Live, b => { settings.Live = b; Save(); }));
        c.Add(Check("Notify on new failures and approvals", settings.Notify, b => { settings.Notify = b; Save(); }));
        c.Add(Check("Dark theme", settings.Dark, b => { settings.Dark = b; Save(); Draw(); }));
        if (!demo)
        {
            try
            {
                c.Add(Check("Start at Windows sign-in", Startup.Enabled, b =>
                {
                    try { Startup.Set(b); } catch { note = "Windows could not update startup settings."; Draw(); }
                }));
            }
            catch { c.Add(Hint("Startup settings unavailable")); }
        }
        var heading = Heading("Watchlist");
        var reload = Btn(operation != null ? "Loading…" : "Reload", () => _ = LoadCatalog());
        reload.IsEnabled = !demo && operation == null;
        c.Add(Pair(heading, reload));
        var projects = catalog.UnionBy(settings.Watch, p => p.Key).OrderBy(p => p.Org).ThenBy(p => p.Name).ToList();
        var orgs = new Dictionary<string, string> { { "", "All organizations" } };
        foreach (var p in projects) orgs[p.OrgId] = p.Org;
        var choices = new StackPanel();
        var searchBox = Input(search);
        AutomationProperties.SetName(searchBox, "Find organizations or projects");
        var count = Hint("");
        var available = catalog.Select(p => p.Key).ToHashSet();
        int index = 0;
        void SetMatches(List<Project> matches, bool watch)
        {
            var keys = matches.Select(p => p.Key).ToHashSet();
            if (watch)
            {
                var selected = settings.Watch.Select(p => p.Key).ToHashSet();
                settings.Watch.AddRange(matches.Where(p => available.Contains(p.Key) && selected.Add(p.Key)));
            }
            else
            {
                settings.Watch.RemoveAll(p => keys.Contains(p.Key));
                projects.RemoveAll(p => keys.Contains(p.Key) && !available.Contains(p.Key));
            }
            dirty = true;
            Save();
            Fill();
        }
        void Fill()
        {
            heading.Text = "Watchlist · " + settings.Watch.Count + " selected";
            choices.Children.Clear();
            var selected = settings.Watch.Select(p => p.Key).ToHashSet();
            var matches = projects.Where(p => (organization == "" || organization == p.OrgId) &&
                (!only || selected.Contains(p.Key)) && (p.Org + " " + p.Name).Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
            index = Math.Clamp(index, 0, Math.Max(0, (matches.Count - 1) / 6));
            count.Text = $"{matches.Count} " + (matches.Count == 1 ? "match" : "matches");
            var select = Btn($"Select all ({matches.Count})", () => SetMatches(matches, true));
            var clear = Btn("Clear matching", () => SetMatches(matches, false));
            select.ToolTip = "Select all available matches across every page";
            clear.ToolTip = "Remove all matching selections across every page";
            select.IsEnabled = matches.Any(p => available.Contains(p.Key) && !selected.Contains(p.Key));
            clear.IsEnabled = matches.Any(p => selected.Contains(p.Key));
            choices.Children.Add(Columns(select, clear));
            if (matches.Count == 0) choices.Children.Add(Box(Hint(only ? "No selected projects match these filters." : "No matching projects.")));
            foreach (var p in matches.Skip(index * 6).Take(6))
            {
                bool missing = !available.Contains(p.Key);
                var toggle = Check(p.Name, selected.Contains(p.Key), b =>
                {
                    settings.Watch.RemoveAll(item => item.Key == p.Key);
                    if (b) settings.Watch.Add(p);
                    else if (missing) projects.Remove(p);
                    dirty = true; Save(); Fill();
                });
                toggle.ToolTip = p.Org + " / " + p.Name;
                toggle.Content = Text(p.Name);
                AutomationProperties.SetName(toggle, p.Org + " / " + p.Name);
                var org = Hint(p.Org);
                org.MaxWidth = 145;
                var row = Pair(toggle, org);
                var card = Box(missing ? Stack(row, Hint("Unavailable · uncheck to remove")) : row);
                card.Padding = new Thickness(6, 2, 8, 2);
                choices.Children.Add(card);
            }
            if (matches.Count > 6)
            {
                var prev = Btn("‹ Previous", () => { index--; Fill(); });
                var more = Btn("Next ›", () => { index++; Fill(); });
                prev.IsEnabled = index > 0; more.IsEnabled = (index + 1) * 6 < matches.Count;
                choices.Children.Add(Columns(prev, Hint($"Page {index + 1} / {(matches.Count + 5) / 6}"), more));
            }
        }
        var orgPicker = Picker(orgs, organization, x => { organization = x; index = 0; Fill(); });
        AutomationProperties.SetName(orgPicker, "Organization");
        c.Add(orgPicker);
        c.Add(Hint("Find organizations or projects"));
        c.Add(searchBox);
        searchBox.TextChanged += (_, _) => { search = searchBox.Text.Trim(); index = 0; Fill(); };
        c.Add(Pair(Check("Selected only", only, b => { only = b; index = 0; Fill(); }), count));
        c.Add(choices); Fill();
    }

    // Exercise the actual published WPF controls with isolated, deterministic sample data.
    public void Smoke()
    {
        var targetName = "https://" + Guid.NewGuid().ToString("N") + ".invalid";
        var example = new Session("synthetic-only", DateTimeOffset.FromUnixTimeSeconds(2000000000));
        try
        {
            Vault.Store(targetName, example);
            var result = Vault.Load(targetName);
            if (result?.Token != example.Token || result.Expires != example.Expires) throw new InvalidOperationException("Session persistence failed");
        }
        finally { Vault.Clear(targetName); }
        if (Vault.Load(targetName) != null) throw new InvalidOperationException("Session was not cleared");
        if (!demo || snapshot.Runs.Count != 15) throw new InvalidOperationException("Demo did not load");
        void Capture(string name)
        {
            UpdateLayout();
            if (ActualWidth < 400 || ActualHeight < 120) throw new InvalidOperationException("Unexpected panel bounds");
            Directory.CreateDirectory("screens");
            var target = new RenderTargetBitmap((int)Math.Ceiling(ActualWidth), (int)Math.Ceiling(ActualHeight), 96, 96, PixelFormats.Pbgra32);
            target.Render((Visual)Content);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(target));
            using var stream = File.Create("screens/" + name + ".png");
            png.Save(stream);
        }
        Capture("projects");
        Home("Attention"); Capture("attention");
        Toggle("Drift alerts"); Capture("drift");
        Home("Activity"); Capture("activity");
        _ = Inspect(snapshot.Runs.Single(r => r.Status == "Queued")); Capture("queued");
        Back();
        Home("Projects"); project = settings.Watch[1]; Draw(); Capture("workspaces");
        _ = Inspect(snapshot.Runs.First(r => r.Id == "18")); Capture("cost");
        Home("Projects"); settings.Dark = true; Edit(); Capture("settings");
        Back(); Capture("dark");
        TestControls();
    }
}
