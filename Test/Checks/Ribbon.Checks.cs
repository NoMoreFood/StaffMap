using StaffMap;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Controls.Ribbon;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

internal static partial class StaffMapChecks
{
    private static void CheckRibbonAppearance(string output)
    {
        WithWindow(window =>
        {
            window.Show();
            Complete(ImportFixture(window, MergerFixture()));
            var ribbon = (Ribbon)window.FindName("oRibbon");
            var theme = (ComboBox)window.FindName("oThemeSelection");
            var check = (RibbonCheckBox)window.FindName("oShowTelephone");
            var layouts = LayoutButtons(window);
            var overview = layouts["TeamOverview"];
            var refresh = (RibbonMenuButton)window.FindName("oRefreshData");
            var home = (RibbonTab)ribbon.Items[0];
            overview.IsChecked = true;

            // Every chart layout must be selectable directly, even when the ribbon only has room for icons.
            void CheckLayoutButtons(bool expectLabels)
            {
                foreach (string name in Enum.GetNames(typeof(OrgLayoutStyle)))
                {
                    var button = layouts[name];
                    var center = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2),
                        ribbon);
                    var hit = ribbon.InputHitTest(center) as Visual;
                    Require(button.IsVisible && button.IsEnabled && hit != null &&
                        (hit == button || button.IsAncestorOf(hit)) &&
                        Descendants<Image>(button).Any(image => image.IsVisible && image.Source != null) &&
                        !string.IsNullOrWhiteSpace(button.ToolTipTitle), name + " is unavailable on the ribbon.");
                    if (expectLabels)
                        Require(Descendants<TextBlock>(button).Any(text => text.IsVisible && text.Text == button.Label),
                            name + " lost its label at the default window width.");
                }
            }

            // Theme changes must repaint the native glyph and retain its real toggle behavior.
            foreach (string mode in new[] { "Light", "Dark", "Light" })
            {
                home.IsSelected = true;
                window.Width = 1180;
                ribbon.FontSize = 13;
                theme.SelectedValue = mode;
                window.UpdateLayout();
                CheckRibbonCaptions(home);
                CheckLayoutButtons(true);

                // A selected layout should have one themed outline and room on both sides of its caption.
                var borders = Descendants<Border>(overview).ToList();
                var label = Descendants<TextBlock>(overview).Single(text => text.IsVisible &&
                    text.Text == overview.Label);
                var first = label.ContentStart.GetCharacterRect(LogicalDirection.Forward).TopLeft;
                var last = label.ContentEnd.GetCharacterRect(LogicalDirection.Backward).TopRight;
                double left = label.TranslatePoint(first, overview).X;
                double right = overview.ActualWidth - label.TranslatePoint(last, overview).X;
                Require(borders.Any(border => border.Background == window.FindResource("ChartSelectedBrush") &&
                    border.BorderBrush == window.FindResource("ChartAccentBrush")) &&
                    !borders.Any(border => border.BorderBrush is GradientBrush || border.Background is GradientBrush),
                    "The selected layout has a second highlight or stale theme colors.");
                Require(Math.Min(left, right) >= 4 && Math.Abs(left - right) <= 3,
                    "The selected layout caption is off-center or too close to the border.");

                foreach (RibbonTab tab in ribbon.Items)
                    foreach (RibbonGroup group in tab.Items)
                        foreach (var item in group.Items.OfType<DependencyObject>().Where(item =>
                            item is RibbonButton || item is RibbonToggleButton || item is RibbonCheckBox))
                        {
                            var image = (DrawingImage)(item.GetValue(RibbonControlService.SmallImageSourceProperty) ??
                                item.GetValue(RibbonControlService.LargeImageSourceProperty));
                            if (item is RibbonCheckBox toggle && image == null)
                            {
                                Require(!string.IsNullOrWhiteSpace(toggle.Label), "A ribbon checkbox has no label.");
                                continue;
                            }
                            Require(image != null && !image.Drawing.Bounds.IsEmpty &&
                                ((GeometryDrawing)image.Drawing).Brush == window.FindResource("ChartTextBrush"),
                                "A ribbon action has no font glyph or retains a stale theme color.");
                        }
                var surface = (Border)check.Template.FindName("PART_CheckBorder", check);
                var overlay = (FrameworkElement)check.Template.FindName("InnerBorder", check);
                var mark = (Shape)check.Template.FindName("CheckMark", check);
                Require(surface.Background == window.FindResource("ChartSurfaceBrush") &&
                    overlay.Visibility == Visibility.Collapsed && mark.Stroke == null &&
                    check.Foreground == window.FindResource("ChartTextBrush"),
                    "A ribbon checkbox retains a pale surface, glass overlay, or stale theme color.");

                // Check the directory refresh popup after each theme switch.
                refresh.IsDropDownOpen = true;
                try
                {
                    DrainPresenceEvents();
                    var popup = (Popup)refresh.Template.FindName("PART_Popup", refresh);
                    var background = (Border)refresh.Template.FindName("SubMenuInnerBorder", refresh);
                    var fill = (Shape)refresh.Template.FindName("OverlayRect", refresh);
                    var item = (RibbonMenuItem)refresh.Items[0];
                    var sidebar = (Panel)item.Template.FindName("SideBarOverlay", item);
                    var brush = window.FindResource("ChartSurfaceBrush");
                    Require(item.IsVisible && background.Background == brush && fill.Fill == brush &&
                        sidebar.Background == brush && item.Foreground == window.FindResource("ChartTextBrush"),
                        "Refresh From AD retains a fixed background or stale text color.");
                    Render((FrameworkElement)popup.Child, System.IO.Path.Combine(output, mode + "-Refresh.png"), 144);
                }
                finally { refresh.IsDropDownOpen = false; }

                check.IsChecked = false;
                WaitForRibbonGlyph(mark, false);
                string uncheckedPath = System.IO.Path.Combine(output, mode + "-Ribbon-Unchecked.png");
                Render(check, uncheckedPath, 192);
                var peer = UIElementAutomationPeer.CreatePeerForElement(check);
                object provider = peer.GetPattern(PatternInterface.Toggle);
                provider.GetType().GetInterfaces().Single(type => type.Name == "IToggleProvider")
                    .GetMethod("Toggle").Invoke(provider, null);
                Require(check.IsChecked == true && UserStruct.TelephoneVisible == Visibility.Visible,
                    "The themed ribbon checkbox does not toggle or update its application setting.");
                WaitForRibbonGlyph(mark, true);
                string checkedPath = System.IO.Path.Combine(output, mode + "-Ribbon-Checked.png");
                Render(check, checkedPath, 192);
                Require(!File.ReadAllBytes(uncheckedPath).SequenceEqual(File.ReadAllBytes(checkedPath)),
                    "Checked and unchecked ribbon controls render identically.");

                // Native keyboard cues and disabled feedback must remain visible after recoloring.
                var cues = (DependencyPropertyKey)typeof(RibbonControlService).GetField("ShowKeyboardCuesPropertyKey",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                check.SetValue(cues, true);
                window.UpdateLayout();
                var focus = (Shape)check.Template.FindName("FocusVisual", check);
                Require(focus.Visibility == Visibility.Visible &&
                    focus.Stroke == window.FindResource("ChartAccentBrush"),
                    "Ribbon keyboard focus is hidden or lacks a contrasting outline.");
                Render(check, System.IO.Path.Combine(output, mode + "-Ribbon-Focus.png"), 192);
                check.ClearValue(cues);
                check.IsEnabled = false;
                window.UpdateLayout();
                Require(surface.Opacity < 1, "Disabled ribbon checkboxes lose their native visual feedback.");
                Render(check, System.IO.Path.Combine(output, mode + "-Ribbon-Disabled.png"), 192);
                check.IsEnabled = true;
                window.UpdateLayout();
                Render(ribbon, System.IO.Path.Combine(output, mode + "-Ribbon.png"), 144);
            }

            // Collapsing and restoring groups replaces their templates; captions must keep their space.
            foreach (double fontSize in new[] { 13.0, 18.0 })
            {
                ribbon.FontSize = fontSize;
                foreach (RibbonTab tab in ribbon.Items)
                {
                    tab.IsSelected = true;
                    window.Width = 1180;
                    window.UpdateLayout();
                    CheckRibbonCaptions(tab);
                    if (tab == home)
                    {
                        var group = home.Items.OfType<RibbonGroup>()
                            .Single(item => (string)item.Header == "Organizations");

                        // At larger text sizes the ribbon can move the actions into a popup.
                        if (group.IsCollapsed)
                        {
                            group.IsDropDownOpen = true;
                            DrainPresenceEvents();
                            window.UpdateLayout();
                        }
                        foreach (var action in group.Items.Cast<Control>())
                        {
                            var icon = Descendants<Image>(action).First(image => image.IsVisible);
                            var caption = (string)action.GetValue(RibbonControlService.LabelProperty);
                            var text = Descendants<TextBlock>(action)
                                .First(item => item.IsVisible && item.Text == caption);
                            var start = text.ContentStart.GetCharacterRect(LogicalDirection.Forward).TopLeft;
                            double gap = text.TranslatePoint(start, action).X -
                                icon.TranslatePoint(new Point(icon.ActualWidth, 0), action).X;
                            Require(gap >= 5, caption + " has insufficient space between its icon and label.");
                        }
                        group.IsDropDownOpen = false;
                    }
                    window.Width = 760;
                    window.UpdateLayout();
                    if (tab == home) CheckLayoutButtons(false);
                    foreach (RibbonGroup group in tab.Items)
                    {
                        if (!group.IsVisible || !group.IsCollapsed) continue;
                        Require(Descendants<Image>(group).Any(icon => icon.IsVisible &&
                            icon.Source is DrawingImage image && !image.Drawing.Bounds.IsEmpty),
                            "Missing collapsed ribbon icon for " + group.Header);
                        group.IsDropDownOpen = true;
                        try
                        {
                            DrainPresenceEvents();
                            window.UpdateLayout();
                            CheckRibbonCaption(group);
                            var popup = (Popup)group.Template.FindName("PART_Popup", group);
                            Render((FrameworkElement)popup.Child, System.IO.Path.Combine(output,
                                "Ribbon-" + group.Header + "-Popup-" + fontSize + ".png"), 192);
                        }
                        finally { group.IsDropDownOpen = false; }
                    }
                    window.Width = 1180;
                    window.UpdateLayout();
                    CheckRibbonCaptions(tab);
                    if (tab == home) CheckLayoutButtons(fontSize == 13);
                    Render(ribbon, System.IO.Path.Combine(output,
                        "Ribbon-" + tab.Header + "-Restored-" + fontSize + ".png"), 192);
                }
            }
        });
    }

    private static void CheckRibbonCaptions(RibbonTab tab)
    {
        foreach (RibbonGroup group in tab.Items)
            if (group.IsVisible && !group.IsCollapsed) CheckRibbonCaption(group);
    }

    private static void CheckRibbonCaption(RibbonGroup group)
    {
        foreach (var label in group.Items.OfType<Grid>().SelectMany(grid => grid.Children.OfType<Label>()))
        {
            if (!label.IsVisible) continue;
            Rect labelText = VisualTreeHelper.GetDescendantBounds(label);
            Require(labelText.Right <= label.ActualWidth + .75,
                "A ribbon label is clipped at the selected text size: " + label.Content);
        }
        var header = (FrameworkElement)group.Template.FindName("PART_Header", group);
        var row = (FrameworkElement)VisualTreeHelper.GetParent(header);
        Rect text = VisualTreeHelper.GetDescendantBounds(header);
        Rect inRow = header.TransformToAncestor(row).TransformBounds(text);
        Require(!text.IsEmpty && inRow.Left >= -.75 && inRow.Right <= row.ActualWidth + .75 &&
            inRow.Bottom <= row.ActualHeight - 3 + .75,
            "A ribbon group caption is clipped or lacks bottom spacing: " + group.Header +
            "; text=" + text + "; header=" + header.RenderSize + "; row=" + row.RenderSize +
            "; inRow=" + inRow + "; max=" + header.MaxHeight + "; margin=" + header.Margin);
    }

    private static void WaitForRibbonGlyph(Shape mark, bool visible)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(2);
        while ((visible ? mark.Opacity < .99 : mark.Opacity > .01) && DateTime.UtcNow < deadline)
        {
            DrainPresenceEvents();
            Thread.Sleep(10);
        }
        mark.UpdateLayout();
        Require(visible ? mark.Opacity >= .99 : mark.Opacity <= .01,
            "The ribbon check mark does not follow its checked state.");
    }
}
