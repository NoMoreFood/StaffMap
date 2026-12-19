using StaffMap;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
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

                    // Measuring text can materialize a Run inside the hit TextBlock.
                    var target = ribbon.InputHitTest(center);
                    var hit = target is Run run ? run.Parent as Visual : target as Visual;
                    Require(button.IsVisible && button.IsEnabled && hit != null &&
                        (hit == button || button.IsAncestorOf(hit)) &&
                        Descendants<Image>(button).Any(image => image.IsVisible && image.Source != null) &&
                        !string.IsNullOrWhiteSpace(button.ToolTipTitle), name + " is unavailable on the ribbon.");
                    if (expectLabels)
                        Require(Descendants<TextBlock>(button).Any(text => text.IsVisible && text.Text == button.Label),
                            name + " lost its label at the default window width.");
                }
            }

            // Theme changes must repaint the glyphs and retain the controls' real toggle behavior.
            foreach (string mode in new[] { "Light", "Dark", "Light" })
            {
                home.IsSelected = true;
                window.Width = 1180;
                ribbon.FontSize = 13;
                theme.SelectedValue = mode;
                window.UpdateLayout();
                CheckRibbonCaptions(home);
                CheckLayoutButtons(true);
                Require(((RibbonCheckBox)window.FindName("oShowMetrics")).IsVisible,
                    "Workforce requires opening a popup at the default width.");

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
                CheckHover(overview, "ChartSelectedHoverBrush");
                CheckHover(Descendants<RibbonTabHeader>(ribbon).Single(tab => tab.IsRibbonTabSelected),
                    "ChartHoverBrush");
                CheckHover(layouts["HorizontalCondensed"], "ChartHoverBrush");
                CheckHover((RibbonButton)window.FindName("oRefresh"), "ChartHoverBrush");
                CheckHover((RibbonToggleButton)refresh.Template.FindName("PART_ToggleButton", refresh),
                    "ChartHoverBrush");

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
                // Check the directory refresh popup after each theme switch.
                refresh.IsDropDownOpen = true;
                try
                {
                    DrainPresenceEvents();
                    var popup = (Popup)refresh.Template.FindName("PART_Popup", refresh);
                    var background = (Border)refresh.Template.FindName("SubMenuInnerBorder", refresh);
                    var fill = (Shape)refresh.Template.FindName("OverlayRect", refresh);
                    var item = (RibbonMenuItem)refresh.Items[0];
                    var caption = (ContentPresenter)item.Template.FindName("ItemLabel", item);
                    var brush = window.FindResource("ChartSurfaceBrush");
                    Require(item.IsVisible && background.Background == brush && fill.Fill == brush &&
                        item.Foreground == window.FindResource("ChartTextBrush") &&
                        caption.TranslatePoint(new Point(), item).X >= 6 &&
                        caption.ActualWidth + 12 <= item.ActualWidth,
                        "Refresh From AD loses its theme or menu padding.");
                    Render((FrameworkElement)popup.Child, System.IO.Path.Combine(output, mode + "-Refresh.png"), 144);
                }
                finally { refresh.IsDropDownOpen = false; }

                window.Width = 1800;
                window.UpdateLayout();

                // A highlighted option must leave the current selection identifiable.
                theme.IsDropDownOpen = true;
                var option = (ComboBoxItem)theme.Items[0];
                var highlight = (DependencyPropertyKey)typeof(ComboBoxItem).GetField("IsHighlightedPropertyKey",
                    BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
                try
                {
                    DrainPresenceEvents();
                    option.SetValue(highlight, true);
                    var selected = (ComboBoxItem)theme.SelectedItem;
                    Require(option.IsVisible && option.Background == window.FindResource("ChartHoverBrush") &&
                        selected.Background == window.FindResource("ChartSelectedBrush") &&
                        selected.BorderBrush == window.FindResource("ChartAccentBrush"),
                        "Hovering a ribbon option obscures the selected option.");
                }
                finally
                {
                    option.ClearValue(highlight);
                    theme.IsDropDownOpen = false;
                }

                CheckHover(check, "ChartHoverBrush");
                check.IsChecked = false;
                CheckRibbonGlyph(check, false);
                string uncheckedPath = System.IO.Path.Combine(output, mode + "-Ribbon-Unchecked.png");
                Render(check, uncheckedPath, 192);
                var peer = UIElementAutomationPeer.CreatePeerForElement(check);
                object provider = peer.GetPattern(PatternInterface.Toggle);
                provider.GetType().GetInterfaces().Single(type => type.Name == "IToggleProvider")
                    .GetMethod("Toggle").Invoke(provider, null);
                Require(check.IsChecked == true && UserStruct.TelephoneVisible == Visibility.Visible,
                    "The themed ribbon checkbox does not toggle or update its application setting.");
                CheckRibbonGlyph(check, true);
                CheckHover(check, "ChartHoverBrush");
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
                Require(check.Opacity < 1, "Disabled ribbon checkboxes lose their visual feedback.");
                Render(check, System.IO.Path.Combine(output, mode + "-Ribbon-Disabled.png"), 192);
                check.IsEnabled = true;
                window.Width = 1180;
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
                    window.Width = 760;
                    window.UpdateLayout();
                    if (tab == home) CheckLayoutButtons(false);
                    foreach (RibbonGroup group in tab.Items)
                    {
                        if (!group.IsVisible || !group.IsCollapsed) continue;
                        Require(Descendants<Image>(group).Any(icon => icon.IsVisible &&
                            icon.Source is DrawingImage image && !image.Drawing.Bounds.IsEmpty),
                            "Missing collapsed ribbon icon for " + group.Header);
                        var button = (RibbonToggleButton)group.Template.FindName("PART_ToggleButton", group);
                        CheckHover(button, "ChartHoverBrush");
                        group.IsDropDownOpen = true;
                        try
                        {
                            DrainPresenceEvents();
                            window.UpdateLayout();
                            Require(Descendants<Border>(group).Any(border =>
                                border.Background == window.FindResource("ChartSelectedBrush") &&
                                border.BorderBrush == window.FindResource("ChartAccentBrush")),
                                group.Header + " lacks an open state.");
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

            // Keep the last Home group reachable without scrolling even with wide characters.
            home.IsSelected = true;
            ribbon.FontFamily = new FontFamily("Consolas");
            ribbon.FontSize = 18;
            window.Width = window.MinWidth;
            window.UpdateLayout();
            CheckLayoutButtons(false);
            var appearance = (RibbonGroup)window.FindName("oAppearanceGroup");
            Require(appearance.IsVisible &&
                appearance.TranslatePoint(new Point(appearance.ActualWidth, 0), ribbon).X <= ribbon.ActualWidth,
                "The narrow ribbon clips Appearance at a larger text size.");
        });
    }

    private static void CheckRibbonCaptions(RibbonTab tab)
    {
        var overlay = (Shape)tab.Template.FindName("OverlayRect", tab);
        Require(overlay.Fill == tab.FindResource("ChartSurfaceBrush"),
            tab.Header + " shows the framework gradient behind the ribbon groups.");
        foreach (RibbonGroup group in tab.Items)
            if (group.IsVisible && !group.IsCollapsed) CheckRibbonCaption(group);
    }

    private static void CheckRibbonCaption(RibbonGroup group)
    {
        // Check the rendered label and glyph across all tabs, including the collapsed group popups.
        foreach (var action in group.Items.OfType<Control>().Where(item => item.IsVisible))
        {
            string caption = RibbonControlService.GetLabel(action);
            if (string.IsNullOrEmpty(caption)) continue;
            var size = RibbonControlService.GetControlSizeDefinition(action);
            if (size?.IsLabelVisible == false) continue;
            var label = Descendants<TextBlock>(action).First(item => item.IsVisible && item.Text == caption);
            CheckSingleLine(label, action);
            if (size?.ImageSize != RibbonImageSize.Small || action is RibbonCheckBox) continue;
            var icon = Descendants<Image>(action).First(image => image.IsVisible);
            var start = label.ContentStart.GetCharacterRect(LogicalDirection.Forward).TopLeft;
            double gap = label.TranslatePoint(start, action).X -
                icon.TranslatePoint(new Point(icon.ActualWidth, 0), action).X;
            Require(gap >= 5, caption + " has insufficient space between its icon and label.");
        }

        // Labeled pickers should form one aligned column with a visible gap between rows.
        Rect previous = Rect.Empty;
        foreach (var picker in group.Items.OfType<Grid>().SelectMany(grid => grid.Children.OfType<ComboBox>()))
        {
            if (!picker.IsVisible) continue;
            var bounds = new Rect(picker.TranslatePoint(new Point(), group), picker.RenderSize);
            Require(previous.IsEmpty || Math.Abs(previous.Left - bounds.Left) < 1 &&
                bounds.Top - previous.Bottom >= 1, group.Header + " pickers touch or wrap into another column.");
            previous = bounds;
        }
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

    private static void CheckRibbonGlyph(RibbonCheckBox check, bool visible)
    {
        check.UpdateLayout();
        var box = (Border)check.Template.FindName("PART_CheckBorder", check);
        var mark = (Shape)check.Template.FindName("CheckMark", check);
        Require(check.IsVisible && mark.Opacity == (visible ? 1 : 0) &&
            box.Background == check.FindResource(visible ? "ChartAccentBrush" : "ChartControlBrush") &&
            mark.Stroke == check.FindResource("ChartSurfaceBrush") &&
            check.Foreground == check.FindResource("ChartTextBrush"),
            "The ribbon check mark does not follow the theme or checked state.");
    }
}
