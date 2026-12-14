using StaffMap;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Controls.Ribbon;

internal static partial class StaffMapChecks
{
    private static void CheckDepartments(string output)
    {
        // Shared groups and repeated people must not inflate counts, even without email or UPN attributes.
        var root = new OrgLevelConstruction.OrgLevel { Description = "Product and Engineering", Path = "Root" };
        var engineering = new OrgLevelConstruction.OrgLevel { Description = "Engineering", Path = "Engineering" };
        var operations = new OrgLevelConstruction.OrgLevel { Description = "Operations", Path = "Operations" };
        var platform = new OrgLevelConstruction.OrgLevel { Description = "Platform Services", Path = "Platform" };
        var director = new UserStruct { DirectoryId = Guid.NewGuid(), DisplayName = "Avery Lee", Title = "Director" };
        var engineer = new UserStruct { DirectoryId = Guid.NewGuid(), DisplayName = "Alex Smith", Title = "Engineer" };
        var duplicate = new UserStruct
        {
            DirectoryId = engineer.DirectoryId, DisplayName = "Alex Smith", Title = " engineer "
        };
        var colleague = new UserStruct
        {
            DirectoryId = Guid.NewGuid(), DisplayName = "Alex Smith", Title = "Engineer"
        };
        var unspecified = new UserStruct { DirectoryId = Guid.NewGuid(), DisplayName = "Morgan Jones", Title = " " };
        root.oManagers.Add(director);
        root.oSubs.AddRange(new[] { engineering, operations });
        root.DepthBelow = 2;
        engineering.oReports.Add(engineer);
        engineering.oSubs.Add(platform);
        engineering.DepthBelow = 1;
        operations.oReports.AddRange(new[] { duplicate, unspecified });
        operations.oSubs.Add(platform);
        operations.DepthBelow = 1;
        platform.oReports.AddRange(new[] { duplicate, colleague });
        var window = new MainWindow(false);
        var content = (FrameworkElement)window.Content;
        var canvas = (Canvas)window.FindName("oCanvas");
        var breadcrumbs = (WrapPanel)window.FindName("oBreadcrumbs");
        var metrics = (ItemsControl)window.FindName("oTitleMetrics");
        var summary = (TextBlock)window.FindName("oMetricsSummary");
        var toggle = (RibbonCheckBox)window.FindName("oShowMetrics");
        Require(((RibbonGroup)window.FindName("oMetricsGroup")).Visibility == Visibility.Collapsed,
            "Metrics are offered without a loaded department.");
        WindowField("oActiveOrgLevel").SetValue(window, root);
        typeof(MainWindow).GetMethod("ConfigureLevels", BindingFlags.NonPublic | BindingFlags.Instance)
            .Invoke(window, new object[] { 1 });
        toggle.IsChecked = true;

        foreach (string layout in StandardLayouts)
        {
            ((RibbonToggleButton)window.FindName(layout)).IsChecked = true;
            Click(window, "oExpandAll");
            Layout(content, 1180, 780);
            var cards = Descendants<OrgLevelControl>(canvas).ToList();
            Require(cards.Count == 5, "The fixture loses an occurrence of its shared department.");
            var rootCard = cards.Single(card => card.Organization == root);
            Require(((Button)rootCard.FindName("oFocusButton")).Visibility == Visibility.Collapsed,
                "The current root offers an inapplicable focus action.");
            Require(((TextBlock)rootCard.FindName("oHeadcount")).Text == "1 This Level · 4 Total",
                "Headcounts omit managers, merge names, or double-count shared memberships.");
            Require(summary.Text == "1 This Level · 4 Total" && metrics.Items.Count == 3,
                "The title metrics do not cover the full hierarchy.");
            Require(MetricCount(metrics, "Engineer") == 2 && MetricCount(metrics, "(No Job Title)") == 1,
                "Job titles do not combine case and whitespace variants or retain missing titles.");
            double totalShare = metrics.Items.Cast<object>().Sum(item =>
                (double)item.GetType().GetProperty("Share").GetValue(item));
            Require(Math.Abs(totalShare - 1) < .0001, "Title shares do not add up to the unique headcount.");

            // Focusing changes the chart, search scope, metrics, and export together.
            ((TextBox)window.FindName("oSearch")).Text = "Avery";
            Click(cards.Single(card => card.Organization == engineering), "oFocusButton");
            Layout(content, 1180, 780);
            Require(Descendants<OrgLevelControl>(canvas).Count() == 2 &&
                Descendants<OrgLevelControl>(canvas).All(card => card.Organization != root),
                "Focus leaves unrelated departments in the chart.");
            Require(summary.Text == "1 This Level · 2 Total" && MetricCount(metrics, "Engineer") == 2,
                "Focusing does not update the title metrics.");
            Require(((TextBlock)window.FindName("oSearchStatus")).Text == "0 Matches",
                "Focused search still contains a person from its parent department.");
            Require(breadcrumbs.Children.OfType<Button>().Count() == 1,
                "Focus does not provide a route to its parent department.");
            Click(window, "oClearSearch");
            Require(window.CreateChartBitmap() != null, "A focused chart cannot be exported.");
            Render(content, System.IO.Path.Combine(output, layout + "-FocusedMetrics.png"), 96);
            breadcrumbs.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

            // A shared department must return through the branch the user actually selected.
            var occurrence = Descendants<OrgLevelControl>(canvas).Single(card =>
                card.Organization == platform && card.ParentDepartment.Organization == operations);
            Click(occurrence, "oFocusButton");
            Require(breadcrumbs.Children.OfType<Button>().Count() == 2 &&
                ((TextBlock)breadcrumbs.Children.OfType<Button>().Last().Content).Text == "Operations",
                "The breadcrumb chooses the wrong parent for a shared department.");
            breadcrumbs.Children.OfType<Button>().Last().RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Require(summary.Text == "2 This Level · 3 Total", "Returning to a parent leaves stale metrics.");
            breadcrumbs.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Click(window, "oCollapseAll");
            Require(summary.Text == "1 This Level · 4 Total" && metrics.Items.Count == 3,
                "Collapsing departments changes headcounts or job-title metrics.");
        }

        // Keep the panel usable at narrow sizes, larger text, and both themes.
        var panel = (Border)window.FindName("oMetricsPanel");
        System.Windows.Documents.TextElement.SetFontSize(panel, 18);
        foreach (string theme in new[] { "Light", "Dark" })
        {
            ((ComboBox)window.FindName("oThemeSelection")).SelectedValue = theme;
            Layout(content, 760, 460);
            Click(window, "oFit");
            Layout(content, 760, 460);
            Require(panel.ActualWidth <= content.ActualWidth / 2 &&
                ((ScrollViewer)panel.Child).ViewportHeight > 0,
                "The metrics panel crowds out the chart or cannot scroll in a narrow window.");
            Render(content, System.IO.Path.Combine(output, theme + "-Metrics-Narrow.png"), 192);
            ((ScrollViewer)panel.Child).ScrollToBottom();
            Layout(content, 760, 460);
            Render(content, System.IO.Path.Combine(output, theme + "-Metrics-Scrolled.png"), 192);
            ((ScrollViewer)panel.Child).ScrollToTop();
        }
        toggle.IsChecked = false;
        Require(panel.Visibility == Visibility.Collapsed && metrics.Items.Count == 0,
            "Hiding metrics retains stale rows.");
        window.Close();

        var emptyWindow = new MainWindow(false);
        WindowField("oActiveOrgLevel").SetValue(emptyWindow,
            new OrgLevelConstruction.OrgLevel { Description = "Empty Department" });
        ((RibbonCheckBox)emptyWindow.FindName("oShowMetrics")).IsChecked = true;
        Require(((ItemsControl)emptyWindow.FindName("oTitleMetrics")).Items.Count == 0 &&
            ((TextBlock)emptyWindow.FindName("oMetricsEmpty")).Visibility == Visibility.Visible,
            "An empty department leaves misleading title metrics.");
        emptyWindow.Close();
        CheckSharedDepartmentUpdates();
    }

    private static void CheckSharedDepartmentUpdates()
    {
        var root = new OrgLevelConstruction.OrgLevel { Description = "Shared Departments", IsCollapsed = true };
        var current = root;
        int notifications = 0;
        for (int index = 0; index <= 16; index++)
        {
            var user = User("Shared Person " + index, "Company", "Site");
            user.PropertyChanged += (sender, args) => notifications++;
            current.oReports.Add(user);
            if (index == 16) break;
            var first = new OrgLevelConstruction.OrgLevel();
            var second = new OrgLevelConstruction.OrgLevel();
            var shared = new OrgLevelConstruction.OrgLevel();
            current.oSubs.AddRange(new[] { first, second });
            first.oSubs.Add(shared);
            second.oSubs.Add(shared);
            current = shared;
        }
        var window = new MainWindow(false);
        WindowField("oActiveOrgLevel").SetValue(window, root);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        ((ComboBox)window.FindName("oThemeSelection")).SelectedValue = "Dark";
        Console.WriteLine("Shared-department theme update: {0} ms, {1} notifications for 17 people.",
            watch.ElapsedMilliseconds, notifications);
        window.Close();
        Require(notifications == 17, "Shared departments repeatedly update the same person's presence binding.");
    }

    private static int MetricCount(ItemsControl metrics, string title)
    {
        object row = metrics.Items.Cast<object>().Single(item =>
            string.Equals((string)item.GetType().GetProperty("Title").GetValue(item), title,
                StringComparison.OrdinalIgnoreCase));
        return (int)row.GetType().GetProperty("Count").GetValue(row);
    }
}
