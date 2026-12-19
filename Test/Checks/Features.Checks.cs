using StaffMap;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Controls.Ribbon;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;

internal static partial class StaffMapChecks
{
    private static void CheckTreeDisclosure(string output)
    {
        var leaf = new OrgLevelConstruction.OrgLevel { Description = "Support" };
        var shared = new OrgLevelConstruction.OrgLevel { Description = "Shared Services", DepthBelow = 1 };
        var first = new OrgLevelConstruction.OrgLevel { Description = "Company A", DepthBelow = 2 };
        var second = new OrgLevelConstruction.OrgLevel { Description = "Company B", DepthBelow = 2 };
        var root = new OrgLevelConstruction.OrgLevel { Description = "Combined Organizations", DepthBelow = 3 };
        shared.oSubs.Add(leaf);
        first.oSubs.Add(shared);
        second.oSubs.Add(shared);
        root.oSubs.AddRange(new[] { first, second });
        var window = new MainWindow(false);
        var content = (FrameworkElement)window.Content;
        try
        {
            WindowField("oActiveOrgLevel").SetValue(window, root);
            typeof(MainWindow).GetMethod("ConfigureLevels", BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(window, new object[] { 1 });
            Layout(content, 1180, 780);
            ((RibbonToggleButton)window.FindName("oLayoutTreeVertical")).IsChecked = true;
            var canvas = (Canvas)window.FindName("oCanvas");
            var scroll = (ScrollViewer)window.FindName("oScrollViewer");
            var zoom = (Slider)window.FindName("oSlider");
            foreach (string theme in new[] { "Light", "Dark" })
            {
                ((ComboBox)window.FindName("oThemeSelection")).SelectedValue = theme;
                Click(window, "oExpandAll");
                zoom.Value = 1;
                Layout(content, 1180, 780);
                var card = Descendants<OrgLevelControl>(canvas).Single(item =>
                    item.Organization == shared && item.ParentDepartment.Organization == second);
                var button = (Button)card.FindName("oBranchButton");
                Point center = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), canvas);
                scroll.ScrollToHorizontalOffset(center.X - scroll.ViewportWidth / 2);
                scroll.ScrollToVerticalOffset(center.Y - scroll.ViewportHeight / 2);
                Layout(content, 1180, 780);

                // Exercise focused activation without depending on the desktop's current keyboard owner.
                for (int pass = 0; pass < 2; pass++)
                {
                    FocusManager.SetFocusedElement(window, button);
                    Require(button.Focusable && ReferenceEquals(FocusManager.GetFocusedElement(window), button),
                        "The tree disclosure cannot retain logical focus.");
                    Point anchor = button.TranslatePoint(
                        new Point(button.ActualWidth / 2, button.ActualHeight / 2), scroll);
                    Click(card, "oBranchButton");
                    Layout(content, 1180, 780);
                    card = Descendants<OrgLevelControl>(canvas).Single(item =>
                        item.Organization == shared && item.ParentDepartment.Organization == second);
                    button = (Button)card.FindName("oBranchButton");
                    Point position = button.TranslatePoint(
                        new Point(button.ActualWidth / 2, button.ActualHeight / 2), scroll);
                    Require(Descendants<OrgLevelControl>(canvas).Count() == (pass == 0 ? 5 : 7) &&
                        ReferenceEquals(FocusManager.GetFocusedElement(window), button) &&
                        zoom.Value == 1 && (position - anchor).Length <= 2,
                        "A focused toggle loses shared branches, focus, zoom, or its anchored occurrence.");
                    var label = (TextBlock)card.FindName("oBranchLabel");
                    Rect labelBounds = label.TransformToAncestor(button).TransformBounds(new Rect(label.RenderSize));
                    Require(label.Visibility == Visibility.Visible && button.Visibility == Visibility.Visible &&
                        button.ActualHeight >= 30 &&
                        labelBounds.Right <= button.ActualWidth && labelBounds.Bottom <= button.ActualHeight,
                        "The tree disclosure label is hidden or clipped.");
                    Render(content,
                        System.IO.Path.Combine(output, "Tree-Disclosure-" + theme + "-" + pass + ".png"), 144);
                }
                Require(Descendants<OrgLevelControl>(canvas).Where(item => item.Organization == leaf)
                    .All(item => ((Button)item.FindName("oBranchButton")).Visibility == Visibility.Collapsed),
                    "A leaf container offers an expansion action.");
            }
        }
        finally { window.Close(); }
    }

    private static void CheckFeatures(string output)
    {
        int count = 0;
        var organization = Organization(2, 2, ref count);
        var hidden = organization.oSubs[0].oSubs[0];
        var person = User("Unique Search Person", "Example Company", "North Site");
        person.Title = "Rare Specialist";
        hidden.oReports.Add(person);
        var window = new MainWindow(false);
        var content = (FrameworkElement)window.Content;
        var canvas = (Canvas)window.FindName("oCanvas");
        var scroll = (ScrollViewer)window.FindName("oScrollViewer");
        var zoom = (Slider)window.FindName("oSlider");
        var depth = (ComboBox)window.FindName("oVisibleLevels");
        var search = (TextBox)window.FindName("oSearch");
        WindowField("oActiveOrgLevel").SetValue(window, organization);
        typeof(MainWindow).GetMethod("ConfigureLevels", BindingFlags.NonPublic | BindingFlags.Instance)
            .Invoke(window, new object[] { 1 });
        Layout(content, 1180, 780);

        // Exercise the same branch and search actions in every rendering layout.
        foreach (string style in StandardLayouts)
        {
            ((RibbonToggleButton)window.FindName(style)).IsChecked = true;
            Click(window, "oExpandAll");
            Layout(content, 1180, 780);
            Require(Descendants<OrgLevelControl>(canvas).Count() == count, "Expand All omits departments.");
            depth.SelectedIndex = 3;
            Require(Descendants<OrgLevelControl>(canvas).Count() == 3,
                "The level limit does not hide deeper branches.");
            search.Text = "rare specialist";
            Click(window, "oSearchNext");
            Require(Descendants<OrgLevelControl>(canvas).Count() == 5 && organization.oSubs[1].IsCollapsed,
                "Finding a depth-limited result expands unrelated branches.");
            search.Clear();
            depth.SelectedIndex = 3;
            Click(Descendants<OrgLevelControl>(canvas).Single(card =>
                card.Organization == organization.oSubs[0]), "oBranchButton");
            Require(Descendants<OrgLevelControl>(canvas).Count() == 5 && organization.oSubs[1].IsCollapsed,
                "Opening one depth-limited branch expands unrelated containers.");
            Click(window, "oCollapseAll");
            Require(Descendants<OrgLevelControl>(canvas).Count() == 1, "Collapse All retains child departments.");
            zoom.Value = 1.25;
            Layout(content, 1180, 780);
            var branch = (Button)Descendants<OrgLevelControl>(canvas).Single().FindName("oBranchButton");
            Point anchor = branch.TranslatePoint(new Point(branch.ActualWidth / 2, branch.ActualHeight / 2), scroll);
            Click(Descendants<OrgLevelControl>(canvas).Single(), "oBranchButton");
            Layout(content, 1180, 780);
            branch = (Button)Descendants<OrgLevelControl>(canvas).First().FindName("oBranchButton");
            Point position = branch.TranslatePoint(new Point(branch.ActualWidth / 2, branch.ActualHeight / 2), scroll);
            Require(Descendants<OrgLevelControl>(canvas).Count() == 3,
                "Opening a collapsed root expands more than its immediate children.");
            Require(zoom.Value == 1.25 && (position - anchor).Length <= 2,
                "Opening a branch changes zoom or moves its disclosure control: " + (position - anchor));
            var child = Descendants<OrgLevelControl>(canvas)
                .First(card => ReferenceEquals(card.Organization, organization.oSubs[0]));
            Click(child, "oBranchButton");
            Require(Descendants<OrgLevelControl>(canvas).Count() == 5,
                "Opening a child branch loses its children or expands its sibling.");
            Click(Descendants<OrgLevelControl>(canvas).First(), "oBranchButton");
            Require(Descendants<OrgLevelControl>(canvas).Count() == 1,
                "Closing the root leaves nested containers visible.");
            Click(Descendants<OrgLevelControl>(canvas).Single(), "oBranchButton");
            Require(Descendants<OrgLevelControl>(canvas).Count() == 5,
                "Reopening a branch forgets which child branches were open.");
            child = Descendants<OrgLevelControl>(canvas).Single(card => card.Organization == organization.oSubs[0]);
            Click(child, "oBranchButton");
            Require(Descendants<OrgLevelControl>(canvas).Count() == 3,
                "Closing one branch changes unrelated branches.");
            search.Text = "rare specialist";
            Require(((TextBlock)window.FindName("oSearchStatus")).Text == "1 Match",
                "Search omits a job title inside a collapsed branch.");
            Click(window, "oSearchNext");
            Layout(content, 1180, 780);
            Require(!organization.oSubs[0].IsCollapsed && Descendants<OrgLevelControl>(canvas).Count() == 5 &&
                organization.oSubs[1].IsCollapsed,
                "Search does not reveal the hidden result's ancestors.");
            var result = Descendants<OrgIndividual>(canvas)
                .Single(item => ReferenceEquals(item.UserStructSource, person));
            Require(((Panel)result.Content).Background == window.FindResource("ChartSearchSelectedBrush"),
                "The selected search result is not highlighted.");
            Point location = result.TranslatePoint(new Point(), scroll);
            Require(location.X >= -1 && location.Y >= -1 && location.X < scroll.ActualWidth &&
                location.Y < scroll.ActualHeight, "Search does not scroll the selected person into view.");
            Click(window, "oSearchNext");
            Click(window, "oSearchPrevious");
            Require(((TextBlock)window.FindName("oSearchStatus")).Text == "1 Of 1", "Search navigation does not wrap.");
            Render(content, System.IO.Path.Combine(output, style + "-Search.png"), 96);
            search.Text = "Research";
            Click(window, "oSearchNext");
            Require(((TextBlock)Descendants<OrgLevelControl>(canvas).First().FindName("oOrgLevelLabel"))
                .Background == window.FindResource("ChartSearchSelectedBrush"),
                "Department search does not highlight the department name.");
            search.Text = "No Such Person";
            Require(!((Button)window.FindName("oSearchNext")).IsEnabled,
                "Search navigation is offered without a match.");
            Click(window, "oClearSearch");
            Require(Descendants<OrgIndividual>(canvas).All(item =>
                ((Panel)item.Content).Background == Brushes.Transparent) &&
                ((Button)window.FindName("oClearSearch")).Visibility == Visibility.Collapsed &&
                ((TextBlock)window.FindName("oSearchStatus")).Visibility == Visibility.Collapsed,
                "Clearing search leaves stale highlights or search controls.");
        }
        Layout(content, 760, 460);
        Click(window, "oFit");
        Layout(content, 760, 460);
        Render(content, System.IO.Path.Combine(output, "Features-Narrow.png"), 144);
        var toolbar = (FrameworkElement)window.FindName("oChartTools");
        var last = (FrameworkElement)window.FindName("oVisibleLevels");
        Require(last.TranslatePoint(new Point(last.ActualWidth, 0), toolbar).X <= toolbar.ActualWidth + 1,
            "The branch controls overflow the narrow window.");
        window.FontSize = 18;
        search.Text = "rare specialist";
        Layout(content, 760, 460);
        Render(content, System.IO.Path.Combine(output, "Features-LargeText.png"), 144);
        var status = (TextBlock)window.FindName("oStatusText");
        var fitWidth = (Button)window.FindName("oFitWidth");
        Require(status.ActualWidth > 40 && fitWidth.IsEnabled && zoom.IsEnabled &&
            fitWidth.TranslatePoint(new Point(fitWidth.ActualWidth, 0), zoom).X <= 0,
            "Fit Width crowds out the status or overlaps the zoom slider at large text sizes.");
        var tools = new[] { "oBack", "oForward", "oSearch", "oSearchPrevious", "oSearchNext", "oSearchStatus",
            "oClearSearch", "oExpandAll", "oCollapseAll", "oVisibleLevels" }
            .Select(name => (FrameworkElement)window.FindName(name)).ToArray();
        foreach (var tool in tools)
        {
            var bounds = new Rect(tool.TranslatePoint(new Point(), toolbar), tool.RenderSize);
            Require(bounds.Left >= -1 && bounds.Right <= toolbar.ActualWidth + 1,
                "Larger text moves a chart tool outside the toolbar: " + tool.Name);
            bounds.Inflate(-1, -1);
            Require(tools.Where(other => other != tool).All(other => !bounds.IntersectsWith(
                new Rect(other.TranslatePoint(new Point(), toolbar), other.RenderSize))),
                "Larger text overlaps chart tools: " + tool.Name);
        }
        window.Close();
        CheckTreeDisclosure(output);
        CheckFocusHistory(output);

        // Context menus expose only actions supported by the selected person's data.
        var contact = new OrgIndividual(person);
        OpenPersonMenu(contact);
        Require(contact.ContextMenu.Items.OfType<MenuItem>().Select(item => (string)item.Header).SequenceEqual(
            new[] { "View Contact Card", "Chat", "Email", "Copy Email", "Copy Phone", "View Details" }),
            "Person actions are incomplete.");
        var unavailable = new OrgIndividual(new UserStruct { DisplayName = "No Contact Details" });
        OpenPersonMenu(unavailable);
        Require(unavailable.ContextMenu.Items.OfType<MenuItem>().Select(item => (string)item.Header)
            .SequenceEqual(new[] { "View Details" }), "Unavailable person actions remain visible.");
        var invalid = new OrgIndividual(new UserStruct { Email = "alice@example.test;mallory@example.test" });
        OpenPersonMenu(invalid);
        Require(invalid.ContextMenu.Items.OfType<MenuItem>().All(item => (string)item.Header != "Email"),
            "The individual contact menu accepts an injected recipient.");
        CheckPreferences();
        CheckImageExport(output);
    }

    private static void CheckFocusHistory(string output)
    {
        WithWindow(window =>
        {
            window.Show();
            var document = MergerFixture();
            var company = document.Departments.Single(entry => entry.Name == "Company B");
            var shared = document.Departments.Single(entry => entry.Name == "Shared Services");
            shared.Managers.Add(document.Departments.Single(entry => entry.Name == "Company A").Managers.Single());
            Complete(ImportFixture(window, document));
            Complete(window.SaveDocumentAsync(true, Path.Combine(output, "Navigation.staffmap")));
            var canvas = (Canvas)window.FindName("oCanvas");
            var back = (Button)window.FindName("oBack");
            var forward = (Button)window.FindName("oForward");
            var breadcrumbs = (Panel)window.FindName("oBreadcrumbs");
            var department = (ComboBox)window.FindName("oBuildDepartment");
            var picker = (ComboBox)window.FindName("oFocusPerson");
            var zoom = (Slider)window.FindName("oSlider");
            var layouts = LayoutButtons(window);
            Require(!back.IsEnabled && !forward.IsEnabled, "A new chart has navigation history.");

            // Visit the shared team through its longer path, then return through its breadcrumb.
            var occurrence = Descendants<OrgLevelControl>(canvas).Single(card =>
                card.Organization.DocumentId == shared.Id &&
                card.ParentDepartment.Organization.Caption == "Product Team");
            Click(occurrence, "oFocusButton");
            zoom.Value = 1.25;
            breadcrumbs.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click(window, "oBack");
            Require((Guid)department.SelectedValue == shared.Id && zoom.Value == 1.25 &&
                ((TextBlock)breadcrumbs.Children.OfType<Button>().Last().Content).Text == "Product Team" &&
                back.IsEnabled && forward.IsEnabled, "Back lost the shared team's occurrence or zoom.");
            Click(window, "oForward");
            Require((Guid)department.SelectedValue == window.Document.RootDepartmentId && !forward.IsEnabled,
                "Forward did not return to the root.");
            window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window),
                Environment.TickCount, Key.BrowserBack) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Require((Guid)department.SelectedValue == shared.Id, "The Back key did not follow chart history.");

            // A new person focus branches from the team. Switching person layouts keeps the same stop.
            layouts["PersonFocus"].IsChecked = true;
            Require(!forward.IsEnabled && ((UserStruct)picker.SelectedItem).NameText == "Alice Manager",
                "Person focus retained the abandoned forward path.");
            layouts["RelationshipNetwork"].IsChecked = true;
            picker.SelectedItem = picker.Items.Cast<UserStruct>().Single(user => user.NameText == "Casey Engineer");
            Click(window, "oBack");
            Require(layouts["RelationshipNetwork"].IsChecked == true &&
                ((UserStruct)picker.SelectedItem).NameText == "Alice Manager",
                "Back lost the previous network center.");
            Click(window, "oBack");
            Require(layouts["VerticalTree"].IsChecked == true && (Guid)department.SelectedValue == shared.Id,
                "Back stopped on a layout change or lost the focused team.");
            Click(window, "oForward");
            Click(window, "oForward");
            Require(((UserStruct)picker.SelectedItem).NameText == "Casey Engineer" && !forward.IsEnabled &&
                !window.DocumentDirty && window.Document.SavedViews.Count == 0,
                "Forward lost the selected person or edited the project.");

            // A change of site can hide a previously focused person from their original filtered view.
            var site = (ComboBox)window.FindName("oFilterSite");
            site.SelectedIndex = 1;
            department.SelectedValue = company.Id;
            Complete(AuthoringChange(window, candidate =>
            {
                candidate.People.Single(person => person.DisplayName == "Casey Engineer").Site = "London";
                return true;
            }));
            Click(window, "oBack");
            Require(site.SelectedIndex == 0 && ((UserStruct)picker.SelectedItem).NameText == "Alice Manager",
                "Back restored a different person in a stale filtered view.");
            window.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.XButton2)
                { RoutedEvent = Mouse.PreviewMouseDownEvent });
            Require((Guid)department.SelectedValue == company.Id && site.SelectedIndex == 1,
                "Mouse Forward lost the branch or filter selected in Build.");

            // Skip the deleted branch while keeping valid destinations.
            Complete(AuthoringChange(window, candidate => candidate.RemoveDepartment(shared.Id)));
            Click(window, "oBack");
            Require((Guid)department.SelectedValue == window.Document.RootDepartmentId && !back.IsEnabled &&
                forward.IsEnabled, "Removing a shared department left stale history or discarded the root.");
            Complete(window.NewDocumentAsync());
            Require(!back.IsEnabled && !forward.IsEnabled, "Navigation crossed project boundaries.");
        });
    }

    private static void OpenPersonMenu(OrgIndividual person)
    {
        var input = new TextBox();
        var content = new StackPanel();
        content.Children.Add(input);
        content.Children.Add(new ScrollViewer { Content = person });
        var host = new Window
        {
            Content = content, Width = 300, Height = 120, Left = -2000, Top = -2000,
            ShowInTaskbar = false, ShowActivated = false
        };
        try
        {
            host.Show();
            input.Focus();
            Descendants<TextBlock>(person).First().RaiseEvent(new MouseButtonEventArgs(
                Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = Mouse.MouseDownEvent
            });
            Require(person.IsKeyboardFocused, "Clicking a person leaves keyboard actions on another control.");
            person.ContextMenu.PlacementTarget = person;
            for (int pass = 0; pass < 2; pass++)
            {
                person.ContextMenu.IsOpen = true;
                DrainPresenceEvents();
                Require(person.ContextMenu.IsOpen && person.ContextMenu.Items.Count > 0,
                    "A displayed person's menu does not open.");
                person.ContextMenu.IsOpen = false;
                DrainPresenceEvents();
            }
        }
        finally { host.Close(); }
    }

    private static void Click(FrameworkElement owner, string name)
    {
        var button = (Button)owner.FindName(name);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
    }

    private static void CheckPreferences()
    {
        var settings = new StaffMap.Properties.Settings
        {
            Layout = "HorizontalCondensed", ShowTelephone = false, ShowPresence = false, ShowTools = false,
            FontFamily = "Consolas", ShowLegend = false, ShowSite = true, ShowLocation = true,
            ShowAwayDuration = true, ShowTitle = true, ShowEmployeeNumber = true, TreeHorizontalSpacing = 40
        };
        var window = new MainWindow(false);
        window.ApplyPreferences(settings);
        Require(((RibbonToggleButton)window.FindName("oLayoutHorizontalCondensed")).IsChecked == true &&
            UserStruct.TelephoneVisible == Visibility.Collapsed && UserStruct.ContactVisible == Visibility.Collapsed &&
            UserStruct.ToolsVisible == Visibility.Collapsed && UserStruct.SiteVisible == Visibility.Visible &&
            UserStruct.LocationVisible == Visibility.Visible && UserStruct.AwayDurationVisible == Visibility.Visible &&
            UserStruct.TitleVisible == Visibility.Visible && UserStruct.EmployeeNumberVisible == Visibility.Visible,
            "Preferences do not restore the layout and information.");
        var saved = new StaffMap.Properties.Settings();
        window.CapturePreferences(saved);
        Require(saved.Layout == settings.Layout && saved.TreeHorizontalSpacing == 40 &&
            !saved.ShowTelephone && !saved.ShowPresence && !saved.ShowTools &&
            saved.ShowSite && saved.ShowLocation && saved.ShowAwayDuration &&
            saved.ShowTitle && saved.ShowEmployeeNumber,
            "Saving preferences loses the layout or information choices.");
        Require(saved.FontFamily == "Consolas" && !saved.ShowLegend,
            "Font and legend preferences are not restored or captured.");
        settings.Layout = "Unknown";
        settings.TreeHorizontalSpacing = -1;
        settings.FontFamily = "Missing Font " + Guid.NewGuid();
        settings.ShowTelephone = settings.ShowPresence = settings.ShowTools = true;
        settings.ShowSite = settings.ShowLocation = settings.ShowAwayDuration = settings.ShowTitle = false;
        window.ApplyPreferences(settings);
        window.CapturePreferences(saved);
        Require(saved.ShowTelephone && UserStruct.TelephoneVisible == Visibility.Visible &&
            saved.TreeHorizontalSpacing == 8, "Restoring telephone or falling back to compact tree spacing failed.");
        Require(((RibbonToggleButton)window.FindName("oLayoutTreeVertical")).IsChecked == true,
            "An invalid saved layout does not fall back to Tree.");
        Require((string)((ComboBox)window.FindName("oFontSelection")).SelectedValue == "Segoe UI",
            "An unavailable saved font leaves the selector empty instead of using Segoe UI.");
        window.Close();
    }

    private static void CheckImageExport(string output)
    {
        var window = new MainWindow(false);
        var canvas = (Canvas)window.FindName("oCanvas");
        Require(window.CreateChartBitmap() == null, "An empty chart produces an export.");
        canvas.Width = 1200;
        canvas.Height = 800;
        var rectangle = new System.Windows.Shapes.Rectangle { Width = 400, Height = 400, Fill = Brushes.Blue };
        Canvas.SetLeft(rectangle, 400);
        Canvas.SetTop(rectangle, 200);
        canvas.Children.Add(rectangle);
        foreach (double zoom in new[] { .2, 1, 3 })
        {
            ((Slider)window.FindName("oSlider")).Value = zoom;
            Layout((FrameworkElement)window.Content, 1180, 780);
            ((ScrollViewer)window.FindName("oScrollViewer")).ScrollToHorizontalOffset(180);
            var bitmap = window.CreateChartBitmap();
            var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
            bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
            Require(Enumerable.Range(0, bitmap.PixelWidth * bitmap.PixelHeight).All(index =>
                pixels[index * 4] == 255 && pixels[index * 4 + 3] == 255),
                "Image export crops content at " + zoom + " zoom.");
            string path = System.IO.Path.Combine(output, "Export.png");
            MainWindow.SavePng(bitmap, path);
            var loaded = new BitmapImage();
            using (var stream = File.OpenRead(path))
            {
                loaded.BeginInit();
                loaded.CacheOption = BitmapCacheOption.OnLoad;
                loaded.StreamSource = stream;
                loaded.EndInit();
            }
            Require(loaded.PixelWidth == bitmap.PixelWidth && loaded.PixelHeight == bitmap.PixelHeight,
                "The saved PNG cannot be decoded at its exported dimensions.");
            byte[] original = File.ReadAllBytes(path);
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                RequireThrows<IOException>(() => MainWindow.SavePng(bitmap, path), "Export overwrites a locked PNG.");
            Require(File.ReadAllBytes(path).SequenceEqual(original),
                "A failed export damages the existing image.");
            Require(!Directory.EnumerateFiles(output, ".*.tmp").Any(), "A failed export leaves temporary files.");
        }
        // Fractional export dimensions still need an opaque background along every edge.
        rectangle.Width = 401;
        Layout((FrameworkElement)window.Content, 1180, 780);
        var odd = window.CreateChartBitmap();
        var edge = new byte[odd.PixelHeight * 4];
        odd.CopyPixels(new Int32Rect(odd.PixelWidth - 1, 0, 1, odd.PixelHeight), edge, 4, 0);
        Require(Enumerable.Range(0, odd.PixelHeight).All(index => edge[index * 4 + 3] == 255),
            "Rounding export dimensions leaves a transparent edge.");
        rectangle.Height = 100000;
        Layout((FrameworkElement)window.Content, 1180, 780);
        var large = window.CreateChartBitmap();
        Require(large.PixelHeight <= 16384 && (long)large.PixelWidth * large.PixelHeight <= 32016384,
            "A large chart creates an unbounded raster export.");
        window.Close();
    }

}
