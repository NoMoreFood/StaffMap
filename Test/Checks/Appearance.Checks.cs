using StaffMap;
using System;
using System.Configuration;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Controls.Ribbon;
using System.Windows.Media;

internal static partial class StaffMapChecks
{
    private static void CheckHover(Control action, string brush)
    {
        // Exercise the real template triggers without moving the desktop pointer to the test window.
        var window = Window.GetWindow(action);
        var hover = (DependencyPropertyKey)typeof(UIElement).GetField("IsMouseOverPropertyKey",
            BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        var bounds = new Rect(action.TranslatePoint(new Point(), window), action.RenderSize);
        action.SetValue(hover, true);
        try
        {
            window.UpdateLayout();
            var surfaces = Descendants<Border>(action).Where(border => border.IsVisible).ToList();
            Require(surfaces.Count(b => b.Background == window.FindResource(brush)) == 1 &&
                !surfaces.Any(b => b.Background is GradientBrush || b.BorderBrush is GradientBrush) &&
                bounds == new Rect(action.TranslatePoint(new Point(), window), action.RenderSize),
                action.Name + " has a missing, layered or shifting hover highlight.");
            if (brush == "ChartSelectedHoverBrush")
                Require(surfaces.Any(border => border.BorderBrush == window.FindResource("ChartAccentBrush")),
                    "Hovering the active button hides its selection.");
            if (action is RibbonTabHeader)
                Require(surfaces.Any(border => border.Background == window.FindResource("ChartAccentBrush")),
                    "Hovering the active tab hides its selection.");
        }
        finally { action.ClearValue(hover); }
    }

    private static void CheckChartBars(string output)
    {
        WithWindow(window =>
        {
            window.Show();
            Complete(ImportFixture(window, MergerFixture()));
            var toolbar = (FrameworkElement)window.FindName("oToolbar");
            var search = (TextBox)window.FindName("oSearch");
            var next = (Button)window.FindName("oSearchNext");
            var levels = (ComboBox)window.FindName("oVisibleLevels");
            Rect Bounds(FrameworkElement item) => new Rect(item.TranslatePoint(new Point(), window), item.RenderSize);

            foreach (string mode in new[] { "Light", "Dark" })
            {
                // Showing results must leave both navigation and the next group in place.
                ((ComboBox)window.FindName("oThemeSelection")).SelectedValue = mode;
                window.Width = mode == "Light" ? 1180 : window.MinWidth;
                window.FontSize = mode == "Light" ? 13 : 18;
                DrainPresenceEvents();
                var arrows = Bounds(next);
                var picker = Bounds(levels);
                search.Text = "Manager";
                window.UpdateLayout();
                Require(next.IsEnabled && arrows == Bounds(next) && picker == Bounds(levels),
                    "The match count moves the chart tools.");
                CheckHover(next, "ChartHoverBrush");
                CheckHover((Button)window.FindName("oClearSearch"), "ChartHoverBrush");
                Render(toolbar, Path.Combine(output, mode + "-Toolbar.png"), 144);
                search.Clear();
            }
        });
    }

    private static void CheckAppearance(MainWindow window, string output)
    {
        var rules = NameRules(@"<displayNameRules>
            <annotation attribute='title' pattern='Classifier' suffix=' ◆'>
                <description>Classifier</description></annotation>
            <annotation attribute='title' pattern='Advisor' suffix=' ★'><description>Advisor</description></annotation>
            <annotation attribute='title' pattern='Critique' suffix=' ✎'>
                <description>Critique Facilitator</description></annotation>
            <annotation attribute='title' pattern='Assistant' suffix=' ✉'>
                <description>Administrator Assistant</description></annotation>
        </displayNameRules>");
        int count = 0;
        var organization = Organization(1, 2, ref count);
        organization.NameRules = rules;
        foreach (var role in rules.Legend)
            organization.oReports.Add(User("Alexandra Montgomery " + role.Key, "Example", "North"));
        WindowField("oActiveOrgLevel").SetValue(window, organization);
        var canvas = (Canvas)window.FindName("oCanvas");
        var content = (FrameworkElement)window.Content;
        var font = (ComboBox)window.FindName("oFontSelection");
        var spacing = (ComboBox)window.FindName("oOrganizationSpacing");
        var showLegend = (RibbonCheckBox)window.FindName("oShowLegend");
        Require(!font.IsEditable && font.Items.Cast<FontFamily>().Any(item => item.Source == "Segoe UI"),
            "The font selector accepts arbitrary text or omits the default font.");

        // Font changes must remeasure every layout, including its connector endpoints and exported legend.
        window.Width = 1180;
        window.Height = 780;
        foreach (string family in new[] { "Consolas", "Times New Roman" })
        {
            ((ComboBox)window.FindName("oThemeSelection")).SelectedValue = family == "Consolas" ? "Dark" : "Light";
            foreach (string style in StandardLayouts)
            {
                ((RibbonToggleButton)window.FindName(style)).IsChecked = true;
                font.SelectedValue = "Segoe UI";
                showLegend.IsChecked = true;
                Layout(content, 1180, 780);
                var previous = Descendants<OrgLevelControl>(canvas).First();
                font.SelectedValue = family;
                Layout(content, 1180, 780);
                var cards = Descendants<OrgLevelControl>(canvas).ToArray();
                Require(cards.Length == count && !ReferenceEquals(cards[0], previous) &&
                    cards.All(card => card.FontFamily.Source == family),
                    "Changing fonts loses departments or fails to remeasure the chart.");
                Require(window.FontFamily.Source == family &&
                    ((TextBox)window.FindName("oSearch")).FontFamily.Source == family &&
                    ((Ribbon)window.FindName("oRibbon")).FontFamily.Source == family,
                    "The selected font is not applied to application controls.");
                var legend = canvas.Children.OfType<Border>().Single();
                Require(AutomationProperties.GetName(legend) == "Legend" &&
                    Descendants<TextBlock>(legend).Select(text => text.Text).Contains("Administrator Assistant") &&
                    Descendants<TextBlock>(legend).All(text => text.FontFamily.Source == family),
                    "The legend loses descriptions, glyphs, or the selected font.");
                var legendBounds = new Rect(Canvas.GetLeft(legend), Canvas.GetTop(legend),
                    legend.ActualWidth, legend.ActualHeight);
                Require(cards.All(card => card.TranslatePoint(new Point(0, card.ActualHeight), canvas).Y <
                    legendBounds.Top), "The legend overlaps a department.");
                foreach (var card in cards)
                    Require(VisualTreeHelper.GetDescendantBounds(card).Right <= card.ActualWidth + 1,
                        "Changing fonts clips chart content.");
                var person = Descendants<OrgIndividual>(cards[0]).First();
                person.ContextMenu.PlacementTarget = person;
                person.ContextMenu.IsOpen = true;
                DrainPresenceEvents();
                Require(person.ContextMenu.FontFamily.Source == family,
                    "The contact menu ignores the application font.");
                person.ContextMenu.IsOpen = false;
                var bitmap = window.CreateChartBitmap();
                MainWindow.SavePng(bitmap, Path.Combine(output, family + "-" + style + "-Legend.png"));
                showLegend.IsChecked = false;
                Layout(content, 1180, 780);
                Require(!canvas.Children.OfType<Border>().Any() &&
                    window.CreateChartBitmap().PixelHeight < bitmap.PixelHeight,
                    "Hiding the legend leaves it visible or included in exports.");
            }
        }

        // Persist through the real settings provider without retaining changes in the test user's profile.
        string path = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath;
        byte[] original = File.Exists(path) ? File.ReadAllBytes(path) : null;
        try
        {
            spacing.SelectedItem = .25;
            var saved = new StaffMap.Properties.Settings();
            window.CapturePreferences(saved);
            saved.Save();
            var restored = new StaffMap.Properties.Settings();
            restored.Reload();
            Require(restored.FontFamily == "Times New Roman" && !restored.ShowLegend,
                "Font and legend choices do not survive saving and reloading user preferences.");
            font.SelectedValue = "Segoe UI";
            showLegend.IsChecked = true;
            spacing.SelectedItem = 1.0;
            window.ApplyPreferences(restored);
            Require((string)font.SelectedValue == "Times New Roman" && showLegend.IsChecked == false &&
                !canvas.Children.OfType<Border>().Any(), "Restoring preferences does not update the chart.");
            Require((double)spacing.SelectedItem == .25, "Organization spacing does not survive a settings reload.");
        }
        finally
        {
            if (original == null) File.Delete(path);
            else File.WriteAllBytes(path, original);
        }
        font.SelectedValue = "Segoe UI";
        showLegend.IsChecked = true;
        window.Width = 760;
        window.Height = 460;
        Layout(content, 760, 460);
        Click(window, "oFit");
        Layout(content, 760, 460);
        Render(content, Path.Combine(output, "Appearance-Narrow.png"), 144);
        var appearance = Descendants<RibbonGroup>((Ribbon)window.FindName("oRibbon"))
            .Single(group => (string)group.Header == "Appearance");
        if (appearance.IsCollapsed) appearance.IsDropDownOpen = true;
        DrainPresenceEvents();
        font.IsDropDownOpen = true;
        DrainPresenceEvents();
        Require(font.IsVisible && font.IsDropDownOpen,
            "The font menu cannot open at the minimum window size.");
        var popup = (Popup)font.Template.FindName("PART_Popup", font);
        Layout((FrameworkElement)popup.Child, 320, 320);
        Render((FrameworkElement)popup.Child, Path.Combine(output, "Fonts.png"), 144);
        font.IsDropDownOpen = false;
        appearance.IsDropDownOpen = false;
        organization.NameRules = NameRules(@"<displayNameRules>
            <annotation attribute='title' pattern='Advisor' suffix=' (A Very Long Annotation)'>
                <description>Advisors who coordinate planning, mentoring and professional development
                across regional engineering teams.</description>
            </annotation>
        </displayNameRules>");
        showLegend.IsChecked = false;
        showLegend.IsChecked = true;
        Layout(content, 760, 460);
        var wide = canvas.Children.OfType<Border>().Single();
        foreach (var field in Descendants<TextBlock>(wide)) CheckSingleLine(field, wide);
        MainWindow.SavePng(window.CreateChartBitmap(), Path.Combine(output, "Legend-Wide.png"));
        organization.NameRules = NameRules("<displayNameRules/>");
        showLegend.IsChecked = false;
        showLegend.IsChecked = true;
        Require(!canvas.Children.OfType<Border>().Any(), "An empty configuration produces an empty legend.");
    }
}
