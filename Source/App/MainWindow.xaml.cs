using DrawTree;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Controls.Ribbon;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OrganizationGroup = StaffMap.OrgLevelConstruction.OrganizationGroup;

namespace StaffMap
{
    public partial class MainWindow : RibbonWindow
    {
        private OrgLayoutStyle SelectedLayout { get; set; } = OrgLayoutStyle.VerticalTree;

        internal sealed class RecentImport
        {
            public string CsvPath { get; set; }
            public OrgLevelConstruction.OrganizationGroup[] Groups { get; set; }

            [ScriptIgnore]
            public string Title => CsvPath != null ? Path.GetFileName(CsvPath) : string.Join(", ",
                Groups.Select(group => string.IsNullOrWhiteSpace(group.DescriptionText) ?
                    group.NameText : group.DescriptionText));

            [ScriptIgnore]
            public string Detail => CsvPath != null ? "CSV · " + CsvPath : "Active Directory · " +
                string.Join(", ", Groups.Select(group => group.NameText));

            internal bool Matches(RecentImport other)
            {
                return CsvPath != null || other.CsvPath != null ?
                    string.Equals(CsvPath, other.CsvPath, StringComparison.OrdinalIgnoreCase) :
                    new HashSet<string>(Groups.Select(group => group.Path), StringComparer.OrdinalIgnoreCase)
                        .SetEquals(other.Groups.Select(group => group.Path));
            }
        }

        private readonly List<RecentImport> recentImports = new List<RecentImport>();
        private readonly string startupProject;
        private readonly Func<IEnumerable<string>, Action<int>, OrgLevelConstruction.OrgLevel> importGroups;
        private readonly Func<string, List<OrganizationGroup>> findOrganizations;
        private Task<List<OrganizationGroup>> directoryDiscovery;
        private string discoveryPrefix;
        private DirectoryAttributes discoveryAttributes;
        private bool bHandlingLayoutToggle;
        private bool bBusy;
        private bool bClosing;
        private bool bFitting;
        private (bool WidthOnly, double Maximum)? fittedView;
        private DispatcherOperation resizeFit;
        private OrgLevelConstruction.OrgLevel oActiveOrgLevel;
        private Point? lastCenterPositionOnTarget;
        private Point? lastMousePositionOnTarget;
        private Point? lastDragPoint;
        private FrameworkElement pressedPerson;
        private readonly DispatcherTimer contactClickTimer = new DispatcherTimer(DispatcherPriority.Background);
        private Action pendingContactCard;
        private readonly Func<UserStruct, Rect, bool> tryShowContactCard;
        private readonly OfficePresence oPresence;
        private readonly DispatcherTimer oPresenceTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(15)
        };

        public MainWindow() : this(true, startupProject: Environment.GetCommandLineArgs().Skip(1).FirstOrDefault())
        {
            // Keep Restore Down and the window controls on screen on smaller desktops.
            Rect area = SystemParameters.WorkArea;
            if (Width > area.Width || Height > area.Height)
            {
                Width = Math.Min(Width, Math.Max(MinWidth, area.Width * .9));
                Height = Math.Min(Height, Math.Max(MinHeight, area.Height * .9));
                Left = area.Left + (area.Width - Width) / 2;
                Top = area.Top + (area.Height - Height) / 2;
            }
        }

        internal MainWindow(bool persistPreferences,
            Func<IEnumerable<string>, Action<int>, OrgLevelConstruction.OrgLevel> importGroups = null,
            Func<string, List<OrganizationGroup>> findOrganizations = null,
            Func<UserStruct, Rect, bool> tryShowContactCard = null, string startupProject = null)
        {
            this.startupProject = startupProject;
            this.importGroups = importGroups ?? OrgLevelConstruction.CreateOrgLevelsFromGroups;
            this.findOrganizations = findOrganizations;
            oPresence = new OfficePresence(Dispatcher);
            this.tryShowContactCard = tryShowContactCard ?? oPresence.TryShowContactCard;
            InitializeComponent();
            InitializeLayoutButtons();
            oFontSelection.ItemsSource = Fonts.SystemFontFamilies.OrderBy(font => font.Source,
                StringComparer.CurrentCultureIgnoreCase).ToArray();
            oFontSelection.SelectedValue = "Segoe UI";
            oShowPresence.IsChecked = UserStruct.ContactVisible == Visibility.Visible;
            oShowAwayDuration.IsChecked = UserStruct.AwayDurationVisible == Visibility.Visible;
            oShowTitle.IsChecked = UserStruct.TitleVisible == Visibility.Visible;
            oShowEmployeeNumber.IsChecked = UserStruct.EmployeeNumberVisible == Visibility.Visible;
            oShowSite.IsChecked = UserStruct.SiteVisible == Visibility.Visible;
            oShowLocation.IsChecked = UserStruct.LocationVisible == Visibility.Visible;
            oShowTelephone.IsChecked = UserStruct.TelephoneVisible == Visibility.Visible;
            oShowTools.IsChecked = UserStruct.ToolsVisible == Visibility.Visible;
            if (persistPreferences)
            {
                try
                {
                    preferences = Properties.Settings.Default;
                    // User settings live in a versioned directory. Carry them forward on the first run of a new build.
                    var config = ConfigurationManager.OpenExeConfiguration(
                        ConfigurationUserLevel.PerUserRoamingAndLocal);
                    if (!File.Exists(config.FilePath)) preferences.Upgrade();
                    ApplyPreferences(preferences);
                }
                catch (Exception exception) { Trace.WriteLine(exception); }
            }
            AddHandler(OrgLevelControl.BranchChangedEvent, new RoutedEventHandler(BranchChanged));
            AddHandler(OrgLevelControl.FocusRequestedEvent, new RoutedEventHandler(FocusDepartment));
            oPresence.StatusChanged += (sender, args) => UpdatePresenceStatus();
            UpdatePresenceStatus();
            oPresenceTimer.Tick += async (sender, args) =>
            {
                // A slow pass on a large chart must finish before the next timer-driven poll.
                oPresenceTimer.Stop();
                try { await RefreshPresenceAsync(); }
                finally { if (!bClosing) oPresenceTimer.Start(); }
            };
            InitializeTheme();
            InitializeDocuments(persistPreferences);
            InitializeEditing();
            contactClickTimer.Tick += (sender, args) =>
            {
                var show = pendingContactCard;
                CancelContactClick();
                show?.Invoke();
            };
            PreviewMouseDown += (sender, args) =>
            {
                pendingMove = null;
                DismissContactDetails();
                oPresence.CloseContactCard();
                if (args.ChangedButton == MouseButton.XButton1 || args.ChangedButton == MouseButton.XButton2)
                {
                    NavigateFocus(args.ChangedButton == MouseButton.XButton2);
                    args.Handled = true;
                }
            };
            // A native contact card can take focus while the user interacts with it.
            Deactivated += (sender, args) => DismissContactDetails();
            PreviewKeyDown += (sender, args) =>
            {
                if (args.Key != Key.Escape) return;
                bool detailsOpen = oContactDetails.IsOpen;
                DismissContactDetails();
                if (oPresence.CloseContactCard() || detailsOpen) args.Handled = true;
            };
            oContactDetails.Closed += (sender, args) =>
            {
                if (oContactDetails.IsOpen) return;
                oContactDetails.PlacementTarget = null;
                oContactDetails.DataContext = null;
            };
            Loaded += MainWindow_Loaded;
            oChartArea.SizeChanged += (sender, args) => oMetricsPanel.MaxWidth = Math.Floor(args.NewSize.Width / 2);

            // Reserve a readable status even when the connected chat application has a long name.
            oStatusMessages.SizeChanged += (sender, args) =>
                oPresenceStatus.MaxWidth = Math.Max(0, args.NewSize.Width - 72);
            SizeChanged += Window_SizeChanged;
            Closed += (sender, args) =>
            {
                bClosing = true;
                CancelContactClick();
                oPresenceTimer.Stop();
                oPresence.Dispose();
                ReleaseDocumentFiles();
                if (preferences != null)
                {
                    try
                    {
                        CapturePreferences(preferences);
                        preferences.Save();
                    }
                    catch (Exception exception) { Trace.WriteLine(exception); }
                }
            };
        }

        private static IEnumerable<UserStruct> Members(OrgLevelConstruction.OrgLevel level) =>
            OrgLevelConstruction.Levels(level).SelectMany(group => group.Positions).Distinct();

        private void UpdatePresenceStatus()
        {
            oPresenceStatus.Content = oPresence.Status;
            oPresenceStatus.ToolTip = new TextBlock
            {
                Text = oPresence.StatusDetails, MaxWidth = 420, TextWrapping = TextWrapping.Wrap
            };
            System.Windows.Automation.AutomationProperties.SetHelpText(oPresenceStatus, oPresence.StatusDetails);
        }

        private async Task RefreshPresenceAsync()
        {
            if (bClosing || !IsLoaded) return;
            bool showAwayDuration = UserStruct.AwayDurationVisible == Visibility.Visible;
            bool needContacts = UserStruct.ContactVisible == Visibility.Visible || showAwayDuration;
            await oPresence.UpdateAsync(oActiveOrgLevel != null && needContacts ?
                Members(oActiveOrgLevel) : Enumerable.Empty<UserStruct>(), showAwayDuration);
        }

        private async void ReconnectPresence_Click(object sender, RoutedEventArgs e)
        {
            oPresence.Disconnect();
            await RefreshPresenceAsync();
        }

        private void SetBusy(bool busy, string status = null)
        {
            bBusy = busy;
            oRibbon.IsEnabled = !busy;
            oStartScreen.IsEnabled = !busy;
            oScrollViewer.IsEnabled = !busy;
            oZoomPanel.IsEnabled = !busy && oActiveOrgLevel != null;
            oChartTools.IsEnabled = !busy && oActiveOrgLevel != null;
            oBreadcrumbs.IsEnabled = !busy;
            oMetricsPanel.IsEnabled = !busy;
            oProgress.IsIndeterminate = busy;
            Cursor = busy ? Cursors.Wait : null;
            if (status != null)
            {
                oStatusText.Text = status;
                oStatusText.ToolTip = null;
            }
            if (busy) oErrorBanner.Visibility = Visibility.Collapsed;
        }

        private void ShowError(string summary, Exception exception)
        {
            // Keep the failure and its cause on screen until it is dismissed or another operation starts.
            Trace.WriteLine(exception);
            oStatusText.Text = oErrorSummary.Text = summary;
            oStatusText.ToolTip = oErrorDetail.Text = OrgLevelConstruction.DescribeDirectoryError(exception);
            oErrorBanner.Visibility = Visibility.Visible;
        }

        private void DismissError_Click(object sender, RoutedEventArgs e)
        {
            oErrorBanner.Visibility = Visibility.Collapsed;
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            Loaded -= MainWindow_Loaded;

            // The maximized ribbon frame otherwise places its icon and status bar under the resize border.
            if (Template.FindName("PART_Icon", this) is Image icon && VisualTreeHelper.GetParent(icon) is Grid frame)
            {
                void InsetFrame() => frame.Margin = new Thickness(WindowState == WindowState.Maximized ? 4 : 0);
                StateChanged += (window, args) => InsetFrame();
                InsetFrame();
            }
            oPresenceTimer.Start();

            // Opening a project starts presence updates and skips the start screen's directory lookup.
            if (!string.IsNullOrWhiteSpace(startupProject) && await OpenDocumentAsync(startupProject)) return;
            await Task.WhenAll(DiscoverOrganizationsAsync(preload: true), RefreshPresenceAsync());
        }

        private async Task<List<OrganizationGroup>> DiscoverOrganizationsAsync(bool preload)
        {
            Task<List<OrganizationGroup>> lookup = null;
            try
            {
                // Share the launch lookup with the first import that uses the same directory settings.
                string prefix = OrgLevelConstruction.ReadOrganizationGroupPrefix();
                var attributes = DirectoryAttributes.Load();
                if (directoryDiscovery == null || !attributes.Equals(discoveryAttributes) ||
                    !string.Equals(prefix, discoveryPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    oDirectoryStatus.Text = "Looking for groups in Active Directory…";
                    discoveryPrefix = prefix;
                    discoveryAttributes = attributes;
                    directoryDiscovery = Task.Run(() =>
                    {
                        var rules = DisplayNameRules.LoadText();
                        var found = findOrganizations == null ?
                            OrgLevelConstruction.FindOrganizations(prefix, attributes) : findOrganizations(prefix);
                        if (rules.HasDisplayReplacements)
                            foreach (var group in found) group.FormatForDisplay(rules);
                        return found;
                    });
                }
                lookup = directoryDiscovery;
                var groups = await lookup;
                if (lookup == directoryDiscovery)
                {
                    if (!bClosing)
                        oDirectoryStatus.Text = groups.Count == 0 ? "No matching groups with members." :
                            groups.Count == 1 ? "1 directory group available." :
                            $"{groups.Count:N0} directory groups available.";
                    if (!preload || groups.Count == 0) directoryDiscovery = null;
                }
                return groups;
            }
            catch (Exception exception)
            {
                if (lookup == null || lookup == directoryDiscovery)
                {
                    directoryDiscovery = null;
                    if (!bClosing) oDirectoryStatus.Text = "Group list unavailable. Select Import to try again.";
                }
                if (!preload) throw;
                Trace.WriteLine(exception);
                return null;
            }
        }

        internal async Task ImportFromDirectoryAsync()
        {
            List<OrganizationGroup> groups;
            SetBusy(true, "Finding organizations...");
            try
            {
                groups = await DiscoverOrganizationsAsync(preload: false);
            }
            catch (Exception exception)
            {
                if (bClosing) return;
                ShowError(exception is ConfigurationErrorsException ?
                    "Invalid group settings in StaffMap.exe.config. Review File → Attribute Map." :
                    "Organizations could not be found in Active Directory.", exception);
                return;
            }
            finally { SetBusy(false); }

            if (bClosing) return;
            if (groups.Count == 0)
            {
                oStatusText.Text = "No matching groups with members. Check the prefix in File → Attribute Map.";
                return;
            }
            await ChooseOrganizationsAsync(groups);
        }

        private async Task ChooseOrganizationsAsync(IEnumerable<OrganizationGroup> groups, bool selectAll = false)
        {
            var dialog = new OrganizationImportDialog(groups, hasMap: Document != null, selectAll: selectAll)
                { Owner = this };
            oStatusText.Text = "Select organizations to import.";
            if (dialog.ShowDialog() == true) await ImportOrganizationsAsync(dialog.SelectedGroups, dialog.ReplaceMap);
            else oStatusText.Text = "Import canceled.";
        }

        internal async Task<bool> ImportOrganizationsAsync(IEnumerable<OrganizationGroup> groups, bool replaceMap = false)
        {
            var selected = groups.ToArray();
            if (selected.Length == 0) return false;
            bool alreadyImported = false;
            bool imported = await EditDocumentAsync(candidate =>
            {
                var organization = importGroups(selected.Select(group => group.Path),
                    count => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (bBusy) oStatusText.Text = $"Importing organizations... {count:N0} groups read.";
                    })));
                var populatedPaths = new HashSet<string>(organization.oSubs.Select(group => group.Path),
                    StringComparer.OrdinalIgnoreCase);
                selected = selected.Where(group => populatedPaths.Contains(group.Path)).ToArray();
                if (selected.Length == 0) return false;
                alreadyImported = candidate.AddOrganizations(OrganizationDocument.FromChart(organization)) == 0;
                return !alreadyImported;
            }, "Importing organizations...", replaceMap ? "Map replaced. Use Undo to restore the previous map." :
                "Organizations imported.", preserveView: false, replaceContents: replaceMap);
            if (selected.Length == 0) oStatusText.Text = "The selected groups are empty.";
            else if (imported || (alreadyImported && !replaceMap))
                RememberImport(new RecentImport { Groups = selected });
            return imported;
        }

        private void LoadRecentImports(string json)
        {
            // Restore only usable sources; a damaged history must not prevent startup.
            recentImports.Clear();
            try
            {
                var imports = new JavaScriptSerializer().Deserialize<RecentImport[]>(json ?? "[]");
                foreach (var item in imports ?? Array.Empty<RecentImport>())
                {
                    if (item == null) continue;
                    if (item.CsvPath != null)
                    {
                        if (!Path.IsPathRooted(item.CsvPath)) continue;
                        item.CsvPath = Path.GetFullPath(item.CsvPath);
                        item.Groups = null;
                    }
                    else if (item.Groups == null || item.Groups.Length == 0 || item.Groups.Any(group =>
                        group == null || string.IsNullOrWhiteSpace(group.Name) || group.Path == null ||
                        !group.Path.StartsWith(DirectorySources.LdapPrefix, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    if (!recentImports.Any(previous => previous.Matches(item))) recentImports.Add(item);
                    if (recentImports.Count == 10) break;
                }
            }
            catch (Exception exception)
            {
                recentImports.Clear();
                Trace.WriteLine(exception);
            }
            UpdateRecentImports();
        }

        private void RememberImport(RecentImport item)
        {
            // Keep each selection together and save immediately after a successful import.
            recentImports.RemoveAll(previous => previous.Matches(item));
            recentImports.Insert(0, item);
            if (recentImports.Count > 10) recentImports.RemoveRange(10, recentImports.Count - 10);
            UpdateRecentImports();
            if (preferences == null) return;
            try
            {
                preferences.RecentImports = new JavaScriptSerializer().Serialize(recentImports);
                preferences.Save();
            }
            catch (Exception exception) { Trace.WriteLine(exception); }
        }

        private void UpdateRecentImports()
        {
            // A display rule error must not discard saved group paths or prevent local projects from opening.
            if (recentImports.Any(item => item.Groups != null))
            {
                try
                {
                    var rules = DisplayNameRules.LoadText();
                    foreach (var group in recentImports.Where(item => item.Groups != null)
                        .SelectMany(item => item.Groups))
                        group.FormatForDisplay(rules);
                }
                catch (ConfigurationErrorsException exception) { Trace.WriteLine(exception); }
            }
            oRecentImports.ItemsSource = recentImports.ToArray();
            oRecentImportsPanel.Visibility = recentImports.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void RecentImport_Click(object sender, RoutedEventArgs e)
        {
            if (bBusy || !((sender as Button)?.DataContext is RecentImport item)) return;
            if (item.CsvPath != null) await ImportCsvAsync(item.CsvPath);
            else if (Document == null) await ImportOrganizationsAsync(item.Groups);
            else await ChooseOrganizationsAsync(item.Groups, selectAll: true);
        }

        private void GenerateLayout(bool fit = true, bool dottedLinesOnly = false, Size minimumPadding = default)
        {
            if (oActiveOrgLevel == null) return;
            bool wasBusy = bBusy;
            string previousStatus = oStatusText.Text;
            object previousToolTip = oStatusText.ToolTip;
            if (!wasBusy) SetBusy(true, "Recalculating graph...");
            try
            {
                if (!dottedLinesOnly || HasDottedLines())
                    RenderLayout(SelectedLayout, fit, minimumPadding);
            }
            finally
            {
                if (!wasBusy)
                {
                    SetBusy(false, previousStatus);
                    oStatusText.ToolTip = previousToolTip;
                }
            }
        }

        private void RenderLayout(OrgLayoutStyle style, bool fit, Size minimumPadding, bool reuseCards = false)
        {
            UpdateNavigation();
            ConfigureVisualization(style);
            oMetricsGroup.Visibility = Visibility.Visible;
            UpdateMetrics();
            oContactDetails.IsOpen = false;
            bool orthogonalTree = IsOrthogonalTree(style);
            bool tree = orthogonalTree || style == OrgLayoutStyle.RadialTree;
            bool condensed = style == OrgLayoutStyle.VerticalCondensed || style == OrgLayoutStyle.HorizontalCondensed;
            bool columns = style == OrgLayoutStyle.DepartmentColumns || style == OrgLayoutStyle.TeamOverview;
            double spacingScale = (double)oOrganizationSpacing.SelectedItem;
            if (!reuseCards || !(tree || condensed)) oCanvas.Children.Clear();
            lastCenterPositionOnTarget = null;
            lastMousePositionOnTarget = null;
            oCanvas.Width = double.NaN;
            oCanvas.Height = double.NaN;
            if (tree)
            {
                var nodes = new List<TreeNodeModel<OrgLevelControl>>();
                var cards = reuseCards ? oCanvas.Children.OfType<OrgLevelControl>()
                    .GroupBy(card => card.Organization.DocumentId)
                    .ToDictionary(group => group.Key, group => new Queue<OrgLevelControl>(group)) : null;
                OrgLevelConstruction.CreateTree(oActiveOrgLevel, nodes, visibleLevels: visibleLevels,
                    filter: MatchesFilter, summary: style == OrgLayoutStyle.RadialTree, existing: cards,
                    vacancies: filterOccupancy == VacantPositions, color: FocusedColor);
                OrgLevelConstruction.PlaceNodes(oCanvas, nodes, style, (int)oTreeSpacing.SelectedItem,
                    reuseCards, spacingScale);
            }
            else if (condensed)
            {
                var orientation = style == OrgLayoutStyle.VerticalCondensed ?
                    Orientation.Vertical : Orientation.Horizontal;
                var nested = oCanvas.Children.OfType<OrgLevelNested>().FirstOrDefault();
                var root = OrgLevelConstruction.CreateTree(oActiveOrgLevel, orientation,
                    visibleLevels: visibleLevels, filter: MatchesFilter, existing: nested, spacingScale: spacingScale,
                    vacancies: filterOccupancy == VacantPositions, color: FocusedColor);
                OrgLevelConstruction.SetCardOrder(oCanvas.Children, new[] { root });
                Canvas.SetLeft(root, 0);
                Canvas.SetTop(root, 0);
            }
            else if (columns) RenderColumns(spacingScale);
            else RenderVisualization(style);

            // The centered roster heading can use the full chart width above the shared columns.
            if (condensed || columns)
            {
                oCanvas.UpdateLayout();
                var chart = oCanvas.Children[0];
                foreach (var card in Descendants<OrgLevelControl>(chart))
                    card.FitHeading(columns && card.ParentDepartment == null ?
                        chart.RenderSize.Width : card.ActualWidth);
            }

            // Reserve panning space once so fitting never moves or rounds the chart's elements again.
            if (orthogonalTree || condensed || (columns && !ShowingOverview))
                DrawDottedReportingLines(columns);
            Rect bounds = GetChartBounds();
            if (!bounds.IsEmpty)
            {
                // Keep the legend with the chart so printing and image export include the same key.
                var entries = oShowLegend.IsChecked == true ? (oActiveOrgLevel.DisplayLegend ??
                    oActiveOrgLevel.NameRules?.Legend ?? oActiveOrgLevel.Legend).ToArray() : null;
                if (entries?.Length > 0)
                {
                    var legend = (FrameworkElement)((DataTemplate)FindResource("AnnotationLegend")).LoadContent();
                    legend.DataContext = entries.Select(entry => new
                    {
                        Key = DisplayNameRules.SingleLine(entry.Key), Value = DisplayNameRules.SingleLine(entry.Value)
                    });
                    Canvas.SetLeft(legend, bounds.Left);
                    Canvas.SetTop(legend, bounds.Bottom + 24);
                    oCanvas.Children.Add(legend);
                    oCanvas.UpdateLayout();
                    bounds = VisualTreeHelper.GetDescendantBounds(oCanvas);
                }
                double paddingX = Math.Max(bounds.Width / 2, fit ? 0 :
                    Math.Max(minimumPadding.Width, oScrollViewer.ViewportWidth / oSlider.Value));
                double paddingY = Math.Max(bounds.Height / 2, fit ? 0 :
                    Math.Max(minimumPadding.Height, oScrollViewer.ViewportHeight / oSlider.Value));
                oCanvas.Width = bounds.Width + paddingX * 2;
                oCanvas.Height = bounds.Height + paddingY * 2;
                foreach (FrameworkElement element in oCanvas.Children)
                {
                    double left = Canvas.GetLeft(element);
                    double top = Canvas.GetTop(element);
                    Canvas.SetLeft(element, (double.IsNaN(left) ? 0 : left) + paddingX - bounds.Left);
                    Canvas.SetTop(element, (double.IsNaN(top) ? 0 : top) + paddingY - bounds.Top);
                }
            }
            oStartScreen.Visibility = Visibility.Collapsed;
            oPrintMenu.Visibility = oCopyImageMenu.Visibility = oSaveImageMenu.Visibility = Visibility.Visible;
            if (fit) SizeViewToContent();
            if (!string.IsNullOrWhiteSpace(oSearch.Text)) HighlightSearch();
            oOrganizationSpacingRow.Visibility = tree || condensed || columns ?
                Visibility.Visible : Visibility.Collapsed;
        }

        private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            // Wait for the ribbon and side panel to settle before fitting the new viewport.
            if (!fittedView.HasValue || resizeFit?.Status == DispatcherOperationStatus.Pending) return;
            resizeFit = Dispatcher.InvokeAsync(() =>
            {
                if (!bClosing && !bBusy && fittedView.HasValue)
                    SizeViewToContent(fittedView.Value.WidthOnly, fittedView.Value.Maximum);
            }, DispatcherPriority.Loaded);
        }

        private void SetFittedView((bool WidthOnly, double Maximum)? view)
        {
            // Show which fit mode will be reapplied on resize until the user pans or zooms.
            if (fittedView == view) return;
            fittedView = view;
            Selector.SetIsSelected(oFit, view?.WidthOnly == false);
            Selector.SetIsSelected(oFitWidth, view?.WidthOnly == true);
        }

        private void SizeViewToContent(bool widthOnly = false, double maximum = 1.5)
        {
            if (oCanvas.Children.Count == 0) return;
            bFitting = true;
            try
            {
                Rect bounds = GetChartBounds();
                if (bounds.IsEmpty) return;
                double scale = oScrollViewer.ViewportWidth / bounds.Width;
                if (!widthOnly) scale = Math.Min(scale, oScrollViewer.ViewportHeight / bounds.Height);
                scale *= .95;
                if (scale <= 0) return;
                oSlider.Minimum = Math.Min(.05, scale);
                oSlider.Value = Math.Min(maximum, scale);
                oScrollViewer.UpdateLayout();

                // Start tall rosters at the header, leaving the same inset as a full fit.
                oScrollViewer.ScrollToHorizontalOffset(oScrollViewer.ScrollableWidth / 2);
                double top = oScrollViewer.ScrollableHeight / 2;
                if (widthOnly)
                    top = Math.Min(top, bounds.Top * oSlider.Value - oScrollViewer.ViewportHeight * .025);
                oScrollViewer.ScrollToVerticalOffset(top);
                oScrollViewer.UpdateLayout();
                SetFittedView((widthOnly, maximum));
            }
            finally
            {
                lastCenterPositionOnTarget = null;
                lastMousePositionOnTarget = null;
                bFitting = false;
            }
        }

        private void Fit_Click(object sender, RoutedEventArgs e)
        {
            SizeViewToContent(sender == oFitWidth, oSlider.Maximum);
        }

        private Action CaptureViewCenter(out Size minimumPadding)
        {
            minimumPadding = default;
            if (oActiveOrgLevel == null || oCanvas.Children.Count == 0) return null;
            oScrollViewer.UpdateLayout();
            if (!(oScrollViewer.Template?.FindName("PART_ScrollContentPresenter", oScrollViewer) is
                ScrollContentPresenter viewport) || viewport.ActualWidth <= 0 || viewport.ActualHeight <= 0)
                return null;
            Point Center() => viewport.TranslatePoint(new Point(viewport.ActualWidth / 2, viewport.ActualHeight / 2),
                oCanvas);
            Rect chart = VisualTreeHelper.GetDescendantBounds(oCanvas);
            if (chart.IsEmpty || chart.Width <= 0 || chart.Height <= 0) return null;
            Point center = Center();

            // Leave enough room to keep a viewport panned beyond the edge of a shrinking chart.
            double Padding(double extent, double before, double beyond) =>
                extent / (2 * oSlider.Value) + Math.Max(0, Math.Max(before, beyond));
            minimumPadding = new Size(Padding(viewport.ActualWidth, chart.Left - center.X, center.X - chart.Right),
                Padding(viewport.ActualHeight, chart.Top - center.Y, center.Y - chart.Bottom));

            // Retain the particular occurrence under the center, even when a department appears on several branches.
            object Item(DependencyObject visual)
            {
                if (visual is OrgLevelControl card) return card.Organization;
                if (visual is OrgLevelNested nested) return nested.OrgLevel.Organization;
                var tag = (visual as FrameworkElement)?.Tag;
                return tag is UserStruct || tag is OrgLevelConstruction.OrgLevel ? tag : null;
            }
            var hit = VisualTreeHelper.HitTest(oCanvas, center)?.VisualHit;
            while (hit != null && hit != oCanvas && Item(hit) == null) hit = VisualTreeHelper.GetParent(hit);
            object item = Item(hit);
            Type itemType = hit?.GetType();
            Rect Bounds(FrameworkElement element) =>
                element.TransformToAncestor(oCanvas).TransformBounds(new Rect(element.RenderSize));
            Rect cardBounds = item == null ? Rect.Empty : Bounds((FrameworkElement)hit);
            var path = new Stack<int>();
            for (var child = hit; item != null && child != oCanvas;)
            {
                var parent = VisualTreeHelper.GetParent(child);
                int index = 0;
                while (VisualTreeHelper.GetChild(parent, index) != child) index++;
                path.Push(index);
                child = parent;
            }

            return () =>
            {
                oScrollViewer.UpdateLayout();
                Rect before = chart, after = VisualTreeHelper.GetDescendantBounds(oCanvas);
                DependencyObject replacement = oCanvas;
                foreach (int index in path)
                {
                    if (index >= VisualTreeHelper.GetChildrenCount(replacement))
                    {
                        replacement = null;
                        break;
                    }
                    replacement = VisualTreeHelper.GetChild(replacement, index);
                }
                if (item != null && replacement?.GetType() == itemType && ReferenceEquals(Item(replacement), item))
                {
                    before = cardBounds;
                    after = Bounds((FrameworkElement)replacement);
                }
                if (after.IsEmpty) return;

                // In empty space use the chart bounds. Outside either edge keep the distance to that edge.
                double Shift(double point, double start, double length, double nextStart, double nextLength)
                {
                    double fraction = length > 0 ? Math.Max(0, Math.Min(1, (point - start) / length)) : 0;
                    return point + nextStart - start + fraction * (nextLength - length);
                }
                Point now = Center();
                double x = Shift(center.X, before.X, before.Width, after.X, after.Width);
                double y = Shift(center.Y, before.Y, before.Height, after.Y, after.Height);
                oScrollViewer.ScrollToHorizontalOffset(oScrollViewer.HorizontalOffset + (x - now.X) * oSlider.Value);
                oScrollViewer.ScrollToVerticalOffset(oScrollViewer.VerticalOffset + (y - now.Y) * oSlider.Value);
            };
        }

        private void ApplyInformationVisibility()
        {
            UserStruct.ContactVisible = oShowPresence.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            UserStruct.AwayDurationVisible = oShowAwayDuration.IsChecked == true ?
                Visibility.Visible : Visibility.Collapsed;
            UserStruct.SiteVisible = oShowSite.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            UserStruct.TitleVisible = oShowTitle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            UserStruct.EmployeeNumberVisible = oShowEmployeeNumber.IsChecked == true ?
                Visibility.Visible : Visibility.Collapsed;
            UserStruct.LocationVisible = oShowLocation.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            UserStruct.TelephoneVisible = oShowTelephone.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            UserStruct.ToolsVisible = oShowTools.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void DisplayOption_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized || bHandlingLayoutToggle || configuringViews) return;
            if (sender is RibbonCheckBox toggle && toggle.Tag is CustomRibbons.Field field)
                fieldVisibility[field.Key] = toggle.IsChecked == true;
            var restoreCenter = CaptureViewCenter(out Size minimumPadding);
            ApplyInformationVisibility();
            GenerateLayout(fit: restoreCenter == null, minimumPadding: minimumPadding);
            restoreCenter?.Invoke();
            if (sender == oShowPresence || sender == oShowAwayDuration) await RefreshPresenceAsync();
        }

        private void Layout_Selected(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized || bHandlingLayoutToggle || bBusy) return;
            string layout = (string)((FrameworkElement)sender).Tag;
            var previous = IsPersonView(SelectedLayout) != IsPersonView(layout) ? CaptureView() : null;
            oAutoLayout.IsChecked = sender == oAutoLayout;
            SelectLayout(layout);
            GenerateLayout();
            RecordFocusChange(previous);
        }

        private static bool IsInteractive(DependencyObject element)
        {
            while (element != null)
            {
                if (element is MatrixHeaders headers) return headers.DepartmentAt(Mouse.GetPosition(headers)) != null;
                if (element is ButtonBase || element is TreeViewItem || element is ComboBox ||
                    (element is OrgIndividual individual && individual.Focusable)) return true;
                if (element is Grid header && header.Name == "oOrgGrid" &&
                    Ancestor<OrgLevelControl>(header)?.Organization?.DocumentId is Guid id && id != Guid.Empty)
                    return true;
                element = element is Visual ?
                    VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
            }
            return false;
        }

        private void oScrollViewer_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            // Keep small pointer movements eligible for a click until the matching release.
            if (pressedPerson != null || pendingMove != null)
            {
                if (!PastDragThreshold(e.GetPosition(oScrollViewer))) return;
                pressedPerson = null;
                if (StartDrag(e)) return;
            }
            if (lastDragPoint.HasValue)
            {
                Point position = e.GetPosition(oScrollViewer);
                oScrollViewer.ScrollToHorizontalOffset(
                    oScrollViewer.HorizontalOffset - position.X + lastDragPoint.Value.X);
                oScrollViewer.ScrollToVerticalOffset(oScrollViewer.VerticalOffset - position.Y + lastDragPoint.Value.Y);
                lastDragPoint = position;
                return;
            }
            oScrollViewer.Cursor = IsInteractive(e.OriginalSource as DependencyObject) ? Cursors.Hand :
                ((TextBlock)Resources["CursorGrab"]).Cursor;
        }

        private void oScrollViewer_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var person = e.ClickCount == 1 ? ContactTarget(e.OriginalSource as DependencyObject) : null;
            var move = GetDragSource(e);
            if (person != null || move != null)
            {
                if (person is Button name)
                {
                    // Outline buttons use Click for keyboard activation. Mouse gestures are shared by all layouts.
                    name.Focus();
                    e.Handled = true;
                }
                // Capture can immediately raise a move. Record the gesture after WPF synchronizes the pointer.
                oCanvas.CaptureMouse();
                dragStart = e.GetPosition(oScrollViewer);
                pressedPerson = person;
                pendingMove = move;
                return;
            }
            if (IsInteractive(e.OriginalSource as DependencyObject)) return;
            Point position = e.GetPosition(oScrollViewer);
            if (position.X > oScrollViewer.ViewportWidth || position.Y >= oScrollViewer.ViewportHeight) return;
            lastDragPoint = position;
            oScrollViewer.Cursor = ((TextBlock)Resources["CursorGrabbing"]).Cursor;
            oScrollViewer.CaptureMouse();
            e.Handled = true;
        }

        private static FrameworkElement ContactTarget(DependencyObject source)
        {
            var row = Ancestor<OrgIndividual>(source);
            if (row != null) return row.UserStructSource.IsVacant ? null : row;
            var button = Ancestor<Button>(source);
            return button?.Tag is UserStruct user && !user.IsVacant ? button : null;
        }

        private void oScrollViewer_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            Point position = e.GetPosition(oScrollViewer);
            if (pressedPerson != null && !PastDragThreshold(position))
            {
                // Resolve the person under the pointer when the canvas owns the release.
                var source = e.OriginalSource == oCanvas ? oScrollViewer.InputHitTest(position) : e.OriginalSource;
                if (pressedPerson == ContactTarget(source as DependencyObject))
                {
                    var user = (pressedPerson as OrgIndividual)?.UserStructSource ?? (UserStruct)pressedPerson.Tag;
                    QueueContactCard(pressedPerson, user);
                }
            }
            pressedPerson = null;
            pendingMove = null;
            if (oCanvas.IsMouseCaptured) oCanvas.ReleaseMouseCapture();
            if (!lastDragPoint.HasValue) return;
            oScrollViewer.ReleaseMouseCapture();
            lastDragPoint = null;
            oScrollViewer.Cursor = ((TextBlock)Resources["CursorGrab"]).Cursor;
        }

        private void oScrollViewer_LostMouseCapture(object sender, MouseEventArgs e)
        {
            if (e.OriginalSource != oCanvas && e.OriginalSource != oScrollViewer) return;
            pressedPerson = null;
            pendingMove = null;
            lastDragPoint = null;
            oScrollViewer.Cursor = ((TextBlock)Resources["CursorGrab"]).Cursor;
        }

        [DllImport("user32.dll")]
        private static extern uint GetDoubleClickTime();

        private void CancelContactClick()
        {
            pressedPerson = null;
            contactClickTimer.Stop();
            pendingContactCard = null;
        }

        private void DismissContactDetails()
        {
            CancelContactClick();
            if (oContactDetails != null) oContactDetails.IsOpen = false;
        }

        private void QueueContactCard(FrameworkElement target, UserStruct user)
        {
            // The next press cancels this single click before a double-click can open a conversation.
            CancelContactClick();
            pendingContactCard = () => ShowContactCard(target, user);
            contactClickTimer.Interval = TimeSpan.FromMilliseconds(GetDoubleClickTime());
            contactClickTimer.Start();
        }

        internal void ShowContactCard(FrameworkElement target, UserStruct user)
        {
            if (bBusy || bClosing || user.IsVacant || !target.IsVisible || !oCanvas.IsAncestorOf(target)) return;
            oContactDetails.IsOpen = false;
            var bounds = new Rect(target.PointToScreen(new Point()),
                target.PointToScreen(new Point(target.ActualWidth, target.ActualHeight)));
            if (tryShowContactCard(user, bounds)) return;

            // Offline and chart-only contacts still have a dismissible card beside their name.
            oContactDetails.PlacementTarget = target;
            oContactDetails.DataContext = user;
            oContactDetails.IsOpen = true;
        }

        private void oScrollViewer_PreviewScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (e.HorizontalChange != 0 || e.VerticalChange != 0)
            {
                DismissContactDetails();
                if (!bFitting && e.ViewportHeightChange == 0 && e.ViewportWidthChange == 0) SetFittedView(null);
            }
            if (bFitting || (e.ExtentHeightChange == 0 && e.ExtentWidthChange == 0)) return;
            Point? before = lastMousePositionOnTarget ?? lastCenterPositionOnTarget;
            if (!before.HasValue) return;
            Point now = lastMousePositionOnTarget.HasValue ? Mouse.GetPosition(oCanvas) :
                oScrollViewer.TranslatePoint(new Point(oScrollViewer.ViewportWidth / 2,
                    oScrollViewer.ViewportHeight / 2), oCanvas);
            lastMousePositionOnTarget = null;
            lastCenterPositionOnTarget = null;
            double x = oScrollViewer.HorizontalOffset - (now.X - before.Value.X) * oSlider.Value;
            double y = oScrollViewer.VerticalOffset - (now.Y - before.Value.Y) * oSlider.Value;
            if (double.IsNaN(x) || double.IsNaN(y) || double.IsInfinity(x) || double.IsInfinity(y)) return;
            oScrollViewer.ScrollToHorizontalOffset(x);
            oScrollViewer.ScrollToVerticalOffset(y);
        }

        private void oScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            lastMousePositionOnTarget = e.GetPosition(oCanvas);
            oSlider.Value *= Math.Pow(1.15, e.Delta / (double)Mouse.MouseWheelDeltaForOneLine);
            e.Handled = true;
        }

        private void oSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            DismissContactDetails();
            if (bFitting || oScrollViewer == null) return;
            SetFittedView(null);
            lastCenterPositionOnTarget = oScrollViewer.TranslatePoint(
                new Point(oScrollViewer.ViewportWidth / 2, oScrollViewer.ViewportHeight / 2), oCanvas);
        }

        private void Print_Click(object sender, RoutedEventArgs e)
        {
            if (oActiveOrgLevel == null) return;
            try
            {
                var dialog = new PrintDialog();
                if (dialog.ShowDialog() != true) return;
                var visual = CreatePrintVisual(new Size(dialog.PrintableAreaWidth, dialog.PrintableAreaHeight));
                if (visual != null) dialog.PrintVisual(visual, "Staff Map");
            }
            catch (Exception exception)
            {
                Trace.WriteLine(exception);
                MessageDialog.Show(this, "The chart could not be printed. Check the printer and try again.");
            }
        }

        private Rect GetChartBounds()
        {
            oCanvas.UpdateLayout();
            Rect bounds = VisualTreeHelper.GetDescendantBounds(oCanvas);
            return bounds.Width > 0 && bounds.Height > 0 ? bounds : Rect.Empty;
        }

        internal DrawingVisual CreatePrintVisual(Size pageSize, Rect? chartBounds = null)
        {
            Rect bounds = chartBounds ?? GetChartBounds();
            if (bounds.IsEmpty) return null;
            double scale = Math.Min(pageSize.Width / bounds.Width, pageSize.Height / bounds.Height);
            var visual = new DrawingVisual();
            using (DrawingContext context = visual.RenderOpen())
            {
                // The brush includes the source visual's zoom and scroll offsets.
                var brush = new VisualBrush(oCanvas)
                {
                    Viewbox = oCanvas.TransformToVisual((Visual)VisualTreeHelper.GetParent(oCanvas))
                        .TransformBounds(bounds),
                    ViewboxUnits = BrushMappingMode.Absolute
                };
                context.DrawRectangle((Brush)FindResource("ChartCanvasBrush"), null,
                    new Rect(pageSize));
                context.DrawRectangle(brush, null, new Rect(0, 0, bounds.Width * scale, bounds.Height * scale));
            }
            return visual;
        }
    }
}
