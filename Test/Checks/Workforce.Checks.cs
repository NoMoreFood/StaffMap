using StaffMap;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Controls.Ribbon;

internal static partial class StaffMapChecks
{
    private static void CheckWorkforceMetrics(string output)
    {
        // Shared placements and same-name managers must retain their position identities after serialization.
        var document = OrganizationDocument.Create();
        var root = document.Departments.Single();
        root.Name = document.Name = "Workforce Planning";
        var engineering = new OrganizationDepartment { Name = "Engineering" };
        var operations = new OrganizationDepartment { Name = "Operations" };
        var shared = new OrganizationDepartment { Name = "Shared Services" };
        document.Departments.AddRange(new[] { engineering, operations, shared });
        root.Children.AddRange(new[] { engineering.Id, operations.Id });
        engineering.Children.Add(shared.Id);
        operations.Children.Add(shared.Id);
        var people = new[]
        {
            new OrganizationPerson { Name = "Alex Morgan", DisplayName = "Alex Morgan" },
            new OrganizationPerson { Name = "Alex Morgan", DisplayName = "Alex Morgan" },
            new OrganizationPerson { Name = "Sam Rivera", DisplayName = "Sam Rivera" },
            new OrganizationPerson { Name = "Jordan Lee", DisplayName = "Jordan Lee" },
            new OrganizationPerson
            {
                Name = "Cameron Alexandra Richardson", DisplayName = "Cameron Alexandra Richardson"
            }
        };
        document.People.AddRange(people);
        var director = new OrganizationPosition { Title = "Engineering Director", PersonId = people[0].Id };
        var otherDirector = new OrganizationPosition { Title = "Operations Director", PersonId = people[1].Id };
        var lead = new OrganizationPosition { Title = "Team Lead", ManagerPositionId = director.Id };
        var engineer = new OrganizationPosition
        {
            Title = "Engineer", PersonId = people[2].Id, ManagerPositionId = lead.Id
        };
        var analyst = new OrganizationPosition
        {
            Title = "Analyst", PersonId = people[3].Id, ManagerPositionId = director.Id
        };
        var vacancy = new OrganizationPosition { Title = "Engineer", ManagerPositionId = otherDirector.Id };
        var coordinator = new OrganizationPosition
        {
            Title = "Cross-Functional Program Manager", PersonId = people[4].Id
        };
        document.Positions.AddRange(new[] { director, otherDirector, lead, engineer, analyst, vacancy, coordinator });
        engineering.Managers.AddRange(new[] { director.Id, coordinator.Id });
        engineering.Members.Add(lead.Id);
        operations.Managers.Add(otherDirector.Id);
        operations.Members.Add(analyst.Id);
        shared.Members.AddRange(new[] { engineer.Id, analyst.Id, vacancy.Id });
        document = RoundTrip(document);

        WithWindow(window =>
        {
            window.ShowActivated = false;
            window.Show();
            var content = (FrameworkElement)window.Content;
            var toggle = (RibbonCheckBox)window.FindName("oShowMetrics");
            var managers = (ItemsControl)window.FindName("oManagerMetrics");
            var panel = (Border)window.FindName("oMetricsPanel");
            toggle.IsChecked = true;
            var imported = ImportFixture(window, document);
            Complete(imported);
            Require(imported.Result, "The workforce fixture could not be imported.");
            Layout(content, 1180, 780);
            CheckWorkforceCounts(window, 5, 2);
            Require(managers.Items.Count == 4, "Workforce metrics merge managers or omit a zero-report manager.");
            CheckManagerMetric(managers, director.Title, "Alex Morgan", 1, 1);
            CheckManagerMetric(managers, otherDirector.Title, "Alex Morgan", 0, 1);
            CheckManagerMetric(managers, lead.Title, "Team Lead (Vacant)", 1, 0);
            CheckManagerMetric(managers, coordinator.Title, people[4].DisplayName, 0, 0);

            // Search and collapsed branches do not alter staffing totals or explicit reporting relationships.
            ((TextBox)window.FindName("oSearch")).Text = "Alex";
            Click(window, "oCollapseAll");
            CheckWorkforceCounts(window, 5, 2);
            CheckManagerMetric(managers, director.Title, "Alex Morgan", 1, 1);
            Click(window, "oClearSearch");
            Click(window, "oExpandAll");
            var canvas = (Canvas)window.FindName("oCanvas");
            foreach (bool presence in new[] { false, true })
            {
                ((RibbonCheckBox)window.FindName("oShowPresence")).IsChecked = presence;
                Layout(content, 1180, 780);
                var card = Descendants<OrgLevelControl>(canvas).First(item =>
                    item.Organization.DocumentId == shared.Id);
                var rows = Descendants<OrgIndividual>(card).ToArray();
                var vacantRow = rows.Single(row => row.UserStructSource.IsVacant);
                var filledRow = rows.First(row => !row.UserStructSource.IsVacant);
                var filledName = (TextBlock)filledRow.FindName("oDisplayName");
                var vacantName = (TextBlock)vacantRow.FindName("oDisplayName");
                Require(vacantName.FontStyle == FontStyles.Italic && filledName.FontStyle == FontStyles.Normal &&
                    Math.Abs(vacantName.TranslatePoint(new Point(), card).X -
                        filledName.TranslatePoint(new Point(), card).X) < .5 &&
                    (filledName.TranslatePoint(new Point(), filledRow).X > .5) == presence &&
                    ((UIElement)vacantRow.FindName("oPresenceDot")).Visibility != Visibility.Visible,
                    "Vacant names lose their italics or alignment when presence visibility changes.");
            }
            var focused = Descendants<OrgLevelControl>(canvas).First(card =>
                card.Organization.DocumentId == shared.Id);
            Click(focused, "oFocusButton");
            CheckWorkforceCounts(window, 2, 1);
            Require(managers.Items.Count == 3, "A focused branch includes unrelated managers or loses external ones.");
            CheckManagerMetric(managers, director.Title, "Alex Morgan", 1, 0);
            CheckManagerMetric(managers, otherDirector.Title, "Alex Morgan", 0, 1);
            CheckManagerMetric(managers, lead.Title, "Team Lead (Vacant)", 1, 0);
            ((WrapPanel)window.FindName("oBreadcrumbs")).Children.OfType<Button>().First()
                .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            CheckWorkforceCounts(window, 5, 2);

            // Filling a vacancy and undoing it must update an already-visible panel immediately.
            var filled = AuthoringChange(window, candidate =>
            {
                var person = new OrganizationPerson { Name = "Taylor Chen", DisplayName = "Taylor Chen" };
                candidate.People.Add(person);
                candidate.Positions.Single(item => item.Id == vacancy.Id).PersonId = person.Id;
                return true;
            });
            Complete(filled);
            Require(filled.Result, "The workforce fixture vacancy could not be filled.");
            CheckWorkforceCounts(window, 6, 1);
            CheckManagerMetric(managers, otherDirector.Title, "Alex Morgan", 1, 0);
            Complete(window.UndoEditAsync());
            CheckWorkforceCounts(window, 5, 2);
            CheckManagerMetric(managers, otherDirector.Title, "Alex Morgan", 0, 1);
            Complete(window.UndoEditAsync(true));
            CheckWorkforceCounts(window, 6, 1);
            CheckManagerMetric(managers, otherDirector.Title, "Alex Morgan", 1, 0);
            Complete(window.UndoEditAsync());

            // Long names and titles can scroll without taking space away from the chart.
            Click(window, "oFit");
            Render(content, System.IO.Path.Combine(output, "Workforce-Metrics.png"), 96);
            System.Windows.Documents.TextElement.SetFontSize(panel, 18);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            foreach (string theme in new[] { "Light", "Dark" })
            {
                ((ComboBox)window.FindName("oThemeSelection")).SelectedValue = theme;
                DrainPresenceEvents();
                Click(window, "oFit");
                var scroll = (ScrollViewer)panel.Child;
                Require(panel.ActualWidth <= content.ActualWidth / 2 && scroll.ViewportHeight > 0 &&
                    (scroll.ExtentWidth <= scroll.ViewportWidth + 1 ||
                        scroll.ComputedHorizontalScrollBarVisibility == Visibility.Visible),
                    "The workforce panel hides fields or crowds out the chart.");
                foreach (var list in new[] { managers, (ItemsControl)window.FindName("oTitleMetrics") })
                    foreach (var field in Descendants<TextBlock>(list)) CheckSingleLine(field, list);
                Render(content, System.IO.Path.Combine(output, theme + "-Workforce-Narrow.png"), 192);
                Descendants<TextBlock>(managers).Last(text => text.Text == coordinator.Title).BringIntoView();
                window.UpdateLayout();
                Render(content, System.IO.Path.Combine(output, theme + "-Workforce-Managers.png"), 192);
                scroll.ScrollToTop();
            }
            toggle.IsChecked = false;
            Require(panel.Visibility == Visibility.Collapsed && managers.Items.Count == 0,
                "Hiding workforce metrics retains stale manager rows.");
            toggle.IsChecked = true;
            CheckWorkforceCounts(window, 5, 2);

            // Empty and entirely vacant organizations retain meaningful totals without stale rows.
            Complete(window.NewDocumentAsync());
            CheckWorkforceCounts(window, 0, 0);
            Require(managers.Items.Count == 0 &&
                ((TextBlock)window.FindName("oManagerMetricsEmpty")).Visibility == Visibility.Visible,
                "An empty organization retains manager metrics.");
            var vacancies = AuthoringChange(window, candidate =>
            {
                var manager = new OrganizationPosition { Title = "Director" };
                var report = new OrganizationPosition { Title = "Engineer", ManagerPositionId = manager.Id };
                candidate.Positions.AddRange(new[] { manager, report });
                candidate.Departments.Single().Managers.Add(manager.Id);
                candidate.Departments.Single().Members.Add(report.Id);
                return true;
            });
            Complete(vacancies);
            Require(vacancies.Result, "The vacant organization could not be created.");
            CheckWorkforceCounts(window, 0, 2);
            CheckManagerMetric(managers, "Director", "Director (Vacant)", 0, 1);
            Require(((ItemsControl)window.FindName("oTitleMetrics")).Items.Count == 0 &&
                ((TextBlock)window.FindName("oMetricsEmpty")).Visibility == Visibility.Visible,
                "Vacancies incorrectly appear in the people-by-title metrics.");
        });
    }

    private static void CheckWorkforceCounts(MainWindow window, int filled, int vacant)
    {
        double rate = filled + vacant == 0 ? 0 : (double)vacant / (filled + vacant);
        Require(((TextBlock)window.FindName("oFilledPositions")).Text == filled.ToString("N0") &&
            ((TextBlock)window.FindName("oVacancies")).Text == vacant.ToString("N0") &&
            ((TextBlock)window.FindName("oVacancyRate")).Text == rate.ToString("P1"),
            "Workforce totals omit or repeat positions, use stale data, or calculate the wrong vacancy rate.");
    }

    private static void CheckManagerMetric(ItemsControl metrics, string title, string manager, int filled, int vacant)
    {
        object row = metrics.Items.Cast<object>().Single(item =>
            (string)item.GetType().GetProperty("Title").GetValue(item) == title);
        Require((string)row.GetType().GetProperty("Manager").GetValue(row) == manager &&
            (int)row.GetType().GetProperty("Filled").GetValue(row) == filled &&
            (int)row.GetType().GetProperty("Vacant").GetValue(row) == vacant,
            "Direct reports are merged, inferred from containers, counted outside the branch, or stale: " + title);
    }
}
