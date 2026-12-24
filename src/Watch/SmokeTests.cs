using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Terrakube;

internal sealed partial class Panel
{
    // The packaged smoke test uses the same controls and event handlers as the tray.
    void TestControls()
    {
        static IEnumerable<T> Find<T>(DependencyObject parent) where T : DependencyObject
        {
            foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
            {
                if (child is T match) yield return match;
                foreach (var nested in Find<T>(child)) yield return nested;
            }
        }
        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }
        Button ButtonNamed(string name) => Find<Button>(this).Single(b => AutomationProperties.GetName(b) == name);
        void Click(string name)
        {
            var button = ButtonNamed(name);
            Require(button.IsEnabled, name + " unexpectedly disabled");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        void CheckOption(string title)
        {
            var option = Find<CheckBox>(this).Single(c => c.Content as string == title);
            option.IsChecked = option.IsChecked != true;
            option.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        }
        bool Shows(string text) => Find<TextBlock>(this).Any(t => t.Text == text);

        Home("Activity");
        Require(Shows("In progress · 1 running · 1 queued"), "Queue breakdown missing");
        Click("Next page");
        Require(page == 1, "Activity did not page");
        Click("Filter by Failed · 3");
        Require(page == 0 && Shows("08-chaos-plan-fail") && !Shows("05-eks-core-cluster"), "Failure filter did not reset paging");
        Click("Show all");
        Click("Filter by Approval · 1");
        Require(Shows("05-eks-core-cluster") && !Shows("08-chaos-plan-fail"), "Approval filter incorrect");
        Click("Show all");
        _ = Inspect(snapshot.Runs.Single(r => r.Status == "Queued"));
        Require(Shows("Waiting for execution") && Shows("Not reported") && !Shows("Plan summary unavailable"), "Queued run copy incorrect");
        Back();

        // Match a saved project that has disappeared since the last catalog refresh.
        var missing = new Project("old", "Archived", "gone", "Unavailable project");
        settings.Watch.Add(missing);
        Edit();
        var searchBox = Find<TextBox>(this).Single();
        searchBox.Text = missing.Name;
        Require(!ButtonNamed("Select all (1)").IsEnabled, "Unavailable project can be added");
        Click("Clear matching");
        Require(!settings.Watch.Contains(missing) && Shows("0 matches"), "Removed project remained visible");
        searchBox.Text = "";
        Click("Select all (8)");
        Require(settings.Watch.Count == 8 && !ButtonNamed("Select all (8)").IsEnabled, "Bulk selection failed");
        var picker = Find<ComboBox>(this).Single(c => AutomationProperties.GetName(c) == "Organization");
        picker.SelectedValue = "demo";
        Click("Next ›");
        Click("Clear matching");
        Require(settings.Watch.Single().Id == "unassigned", "Clear crossed the organization filter");
        Click("Select all (7)");
        searchBox.Text = "drift";
        Click("Clear matching");
        Require(settings.Watch.Count == 7 && settings.Watch.All(p => p.Name != "drift-detection"), "Search filter ignored");
        CheckOption("Selected only");
        Require(Shows("0 matches"), "Selected-only filter did not update");
        CheckOption("Selected only");
        Click("Select all (1)");
        Require(settings.Watch.DistinctBy(p => p.Key).Count() == 8 && settings.Watch.Count == 8, "Project duplicated or lost");
        Click("Done");
        CheckOption("Hide projects with no runs");
        Require(Shows("Projects · 7 of 8") && settings.Watch.Count == 8, "Empty filter changed the watchlist");
        CheckOption("Hide projects with no runs");
        Require(Shows("Projects · 8"), "Could not restore hidden projects");
    }
}
