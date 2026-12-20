using StaffMap;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Ribbon;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

internal static partial class StaffMapChecks
{
    private static void CheckVisualizations(string output)
    {
        string directory = System.IO.Path.Combine(output, "Visualizations");
        Directory.CreateDirectory(directory);
        var document = MergerFixture();
        var alice = document.People.Single(person => person.DisplayName == "Alice Manager");
        var blake = document.People.Single(person => person.DisplayName == "Blake Manager");
        var casey = document.People.Single(person => person.DisplayName == "Casey Engineer");
        alice.Site = blake.Site = "London";
        casey.Site = "Seattle";
        Guid alicePosition = document.Positions.Single(position => position.PersonId == alice.Id).Id;
        Guid blakePosition = document.Positions.Single(position => position.PersonId == blake.Id).Id;
        var caseyPosition = document.Positions.Single(position => position.PersonId == casey.Id);
        caseyPosition.SecondaryManagerPositionIds.Add(blakePosition);
        caseyPosition.Title = "Principal Software Engineer for International Developer Infrastructure";
        casey.DisplayName = "Casey Alexandra Montgomery — International Engineering";
        blake.DisplayName = "Blake Taylor — Regional Operations and Shared Services";

        // Each shared placement includes its primary manager in the same directory group.
        var team = document.Departments.Single(department => department.Name == "Product Team");
        team.Managers.Add(alicePosition);
        document.Departments.Single(department => department.Name == "Shared Services").Managers.Add(alicePosition);
        const string campus = "Seattle Waterfront Research and Development Campus";
        foreach (string name in new[] { "Dana Chen", "Erin Taylor", "Finn Patel" })
        {
            var person = new OrganizationPerson
            {
                Name = name, DisplayName = name,
                Site = name == "Erin Taylor" ? "London" : name == "Dana Chen" ? campus : "",
                Company = "Example", Email = name.Replace(" ", ".") + "@example.test"
            };
            var position = new OrganizationPosition
            {
                PersonId = person.Id, Title = "Software Engineer", ManagerPositionId = alicePosition
            };
            document.People.Add(person);
            document.Positions.Add(position);
            team.Members.Add(position.Id);
        }
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var window = new MainWindow(false)
        {
            ConfirmSaveChanges = () => MessageBoxResult.No, WindowState = WindowState.Normal,
            Left = -2000, Top = -2000, ShowInTaskbar = false, Width = 1180, Height = 780
        };
        try
        {
            window.Show();
            Complete(ImportFixture(window, document));
            ((ComboBox)window.FindName("oThemeSelection")).SelectedValue = "Light";
            var content = (FrameworkElement)window.Content;
            var canvas = (Canvas)window.FindName("oCanvas");
            var layouts = LayoutButtons(window);
            var picker = (ComboBox)window.FindName("oFocusPerson");
            var styles = new[] { "PersonFocus", "Outline", "HorizontalTree", "PairedLeafTree", "Treemap", "Matrix",
                "RelationshipNetwork", "RadialTree", "Sunburst" };
            string ActiveLayout() => layouts.Single(pair => pair.Value.IsChecked == true).Key;
            void Select(string style)
            {
                layouts[style].IsChecked = true;
                Layout(content, window.Width, window.Height);
                Require(ActiveLayout() == style, "Choosing " + style + " leaves conflicting layout selections.");
            }

            // Exercise every view through the ribbon, including saved views, preferences, printing, and image export.
            var titles = (RibbonCheckBox)window.FindName("oShowTitle");
            titles.IsChecked = true;
            foreach (string style in styles)
            {
                Select(style);
                if (picker.IsVisible)
                    picker.SelectedItem = picker.Items.Cast<UserStruct>()
                        .Single(user => user.PositionId == caseyPosition.Id);
                Layout(content, window.Width, window.Height);
                Rect bounds = VisualTreeHelper.GetDescendantBounds(canvas);
                Require(!bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0 &&
                    !double.IsInfinity(bounds.Width) && !double.IsInfinity(bounds.Height),
                    style + " produces an empty or unbounded chart.");
                bool canAdjustSpacing = style == "HorizontalTree" || style == "PairedLeafTree" || style == "RadialTree";
                Require(((FrameworkElement)window.FindName("oOrganizationSpacingRow")).Visibility ==
                    (canAdjustSpacing ? Visibility.Visible : Visibility.Collapsed),
                    "The organization spacing control has the wrong visibility in " + style + ".");
                if (canAdjustSpacing) CheckOrganizationSpacing(window, style, window.Width, window.Height);
                foreach (var card in Descendants<Border>(canvas).Where(border => border.Tag is UserStruct))
                {
                    Require(VisualTreeHelper.GetDescendantBounds(card).Right <= card.ActualWidth + 1,
                        style + " clips a person's details or contact controls.");
                    foreach (var field in Descendants<TextBlock>(card).Where(text => text.IsVisible))
                        CheckSingleLine(field, card);
                }
                // The second top-level branch keeps its roster color, including in aggregate layouts.
                if (!picker.IsVisible)
                {
                    var department = Descendants<OrgLevelControl>(canvas).FirstOrDefault(card =>
                        card.Organization.Description == "Company B");
                    var fill = department?.Background ?? Descendants<Button>(canvas).First(button =>
                        (button.Tag as OrgLevelConstruction.OrgLevel)?.Description == "Company B").Background;
                    Require(fill == window.FindResource("ChartBranch1Brush"),
                        style + " changes the department color.");
                }

                if (style == "RelationshipNetwork")
                {
                    var boxes = Descendants<Border>(canvas).Where(card => card.Tag is UserStruct)
                        .ToDictionary(card => ((UserStruct)card.Tag).PositionId,
                            card => new Rect(card.TranslatePoint(new Point(), canvas), card.RenderSize));
                    var selected = boxes[caseyPosition.Id];
                    Require(boxes[alicePosition].Bottom < selected.Top && boxes[blakePosition].Right < selected.Left &&
                        boxes[blakePosition].Bottom > selected.Top && ((Slider)window.FindName("oSlider")).Value >= .9,
                        "A long job title spreads the manager cards beyond a readable fit.");
                }
                if (style == "Outline")
                {
                    var rows = Descendants<TreeViewItem>(canvas).Select(item => (Grid)item.Header).ToArray();
                    var sites = rows.Select(row => (TextBlock)row.Children[2]).ToArray();
                    double left = sites[0].TranslatePoint(new Point(), canvas).X;
                    Require(sites.All(site => Math.Abs(site.TranslatePoint(new Point(), canvas).X - left) <= 1),
                        "Long values or nested rows misalign outline columns.");
                    foreach (var row in rows.Where(item => ((Button)item.Children[0]).Tag is UserStruct))
                        foreach (var field in Descendants<TextBlock>(row)) CheckSingleLine(field, row);
                }
                if (style == "Matrix")
                {
                    var site = Descendants<TextBlock>(canvas).Single(text => text.Text == campus);
                    var matrix = (Grid)site.Parent;
                    CheckSingleLine(site, matrix);
                    var labels = matrix.Children.OfType<Button>().ToDictionary(button =>
                        ((OrgLevelConstruction.OrgLevel)button.Tag).Description, button => (TextBlock)button.Content);
                    double Start(string name) => labels[name].TranslatePoint(new Point(), matrix).X;
                    Require(Start("Company A") < Start("Product Team") &&
                        Start("Product Team") < Start("Shared Services") && Start("Company A") == Start("Company B"),
                        "Matrix labels do not follow their hierarchy.");
                    var totals = matrix.Children.OfType<TextBlock>().Where(text =>
                        Grid.GetColumn(text) == matrix.ColumnDefinitions.Count - 1 && Grid.GetRow(text) > 0).ToArray();
                    Require(totals.First().FontWeight == FontWeights.SemiBold &&
                        totals.Single(text => text.Text == "2").FontWeight == FontWeights.Normal,
                        "The matrix does not distinguish parent totals from leaf counts.");
                }
                if (style == "PairedLeafTree")
                    Require(((FrameworkElement)window.FindName("oTreeSpacingRow")).Visibility == Visibility.Visible &&
                        Descendants<Polyline>(canvas).Any(line => (string)line.Tag == "DottedReportingLine"),
                        "The paired tree loses spacing controls or dotted reporting lines.");
                if (style == "RadialTree")
                    Require(Descendants<OrgLevelControl>(canvas).Any(card =>
                        ((Button)card.FindName("oEmailButton")).IsVisible) && !Descendants<OrgIndividual>(canvas).Any(),
                        "The radial layout hides organization mail or displays individual rows.");
                if (style == "Treemap")
                    foreach (var tile in Descendants<Button>(canvas).Where(button =>
                        button.Tag is OrgLevelConstruction.OrgLevel))
                        Require(((TextBlock)tile.Content).TranslatePoint(new Point(), tile).Y < 16,
                            "A treemap header is hidden beneath its child rectangles.");
                var bitmap = window.CreateChartBitmap();
                Require(bitmap != null && bitmap.PixelWidth > 100 && bitmap.PixelHeight > 100,
                    style + " cannot export its chart.");
                MainWindow.SavePng(bitmap, System.IO.Path.Combine(directory, style + "-Chart.png"));
                Require(window.CreateChartPaginator(new Size(1000, 700), new Rect(0, 0, 1000, 700), false)
                    .PageCount == 1, style + " cannot print a fitted page.");
                Render(content, System.IO.Path.Combine(directory, style + "-Window.png"), 144);
                Complete(window.SaveViewAsync(style));
                var saved = window.Document.SavedViews.Single(view => view.Name == style);
                Require(saved.Layout == style && (style != "PersonFocus" && style != "RelationshipNetwork" ||
                    saved.FocusedPositionId == caseyPosition.Id),
                    style + " loses its layout or selected person on save.");
                var preferences = new StaffMap.Properties.Settings();
                window.CapturePreferences(preferences);
                Select("VerticalCondensed");
                window.ApplyPreferences(preferences);
                Require(ActiveLayout() == style, style + " does not survive restoring application preferences.");
                window.ApplyView(saved);
                Require(ActiveLayout() == style, style + " cannot be restored from a saved view.");
            }
            titles.IsChecked = false;
            var reopened = RoundTrip(window.Document);
            Require(reopened.SavedViews.Select(view => view.Layout).SequenceEqual(styles),
                "Projects reject or discard new visualization layouts.");

            // The same person placed in several containers must occupy only one share of an aggregate chart.
            foreach (string style in new[] { "Treemap", "Sunburst" })
            {
                Select(style);
                Require(Descendants<TextBlock>(canvas).Any(label => label.Text.StartsWith("6 unique people.")),
                    style + " counts shared memberships more than once.");
                var company = Descendants<Button>(canvas).First(button =>
                    (button.Tag as OrgLevelConstruction.OrgLevel)?.Description == "Company A");
                if (style == "Sunburst")
                {
                    var query = (TextBox)window.FindName("oSearch");
                    query.Text = "Company A";
                    Click(window, "oSearchNext");
                    var sector = (Canvas)company.Content;
                    Require(sector.Children.OfType<System.Windows.Shapes.Path>().Single().Fill ==
                        window.FindResource("ChartSearchSelectedBrush") &&
                        sector.Children.OfType<TextBlock>().All(label => label.Foreground ==
                            window.FindResource("ChartSelectedTextBrush")), "Search does not highlight the sector.");
                    ((ComboBox)window.FindName("oThemeSelection")).SelectedValue = "Dark";
                    query.Clear();
                    Require(company.Background == window.FindResource("ChartBranch0Brush"),
                        "Clearing search did not restore the department's dark color.");
                    ((ComboBox)window.FindName("oThemeSelection")).SelectedValue = "Light";
                    Rect area = company.Clip.Bounds;
                    var point = Enumerable.Range(1, 19).SelectMany(x => Enumerable.Range(1, 19)
                        .Select(y => new Point(area.X + area.Width * x / 20, area.Y + area.Height * y / 20)))
                        .First(value => company.Clip.FillContains(value));
                    DependencyObject hit = VisualTreeHelper.HitTest((Canvas)company.Parent, point).VisualHit;
                    while (hit != null && !(hit is Button)) hit = VisualTreeHelper.GetParent(hit);
                    Require(hit == company, "A sunburst sector's hit area is intercepted by another sector.");
                }
                company.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, company));
                Require(((Panel)window.FindName("oBreadcrumbs")).Children.Count == 3,
                    style + " cannot drill into a container.");
                var product = Descendants<Button>(canvas).First(button =>
                    (button.Tag as OrgLevelConstruction.OrgLevel)?.Description == "Product Team");
                Require(product.Background == window.FindResource("ChartBranch0SubtleBrush"),
                    style + " changes a team's color after focusing its parent.");
                window.ApplyView(window.Document.SavedViews.Single(view => view.Name == style));
                window.SaveChartXps(System.IO.Path.Combine(directory, style + ".xps"));

                // Shared Services has no area of its own because its members were counted in Company A.
                ((TextBox)window.FindName("oSearch")).Text = "Shared Services";
                Click(window, "oSearchNext");
                Require(Descendants<Button>(canvas).Any(button => button.IsVisible &&
                    (button.Tag as OrgLevelConstruction.OrgLevel)?.Description == "Shared Services" &&
                    button.Background == window.FindResource("ChartSearchSelectedBrush")),
                    style + " reports a search result without revealing its container.");
                ((TextBox)window.FindName("oSearch")).Clear();
            }

            Select("RelationshipNetwork");
            picker.SelectedItem = picker.Items.Cast<UserStruct>().Single(user => user.PositionId == caseyPosition.Id);
            Require(Descendants<Polyline>(canvas).Count(line => (string)line.Tag == "PrimaryReportingLine") == 1 &&
                Descendants<Polyline>(canvas).Count(line => (string)line.Tag == "DottedReportingLine") == 1 &&
                Descendants<OrgIndividual>(canvas).Count() == 3,
                "The relationship neighborhood invents, omits, or duplicates manager links.");

            // Both primary and secondary arrowheads must touch the manager, including on a dashed line.
            Layout(content, window.Width, window.Height);
            var network = Descendants<Canvas>(canvas).Single();
            foreach (var link in network.Children.OfType<Polyline>())
            {
                Guid id = (string)link.Tag == "PrimaryReportingLine" ? alicePosition : blakePosition;
                var manager = network.Children.OfType<Border>().Single(card => ((UserStruct)card.Tag).PositionId == id);
                Point tip = link.TranslatePoint(link.Points.Last(), manager);
                Require(Rect.Inflate(new Rect(manager.RenderSize), 2, 2).Contains(tip) &&
                    network.Children.OfType<System.Windows.Shapes.Path>().Any(arrow => arrow.Data.StrokeContains(
                        new Pen(Brushes.Black, 3), manager.TranslatePoint(tip, arrow))),
                    "A reporting arrow does not point at its manager.");
            }
            var dotted = (RibbonCheckBox)window.FindName("oShowDottedLines");
            dotted.IsChecked = false;
            Require(!Descendants<Polyline>(canvas).Any(line => (string)line.Tag == "DottedReportingLine") &&
                Descendants<OrgIndividual>(canvas).Count() == 2,
                "Hiding secondary links leaves unrelated people in the network.");
            dotted.IsChecked = true;
            Select("PersonFocus");
            ((TextBox)window.FindName("oSearch")).Text = "Casey";
            Click(window, "oSearchNext");
            Require(((UserStruct)picker.SelectedItem).PositionId == caseyPosition.Id &&
                Descendants<OrgIndividual>(canvas).Any(row => row.UserStructSource.PositionId == alicePosition) &&
                !Descendants<OrgIndividual>(canvas).Any(row => row.UserStructSource.PositionId == blakePosition),
                "Person focus does not follow search or treats a secondary manager as the primary manager.");
            ((TextBox)window.FindName("oSearch")).Clear();

            // The magnifying glass identifies its target and moves focus to that person.
            var focus = Descendants<Button>(canvas).Single(button =>
                AutomationProperties.GetName(button) == "Focus On " + alice.DisplayName);
            Require(focus.IsVisible && focus.ToolTip != null &&
                Descendants<System.Windows.Shapes.Path>(focus).Any(icon => icon.IsVisible && icon.ActualWidth > 0),
                "The person focus icon or its tooltip is missing.");
            focus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, focus));
            Require(((UserStruct)picker.SelectedItem).PositionId == alicePosition,
                "The person focus icon did not select the manager.");
            Click(window, "oBack");
            Require(((UserStruct)picker.SelectedItem).PositionId == caseyPosition.Id,
                "Back did not return from the manager card to the selected report.");
            Click(window, "oForward");

            foreach (string style in new[] { "Treemap", "Sunburst", "Matrix", "RadialTree" })
            {
                Select(style);
                ((TextBox)window.FindName("oSearch")).Text = "Casey";
                Click(window, "oSearchNext");
                Require(((UserStruct)picker.SelectedItem).PositionId == caseyPosition.Id &&
                    ActiveLayout() == "PersonFocus",
                    style + " cannot reveal a person found by search.");
                ((TextBox)window.FindName("oSearch")).Clear();
                Click(window, "oBack");
                Require(ActiveLayout() == style, "Back lost the layout that opened the search result.");
            }

            Select("Outline");
            var root = Descendants<TreeViewItem>(canvas).First(item => item.Tag is OrgLevelConstruction.OrgLevel);
            root.IsSelected = true;
            var scope = FocusManager.GetFocusScope(root);
            FocusManager.SetFocusedElement(scope, root);
            root.IsExpanded = false;
            DrainPresenceEvents();
            root = Descendants<TreeViewItem>(canvas).First();
            Require(root.IsSelected && FocusManager.GetFocusedElement(scope) == root,
                "Collapsing the outline drops the selected row or keyboard focus.");
            Require(Descendants<Button>(canvas).Count(button => button.IsVisible &&
                button.Tag is OrgLevelConstruction.OrgLevel) == 1, "The outline does not collapse its branch.");
            Click(window, "oExpandAll");
            DrainPresenceEvents();
            Require(Descendants<TreeViewItem>(canvas).Count(item => item.Tag is OrgLevelConstruction.OrgLevel) >= 5,
                "The outline cannot expand its containers again.");
            Click(window, "oCollapseAll");
            Require(Descendants<Button>(canvas).Count(button => button.IsVisible &&
                button.Tag is OrgLevelConstruction.OrgLevel) == 1, "One outline level includes child containers.");
            Click(window, "oExpandAll");
            var shared = Descendants<Button>(canvas).First(button =>
                (button.Tag as OrgLevelConstruction.OrgLevel)?.Description == "Shared Services");
            shared.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, shared));
            Require(((Panel)window.FindName("oBreadcrumbs")).Children.OfType<Button>().Any(button =>
                ((TextBlock)button.Content).Text == "Product Team"), "Focusing a shared row opens another branch.");
            window.ApplyView(window.Document.SavedViews.Single(view => view.Name == "Outline"));

            var search = (TextBox)window.FindName("oSearch");
            search.Text = "Casey";
            foreach (int occurrences in new[] { 1, 2 })
            {
                Click(window, "oSearchNext");
                var matches = Descendants<Button>(canvas).Where(button => button.Tag is UserStruct &&
                    button.Background == window.FindResource("ChartSearchSelectedBrush")).ToArray();
                Require(matches.Length == occurrences && matches.All(button =>
                    ((UserStruct)button.Tag).PositionId == caseyPosition.Id),
                    "Outline search selects a different placement of the same person.");
            }
            search.Clear();

            Select("Matrix");
            var cell = Descendants<Button>(canvas).First(button =>
                AutomationProperties.GetName(button).Contains("Company A, Seattle:"));
            cell.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, cell));
            Require(ActiveLayout() == "Outline" &&
                ((KeyValuePair<string, string>)((ComboBox)window.FindName("oFilterSite")).SelectedItem)
                    .Key == "Seattle",
                "A matrix cell does not open the corresponding people and site in the outline.");
            Click(window, "oBack");
            Require(ActiveLayout() == "Matrix" && ((ComboBox)window.FindName("oFilterSite")).SelectedIndex == 0 &&
                ((ComboBox)window.FindName("oFilterOccupancy")).SelectedIndex == 0,
                "Back kept the site or occupancy filter from the matrix drill-down.");

            // A missing site can contain both filled positions and vacancies. Each drill-down must match its count.
            var occupancy = (ComboBox)window.FindName("oFilterOccupancy");
            foreach (int kind in new[] { 0, 2 })
            {
                occupancy.SelectedIndex = kind;
                var unspecified = Descendants<Button>(canvas).Single(button =>
                    AutomationProperties.GetName(button).StartsWith("Product Team, Not Specified:"));
                unspecified.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, unspecified));
                var rows = Descendants<Button>(canvas).Where(button => button.Tag is UserStruct).ToArray();
                var container = Descendants<Button>(canvas).First(button =>
                    (button.Tag as OrgLevelConstruction.OrgLevel)?.Description == "Product Team");
                Require(rows.Length == 1 && ((UserStruct)rows[0].Tag).IsVacant == (kind == 2) &&
                    ((TextBlock)rows[0].Content).FontStyle == (kind == 2 ? FontStyles.Italic : FontStyles.Normal) &&
                    ((TextBlock)((Grid)container.Parent).Children[3]).Text == "1",
                    "The matrix drill-down shows positions or totals outside the selected count.");
                window.ApplyView(window.Document.SavedViews.Single(view => view.Name == "Matrix"));
            }
            var siteFilter = (ComboBox)window.FindName("oFilterSite");
            siteFilter.SelectedItem = siteFilter.Items.Cast<KeyValuePair<string, string>>()
                .Single(item => item.Key == "London");
            foreach (string style in styles)
            {
                Select(style);
                if (picker.IsVisible)
                    Require(picker.Items.Cast<UserStruct>().All(user => user.Site == "London"),
                        style + " retains people excluded by the site filter.");
                if (style == "Treemap" || style == "Sunburst")
                    Require(Descendants<TextBlock>(canvas).Any(label => label.Text.StartsWith("3 unique people.")),
                        style + " ignores filtering when allocating its areas.");
            }
            siteFilter.SelectedIndex = 0;
            occupancy.SelectedIndex = 2;
            foreach (string style in new[] { "Treemap", "Sunburst", "Matrix" })
            {
                Select(style);
                Require(Descendants<TextBlock>(canvas).Any(label => label.Text.Contains("vacancies")) &&
                    !Descendants<TextBlock>(canvas).Any(label => label.Text.StartsWith("No Positions")),
                    style + " cannot visualize vacant positions.");
            }
            occupancy.SelectedIndex = 0;

            // View-specific controls must fit at the minimum window size with enlarged text and a dark theme.
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.FontSize = 18;
            ((ComboBox)window.FindName("oThemeSelection")).SelectedValue = "Dark";
            foreach (string style in styles)
            {
                Select(style);
                var scroll = (ScrollViewer)window.FindName("oScrollViewer");
                Require(scroll.ActualHeight > 0 && ((FrameworkElement)window.FindName("oChartTools"))
                    .ActualWidth <= content.ActualWidth,
                    style + " clips the narrow-window controls or hides the chart.");
                if (style == "RelationshipNetwork")
                {
                    var cards = Descendants<Border>(canvas).Where(card => card.Tag is UserStruct)
                        .Select(card => new Rect(card.TranslatePoint(new Point(), canvas), card.RenderSize)).ToArray();
                    foreach (var line in Descendants<Polyline>(canvas))
                        foreach (var point in new[] { line.Points.First(), line.Points.Last() }
                            .Select(value => line.TranslatePoint(value, canvas)))
                            Require(cards.Any(card => Rect.Inflate(card, 2, 2).Contains(point) &&
                                !Rect.Inflate(card, -2, -2).Contains(point)),
                                "A reporting arrow at " + point + " misses its card with enlarged text: " +
                                string.Join(" / ", cards.Select(card => card.ToString())));
                }
                Render(content, System.IO.Path.Combine(directory, style + "-Narrow-Dark.png"), 144);
            }

            Complete(window.NewDocumentAsync());
            foreach (string style in styles)
            {
                Select(style);
                Require(!VisualTreeHelper.GetDescendantBounds(canvas).IsEmpty,
                    style + " cannot display an empty organization.");
            }
            Require(window.Document.Departments.Count == 1 && window.Document.People.Count == 0,
                "Changing visualization modifies the underlying organization.");

            // Broad organizations exercise the new renderers beyond the small interaction fixture.
            var large = OrganizationDocument.Create();
            for (int index = 0; index < 25; index++)
            {
                var department = new OrganizationDepartment { Name = "Department " + index };
                large.Departments.Add(department);
                large.Departments[0].Children.Add(department.Id);
                Guid? manager = null;
                for (int personIndex = 0; personIndex < 40; personIndex++)
                {
                    var person = new OrganizationPerson
                    {
                        Name = "Employee " + index + "-" + personIndex,
                        DisplayName = "Employee " + index + "-" + personIndex, Site = "Site " + index
                    };
                    var position = new OrganizationPosition { PersonId = person.Id, ManagerPositionId = manager };
                    if (!manager.HasValue) manager = position.Id;
                    large.People.Add(person);
                    large.Positions.Add(position);
                    department.Members.Add(position.Id);
                }
            }

            // Include a team lead with a primary manager, direct reports and dotted links in both directions.
            var lead = large.Positions[41];
            lead.SecondaryManagerPositionIds.Add(large.Positions[80].Id);
            lead.SecondaryManagerPositionIds.Add(large.Positions[120].Id);
            large.Positions[42].ManagerPositionId = large.Positions[43].ManagerPositionId = lead.Id;
            large.Positions[44].SecondaryManagerPositionIds.Add(lead.Id);
            large.Positions[45].SecondaryManagerPositionIds.Add(lead.Id);
            window.Width = 1180;
            window.Height = 780;
            window.FontSize = 13;
            Complete(ImportFixture(window, large));
            foreach (string style in styles)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                Select(style);
                Require(!VisualTreeHelper.GetDescendantBounds(canvas).IsEmpty && window.Document.People.Count == 1000,
                    style + " fails on a broad organization.");
                Console.WriteLine("{0}, 1,000 people: {1} ms.", style, watch.ElapsedMilliseconds);
                if (style == "Matrix")
                {
                    Require(Descendants<Button>(canvas).Count(button => button.Content is string) == 50,
                        "The sparse matrix builds controls for empty department/site combinations.");
                    CheckMatrixScrolling(window, canvas, directory);
                }
                if (style == "RelationshipNetwork")
                {
                    var manager = picker.Items.Cast<UserStruct>().First(user => user.Manager == null);
                    picker.SelectedItem = manager;
                    Layout(content, window.Width, window.Height);
                    var cards = Descendants<Border>(canvas).Where(card => card.Tag is UserStruct)
                        .ToDictionary(card => (UserStruct)card.Tag,
                            card => new Rect(card.TranslatePoint(new Point(), canvas), card.RenderSize));
                    var reports = cards.Where(pair => pair.Key != manager).Select(pair => pair.Value).ToArray();
                    Require(reports.Length == 39 && reports.All(card => card.Top > cards[manager].Bottom) &&
                        reports.Select(card => card.Top).Distinct().Count() > 1 &&
                        reports.All(card => reports.Count(card.IntersectsWith) == 1),
                        "A large team overlaps or spreads its direct reports across a single row.");
                    var lines = Descendants<Polyline>(canvas).ToArray();
                    Require(lines.Length == reports.Length, "Wrapping reports lost a primary reporting link.");
                    foreach (var line in lines)
                    {
                        var points = line.Points.Select(point => line.TranslatePoint(point, canvas)).ToArray();
                        var segments = points.Zip(points.Skip(1), (a, b) => new Rect(a, b)).ToArray();
                        Require(Rect.Inflate(cards[manager], 2, 2).Contains(points.Last()) &&
                            !cards.Values.Any(box => segments.Any(Rect.Inflate(box, -2, -2).IntersectsWith)),
                            "A reporting link crosses a card or misses the manager.");
                    }
                    Render(content, System.IO.Path.Combine(directory, "Network-Large.png"), 144);

                    picker.SelectedItem = picker.Items.Cast<UserStruct>().Single(user => user.PositionId == lead.Id);
                    Layout(content, window.Width, window.Height);
                    var mixed = Descendants<Border>(canvas).Where(card => card.Tag is UserStruct)
                        .ToDictionary(card => ((UserStruct)card.Tag).PositionId,
                            card => new Rect(card.TranslatePoint(new Point(), canvas), card.RenderSize));
                    lines = Descendants<Polyline>(canvas).ToArray();
                    Require(mixed.Count == 8 && lines.Length == 9 &&
                        lines.Count(line => (string)line.Tag == "DottedReportingLine") == 4 &&
                        mixed[large.Positions[80].Id].Right < mixed[lead.Id].Left &&
                        mixed[large.Positions[44].Id].Left > mixed[lead.Id].Right,
                        "Mixed reporting lost links between neighbors or misplaced a dotted-line relationship.");
                    var solid = lines.Where(line => (string)line.Tag == "PrimaryReportingLine");
                    var dashed = lines.Where(line => (string)line.Tag == "DottedReportingLine");
                    Require(!solid.Select(line => line.Points[0])
                        .Intersect(dashed.Select(line => line.Points[0])).Any(),
                        "A solid connector covers the start of a dotted relationship.");
                    Render(content, System.IO.Path.Combine(directory, "Network-Mixed.png"), 144);
                }
                if (style == "HorizontalTree" || style == "RadialTree" || style == "PairedLeafTree")
                {
                    var cards = Descendants<OrgLevelControl>(canvas).ToArray();
                    if (style == "HorizontalTree")
                    {
                        double Center(OrgLevelControl card) =>
                            card.TranslatePoint(new Point(0, card.ActualHeight / 2), canvas).Y;
                        foreach (var children in cards.Where(card => card.ParentDepartment != null)
                            .GroupBy(card => card.ParentDepartment))
                            Require(Math.Abs(Center(children.Key) -
                                (children.Min(Center) + children.Max(Center)) / 2) <= 2,
                                "A horizontal tree places a parent off-center between its child containers.");
                    }
                    for (int first = 0; first < cards.Length; first++)
                        for (int second = first + 1; second < cards.Length; second++)
                            Require(!new Rect(cards[first].TranslatePoint(new Point(), canvas), cards[first].RenderSize)
                                .IntersectsWith(new Rect(cards[second].TranslatePoint(new Point(), canvas),
                                    cards[second].RenderSize)), style + " overlaps container cards.");
                }
            }
            CheckPairedLeafTree(window, directory, () => Select("PairedLeafTree"));
        }
        finally
        {
            window.Close();
            DrainPresenceEvents();
            SynchronizationContext.SetSynchronizationContext(previous);
            AppTheme.Apply("Light", false, false);
        }
    }

    private static void CheckMatrixScrolling(MainWindow window, Canvas canvas, string directory)
    {
        // Scroll both sets of headers out of view at reading size.
        var viewer = (ScrollViewer)window.FindName("oScrollViewer");
        var viewport = (ScrollContentPresenter)viewer.Template.FindName("PART_ScrollContentPresenter", viewer);
        var title = Descendants<TextBlock>(canvas).Single(label => label.Text == "Container");
        var matrix = (Grid)title.Parent;
        ((Slider)window.FindName("oSlider")).Value = 1;
        DrainPresenceEvents();
        var start = matrix.TranslatePoint(new Point(), canvas);
        viewer.ScrollToHorizontalOffset(start.X + 650);
        viewer.ScrollToVerticalOffset(start.Y + 180);
        DrainPresenceEvents();
        var corner = viewport.TranslatePoint(new Point(), matrix);
        var layer = System.Windows.Documents.AdornerLayer.GetAdornerLayer(matrix);
        var headers = layer.GetAdorners(matrix)?.OfType<MainWindow.MatrixHeaders>().Single();
        Require(corner.X > 500 && corner.Y > 150 && headers != null &&
            viewport.InputHitTest(new Point(12, 12)) == headers &&
            viewport.InputHitTest(new Point(350, 12)) == headers &&
            viewport.InputHitTest(new Point(12, 125)) == headers,
            "Scrolling the matrix loses the site headers, department column or their shared corner.");
        var row = matrix.Children.OfType<Button>().First(button => Grid.GetRow(button) == 10);
        Point center = row.TranslatePoint(new Point(12, row.ActualHeight / 2), matrix);
        center.X += corner.X;
        Require(headers.DepartmentAt(center) == row, "A pinned label would focus the wrong department.");
        var content = (FrameworkElement)window.Content;
        string path = System.IO.Path.Combine(directory, "Matrix-Scrolled.png");
        Render(content, path, 144);
        var background = ((SolidColorBrush)window.FindResource("ChartRootBrush")).Color;
        using (var stream = File.OpenRead(path))
        {
            var image = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var pixel = viewport.TranslatePoint(new Point(8, 8), content);
            Require(PublishingPixel(image, (int)(pixel.X * 1.5), (int)(pixel.Y * 1.5), background),
                "The pinned matrix header is blank.");
        }

        // The on-screen copies must not cover the data in a full-chart export.
        var bitmap = window.CreateChartBitmap();
        var bounds = VisualTreeHelper.GetDescendantBounds(canvas);
        var position = viewport.TranslatePoint(new Point(12, 12), canvas);
        Require(!PublishingPixel(bitmap, (int)((position.X - bounds.Left) * bitmap.PixelWidth / bounds.Width),
            (int)((position.Y - bounds.Top) * bitmap.PixelHeight / bounds.Height), background),
            "The pinned corner covers a count in the exported matrix.");
    }

    private static void CheckPairedLeafTree(MainWindow window, string directory, Action select)
    {
        var root = new OrgLevelConstruction.OrgLevel { Description = "Product Operations" };
        root.oManagers.Add(User("Alex Morgan", "Northwind", "Boston"));
        foreach (var team in new[] { ("Design", "Avery Lee"), ("Engineering", "Sam Rivera"),
            ("Customer Success", "Jordan Chen"), ("Operations", "Taylor Brooks") })
        {
            var child = new OrgLevelConstruction.OrgLevel { Description = team.Item1 };
            child.oManagers.Add(User(team.Item2, "Northwind", "Boston"));
            root.oSubs.Add(child);
        }
        root.oSubs[2].Notes = new[] { "Customer onboarding and training." };
        Complete(window.NewDocumentAsync());
        Complete(ImportFixture(window, OrganizationDocument.FromChart(root)));
        ((ComboBox)window.FindName("oThemeSelection")).SelectedValue = "Light";
        select();
        var canvas = (Canvas)window.FindName("oCanvas");
        var pen = new Pen(Brushes.Black, 3);
        Rect Bounds(OrgLevelControl card) => new Rect(Canvas.GetLeft(card), Canvas.GetTop(card),
            card.ActualWidth, card.ActualHeight);
        double CenterY(Rect box) => box.Top + box.Height / 2;
        void CheckPairs(int count)
        {
            var cards = canvas.Children.OfType<OrgLevelControl>().ToArray();
            var parent = cards.Single(card => card.ParentDepartment == null);
            var leaves = parent.Organization.oSubs.Select(level => Bounds(cards.Single(card =>
                card.ParentDepartment == parent && card.Organization == level))).ToArray();
            var lines = canvas.Children.OfType<System.Windows.Shapes.Path>().Single();
            bool HasLine(double x, double y) => lines.Data.StrokeContains(pen,
                new Point(x - Canvas.GetLeft(lines), y - Canvas.GetTop(lines)));
            double spine = Bounds(parent).Left + parent.ActualWidth / 2;
            double gutter = leaves[1].Left - leaves[0].Right;
            Require(cards.Length == count + 1 && leaves.Length == count && gutter > 0 &&
                HasLine(spine, Bounds(parent).Bottom + 2), "The paired group has extra cards or a detached trunk.");
            Require(HasLine(spine - 4, Bounds(parent).Bottom + 7) && HasLine(spine + 4, Bounds(parent).Bottom + 7),
                "The shared connector has no arrow pointing to the parent.");
            Require(leaves.All(box => Math.Abs(box.Width - leaves[0].Width) <= .5),
                "Bottom-level cards with different names or notes have different widths.");
            var firstPair = leaves.Take(2);
            Require(Math.Abs(firstPair.Min(box => box.Top) - Bounds(parent).Bottom - 27) <= 1 &&
                Math.Abs(leaves.Skip(2).Take(2).Min(box => box.Top) - firstPair.Max(box => box.Bottom) - 27) <= 1,
                "The paired tree does not keep the compact gap above and between leaf rows.");
            for (int index = 0; index < count; index++)
            {
                Rect box = leaves[index];
                bool left = index % 2 == 0;
                double edge = left ? box.Right : box.Left;
                double y = CenterY(box);
                Require(Math.Abs(edge - (spine + (left ? -gutter : gutter) / 2)) <= 1 &&
                    HasLine(edge + (left ? .5 : -.5), y) && HasLine((edge + spine) / 2, y) && HasLine(spine, y) &&
                    (left || Math.Abs(y - CenterY(leaves[index - 1])) <= 1) &&
                    (index < 2 || box.Top > leaves[index - 2].Bottom),
                    "A leaf is out of order, overlaps a row, or misses its shared connector.");
            }
            double lastY = CenterY(leaves.Last());
            Require(!HasLine(spine, lastY + 3) && (count % 2 == 0 || !HasLine(spine + gutter / 4, lastY)),
                "The final row has a dangling connector.");
        }

        CheckPairs(4);
        MainWindow.SavePng(window.CreateChartBitmap(), System.IO.Path.Combine(directory, "Paired-Leaf-Example.png"));

        // Check different branches at the same time, then collapse them to produce an odd bottom row.
        Complete(AuthoringChange(window, document =>
        {
            var research = new OrganizationDepartment { Name = "Research" };
            var platform = new OrganizationDepartment { Name = "Platform" };
            var quality = new OrganizationDepartment { Name = "Quality Engineering and Release Management" };
            var support = new OrganizationDepartment { Name = "Field Support" };
            document.Departments.AddRange(new[] { research, platform, quality, support });
            document.Departments.Single(item => item.Name == "Design").Children.Add(research.Id);
            document.Departments.Single(item => item.Name == "Engineering").Children.AddRange(new[]
                { platform.Id, quality.Id });
            document.Departments.Single(item => item.Name == "Product Operations").Children.Add(support.Id);
            return true;
        }));
        var all = canvas.Children.OfType<OrgLevelControl>().ToArray();
        CheckGroupWidths(canvas, "PairedLeafTree");
        var design = all.Single(card => card.Organization.Description == "Design");
        var topic = Bounds(all.Single(card => card.ParentDepartment == design));
        var upper = Bounds(design);
        var parents = new HashSet<OrgLevelControl>(all.Select(card => card.ParentDepartment));
        Require(all.Where(card => !parents.Contains(card)).All(card => Math.Abs(card.ActualWidth - topic.Width) <= .5),
            "Terminal containers under different parents do not share the same width.");
        Require(all.Where(card => card.ParentDepartment == design.ParentDepartment)
            .All(card => Math.Abs(Bounds(card).Top - upper.Top) <= 1) && topic.Top > upper.Bottom &&
            Math.Abs(topic.Left + topic.Width / 2 - upper.Left - upper.Width / 2) <= 1,
            "Mixed-depth branches lose the upper tier or offset a single child.");
        Click(design, "oBranchButton");
        Click(canvas.Children.OfType<OrgLevelControl>().Single(card => card.Organization.Description == "Engineering"),
            "oBranchButton");
        CheckPairs(5);
    }
}
