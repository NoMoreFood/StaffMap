using Microsoft.Win32;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Ribbon;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;

namespace StaffMap
{
    public sealed class FontGlyphExtension : MarkupExtension
    {
        public string Glyph { get; set; }

        public FontGlyphExtension() { }
        public FontGlyphExtension(string glyph) { Glyph = glyph; }

        public override object ProvideValue(IServiceProvider serviceProvider)
        {
            // Keep the outlined glyph sharp and resolve its brush again when the theme changes.
            var drawing = new GeometryDrawing
            {
                Geometry = new FormattedText(Glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe MDL2 Assets"), 24, Brushes.Black, 1).BuildGeometry(new Point())
            };
            drawing.SetValue(GeometryDrawing.BrushProperty,
                new DynamicResourceExtension("ChartTextBrush").ProvideValue(null));
            return new DrawingImage(drawing);
        }
    }

    // Each placement inherits its top-level department's color, including shared teams.
    internal readonly struct DepartmentColor
    {
        internal const int Count = 5;
        internal readonly string Branch;
        private readonly int depth;

        internal DepartmentColor(int index, int depth) : this(BranchKey(index), depth) { }

        private DepartmentColor(string branch, int depth)
        {
            Branch = branch;
            this.depth = depth;
        }

        internal static string BranchKey(int index) => "ChartBranch" + index % Count;
        internal DepartmentColor Child(int index) => new DepartmentColor(Branch ?? BranchKey(index), depth + 1);
        internal string Text => Branch == null ? "ChartTextBrush" : Branch + "TextBrush";
        internal string Fill => Branch == null ? "ChartSurfaceBrush" :
            Branch + (depth == 1 ? "Brush" : depth % 2 == 0 ? "SubtleBrush" : "PaleBrush");

        internal void Apply(Button button)
        {
            button.SetResourceReference(Control.BackgroundProperty, Fill);
            button.SetResourceReference(Control.ForegroundProperty, Text);
        }
    }

    internal static class AppTheme
    {
        private static readonly string[,] DarkPalette =
        {
            { "ChartCanvasBrush", "#151B24" },
            { "ChartSurfaceBrush", "#212A36" },
            { "ChartBorderBrush", "#485565" },
            { "ChartDividerBorderBrush", "#394657" },
            { "ChartTextBrush", "#E8EDF5" },
            { "ChartSecondaryTextBrush", "#B8C5D6" },
            { "ChartControlBrush", "#2B3544" },
            { "ChartHoverBrush", "#3A4B61" },
            { "ChartSelectedBrush", "#35577D" },
            { "ChartSelectedHoverBrush", "#426B95" },
            { "ChartSelectedTextBrush", "#E8EDF5" },
            { "ChartAccentBrush", "#8FC7FF" },
            { "ChartSearchBrush", "#514322" },
            { "ChartSearchSelectedBrush", "#695015" },
            { "ChartAvailableBrush", "#57C68A" },
            { "ChartBusyBrush", "#F48686" },
            { "ChartAwayBrush", "#EAC360" },
            { "ChartUnavailableBrush", "#A6B5C9" },
            { "ChartRootBrush", "#304B6E" },
            { "ChartRootTextBrush", "#F1F7FF" },
            { "ChartConnectorBorderBrush", "#8095AE" },
            { "ChartBranch0TextBrush", "#96C8FF" },
            { "ChartBranch0Brush", "#253E59" },
            { "ChartBranch1TextBrush", "#7AD9C5" },
            { "ChartBranch1Brush", "#203F42" },
            { "ChartBranch2TextBrush", "#C5AEFF" },
            { "ChartBranch2Brush", "#393351" },
            { "ChartBranch3TextBrush", "#F1BC83" },
            { "ChartBranch3Brush", "#49372C" },
            { "ChartBranch4TextBrush", "#FFACC3" },
            { "ChartBranch4Brush", "#4C303F" }
        };

        internal static bool WindowsUsesDarkMode()
        {
            try
            {
                return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\" +
                    "Personalize",
                    "AppsUseLightTheme", 1) is int value && value == 0;
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException ||
                exception is SecurityException)
            {
                Trace.WriteLine(exception);
                return false;
            }
        }

        private static bool dark;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        internal static void ApplyTitleBar(Window window)
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            int enabled = dark ? 1 : 0;
            DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int));
        }

        internal static void Apply(string choice, bool windowsDark, bool highContrast)
        {
            dark = !highContrast && (choice == "Dark" || (choice != "Light" && windowsDark));
            var resources = Application.Current.Resources;

            // Keep system contrast colors authoritative even when a light or dark override is saved.
            for (int index = 0; index < DarkPalette.GetLength(0); index++)
            {
                string key = DarkPalette[index, 0];
                if (!dark && !highContrast)
                {
                    resources.Remove(key);
                    continue;
                }
                Color color;
                if (highContrast)
                {
                    color = key.Contains("SelectedText") ? SystemColors.HighlightTextColor :
                        key.Contains("Search") || key.Contains("Selected") || key.Contains("Hover") ?
                            SystemColors.HighlightColor :
                        key == "ChartControlBrush" ? SystemColors.ControlColor :
                        key.Contains("Text") || key.Contains("Border") || key.Contains("Accent") ||
                            key.Contains("Available") || key.Contains("Busy") || key.Contains("Away") ||
                            key.Contains("Unavailable") ? SystemColors.WindowTextColor : SystemColors.WindowColor;
                }
                else color = (Color)ColorConverter.ConvertFromString(DarkPalette[index, 1]);
                resources[key] = new SolidColorBrush(color);
            }

            // Blend opaque descendant fills with the current surface so underlying links never show through.
            Color surface = ((SolidColorBrush)resources["ChartSurfaceBrush"]).Color;
            for (int index = 0; index < DepartmentColor.Count; index++)
            {
                string branch = DepartmentColor.BranchKey(index);
                Color fill = ((SolidColorBrush)resources[branch + "Brush"]).Color;
                SolidColorBrush Tint(double weight)
                {
                    byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * weight);
                    return new SolidColorBrush(Color.FromRgb(Mix(surface.R, fill.R), Mix(surface.G, fill.G),
                        Mix(surface.B, fill.B)));
                }
                resources[branch + "SubtleBrush"] = Tint(.6);
                resources[branch + "PaleBrush"] = Tint(.3);
            }

            // Native WPF templates also look up these system resources for text, popups, and ribbon headers.
            object[,] systemBrushes =
            {
                { SystemColors.WindowBrushKey, "ChartSurfaceBrush" },
                { SystemColors.WindowTextBrushKey, "ChartTextBrush" },
                { SystemColors.ControlBrushKey, "ChartControlBrush" },
                { SystemColors.ControlTextBrushKey, "ChartTextBrush" },
                { SystemColors.ControlLightBrushKey, "ChartSurfaceBrush" },
                { SystemColors.ControlLightLightBrushKey, "ChartSurfaceBrush" },
                { SystemColors.ControlDarkBrushKey, "ChartBorderBrush" },
                { SystemColors.ControlDarkDarkBrushKey, "ChartSecondaryTextBrush" },
                { SystemColors.MenuBrushKey, "ChartSurfaceBrush" },
                { SystemColors.MenuBarBrushKey, "ChartSurfaceBrush" },
                { SystemColors.MenuTextBrushKey, "ChartTextBrush" },
                { SystemColors.InfoBrushKey, "ChartSurfaceBrush" },
                { SystemColors.InfoTextBrushKey, "ChartTextBrush" },
                { SystemColors.GrayTextBrushKey, "ChartSecondaryTextBrush" },
                { SystemColors.HighlightBrushKey, "ChartSelectedBrush" },
                { SystemColors.HighlightTextBrushKey, "ChartSelectedTextBrush" },
                { SystemColors.ActiveCaptionTextBrushKey, "ChartTextBrush" },
                { SystemColors.InactiveCaptionTextBrushKey, "ChartSecondaryTextBrush" },
                { SystemColors.ScrollBarBrushKey, "ChartControlBrush" }
            };
            for (int index = 0; index < systemBrushes.GetLength(0); index++)
            {
                if (highContrast) resources.Remove(systemBrushes[index, 0]);
                else resources[systemBrushes[index, 0]] = resources[systemBrushes[index, 1]];
            }
            foreach (string caption in new[] { "ActiveCaptionGradient", "InactiveCaptionGradient" })
                resources[new ComponentResourceKey(typeof(Ribbon), caption)] = resources["ChartSurfaceBrush"];

            // Native title bars do not pick up changes to WPF resources.
            foreach (Window window in Application.Current.Windows) ApplyTitleBar(window);
        }

        private static readonly string[] RibbonBackgrounds =
        { "groupsBorder", "titleBarBackground", "PopupOverlayBorder",
            "SubMenuInnerBorder", "ResizeControl", "PopupBorder", "MenuBorder",
            "OpaqueRect", "OverlayRect", "InnerOverlayRect", "CollapsedPopupBackgroundBorder" };

        internal static void StyleRibbon(Control control)
        {
            bool highContrast = SystemParameters.HighContrast;
            control.ApplyTemplate();
            if (control.Template == null) return;

            // The framework ribbon has fixed glass overlays that bypass its background property.
            foreach (string name in RibbonBackgrounds)
            {
                var element = control.Template.FindName(name, control) as FrameworkElement;
                DependencyProperty background = element is Border ? Border.BackgroundProperty :
                    element is Panel ? Panel.BackgroundProperty : element is Shape ? Shape.FillProperty : null;
                if (background == null) continue;
                if (highContrast) element.ClearValue(background);
                else element.SetResourceReference(background, "ChartSurfaceBrush");
            }
            if (control is Ribbon ribbon)
            {
                if (ribbon.Template.FindName("groupsBorder", ribbon) is Border band)
                    band.SetResourceReference(FrameworkElement.HeightProperty, "RibbonGroupsHeight");
                foreach (RibbonTab tab in ribbon.Items) StyleRibbon(tab);
            }
            else if (control is RibbonTab tab)
                foreach (RibbonGroup group in tab.Items) StyleRibbon(group);
            else if (control is RibbonGroup group)
            {
                // Native caption caps clip the selected application font, including in collapsed groups.
                if (control.Template.FindName("PART_Header", control) is FrameworkElement header)
                {
                    header.MaxHeight = double.PositiveInfinity;
                    header.Margin = new Thickness(2, 1, 2, 4);
                }
                if (group.Template.FindName("PART_ToggleButton", group) is RibbonToggleButton button)
                {
                    if (highContrast) button.ClearValue(Control.TemplateProperty);
                    else button.SetResourceReference(Control.TemplateProperty, "CollapsedGroupButton");
                }
                foreach (object item in group.Items)
                    if (item is RibbonButton || item is RibbonMenuButton || item is RibbonToggleButton)
                        StyleRibbon((Control)item);
            }
            else if (control is RibbonMenuButton menu)
            {
                if (menu.Template.FindName("PART_ToggleButton", menu) is RibbonToggleButton button)
                {
                    button.SetResourceReference(FrameworkElement.MinHeightProperty, "RibbonItemHeight");
                    StyleRibbon(button);
                }
            }
            else if (control is RibbonButton || control is RibbonToggleButton)
            {
                // Leave selection and focus to the themed outer border without the native gold rim and gloss.
                if (control.Template.FindName("InnerBorder", control) is Border inner)
                {
                    if (highContrast) inner.ClearValue(Border.BorderBrushProperty);
                    else inner.BorderBrush = null;
                }
                if (control.Template.FindName("MiddleBorder", control) is Border middle)
                {
                    if (highContrast) middle.ClearValue(Border.BackgroundProperty);
                    else middle.Background = null;
                }

                // Use the active font's line height and center the icon with its single-line caption.
                if (control.Template.FindName("TwoLineText", control) is RibbonTwoLineText text)
                    text.LineHeight = double.NaN;
                if (control.Template.FindName("Grid", control) is Grid caption) caption.MinHeight = 0;
            }
        }

    }

    public partial class MainWindow
    {
        private HwndSource themeSource;

        private void InitializeTheme()
        {
            // Size the three rows and their caption together, including when the application font changes.
            void SizeRibbon(object sender, EventArgs args)
            {
                double line = Math.Ceiling(oRibbon.FontFamily.LineSpacing * oRibbon.FontSize);
                double item = Math.Max(24, line + 6);
                double rows = 3 * (item + 2);
                oRibbon.Resources["RibbonItemHeight"] = item;
                oRibbon.Resources["RibbonLargeItemHeight"] = rows - 2;
                oRibbon.Resources["RibbonGroupsHeight"] = rows + line + 16;
            }
            var font = DependencyPropertyDescriptor.FromProperty(FontFamilyProperty, typeof(Ribbon));
            var size = DependencyPropertyDescriptor.FromProperty(FontSizeProperty, typeof(Ribbon));
            font.AddValueChanged(oRibbon, SizeRibbon);
            size.AddValueChanged(oRibbon, SizeRibbon);
            SizeRibbon(null, EventArgs.Empty);

            // Center File menu key tips in the gap between the item label and its shortcut.
            foreach (var entry in oRibbon.ApplicationMenu.Items)
                if (entry is RibbonApplicationMenuItem item)
                    item.AddHandler(KeyTipService.ActivatingKeyTipEvent, new ActivatingKeyTipEventHandler((sender, e) =>
                    {
                        if (!(item.Template?.FindName("ItemLabel", item) is ContentPresenter label)) return;
                        e.PlacementTarget = label;
                        e.KeyTipHorizontalPlacement = KeyTipHorizontalPlacement.KeyTipCenterAtTargetRight;
                        e.KeyTipHorizontalOffset = label.Margin.Right / 2;
                        e.KeyTipVerticalPlacement = KeyTipVerticalPlacement.KeyTipCenterAtTargetCenter;
                        e.KeyTipVerticalOffset = 0;
                    }), true);

            // Native popups can rebuild captions without changing the template or group size.
            foreach (RibbonTab tab in oRibbon.Items)
                foreach (RibbonGroup group in tab.Items)
                    TrackRibbonGroup(group);
            Loaded += (sender, args) => AppTheme.StyleRibbon(oRibbon);
            SourceInitialized += (sender, args) =>
            {
                themeSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
                themeSource.AddHook(ThemeWindowMessage);
                ApplyTheme();
            };
            Closed += (sender, args) =>
            {
                font.RemoveValueChanged(oRibbon, SizeRibbon);
                size.RemoveValueChanged(oRibbon, SizeRibbon);
                themeSource?.RemoveHook(ThemeWindowMessage);
            };
            ApplyTheme();
        }

        private static void TrackRibbonGroup(RibbonGroup group)
        {
            group.LayoutUpdated += (sender, args) =>
            {
                if (group.Template?.FindName("PART_Header", group) is FrameworkElement header &&
                    !double.IsPositiveInfinity(header.MaxHeight)) AppTheme.StyleRibbon(group);
            };
        }

        private IntPtr ThemeWindowMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == 0x001A || message == 0x031A)
                Dispatcher.BeginInvoke(new Action(() => { if (!bClosing) ApplyTheme(); }));
            return IntPtr.Zero;
        }

        private void Theme_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IsInitialized && !bHandlingLayoutToggle) ApplyTheme();
        }

        private void ApplyTheme()
        {
            string choice = (oThemeSelection.SelectedItem as ComboBoxItem)?.Tag as string ?? "System";
            AppTheme.Apply(choice, AppTheme.WindowsUsesDarkMode(), SystemParameters.HighContrast);
            AppTheme.StyleRibbon(oRibbon);
            if (oActiveOrgLevel != null)
                foreach (var user in Members(oActiveOrgLevel)) user.RefreshTheme();
            HighlightSearch();
        }
    }
}
