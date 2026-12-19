using Microsoft.Win32;
using StaffMap;
using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Controls.Ribbon;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Linq;

internal static partial class StaffMapChecks
{
    private sealed class PressedButton : Button
    {
        public PressedButton() { IsPressed = true; }
    }

    private static void CheckThemes(string output)
    {
        int count = 0;
        var organization = Organization(2, 2, ref count);
        var window = new MainWindow(false)
        {
            WindowState = WindowState.Normal, ShowInTaskbar = false, Left = -2000, Top = -2000
        };
        window.Show();
        WaitForEdit(window);
        var theme = (ComboBox)window.FindName("oThemeSelection");
        var canvas = (Canvas)window.FindName("oCanvas");
        var content = (FrameworkElement)window.Content;
        Require((string)((ComboBoxItem)theme.SelectedItem).Tag == "System",
            "The default theme does not follow Windows.");
        WindowField("oActiveOrgLevel").SetValue(window, organization);
        typeof(MainWindow).GetMethod("ConfigureLevels", BindingFlags.NonPublic | BindingFlags.Instance)
            .Invoke(window, new object[] { 1 });
        Layout(content, 1180, 780);
        foreach (string mode in new[] { "Light", "Dark", "Light" })
        {
            window.Width = 1180;
            window.Height = 780;
            theme.SelectedValue = mode;
            foreach (string layout in StandardLayouts)
            {
                ((RibbonToggleButton)window.FindName(layout)).IsChecked = true;
                Layout(content, 1180, 780);
                var cards = Descendants<OrgLevelControl>(canvas).ToList();
                Require(cards.Count == count && cards.All(item =>
                    item.Foreground == window.FindResource("ChartTextBrush")),
                    "Theme changes lose departments or leave stale text colors.");
                ((TextBox)window.FindName("oSearch")).Text = "Morgan";
                Click(window, "oSearchNext");
                var person = Descendants<OrgIndividual>(canvas).First();
                person.UserStructSource.SetPresence(3500, "Available");
                Require(person.UserStructSource.PresenceBrush == window.FindResource("ChartAvailableBrush"),
                    "Presence indicators do not use the current theme.");
                Layout(content, 1180, 780);
                Render(content, System.IO.Path.Combine(output, mode + "-" + layout + ".png"), 96);
                var surface = (SolidColorBrush)window.FindResource("ChartSurfaceBrush");
                var text = (SolidColorBrush)person.Foreground;
                Require((mode == "Dark" ? surface.Color.R < 80 && text.Color.R > 200 :
                    surface.Color.R > 200 && text.Color.R < 80), "Text and surfaces do not follow the selected theme.");
                ((TextBox)window.FindName("oSearch")).Clear();
            }
            var card = Descendants<OrgLevelControl>(canvas).First(item => item.ParentDepartment != null &&
                item.Organization.oSubs.Count > 0 && ((Button)item.FindName("oEmailButton")).IsVisible &&
                ((Button)item.FindName("oMessageButton")).IsVisible);
            foreach (string name in new[] { "oMessageButton", "oEmailButton", "oBranchButton", "oFocusButton" })
            {
                var button = (Button)card.FindName(name);
                var icon = Descendants<System.Windows.Shapes.Path>(button).SingleOrDefault();
                Require(icon != null && icon.Data != null && icon.Stroke == window.FindResource("ChartTextBrush"),
                    "Chart action icons are missing or do not follow the theme.");
            }
            var individual = Descendants<OrgIndividual>(card).First();
            var menu = individual.ContextMenu;
            menu.PlacementTarget = individual;
            menu.IsOpen = true;
            try
            {
                Layout(menu, 240, 180);
                Require(menu.Background == window.FindResource("ChartSurfaceBrush"),
                    "The contact menu keeps the previous theme.");
                Render(menu, System.IO.Path.Combine(output, mode + "-Menu.png"), 96);
            }
            finally { menu.IsOpen = false; }

            // Open the actual contact acknowledgement after each palette change.
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                var dialog = window.OwnedWindows.OfType<MessageDialog>().Single();
                var message = (TextBox)dialog.FindName("oMessage");
                var ok = (Button)dialog.FindName("oAccept");
                Require(message.Text.Contains(individual.UserStructSource.NameText) && message.IsReadOnly &&
                    dialog.Background == window.FindResource("ChartSurfaceBrush") &&
                    message.Foreground == window.FindResource("ChartTextBrush") &&
                    ok.Background == window.FindResource("ChartControlBrush") && ok.IsDefault && ok.IsCancel,
                    "Person Details loses the contact, theme or acknowledgement button.");
                Render(dialog, System.IO.Path.Combine(output, mode + "-PersonDetails.png"), 96);
                Click(dialog, "oAccept");
            }));
            var details = menu.Items.OfType<MenuItem>().Single(item => (string)item.Header == "View Details");
            details.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, details));

            theme.IsDropDownOpen = true;
            try
            {
                var popup = (Popup)theme.Template.FindName("PART_Popup", theme);
                Layout((FrameworkElement)popup.Child, 180, 110);
                Render((FrameworkElement)popup.Child, System.IO.Path.Combine(output, mode + "-Themes.png"), 96);
            }
            finally { theme.IsDropDownOpen = false; }
            var fileMenu = ((Ribbon)window.FindName("oRibbon")).ApplicationMenu;
            var fileButton = (RibbonToggleButton)fileMenu.Template.FindName("PART_ToggleButton", fileMenu);
            var source = PresentationSource.FromVisual(window);
            fileButton.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            fileButton.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter)
                { RoutedEvent = Keyboard.KeyUpEvent });
            try
            {
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
                var popup = (Popup)fileMenu.Template.FindName("PART_Popup", fileMenu);
                var surface = (FrameworkElement)popup.Child;
                Require(fileMenu.IsDropDownOpen && surface.ActualWidth >= 260 && surface.ActualWidth <= 400,
                    "The File menu cannot open from the keyboard or leaves an oversized empty pane.");
                Render(surface, System.IO.Path.Combine(output, mode + "-FileMenu.png"), 96);

                // Menu labels and shortcuts must remain separate when text and display scaling increase.
                fileMenu.FontSize = 18;
                surface.UpdateLayout();
                DrainPresenceEvents();
                foreach (var item in fileMenu.Items.OfType<RibbonApplicationMenuItem>().Where(item => item.IsVisible))
                {
                    var label = (ContentPresenter)item.Template.FindName("ItemLabel", item);
                    Rect labelBounds = label.TransformToAncestor(item)
                        .TransformBounds(VisualTreeHelper.GetDescendantBounds(label));
                    var shortcut = (TextBlock)item.Template.FindName("Shortcut", item);
                    Require(!labelBounds.IsEmpty && labelBounds.Right <= item.ActualWidth + 1 &&
                        shortcut.TranslatePoint(new Point(shortcut.ActualWidth, 0), item).X <= item.ActualWidth + 1,
                        "Larger text clips a File menu label or shortcut.");
                    if (!string.IsNullOrEmpty(shortcut.Text))
                        Require(labelBounds.Right <= shortcut.TranslatePoint(new Point(), item).X,
                            "File menu shortcuts overlap their labels.");
                }
                Render(surface, System.IO.Path.Combine(output, mode + "-FileMenu-LargeText.png"), 192);
                fileMenu.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape)
                    { RoutedEvent = Keyboard.KeyDownEvent });
                Require(!fileMenu.IsDropDownOpen, "Escape does not dismiss the File menu.");
            }
            finally
            {
                fileMenu.IsDropDownOpen = false;
                fileMenu.ClearValue(Control.FontSizeProperty);
            }
            // Exported charts need the same contrasting background as the visible chart.
            var bitmap = window.CreateChartBitmap();
            var corner = new byte[4];
            bitmap.CopyPixels(new Int32Rect(0, 0, 1, 1), corner, 4, 0);
            Color background = ((SolidColorBrush)window.FindResource("ChartCanvasBrush")).Color;
            Require(corner[0] == background.B && corner[1] == background.G && corner[2] == background.R &&
                corner[3] == 255, "The exported chart background does not follow the theme.");
            MainWindow.SavePng(bitmap, System.IO.Path.Combine(output, mode + "-Export.png"));
            window.Width = 760;
            window.Height = 460;
            Layout(content, 760, 460);
            Click(window, "oFit");
            Layout(content, 760, 460);
            Render(content, System.IO.Path.Combine(output, mode + "-Narrow.png"), 144);
            var toolbar = (FrameworkElement)window.FindName("oChartTools");
            var levels = (FrameworkElement)window.FindName("oVisibleLevels");
            Require(levels.TranslatePoint(new Point(levels.ActualWidth, 0), toolbar).X <= toolbar.ActualWidth + 1,
                "The theme controls overflow the minimum window size.");
        }

        // Palette updates must repaint existing controls without rebuilding the chart or resetting the view.
        var original = canvas.Children[0];
        var slider = (Slider)window.FindName("oSlider");
        slider.Value = 1.25;
        Layout(content, 1180, 780);
        theme.SelectedValue = "Dark";
        Require(ReferenceEquals(canvas.Children[0], original) && slider.Value == 1.25,
            "Changing theme rebuilds the chart or resets zoom.");
        var saved = new StaffMap.Properties.Settings();
        window.CapturePreferences(saved);
        Require(saved.Theme == "Dark", "The theme override is not saved.");
        saved.Theme = "Light";
        window.ApplyPreferences(saved);
        Require((string)theme.SelectedValue == "Light", "The saved theme override is not restored.");
        saved.Theme = "Invalid";
        window.ApplyPreferences(saved);
        Require((string)theme.SelectedValue == "System", "An invalid theme does not fall back to Windows.");
        AppTheme.Apply("Dark", true, true);
        Require(((SolidColorBrush)window.FindResource("ChartTextBrush")).Color == SystemColors.WindowTextColor &&
            ((SolidColorBrush)window.FindResource("ChartSurfaceBrush")).Color == SystemColors.WindowColor,
            "A dark override ignores Windows high contrast colors.");
        Require(!Application.Current.Resources.Contains(SystemColors.ControlBrushKey),
            "The application replaces Windows high contrast system brushes.");
        var pressed = new PressedButton
        {
            Content = "Reconnect", Foreground = Brushes.Black, Style = (Style)window.FindResource(typeof(Button))
        };
        Layout(pressed, 120, 30);
        Require(Descendants<TextBlock>(pressed).Single().Foreground ==
            window.FindResource("ChartSelectedTextBrush"), "Pressed controls ignore high contrast selection text.");
        var actionIcon = new System.Windows.Shapes.Path
        {
            Style = (Style)window.FindResource("ChartActionIcon"),
            Data = ((System.Windows.Shapes.Path)((Button)Descendants<OrgLevelControl>(canvas).First()
                .FindName("oEmailButton")).Content).Data
        };
        pressed.Style = (Style)window.FindResource("ContactToolButton");
        pressed.Content = actionIcon;
        Layout(pressed, 28, 26);
        Require(actionIcon.Stroke == window.FindResource("ChartSelectedTextBrush"),
            "Pressed action icons ignore high contrast selection text.");
        var treeCard = new OrgLevelControl();
        treeCard.SetOrganization(organization, treeView: true);
        var treeButton = (Button)treeCard.FindName("oBranchButton");
        var treeContent = treeButton.Content;
        treeButton.Content = null;
        pressed.Style = treeButton.Style;
        pressed.Content = treeContent;
        Layout(pressed, 200, 40);
        Require(Descendants<TextBlock>(pressed).Single().Foreground == window.FindResource("ChartSelectedTextBrush") &&
            Descendants<System.Windows.Shapes.Path>(pressed).Single().Stroke ==
                window.FindResource("ChartSelectedTextBrush"),
            "The tree disclosure label or arrow ignores high contrast selection text.");
        theme.SelectedValue = "Light";
        CheckAppearance(window, output);
        window.Close();
        CheckRibbonAppearance(output);
        CheckChartBars(output);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, string lParam);

    private static void CheckWindowsThemeTracking()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
        {
            object original = key.GetValue("AppsUseLightTheme");
            RegistryValueKind originalKind = original == null ? RegistryValueKind.DWord :
                key.GetValueKind("AppsUseLightTheme");
            var window = new MainWindow(false);
            var selector = (ComboBox)window.FindName("oThemeSelection");
            IntPtr handle = new WindowInteropHelper(window).EnsureHandle();
            try
            {
                selector.SelectedValue = "System";
                key.SetValue("AppsUseLightTheme", 1);
                SendMessage(handle, 0x001A, IntPtr.Zero, "ImmersiveColorSet");
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
                Color light = ((SolidColorBrush)window.FindResource("ChartCanvasBrush")).Color;
                key.SetValue("AppsUseLightTheme", 0);
                SendMessage(handle, 0x001A, IntPtr.Zero, "ImmersiveColorSet");
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
                Color dark = ((SolidColorBrush)window.FindResource("ChartCanvasBrush")).Color;
                Require(dark.R < light.R, "The app does not react to a Windows theme change.");
                selector.SelectedValue = "Light";
                SendMessage(handle, 0x001A, IntPtr.Zero, "ImmersiveColorSet");
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
                Require(((SolidColorBrush)window.FindResource("ChartCanvasBrush")).Color == light,
                    "Windows theme changes overwrite the explicit light override.");
            }
            finally
            {
                if (original == null) key.DeleteValue("AppsUseLightTheme", false);
                else key.SetValue("AppsUseLightTheme", original, originalKind);
                window.Close();
            }
        }
    }
}
