using StaffMap;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Ribbon;
using Polyline = System.Windows.Shapes.Polyline;
using Level = StaffMap.OrgLevelConstruction.OrgLevel;

internal static partial class StaffMapChecks
{
    private static void CheckDepartmentColumns(string output)
    {
        OrganizationDocument ExampleChart(int size, int teamSize, bool shared)
        {
            int number = 0;
            UserStruct Member(string name) => User(name + " " + ++number, "Example", "North");
            Level Group(string name) => new Level { Description = name, oManagers = { Member("Lead") } };
            var root = Group("Product and Technology");
            for (int department = 1; department <= size; department++)
            {
                var branch = Group("Department " + department);
                root.oSubs.Add(branch);
                for (int index = 1; index <= size; index++)
                {
                    var team = Group("Team " + department + "." + index);
                    branch.oSubs.Add(team);
                    for (int person = 1; person < teamSize; person++) team.oReports.Add(Member("Employee"));
                }
            }
            if (shared) root.oSubs[1].oSubs.Add(root.oSubs[0].oSubs[0]);
            var document = OrganizationDocument.FromChart(root);
            var teams = document.Departments.Where(department => department.Members.Count > 0).ToArray();
            document.Positions.Single(position => position.Id == teams[0].Members[0])
                .SecondaryManagerPositionIds.Add(teams.Last().Managers[0]);
            return document;
        }

        WithWindow(window =>
        {
            // Preserve the target viewport when Windows caps off-screen windows on smaller displays.
            window.MinWidth = window.Width = 1440;
            window.MinHeight = window.Height = 900;
            window.ShowActivated = false;
            window.Show();
            var content = (FrameworkElement)window.Content;
            var canvas = (Canvas)window.FindName("oCanvas");
            var zoom = (Slider)window.FindName("oSlider");
            var scroll = (ScrollViewer)window.FindName("oScrollViewer");
            var breadcrumbs = (Panel)window.FindName("oBreadcrumbs");
            var automatic = (RibbonCheckBox)window.FindName("oAutoLayout");
            var columns = (RibbonToggleButton)window.FindName("oLayoutColumns");
            var overview = (RibbonToggleButton)window.FindName("oLayoutOverview");
            OrgLevelControl Card(string name) => Descendants<OrgLevelControl>(canvas)
                .Single(item => item.Organization.Description == name);
            void OpenChart(int size, int teamSize, bool shared = false)
            {
                string path = Path.Combine(output, "Columns-" + size + ".staffmap");
                File.WriteAllBytes(path, OrganizationFile.Serialize(ExampleChart(size, teamSize, shared)));
                var open = window.OpenDocumentAsync(path);
                Complete(open);
                Require(open.Result, "The column layout project could not be opened.");
                Layout(content, window.Width, window.Height);
            }

            // Check the actual placement of teams and employees in a fitted four-department chart.
            OpenChart(4, 9);
            var people = Descendants<OrgIndividual>(canvas).ToArray();
            Require(automatic.IsChecked == true && columns.IsChecked == true && people.Length == 149 &&
                people.Select(person => person.UserStructSource.PositionId).Distinct().Count() == 149 &&
                zoom.Value > 0.8 && !breadcrumbs.IsVisible, "The automatic roster is incomplete or too small.");
            var first = Card("Team 1.1");
            var next = Card("Team 1.2");
            var other = Card("Team 2.1");
            var start = first.TranslatePoint(new Point(), canvas);
            Require(next.TranslatePoint(new Point(), canvas).Y >= start.Y + first.ActualHeight - 1 &&
                other.TranslatePoint(new Point(), canvas).X >= start.X + first.ActualWidth - 1 &&
                ((StackPanel)first.FindName("oContactTools")).Opacity == 0,
                "Team columns overlap or show idle contact controls.");
            var reports = Descendants<OrgIndividual>(first).Where(row =>
                first.Organization.oReports.Contains(row.UserStructSource)).ToArray();
            Require(reports.Length == 8, "The roster lost direct reports.");
            var right = reports[1].TranslatePoint(new Point(), first);
            Require(right.X >= first.ActualWidth * 0.45 &&
                reports[0].TranslatePoint(new Point(), first).Y == right.Y &&
                reports[2].TranslatePoint(new Point(), first).Y >= right.Y + reports[1].ActualHeight - 1,
                "Employees are not paired into distinct rows.");

            // A cross-department connector must stay outside the text in both columns of every roster.
            var line = canvas.Children.OfType<Polyline>().Single(item => Equals(item.Tag, "DottedReportingLine"));
            var segments = line.Points.Zip(line.Points.Skip(1), (a, b) => new Rect(a, b)).ToArray();
            foreach (var person in people)
            {
                var bounds = new Rect(person.TranslatePoint(new Point(), line), person.RenderSize);
                bounds.Inflate(-1, -1);
                Require(!segments.Any(bounds.IntersectsWith), "A dotted reporting line crosses an employee.");
            }
            foreach (var team in Descendants<OrgLevelControl>(canvas)
                .Where(card => card.ParentDepartment?.ParentDepartment != null))
            {
                var badge = (Button)team.FindName("oFocusButton");
                var bounds = new Rect(badge.TranslatePoint(new Point(), line), badge.RenderSize);
                double rightEdge = badge.TranslatePoint(new Point(badge.ActualWidth, 0), team).X;
                Require(badge.IsVisible && team.ActualWidth - rightEdge <= 1 && !segments.Any(bounds.IntersectsWith) &&
                    Descendants<TextBlock>(badge).Any(label => label.Text.StartsWith((string)badge.Content)),
                    "A team badge is missing its count, misplaced or crossed by a dotted reporting line.");
            }
            Render(content, Path.Combine(output, "DepartmentColumns.png"), 144);

            // Dragging a roster row between departments updates both team badges.
            CheckDragStart(window, reports[0], true);
            CheckDragStart(window, (Grid)first.FindName("oOrgGrid"), true);
            var move = new MainWindow.ChartMove
            {
                Document = window.Document, DepartmentId = first.Organization.DocumentId,
                PositionId = reports[0].UserStructSource.PositionId
            };
            Require(DropChartItem(window, move, other) == DragDropEffects.Move &&
                (string)((Button)Card("Team 1.1").FindName("oFocusButton")).Content == "8" &&
                (string)((Button)Card("Team 2.1").FindName("oFocusButton")).Content == "10",
                "A roster move left team counts out of date.");
            Complete(window.UndoEditAsync());

            // Fit Width keeps all four columns readable and starts a tall chart at its heading.
            var titles = (RibbonCheckBox)window.FindName("oShowTitle");
            titles.IsChecked = true;
            Click(window, "oFit");
            Layout(content, window.Width, window.Height);
            double fit = zoom.Value;
            Click(window, "oFitWidth");
            Layout(content, window.Width, window.Height);
            var chart = System.Windows.Media.VisualTreeHelper.GetDescendantBounds(canvas);
            double top = chart.Top * zoom.Value - scroll.VerticalOffset;
            Require(zoom.Value > fit && chart.Width * zoom.Value <= scroll.ViewportWidth &&
                chart.Width * zoom.Value > scroll.ViewportWidth * .9 && top >= 0 && top < scroll.ViewportHeight * .1,
                "Fit Width clips a column, leaves large margins or opens below the chart heading.");
            titles.IsChecked = false;

            // Team focus uses a neutral roster beneath a colored heading. Find must restore the detail color.
            Click(Card("Team 1.1"), "oFocusButton");
            Layout(content, window.Width, window.Height);
            Require(breadcrumbs.IsVisible && zoom.Value == 1.5, "Team focus loses navigation or over-enlarges names.");
            var search = (TextBox)window.FindName("oSearch");
            var detail = Descendants<TextBlock>(canvas).Single(text => text.IsVisible &&
                text.Text.StartsWith("Dotted Line:"));
            var original = detail.Foreground;
            search.Text = reports[0].UserStructSource.DisplayName;
            Click(window, "oSearchNext");
            Require(detail.Foreground == window.FindResource("ChartSelectedTextBrush"),
                "Secondary manager details do not contrast with the search highlight.");
            search.Clear();
            Require(detail.Foreground == original, "Clearing Find did not restore the original detail color.");

            // Large organizations start with leads. Focusing a department or team reveals all its positions.
            OpenChart(5, 12);
            Require(overview.IsChecked == true && Descendants<OrgIndividual>(canvas).Count() == 31 &&
                ((TextBlock)Card("Product and Technology").FindName("oHeadcount")).Text.Contains("306 people") &&
                (string)((Button)Card("Team 5.5").FindName("oFocusButton")).Content == "12",
                "The large overview lost leaders or counted only visible rows.");
            Complete(window.SaveViewAsync("Overview"));
            var saved = RoundTrip(window.Document).SavedViews.Single();
            Require(saved.Layout == "TeamOverview", "The saved view lost its concrete layout.");
            Click(Card("Department 1"), "oFocusButton");
            Layout(content, window.Width, window.Height);
            Require(Descendants<OrgIndividual>(canvas).Count() == 61 &&
                zoom.Value > 0.9, "Focus did not reveal a readable full department.");
            var root = breadcrumbs.Children.OfType<Button>().First();
            root.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, root));
            Require(Descendants<OrgIndividual>(canvas).Count() == 31, "Breadcrumbs did not restore the overview.");
            Click(Card("Team 5.5"), "oFocusButton");
            Require(Descendants<OrgIndividual>(canvas).Count() == 12, "Team focus omitted employees.");

            // Navigate to an employee hidden by both a collapsed branch and the overview, then restore the view.
            window.ApplyView(saved);
            Click(Card("Department 5"), "oBranchButton");
            search.Text = "Employee 306";
            Click(window, "oSearchNext");
            var match = Descendants<OrgIndividual>(canvas).Single(row =>
                row.UserStructSource.DisplayName == "Employee 306");
            Require(columns.IsChecked == true &&
                ((Panel)match.Content).Background == window.FindResource("ChartSearchSelectedBrush"),
                "Find did not reveal and select a hidden employee.");
            window.ApplyView(saved);
            ((ComboBox)window.FindName("oThemeSelection")).SelectedValue = "Dark";
            Layout(content, window.Width, window.Height);
            Require(overview.IsChecked == true && Descendants<OrgIndividual>(canvas).Count() == 31 &&
                window.CreateChartBitmap() != null, "The overview cannot be restored or exported.");
            Render(content, Path.Combine(output, "TeamOverview.png"), 144);

            // A shared team has two placements but contributes only once to the whole organization's totals.
            var settings = new StaffMap.Properties.Settings();
            window.CapturePreferences(settings);
            Require(settings.Layout == "Automatic", "Applying a saved view or finding a person disabled Auto.");
            OpenChart(2, 50, shared: true);
            var totals = ((TextBlock)Card("Product and Technology").FindName("oHeadcount")).Text;
            Require(overview.IsChecked == true && Descendants<OrgLevelControl>(canvas).Count() == 8 &&
                totals.Contains("4 teams") && totals.Contains("203 people"),
                "Auto ignored a large workforce or counted a shared team twice.");
            columns.IsChecked = true;
            OpenChart(5, 12);
            Require(automatic.IsChecked == false && columns.IsChecked == true &&
                Descendants<OrgIndividual>(canvas).Count() == 306, "Opening a project overrode the explicit layout.");
            automatic.IsChecked = true;
            Require(overview.IsChecked == true && Descendants<OrgIndividual>(canvas).Count() == 31,
                "Enabling Auto did not choose the layout for the open organization.");

            // A wide right-hand report and long manager titles set the width for all departments.
            var wide = ExampleChart(2, 3, false);
            var wideTeam = wide.Departments.Single(item => item.Name == "Team 1.1");
            wideTeam.Name = "Application Infrastructure and International Engineering Support Services";
            var rightReport = wide.Positions.Single(item => item.Id == wideTeam.Members[1]);
            wide.People.Single(item => item.Id == rightReport.PersonId).DisplayName =
                "Jordan Alexandra Montgomery-Williams — Enterprise Systems Engineering";
            const string title = "Senior Director of Operations and International Product Development";
            foreach (var department in wide.Departments.Where(item =>
                item.Id == wide.RootDepartmentId || item.Name == "Department 1" || item == wideTeam))
                wide.Positions.Single(item => item.Id == department.Managers[0]).Title = title;
            rightReport.Title = "Technical Lead\r\nEnterprise Systems Engineering";
            Complete(window.NewDocumentAsync());
            Complete(ImportFixture(window, wide));
            window.FontSize = 18;
            titles.IsChecked = true;
            foreach (var layout in new[] { columns, overview })
            {
                layout.IsChecked = true;
                Layout(content, window.Width, window.Height);
                var heading = (TextBlock)Card(wideTeam.Name).FindName("oOrgLevelLabel");
                Require(heading.ActualHeight > 2 * heading.FontSize, "A long group name cannot wrap.");
                CheckGroupWidths(canvas, layout.Name);
                foreach (var department in new[] { Card("Department 1"), Card("Department 2") })
                {
                    var center = new Point(department.ActualWidth / 2, 0);
                    Require(Descendants<System.Windows.Shapes.Line>(canvas).Any(link =>
                        (link.TranslatePoint(new Point(link.X2, link.Y2), department) - center).Length <= 2),
                        "A connector misses the center of a resized department.");
                }
                foreach (var person in Descendants<OrgIndividual>(canvas))
                    foreach (var field in Descendants<TextBlock>(person).Where(text => text.IsVisible))
                        CheckSingleLine(field, person);
                if (layout == columns)
                {
                    var pair = Descendants<OrgIndividual>(Card(wideTeam.Name)).Where(person =>
                        wideTeam.Members.Contains(person.UserStructSource.PositionId)).ToArray();
                    Require(pair.Length == 2 &&
                        pair[0].TranslatePoint(new Point(pair[0].ActualWidth, 0), pair[1]).X < 0 &&
                        pair[1].TitleField.Text == "Technical Lead Enterprise Systems Engineering" &&
                        pair[1].UserStructSource.Title == rightReport.Title,
                        "Roster fields overlap or displaying an embedded line break changes the stored title.");
                }
                MainWindow.SavePng(window.CreateChartBitmap(), Path.Combine(output, layout.Name + "-Wide.png"));
            }
            titles.IsChecked = false;
        });
    }
}
