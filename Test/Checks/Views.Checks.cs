using StaffMap;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Ribbon;
using System.Windows.Input;
using System.Windows.Shapes;
using System.Windows.Media;

internal static partial class StaffMapChecks
{
    private static void CheckViewsAndReporting(string output)
    {
        var document = OrganizationDocument.Create();
        var root = document.Departments.Single();
        root.Name = document.Name = "Matrix Organization";
        var branch = new OrganizationDepartment { Name = "Engineering" };
        root.Children.Add(branch.Id);
        document.Departments.Add(branch);
        var people = new[]
        {
            new OrganizationPerson { Name = "Primary Manager", Company = "Acme", Site = "London" },
            new OrganizationPerson { Name = "Project Manager", Company = "Acme", Site = "Boston" },
            new OrganizationPerson { Name = "Developer", Company = "Acme", Site = "London", Telephone = null }
        };
        document.People.AddRange(people);
        var primary = new OrganizationPosition { PersonId = people[0].Id, Title = "Director" };
        var secondary = new OrganizationPosition { PersonId = people[1].Id, Title = "Project Lead" };
        var report = new OrganizationPosition
        {
            PersonId = people[2].Id, Title = "Engineer", ManagerPositionId = primary.Id,
            SecondaryManagerPositionIds = new List<Guid> { secondary.Id }
        };
        var vacancy = new OrganizationPosition { Title = "Engineer", ManagerPositionId = primary.Id };
        document.Positions.AddRange(new[] { primary, secondary, report, vacancy });
        root.Managers.AddRange(new[] { primary.Id, secondary.Id });
        branch.Members.AddRange(new[] { report.Id, vacancy.Id });
        document.Validate();

        // A fitted chart can disappear into its panning margin after a window is narrowed.
        WithWindow(window =>
        {
            window.Width = 1280;
            window.Height = 800;
            window.Show();
            Complete(ImportFixture(window, document));
            ((RibbonCheckBox)window.FindName("oShowMetrics")).IsChecked = true;
            Click(window, "oFit");
            var canvas = (Canvas)window.FindName("oCanvas");
            var scroll = (ScrollViewer)window.FindName("oScrollViewer");
            var zoom = (Slider)window.FindName("oSlider");
            double wide = zoom.Value;
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            DrainPresenceEvents();
            var bounds = canvas.TransformToAncestor(scroll).TransformBounds(
                VisualTreeHelper.GetDescendantBounds(canvas));
            Require(zoom.Value < wide && new Rect(scroll.RenderSize).Contains(bounds),
                "Narrowing a fitted chart clips its cards or leaves the viewport blank.");
            Click(window, "oFitWidth");
            window.Width = 1060;
            DrainPresenceEvents();
            double width = VisualTreeHelper.GetDescendantBounds(canvas).Width * zoom.Value;
            Require(width <= scroll.ViewportWidth && width > scroll.ViewportWidth * .85,
                "Resizing lost Fit Width.");
            zoom.Value = 1.25;
            window.Width = 900;
            DrainPresenceEvents();
            Require(zoom.Value == 1.25, "Resizing overrides a manual zoom.");
        });

        var copy = RoundTrip(document);
        var copiedReport = copy.Positions.Single(item => item.Id == report.Id);
        Require(copiedReport.SecondaryManagerPositionIds.SequenceEqual(new[] { secondary.Id }),
            "Dotted-line managers are lost in project files.");
        copy.Positions.Single(item => item.Id == secondary.Id).SecondaryManagerPositionIds.Add(report.Id);
        RequireThrows<InvalidDataException>(() => copy.Validate(),
            "A cycle through dotted-line managers was accepted.");
        Require(document.PositionMoveError(secondary.Id, root.Id, branch.Id, report.Id) != null,
            "Drag preview accepts a circular dotted-line manager.");
        copy = RoundTrip(document);
        copy.MovePosition(report.Id, branch.Id, root.Id, secondary.Id);
        Require(copy.Positions.Single(item => item.Id == report.Id).SecondaryManagerPositionIds.Count == 0,
            "Promoting a dotted-line manager leaves a duplicate relationship.");
        copy.RemovePosition(secondary.Id);
        copy.Validate();
        var matrix = OrganizationDocument.Create();
        for (int index = 0; index < 28; index++)
        {
            var position = new OrganizationPosition { Title = "Matrix Position " + index };
            if (index > 0) position.ManagerPositionId = matrix.Positions[index - 1].Id;
            if (index > 1) position.SecondaryManagerPositionIds.Add(matrix.Positions[index - 2].Id);
            matrix.Positions.Add(position);
            matrix.Departments[0].Members.Add(position.Id);
        }
        matrix.Validate();
        Require(matrix.ToChart().oReports.Count == 28, "A small acyclic matrix is rejected as an oversized chart.");
        var wrapped = RoundTrip(document);
        wrapped.SavedViews.Add(new OrganizationView
        {
            Name = "Engineering", FocusPath = new List<Guid> { root.Id, branch.Id }
        });
        wrapped.AddOrganizations(OrganizationDocument.Create());
        Require(wrapped.SavedViews.Single().FocusPath.SequenceEqual(new[] { wrapped.RootDepartmentId, root.Id, branch.Id }),
            "Adding an organization breaks a saved focus path when the root becomes a combined organization.");

        WithWindow(window =>
        {
            Complete(ImportFixture(window, document));
            var content = (FrameworkElement)window.Content;
            Layout(content, 1180, 780);
            ((RibbonCheckBox)window.FindName("oShowMetrics")).IsChecked = true;
            CheckWorkforceCounts(window, 3, 1);
            foreach (string layout in new[] { "oLayoutTreeVertical", "oLayoutColumns",
                "oLayoutHorizontalCondensed", "oLayoutVerticalCondensed" })
            {
                ((RibbonToggleButton)window.FindName(layout)).IsChecked = true;
                Layout(content, 1180, 780);
                var canvas = (Canvas)window.FindName("oCanvas");
                Require(canvas.Children.OfType<Polyline>().Count(line => (string)line.Tag == "DottedReportingLine") == 1,
                    "The chart does not show the secondary reporting connector in " + layout);
                Require(Descendants<OrgIndividual>(canvas).Single(row => row.UserStructSource.PositionId == report.Id)
                    .UserStructSource.DottedLineManagers == "Project Manager", "Dotted-line labels omit the manager.");
                var occupancy = (ComboBox)window.FindName("oFilterOccupancy");
                occupancy.SelectedIndex = 2;
                Require(Descendants<OrgIndividual>(canvas).Single().UserStructSource.IsVacant &&
                    ((TextBlock)window.FindName("oMetricsSummary")).Text == "0 This Level · 1 Total" &&
                    Descendants<OrgLevelControl>(canvas).All(card =>
                        ((TextBlock)card.FindName("oHeadcount")).Text == "1 vacancy"),
                    "Vacancy filtering leaves stale totals or occupied positions in " + layout);
                occupancy.SelectedIndex = 0;
            }
            var dialog = new ChartEntryDialog(window.Document, branch.Id,
                window.Document.Positions.Single(item => item.Id == report.Id), false);
            Require(((ListBox)dialog.FindName("oSecondaryManagers")).SelectedItems.Count == 1 && dialog.PrepareChange(),
                "The position editor does not retain dotted-line managers.");
            var untouched = window.SaveEntryAsync(dialog);
            Complete(untouched);
            dialog.Close();
            var developer = window.Document.People.Single(item => item.Id == people[2].Id);
            Require(!untouched.Result && developer.DisplayName == "" && developer.Telephone == null,
                "Saving an untouched position rewrites optional fields and creates a spurious edit.");
            Render(content, System.IO.Path.Combine(output, "Dotted-Line-Reporting.png"), 144);

            // Filters must affect visible rows, search, and metrics without changing saved organization data.
            byte[] unchanged = OrganizationFile.Serialize(window.Document);
            var site = (ComboBox)window.FindName("oFilterSite");
            site.SelectedItem = site.Items.Cast<KeyValuePair<string, string>>().Single(item => item.Key == "London");
            CheckWorkforceCounts(window, 2, 0);
            Require(Descendants<OrgIndividual>((Canvas)window.FindName("oCanvas")).Count() == 2,
                "A site filter leaves nonmatching positions visible.");
            ((TextBox)window.FindName("oSearch")).Text = "Project Manager";
            Require(((TextBlock)window.FindName("oSearchStatus")).Text == "0 Matches",
                "Search navigates to filtered-out positions.");
            Require(unchanged.SequenceEqual(OrganizationFile.Serialize(window.Document)), "Filtering edits the document.");
            var chartCanvas = (Canvas)window.FindName("oCanvas");
            var slider = (Slider)window.FindName("oSlider");
            var scroll = (ScrollViewer)window.FindName("oScrollViewer");
            slider.Value = .7;
            Layout(content, 1180, 780);
            scroll.ScrollToHorizontalOffset(180);
            scroll.ScrollToVerticalOffset(60);
            scroll.UpdateLayout();
            Rect bounds = VisualTreeHelper.GetDescendantBounds(chartCanvas);
            var anchor = new Point(bounds.Left * slider.Value - scroll.HorizontalOffset,
                bounds.Top * slider.Value - scroll.VerticalOffset);
            Complete(window.SaveViewAsync("London Team"));
            scroll.UpdateLayout();
            bounds = VisualTreeHelper.GetDescendantBounds(chartCanvas);
            Require(Math.Abs(bounds.Left * slider.Value - scroll.HorizontalOffset - anchor.X) < 1 &&
                Math.Abs(bounds.Top * slider.Value - scroll.VerticalOffset - anchor.Y) < 1,
                "Saving a view moves the chart in the viewport.");
            var saved = window.Document.SavedViews.Single();
            Require(saved.Site == "London", "The saved view omits its filter.");
            var positionFilter = (ComboBox)window.FindName("oFilterOccupancy");
            positionFilter.SelectedIndex = 2;
            CheckWorkforceCounts(window, 0, 0);
            slider.Value = .2;
            window.ApplyView(saved);
            scroll.UpdateLayout();
            bounds = VisualTreeHelper.GetDescendantBounds(chartCanvas);
            Require(Math.Abs(bounds.Left * slider.Value - scroll.HorizontalOffset - anchor.X) < 1 &&
                Math.Abs(bounds.Top * slider.Value - scroll.VerticalOffset - anchor.Y) < 1,
                "Applying a view changes its viewport anchor when layout padding or zoom differs.");
            CheckWorkforceCounts(window, 2, 0);
            var reopened = RoundTrip(window.Document);
            Require(reopened.SavedViews.Single().Site == "London", "Saved views do not round-trip.");

            // Route the commands to the ribbon and chart without taking keyboard focus from the desktop.
            window.MinWidth = window.Width;
            window.ShowActivated = false;
            window.Show();
            ((RibbonTab)window.FindName("oViewTab")).IsSelected = true;
            window.UpdateLayout();

            // Text editing owns its undo history even when a chart edit can also be undone.
            var viewName = (TextBox)window.FindName("oViewName");
            viewName.Text = "";
            viewName.IsUndoEnabled = false;
            viewName.IsUndoEnabled = true;
            viewName.SelectedText = "Draft";
            ApplicationCommands.Undo.Execute(null, viewName);
            Require(viewName.Text == "" && window.Document.SavedViews.Count == 1,
                "Undo did not clear the view name while preserving the saved view. Text: " + viewName.Text);
            Require(!ApplicationCommands.Undo.CanExecute(null, viewName),
                "An empty text history allows Undo to reach the chart.");
            ApplicationCommands.Redo.Execute(null, viewName);
            Require(viewName.Text == "Draft" && window.Document.SavedViews.Count == 1,
                "Redo in the view name changes chart history.");

            // Chart commands remain available outside the text editor.
            Require(ApplicationCommands.Undo.CanExecute(null, slider), "Chart Undo is disabled.");
            ApplicationCommands.Undo.Execute(null, slider);
            WaitForEdit(window);
            Require(window.Document.SavedViews.Count == 0, "Saving a view is not undoable.");
            Require(ApplicationCommands.Redo.CanExecute(null, slider), "Chart Redo is disabled.");
            ApplicationCommands.Redo.Execute(null, slider);
            WaitForEdit(window);
            Require(window.Document.SavedViews.Count == 1, "Redo does not restore a saved view.");
            var dotted = (RibbonCheckBox)window.FindName("oShowDottedLines");
            dotted.IsChecked = false;
            var clearFilters = new RoutedEventArgs();
            typeof(MainWindow).GetMethod("ClearFilters_Click", System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic).Invoke(window, new object[] { window, clearFilters });
            Require(dotted.IsChecked == false && positionFilter.SelectedIndex == 0,
                "Clearing filters changes secondary reporting display preferences.");
            var focusedCard = Descendants<OrgLevelControl>(chartCanvas)
                .Single(card => card.Organization.DocumentId == root.Id);
            Click(focusedCard, "oFocusButton");
            Click(Descendants<OrgLevelControl>(chartCanvas).Single(card => card.Organization.DocumentId == root.Id),
                "oBranchButton");
            Complete(window.SaveViewAsync("Focused And Collapsed"));
            var focused = window.Document.SavedViews.Single(view => view.Name == "Focused And Collapsed");
            window.ApplyView(saved);
            window.ApplyView(focused);
            Require(Descendants<OrgLevelControl>(chartCanvas).Count() == 1 &&
                Descendants<OrgLevelControl>(chartCanvas).Single().Organization.DocumentId == root.Id &&
                ((ComboBox)window.FindName("oVisibleLevels")).SelectedIndex == 0,
                "A saved view loses its focus, collapsed state, or custom-level indication.");
            window.ApplyView(saved);
            ((RibbonTab)window.FindName("oViewTab")).IsSelected = true;
            Layout(content, 1180, 780);
            Render(content, System.IO.Path.Combine(output, "Filters-And-Views.png"), 144);

            // Saving identical view settings must not consume an undo step or clear Redo.
            Complete(window.UndoEditAsync());
            var sameView = window.SaveViewAsync(saved.Name);
            Complete(sameView);
            Require(!sameView.Result && ((RibbonButton)window.FindName("oRedo")).IsEnabled,
                "Saving the same view again discards redo history.");

            // Replacing the project must not carry a name or an action target over from the last chart.
            var views = (ComboBox)window.FindName("oSavedViews");
            views.SelectedItem = window.Document.SavedViews.First();
            Complete(window.NewDocumentAsync());
            Require(views.SelectedIndex < 0 && viewName.Text.Length == 0,
                "A new project retains the previous project's view name.");
        });
    }
}
