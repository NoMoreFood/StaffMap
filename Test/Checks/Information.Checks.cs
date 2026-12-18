using StaffMap;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Ribbon;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static partial class StaffMapChecks
{
    private static void CheckSingleLine(TextBlock field, FrameworkElement container)
    {
        // Compare the rendered field with the width of the full value in the active typeface.
        var face = new Typeface(field.FontFamily, field.FontStyle, field.FontWeight, field.FontStretch);
        var text = new FormattedText(field.Text, System.Globalization.CultureInfo.CurrentCulture, field.FlowDirection,
            face, field.FontSize, field.Foreground, VisualTreeHelper.GetDpi(field).PixelsPerDip);
        double left = field.TranslatePoint(new Point(), container).X;
        Require(field.TextWrapping == TextWrapping.NoWrap && field.TextTrimming == TextTrimming.None &&
            !field.Text.Contains("\n") && !field.Text.Contains("\r") && field.ActualWidth + 1 >= text.Width &&
            left >= -1 && left + field.ActualWidth <= container.ActualWidth + 1,
            $"'{field.Text}' wraps or is clipped in {container.GetType().Name} " +
            $"({text.Width:F1} needed, {field.ActualWidth:F1} available at {left:F1} of {container.ActualWidth:F1}).");
    }

    private static void CheckInformation(string output)
    {
        var window = new MainWindow(false)
        {
            WindowState = WindowState.Normal, Left = -2000, Top = -2000, ShowInTaskbar = false
        };
        window.Show();
        var settings = new StaffMap.Properties.Settings();
        var numberToggle = (RibbonCheckBox)window.FindName("oShowEmployeeNumber");
        Require(((RibbonGroup)window.FindName("oInformationGroup")).Items.Contains(numberToggle) &&
            !settings.ShowEmployeeNumber && numberToggle.IsChecked == false && numberToggle.IsEnabled,
            "Employee Number must start unchecked in the built-in Information group.");
        Require(!settings.ShowTelephone && !settings.ShowSite && !settings.ShowLocation && !settings.ShowAwayDuration &&
            !settings.ShowTitle && ((RibbonCheckBox)window.FindName("oShowTelephone")).IsChecked == false &&
            ((RibbonCheckBox)window.FindName("oShowTitle")).IsChecked == false &&
            ((RibbonCheckBox)window.FindName("oShowSite")).IsChecked == false &&
            ((RibbonCheckBox)window.FindName("oShowLocation")).IsChecked == false &&
            ((RibbonCheckBox)window.FindName("oShowAwayDuration")).IsChecked == false,
            "Optional contact details must be deselected by default.");
        var manager = User("Alex Morgan", "Example", "North Campus");
        manager.Title = "Engineering Manager";
        manager.EmployeeNumber = "001234";
        manager.DirectoryId = Guid.NewGuid();
        manager.Location = "Building A, Room 205";
        var report = User("Jordan Lee", "Example", "North Campus");
        report.Manager = manager;
        report.ReportingManager = manager.DisplayName;
        report.Title = "Engineer";
        report.Location = "Building B, Room 301";
        report.SetPresence(15500, "Away", "17 min");
        var empty = new UserStruct { DisplayName = "No Office Details", Site = "", Location = null };
        var level = new OrgLevelConstruction.OrgLevel { Description = "Engineering" };
        level.oManagers.Add(manager);
        level.oReports.AddRange(new[] { report, empty });
        var card = new OrgLevelControl();
        card.SetOrganization(level);
        ((Canvas)window.FindName("oCanvas")).Children.Add(card);
        try
        {
            foreach (string mode in new[] { "Light", "Dark" })
            {
                ((ComboBox)window.FindName("oThemeSelection")).SelectedValue = mode;
                foreach (double fontSize in new[] { 12.0, 18.0 })
                {
                    card.FontSize = fontSize;
                    foreach (bool shown in new[] { false, true, false })
                    {
                        ((RibbonCheckBox)window.FindName("oShowTelephone")).IsChecked = shown;
                        ((RibbonCheckBox)window.FindName("oShowSite")).IsChecked = shown;
                        ((RibbonCheckBox)window.FindName("oShowTitle")).IsChecked = shown;
                        numberToggle.IsChecked = shown;
                        ((RibbonCheckBox)window.FindName("oShowLocation")).IsChecked = shown;
                        ((RibbonCheckBox)window.FindName("oShowAwayDuration")).IsChecked = shown;
                        card.SetOrganization(level);
                        card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        card.Arrange(new Rect(card.DesiredSize));
                        card.UpdateLayout();
                        Require(card.Background == window.FindResource("ChartSurfaceBrush"),
                            "Information cards do not follow the selected theme.");
                        foreach (var row in Descendants<OrgIndividual>(card))
                        {
                            var duration = (ContentPresenter)row.FindName("oAwayDuration");
                            Require(duration.IsVisible == shown, "Away Duration ignores its visibility setting.");
                            if (shown)
                            {
                                var label = Descendants<TextBlock>(duration).Single(text => text.IsVisible);
                                Require(label.Text == (row.UserStructSource == report ? "Away 17 min" : ""),
                                    "A person's row shows the wrong away duration.");
                                Require(label.TranslatePoint(new Point(label.ActualWidth, 0), card).X <=
                                    card.ActualWidth, "The away duration is clipped by its card.");
                            }
                            Require((row.TitleField != null) == (shown && row.UserStructSource != empty) &&
                                (row.TitleField == null || row.TitleField.TranslatePoint(
                                    new Point(row.TitleField.ActualWidth, 0), card).X <= card.ActualWidth),
                                "The job title is missing, duplicated on an empty row, or clipped.");
                            var number = row.EmployeeNumberField;
                            Require((number != null) == (shown && row.UserStructSource == manager),
                                "Employee Number ignores its toggle or displays an empty value.");
                            if (number != null)
                                Require(number.IsVisible && number.Text == "Employee Number: 001234" &&
                                    number.TranslatePoint(new Point(number.ActualWidth, 0), card).X <= card.ActualWidth,
                                    "The employee number is incorrect or clipped.");
                            foreach (string name in new[] { "Telephone", "Site", "Location" })
                            {
                                var field = (TextBlock)row.FindName("o" + name);
                                Require(field.Visibility == (shown && row.UserStructSource != empty ?
                                    Visibility.Visible : Visibility.Collapsed),
                                    name + " ignores its Information toggle or displays an empty value.");
                                if (field.Visibility == Visibility.Visible)
                                    Require(field.TranslatePoint(new Point(field.ActualWidth, 0), card).X <=
                                        card.ActualWidth, "An information field is clipped by its card.");
                            }
                        }
                        Require(!Descendants<TextBlock>(card).Any(text => text.Text.StartsWith("Reports To:")),
                            "The chart still includes inline Reports To labels.");
                        var heading = (TextBlock)card.FindName("oOrgLevelLabel");
                        var managers = (StackPanel)card.FindName("oManagerStackPanel");
                        var headcount = (TextBlock)card.FindName("oHeadcount");
                        Require(heading.TranslatePoint(new Point(0, heading.ActualHeight), card).Y <=
                            managers.TranslatePoint(new Point(), card).Y &&
                            managers.TranslatePoint(new Point(0, managers.ActualHeight), card).Y <=
                            headcount.TranslatePoint(new Point(), card).Y,
                            "Manager names are not directly under the group heading and above headcounts.");
                        if (shown) Render(card, Path.Combine(output, mode + "-Information-" + fontSize + ".png"), 144);
                    }
                }
                CheckCardCorners(new OrgLevelControl { Margin = new Thickness(0) });
                CheckCardCorners(OrgLevelConstruction.CreateTree(level, Orientation.Vertical));
            }

            // Information fields survive project and CSV round trips and accept reviewed directory updates.
            var document = OrganizationDocument.FromChart(level);
            var roundtrip = OrganizationCsv.Parse(OrganizationCsv.Export(
                RoundTrip(document)));
            var restored = roundtrip.ToChart().oManagers.Single();
            Require(restored.Location == manager.Location && restored.EmployeeNumber == "001234" &&
                roundtrip.People.Single(person => person.DisplayName == report.DisplayName).Site == report.Site,
                "Saving or exporting loses an information field.");
            var stored = document.People.Single(person => person.DirectoryId == manager.DirectoryId);
            stored.EmployeeNumber = null;
            stored.AdditionalAttributes = new Dictionary<string, string[]>
                { ["employeeID"] = new[] { "001234" } };
            document = RoundTrip(document);
            var incoming = RoundTrip(document);
            incoming.People[0].Location = "Building C";
            incoming.People[0].EmployeeNumber = "";
            var review = new OrganizationRefresh(document, incoming);
            var change = review.Changes.Single(item => item.Field == "Office");
            var cleared = review.Changes.Single(item => item.Field == "Employee Number");
            Require(cleared.Current == "001234" && review.Apply(document, new[] { change, cleared }) &&
                document.People[0].Location == "Building C" &&
                RoundTrip(document).ToChart().oManagers.Single().EmployeeNumber == "",
                "Reviewing directory updates loses the office change or restores a cleared employee number.");
        }
        finally
        {
            window.ApplyPreferences(settings);
            window.Close();
        }
        CheckInformationReflow(output);
    }

    private static void CheckInformationReflow(string output)
    {
        var shared = new OrgLevelConstruction.OrgLevel { Description = "Shared Team" };
        var alex = User("Alex", "Example", "");
        alex.Location = "North Campus, Administration Building, Sixth Floor, Office 620";
        shared.oReports.Add(alex);
        var wide = new OrgLevelConstruction.OrgLevel { Description = "Another Team" };
        wide.oReports.Add(new UserStruct { DisplayName = new string('W', 90), Location = new string('W', 110),
            Email = "wide@example.test" });
        var left = new OrgLevelConstruction.OrgLevel { Description = "Left" };
        var right = new OrgLevelConstruction.OrgLevel { Description = "Right" };
        left.oSubs.Add(shared);
        right.oSubs.AddRange(new[] { wide, shared });
        var root = new OrgLevelConstruction.OrgLevel { Description = "Company" };
        root.oSubs.AddRange(new[] { left, right });
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var window = new MainWindow(false, findOrganizations: prefix =>
            new System.Collections.Generic.List<OrgLevelConstruction.OrganizationGroup>())
        {
            ConfirmSaveChanges = () => MessageBoxResult.No, WindowState = WindowState.Normal,
            Left = -2000, Top = -2000, ShowInTaskbar = false, Width = 1040, Height = 710
        };
        var saved = new StaffMap.Properties.Settings();
        window.CapturePreferences(saved);
        try
        {
            window.ApplyPreferences(new StaffMap.Properties.Settings { ShowTelephone = false, ShowPresence = false,
                ShowTools = false, ShowLocation = true });
            window.Show();
            Complete(ImportFixture(window, OrganizationDocument.FromChart(root)));
            var scroll = (ScrollViewer)window.FindName("oScrollViewer");
            var viewport = (ScrollContentPresenter)scroll.Template.FindName("PART_ScrollContentPresenter", scroll);
            var canvas = (Canvas)window.FindName("oCanvas");
            var zoom = (Slider)window.FindName("oSlider");
            var location = (RibbonCheckBox)window.FindName("oShowLocation");
            Point Center() => new Point(viewport.ActualWidth / 2, viewport.ActualHeight / 2);
            void PanTo(FrameworkElement element, Point point)
            {
                Vector delta = element.TranslatePoint(point, viewport) - Center();
                scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset + delta.X);
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset + delta.Y);
                scroll.UpdateLayout();
            }
            foreach (var style in new[] { "PersonFocus", "RelationshipNetwork", "HorizontalTree", "VerticalCondensed",
                "HorizontalCondensed", "VerticalTree" })
            {
                location.IsChecked = true;
                var toggle = ((RibbonGroup)window.FindName("oLayoutStyleGroup")).Items.OfType<RibbonToggleButton>()
                    .FirstOrDefault(item => (string)item.Tag == style);
                if (toggle != null) toggle.IsChecked = true;
                else
                {
                    var menu = ((RibbonMenuButton)window.FindName("oMoreLayouts")).Items.OfType<RibbonMenuItem>()
                        .Single(item => (string)item.Tag == style);
                    menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, menu));
                }
                bool people = style == "PersonFocus" || style == "RelationshipNetwork";
                FrameworkElement Card() => people ? (FrameworkElement)Descendants<Border>(canvas)
                    .Single(card => card.Tag is UserStruct user && user.DisplayName == "Alex") :
                    Descendants<OrgLevelControl>(canvas).Single(card =>
                        card.Organization.Description == "Shared Team" &&
                        card.ParentDepartment.Organization.Description == "Right");
                Point InCard(FrameworkElement card) => new Point(card.ActualWidth * .42, card.ActualHeight * .53);
                zoom.Value = 1.6;
                scroll.UpdateLayout();
                DrainPresenceEvents();
                var original = Card();
                double width = original.ActualWidth;
                double height = original.ActualHeight;
                PanTo(original, InCard(original));
                Require((original.TranslatePoint(InCard(original), viewport) - Center()).Length < 2,
                    style + " could not pan to the test card.");

                // Keep the same occurrence centered while the widest field changes across branches.
                foreach (bool show in new[] { false, true, false })
                {
                    location.IsChecked = show;
                    scroll.UpdateLayout();
                    DrainPresenceEvents();
                    var card = Card();
                    double drift = (card.TranslatePoint(InCard(card), viewport) - Center()).Length;
                    if (people)
                        Require(show ? Math.Abs(card.ActualHeight - height) < 2 : card.ActualHeight < height - 5,
                            $"{style} did not resize the person card vertically when Location changed.");
                    else CheckGroupWidths(canvas, style);
                    Require((show ? Math.Abs(width - card.ActualWidth) < 2 : card.ActualWidth < width - 20) &&
                        zoom.Value == 1.6 && drift < 2,
                        $"{style} reflowed from {width:F1} to {card.ActualWidth:F1} at zoom {zoom.Value:F2} " +
                        $"with {drift:F1} DIPs of center drift (Location = {show}).");
                    if (style == "VerticalCondensed")
                        Render(viewport, Path.Combine(output, show ? "Location-Shown.png" : "Location-Hidden.png"), 96);
                }
                if (style == "VerticalTree")
                {
                    var title = (RibbonCheckBox)window.FindName("oShowTitle");
                    title.IsChecked = true;
                    location.IsChecked = true;
                    title.IsChecked = false;
                    location.IsChecked = false;
                    DrainPresenceEvents();
                    var card = Card();
                    Require((card.TranslatePoint(InCard(card), viewport) - Center()).Length < 2 && zoom.Value == 1.6,
                        "Changing multiple display fields in succession moves the centered department.");
                }
            }

            // Keep a center in the pan margin at the same distance from the chart edge.
            Rect bounds = VisualTreeHelper.GetDescendantBounds(canvas);
            var margin = new Vector(30, 20);
            PanTo(canvas, bounds.TopLeft - margin);
            location.IsChecked = true;
            scroll.UpdateLayout();
            bounds = VisualTreeHelper.GetDescendantBounds(canvas);
            double marginDrift = (canvas.TranslatePoint(bounds.TopLeft - margin, viewport) - Center()).Length;
            Require(marginDrift < 2 && zoom.Value == 1.6,
                "Changing fields moves a viewport centered in the chart margin.");

            scroll.ScrollToHorizontalOffset(scroll.ScrollableWidth);
            scroll.UpdateLayout();
            double gap = viewport.TranslatePoint(Center(), canvas).X - bounds.Right;
            location.IsChecked = false;
            scroll.UpdateLayout();
            bounds = VisualTreeHelper.GetDescendantBounds(canvas);
            double newGap = viewport.TranslatePoint(Center(), canvas).X - bounds.Right;
            Require(gap > 0 && Math.Abs(newGap - gap) * zoom.Value < 2,
                $"Shrinking a chart at the scroll limit changed the margin from {gap:F1} to {newGap:F1}.");
        }
        finally
        {
            window.ApplyPreferences(saved);
            window.Close();
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private static void CheckCardCorners(FrameworkElement card)
    {
        card.Margin = new Thickness(0);
        Layout(card, 480, 180);
        var border = (Border)card.FindName("oMainBorder");
        var bitmap = new RenderTargetBitmap(960, 360, 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(card);
        var start = border.TranslatePoint(new Point(), card);
        var sample = new byte[4];
        byte Alpha(double x, double y)
        {
            bitmap.CopyPixels(new Int32Rect((int)((start.X + x) * 2), (int)((start.Y + y) * 2), 1, 1),
                sample, 4, 0);
            return sample[3];
        }
        Require(Alpha(2, 12) == 255 && new[] { 0.5, border.ActualWidth - 1 }.All(x =>
            new[] { 0.5, border.ActualHeight - 1 }.All(y => Alpha(x, y) == 0)),
            "The organization fill paints outside its rounded border.");
    }
}
