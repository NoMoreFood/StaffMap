using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Level = StaffMap.OrgLevelConstruction.OrgLevel;

namespace StaffMap
{
    public partial class MainWindow
    {
        private sealed class ChartMatch
        {
            public Level Level;
            public UserStruct User;
            public Level[] Path;
        }

        private Properties.Settings preferences;
        private readonly List<ChartMatch> searchMatches = new List<ChartMatch>();
        private int searchIndex = -1;
        private int visibleLevels = int.MaxValue;
        private bool configuringLevels;
        private readonly List<Level> focusPath = new List<Level>();
        private readonly List<OrganizationView> backHistory = new List<OrganizationView>();
        private readonly List<OrganizationView> forwardHistory = new List<OrganizationView>();

        private bool IsCurrentFocus(OrganizationView view)
        {
            // A position remembered by a department layout is not the current focus.
            bool person = IsPersonView(SelectedLayout);
            return person == IsPersonView(view.Layout) &&
                (!person || view.FocusedPositionId == focusedPositionId) &&
                view.FocusPath.SequenceEqual(focusPath.Select(level => level.DocumentId));
        }

        private void RecordFocusChange(OrganizationView previous)
        {
            if (previous == null || IsCurrentFocus(previous)) return;

            // Only a new destination replaces the forward path. Layout changes alone keep it intact.
            const int maximumHistory = 50;
            if (backHistory.Count == maximumHistory) backHistory.RemoveAt(0);
            backHistory.Add(previous);
            forwardHistory.Clear();
            oBack.IsEnabled = true;
            oForward.IsEnabled = false;
        }

        private bool CanRestoreFocus(OrganizationView view)
        {
            // Resolve the original occurrence against the current chart, including shared departments.
            var level = focusPath[0];
            if (view.FocusPath[0] != level.DocumentId) return false;
            foreach (Guid id in view.FocusPath.Skip(1))
            {
                level = level.oSubs.FirstOrDefault(child => child.DocumentId == id);
                if (level == null) return false;
            }

            // An edit can move a person outside the branch or the filters that selected them.
            if (!IsPersonView(view.Layout) || !(view.FocusedPositionId is Guid position)) return true;
            var user = Members(level).FirstOrDefault(item => item.PositionId == position);
            return user != null && MatchesFilter(user, view.Occupancy, view.Company, view.Site, view.AttributeFilters);
        }

        private void RefreshFocusHistory(bool reset = false)
        {
            // Check just the next destination in each direction, skipping obsolete or repeated stops.
            bool Available(List<OrganizationView> history)
            {
                if (reset) history.Clear();
                while (history.Count > 0)
                {
                    var view = history.Last();
                    if (!IsCurrentFocus(view) && CanRestoreFocus(view)) return true;
                    history.RemoveAt(history.Count - 1);
                }
                return false;
            }

            oBack.IsEnabled = Available(backHistory);
            oForward.IsEnabled = Available(forwardHistory);
        }

        private void Navigate_Click(object sender, RoutedEventArgs e) => NavigateFocus(sender == oForward);

        private void NavigateFocus(bool forward)
        {
            var history = forward ? forwardHistory : backHistory;
            if (bBusy || activeMove != null || history.Count == 0) return;

            // Save the current viewport before returning, without creating a fresh navigation branch.
            var current = CaptureView();
            RestoreView(history.Last());
            history.RemoveAt(history.Count - 1);
            (forward ? backHistory : forwardHistory).Add(current);
            RefreshFocusHistory();
            oStatusText.Text = (oFocusPerson.SelectedItem as UserStruct)?.NameText ?? oActiveOrgLevel.Caption;
        }

        private void FocusDepartment(object sender, RoutedEventArgs e)
        {
            if (bBusy || !(e.OriginalSource is OrgLevelControl card) || card.ParentDepartment == null) return;
            e.Handled = true;

            // Follow the displayed occurrence when a department belongs to more than one branch.
            var path = new List<Level>();
            for (var current = card; current.ParentDepartment != null; current = current.ParentDepartment)
                path.Add(current.Organization);
            path.Reverse();
            ShowFocusedDepartment(path);
        }

        private void Breadcrumb_Click(object sender, RoutedEventArgs e)
        {
            if (bBusy) return;
            var previous = CaptureView();
            int index = (int)((Button)sender).Tag;
            focusPath.RemoveRange(index + 1, focusPath.Count - index - 1);
            ShowFocusedDepartment(previous: previous);
        }

        private void RestoreFocusPath(Level root, IEnumerable<Guid> path)
        {
            focusPath.Clear();
            focusPath.Add(root);
            oActiveOrgLevel = root;
            foreach (Guid id in path)
            {
                if (id == root.DocumentId) continue;
                var child = oActiveOrgLevel.oSubs.FirstOrDefault(level => level.DocumentId == id);
                if (child == null) break;
                focusPath.Add(child);
                oActiveOrgLevel = child;
            }
        }

        private void ShowFocusedDepartment(IEnumerable<Level> path = null, OrganizationView previous = null)
        {
            previous = previous ?? CaptureView();
            if (path != null) focusPath.AddRange(path);
            oActiveOrgLevel = focusPath.Last();
            if (Document != null && (!(oBuildDepartment.SelectedItem is KeyValuePair<Guid, string> selection) ||
                selection.Key != oActiveOrgLevel.DocumentId)) oBuildDepartment.SelectedValue = oActiveOrgLevel.DocumentId;
            oActiveOrgLevel.IsCollapsed = false;
            ConfigureLevels();
            UpdateSearch();
            GenerateLayout();
            RecordFocusChange(previous);
            oStatusText.Text = oActiveOrgLevel.Caption;
        }

        private void UpdateNavigation()
        {
            if (focusPath.Count == 0) focusPath.Add(oActiveOrgLevel);
            oBreadcrumbs.Children.Clear();
            oBreadcrumbs.Visibility = focusPath.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (focusPath.Count == 1) return;

            // Allow the path to wrap between containers without crowding the chart off screen.
            for (int index = 0; index < focusPath.Count; index++)
            {
                if (index > 0) oBreadcrumbs.Children.Add(new TextBlock
                {
                    Text = "›", Margin = new Thickness(5, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center
                });
                var label = new TextBlock
                {
                    Text = focusPath[index].Caption, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 300,
                    VerticalAlignment = VerticalAlignment.Center
                };
                if (index == focusPath.Count - 1)
                {
                    label.ToolTip = label.Text;
                    label.FontWeight = FontWeights.SemiBold;
                    label.SetResourceReference(ForegroundProperty, "ChartSelectedTextBrush");
                    var current = new Border { Child = label, CornerRadius = new CornerRadius(3), MinHeight = 26,
                        Margin = new Thickness(0, 2, 0, 2), Padding = new Thickness(8, 3, 8, 3) };
                    current.SetResourceReference(Border.BackgroundProperty, "ChartSelectedBrush");
                    oBreadcrumbs.Children.Add(current);
                    continue;
                }
                var button = new Button { Content = label, Tag = index,
                    ToolTip = "Return To This Container" + Environment.NewLine + label.Text };
                button.Click += Breadcrumb_Click;
                oBreadcrumbs.Children.Add(button);
            }
            oBreadcrumbScroll.ScrollToBottom();
        }

        private void ShowMetrics_Changed(object sender, RoutedEventArgs e)
        {
            if (oMetricsPanel == null) return;
            UpdateMetrics();
            oScrollViewer.UpdateLayout();
            SizeViewToContent();
        }

        private void UpdateMetrics()
        {
            bool visible = oActiveOrgLevel != null && oShowMetrics.IsChecked == true;
            oMetricsPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            oTitleMetrics.ItemsSource = null;
            oManagerMetrics.ItemsSource = null;
            if (!visible) return;

            // Filters apply to the full focused branch, regardless of highlights or collapsed departments.
            var levels = OrgLevelConstruction.Levels(oActiveOrgLevel).ToArray();
            var positions = levels.SelectMany(level => level.Positions).Where(MatchesFilter).Distinct().ToArray();
            int vacant = positions.Count(user => user.IsVacant);
            oFilledPositions.Text = (positions.Length - vacant).ToString("N0");
            oVacancies.Text = vacant.ToString("N0");
            oVacancyRate.Text = (positions.Length == 0 ? 0 : (double)vacant / positions.Length).ToString("P1");

            // Shared position instances retain explicit reporting links, including managers outside this branch.
            var reports = positions.Where(user => user.Manager != null).ToLookup(user => user.Manager);
            var managers = levels.SelectMany(level => level.oManagers).Where(MatchesFilter)
                .Concat(reports.Select(group => group.Key))
                .Distinct().Select(user =>
                {
                    var direct = reports[user];
                    int open = direct.Count(report => report.IsVacant);
                    return new
                    {
                        Manager = user.NameText, Title = user.TitleText, user.PositionFontStyle,
                        Filled = direct.Count() - open, Vacant = open
                    };
                }).OrderByDescending(row => row.Filled + row.Vacant)
                .ThenBy(row => row.Manager, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(row => row.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
            oManagerMetrics.ItemsSource = managers;
            oManagerMetricsEmpty.Visibility = managers.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

            // Only filled positions contribute to job-title shares.
            var members = OrgLevelConstruction.UniqueMembers(oActiveOrgLevel).Where(MatchesFilter).ToList();
            oMetricsDepartment.Text = oActiveOrgLevel.Caption;
            oMetricsSummary.Text = string.Format("{0:N0} This Level · {1:N0} Total",
                CountedMembers(oActiveOrgLevel, false).Count(),
                filterOccupancy == VacantPositions ? vacant : members.Count);
            oTitleMetrics.ItemsSource = members
                .GroupBy(user => user.Title?.Trim() ?? "", StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(group => group.Count())
                .ThenBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase)
                .Select(group =>
                {
                    string title = group.First().TitleText?.Trim();
                    int count = group.Count();
                    return new
                    {
                        Title = string.IsNullOrEmpty(title) ? "(No Job Title)" : title,
                        Count = count, Share = (double)count / members.Count
                    };
                }).ToArray();
            oMetricsEmpty.Visibility = members.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        internal void ApplyPreferences(Properties.Settings settings)
        {
            // Restore choices without running their change handlers.
            bHandlingLayoutToggle = true;
            try
            {
                oShowSite.IsChecked = settings.ShowSite;
                oShowLocation.IsChecked = settings.ShowLocation;
                oShowTelephone.IsChecked = settings.ShowTelephone;
                oTreeSpacing.SelectedItem = oTreeSpacing.Items.Contains(settings.TreeHorizontalSpacing) ?
                    settings.TreeHorizontalSpacing : 8;
                double spacingScale = settings.OrganizationSpacingScale;
                oOrganizationSpacing.SelectedItem = oOrganizationSpacing.Items.Contains(spacingScale) ? spacingScale : 1.0;
                oShowPresence.IsChecked = settings.ShowPresence;
                oShowAwayDuration.IsChecked = settings.ShowAwayDuration;
                oShowTitle.IsChecked = settings.ShowTitle;
                oShowEmployeeNumber.IsChecked = settings.ShowEmployeeNumber;
                oShowTools.IsChecked = settings.ShowTools;
                oShowLegend.IsChecked = settings.ShowLegend;

                // Untouched fields follow their configured defaults when the chart reopens.
                fieldVisibility.Clear();
                foreach (bool visible in new[] { false, true })
                {
                    string keys = visible ? settings.ShownCustomFields : settings.HiddenCustomFields;
                    foreach (string key in keys.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                        fieldVisibility[key] = visible;
                }
                foreach (var toggle in fieldToggles)
                    toggle.IsChecked = ((CustomRibbons.Field)toggle.Tag).IsChecked(fieldVisibility);
                oFontSelection.SelectedValue = settings.FontFamily;
                if (oFontSelection.SelectedIndex < 0) oFontSelection.SelectedValue = "Segoe UI";
                oThemeSelection.SelectedValue = settings.Theme;
                if (oThemeSelection.SelectedIndex < 0) oThemeSelection.SelectedIndex = 0;
                ApplyInformationVisibility();
                oAutoLayout.IsChecked = settings.Layout == AutomaticLayout;
                SelectLayout(settings.Layout);
            }
            finally { bHandlingLayoutToggle = false; }
            ApplyTheme();
            ApplyFont();
            LoadRecentImports(settings.RecentImports);
        }

        internal void CapturePreferences(Properties.Settings settings)
        {
            settings.Layout = oAutoLayout.IsChecked == true ? AutomaticLayout : SelectedLayout.ToString();
            settings.TreeHorizontalSpacing = (int)oTreeSpacing.SelectedItem;
            settings.OrganizationSpacingScale = (double)oOrganizationSpacing.SelectedItem;
            settings.ShowSite = oShowSite.IsChecked == true;
            settings.ShowLocation = oShowLocation.IsChecked == true;
            settings.ShowTelephone = oShowTelephone.IsChecked == true;
            settings.ShowPresence = oShowPresence.IsChecked == true;
            settings.ShowAwayDuration = oShowAwayDuration.IsChecked == true;
            settings.ShowTitle = oShowTitle.IsChecked == true;
            settings.ShowEmployeeNumber = oShowEmployeeNumber.IsChecked == true;
            settings.ShowTools = oShowTools.IsChecked == true;
            settings.ShowLegend = oShowLegend.IsChecked == true;
            string FieldKeys(bool visible) => string.Join(";", fieldVisibility.Where(pair => pair.Value == visible)
                .Select(pair => pair.Key).OrderBy(key => key, StringComparer.Ordinal));
            settings.HiddenCustomFields = FieldKeys(false);
            settings.ShownCustomFields = FieldKeys(true);
            settings.FontFamily = ((FontFamily)oFontSelection.SelectedItem).Source;
            settings.Theme = (string)((ComboBoxItem)oThemeSelection.SelectedItem).Tag;
            settings.RecentImports = new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(recentImports);
        }

        private void Font_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IsInitialized && !bHandlingLayoutToggle) ApplyFont();
        }

        private void ApplyFont()
        {
            if (!(oFontSelection.SelectedItem is FontFamily font)) return;
            Application.Current.Resources["AppFontFamily"] = font;
            GenerateLayout();
        }

        private void ConfigureLevels(int selectedIndex = 1)
        {
            configuringLevels = true;
            try
            {
                oVisibleLevels.Items.Clear();
                oVisibleLevels.Items.Add(new ComboBoxItem { Content = "Custom", IsEnabled = false });
                oVisibleLevels.Items.Add(new ComboBoxItem { Content = "All Levels", Tag = int.MaxValue });
                for (int level = 1; level <= oActiveOrgLevel.DepthBelow + 1; level++)
                    oVisibleLevels.Items.Add(new ComboBoxItem
                    {
                        Content = level + (level == 1 ? " Level" : " Levels"), Tag = level
                    });
                oVisibleLevels.SelectedIndex = selectedIndex >= 0 && selectedIndex < oVisibleLevels.Items.Count ?
                    selectedIndex : 1;
                visibleLevels = (oVisibleLevels.SelectedItem as ComboBoxItem)?.Tag as int? ?? int.MaxValue;
            }
            finally { configuringLevels = false; }
        }

        private void SetCustomLevels()
        {
            // Preserve the displayed branches when replacing the level limit with individual expansion states.
            if (visibleLevels != int.MaxValue)
            {
                var expanded = new HashSet<Level>();
                var row = new[] { oActiveOrgLevel };
                for (int depth = 1; depth < visibleLevels && row.Length > 0; depth++)
                    row = row.Where(expanded.Add).SelectMany(level => level.oSubs).ToArray();
                foreach (var level in OrgLevelConstruction.Levels(oActiveOrgLevel))
                    if (!expanded.Contains(level)) level.IsCollapsed = true;
            }
            visibleLevels = int.MaxValue;
            oVisibleLevels.SelectedIndex = 0;
        }

        private void BranchChanged(object sender, RoutedEventArgs e)
        {
            if (bBusy || !(e.OriginalSource is OrgLevelControl card)) return;
            e.Handled = true;
            var button = (Button)card.FindName("oBranchButton");
            Point anchor = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2),
                oScrollViewer);
            var focusScope = FocusManager.GetFocusScope(button);
            bool restoreFocus = ReferenceEquals(FocusManager.GetFocusedElement(focusScope), button);
            int occurrence = Descendants<OrgLevelControl>(oCanvas)
                .Where(item => ReferenceEquals(item.Organization, card.Organization))
                .TakeWhile(item => item != card).Count();

            bool collapsed = card.Organization.IsCollapsed;
            SetCustomLevels();
            card.Organization.IsCollapsed = collapsed;
            GenerateLayout(fit: false);

            // Keep the clicked occurrence in place when a container is shared by several branches.
            var replacement = Descendants<OrgLevelControl>(oCanvas)
                .Where(item => ReferenceEquals(item.Organization, card.Organization)).ElementAt(occurrence);
            var replacementButton = (Button)replacement.FindName("oBranchButton");
            if (restoreFocus) FocusManager.SetFocusedElement(focusScope, replacementButton);
            oScrollViewer.UpdateLayout();
            Point position = replacementButton.TranslatePoint(
                new Point(replacementButton.ActualWidth / 2, replacementButton.ActualHeight / 2), oScrollViewer);
            oScrollViewer.ScrollToHorizontalOffset(oScrollViewer.HorizontalOffset + position.X - anchor.X);
            oScrollViewer.ScrollToVerticalOffset(oScrollViewer.VerticalOffset + position.Y - anchor.Y);
        }

        private void VisibleLevels_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (configuringLevels || oActiveOrgLevel == null ||
                !((oVisibleLevels.SelectedItem as ComboBoxItem)?.Tag is int levels)) return;
            visibleLevels = levels;
            foreach (var level in OrgLevelConstruction.Levels(oActiveOrgLevel)) level.IsCollapsed = false;
            GenerateLayout();
        }

        private void ExpandAll_Click(object sender, RoutedEventArgs e)
        {
            oVisibleLevels.SelectedIndex = -1;
            oVisibleLevels.SelectedIndex = 1;
        }

        private void CollapseAll_Click(object sender, RoutedEventArgs e)
        {
            oVisibleLevels.SelectedIndex = -1;
            oVisibleLevels.SelectedIndex = 2;
        }

        private static bool Contains(string value, string query) =>
            value?.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0;

        private void Search_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (oSearchStatus == null) return;
            UpdateSearch();
            HighlightSearch();
        }

        private void UpdateSearch()
        {
            // Search the loaded hierarchy, including hidden departments.
            searchMatches.Clear();
            searchIndex = -1;
            string text = oSearch.Text;
            string query = text.Trim();
            oClearSearch.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            oSearchStatus.Visibility = query.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (oActiveOrgLevel != null && query.Length > 0)
                FindMatches(oActiveOrgLevel, query, new List<Level>(), new HashSet<Level>());
            oSearchStatus.Text = query.Length == 0 ? "" : searchMatches.Count +
                (searchMatches.Count == 1 ? " Match" : " Matches");
            oSearchNext.IsEnabled = oSearchPrevious.IsEnabled = searchMatches.Count > 0;
        }

        private void FindMatches(Level level, string query, List<Level> path, HashSet<Level> visited)
        {
            if (!visited.Add(level)) return;
            path.Add(level);

            // All matches in this container follow the same path, even when it has several parents.
            Level[] matchPath = null;
            void AddMatch(UserStruct user)
            {
                if (matchPath == null) matchPath = path.ToArray();
                searchMatches.Add(new ChartMatch { Level = level, User = user, Path = matchPath });
            }
            if (DepartmentMatches(level, query)) AddMatch(null);
            foreach (var user in level.Positions)
                if (MatchesFilter(user) && PersonMatches(user, query)) AddMatch(user);
            foreach (var child in level.oSubs) FindMatches(child, query, path, visited);
            path.RemoveAt(path.Count - 1);
        }

        private static bool DepartmentMatches(Level level, string query) =>
            level != null && query.Length > 0 && (Contains(level.Description, query) ||
                (level.Caption != level.Description && Contains(level.Caption, query)));

        private static bool PersonMatches(UserStruct user, string query)
        {
            if (user == null || query.Length == 0) return false;
            if (Contains(user.DisplayName, query) || Contains(user.Title, query) ||
                (user.Name != user.DisplayName && Contains(user.Name, query)) || Contains(user.EmployeeNumber, query) ||
                (user.NameText != user.DisplayName && Contains(user.NameText, query)) ||
                (user.TitleText != user.Title && Contains(user.TitleText, query))) return true;
            if (user.CustomValues == null) return false;
            foreach (var values in user.CustomValues.Values)
                foreach (string value in values)
                    if (Contains(value, query)) return true;
            return false;
        }

        private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
        {
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int index = 0; index < count; index++)
            {
                var child = VisualTreeHelper.GetChild(parent, index);
                if (child is T match) yield return match;
                foreach (var descendant in Descendants<T>(child)) yield return descendant;
            }
        }

        private FrameworkElement HighlightCardSearch(string query, ChartMatch selected)
        {
            FrameworkElement target = null;
            foreach (var card in Descendants<OrgLevelControl>(oCanvas))
            {
                var label = card.oOrgLevelLabel;
                bool selectedLevel = selected != null && ReferenceEquals(card.Organization, selected.Level);
                bool selectedDepartment = selectedLevel && selected.User == null;
                bool departmentMatch = DepartmentMatches(card.Organization, query);
                label.Background = selectedDepartment ? (Brush)FindResource("ChartSearchSelectedBrush") :
                    departmentMatch ? (Brush)FindResource("ChartSearchBrush") : null;
                if (departmentMatch) label.SetResourceReference(TextBlock.ForegroundProperty, "ChartSelectedTextBrush");
                else label.ClearValue(TextBlock.ForegroundProperty);
                if (selectedDepartment && target == null) target = card;
                foreach (var person in Descendants<OrgIndividual>(card))
                {
                    var user = person.UserStructSource;
                    bool selectedPerson = selectedLevel && ReferenceEquals(user, selected.User);
                    var fields = (Panel)person.Content;

                    // Highlight the whole matching row, including its custom fields and presence details.
                    if (PersonMatches(user, query))
                    {
                        fields.Background = (Brush)FindResource(selectedPerson ?
                            "ChartSearchSelectedBrush" : "ChartSearchBrush");
                        person.Foreground = (Brush)FindResource("ChartSelectedTextBrush");
                        person.Resources["ChartSecondaryTextBrush"] = person.Foreground;
                    }
                    else if (fields.ReadLocalValue(Panel.BackgroundProperty) != DependencyProperty.UnsetValue)
                    {
                        fields.ClearValue(Panel.BackgroundProperty);
                        person.ClearValue(ForegroundProperty);
                        person.Resources.Remove("ChartSecondaryTextBrush");
                    }
                    if (selectedPerson && target == null) target = person;
                }
            }
            return target;
        }

        private bool HighlightSearch(bool scroll = false)
        {
            string query = oSearch.Text.Trim();
            ChartMatch selected = searchIndex >= 0 ? searchMatches[searchIndex] : null;

            // Radial trees use the same department cards as the other trees.
            bool visualization = IsPersonView(SelectedLayout) || SelectedLayout == OrgLayoutStyle.Outline ||
                (IsDepartmentSummary(SelectedLayout) && SelectedLayout != OrgLayoutStyle.RadialTree);
            var target = visualization ? HighlightVisualizationSearch(query, selected) :
                HighlightCardSearch(query, selected);
            if (!scroll || target == null) return target != null;

            // Keep a search result readable even when Fit has reduced a large chart to a thumbnail.
            if (oSlider.Value < 1) oSlider.Value = 1;
            oCanvas.UpdateLayout();
            Rect targetBounds = target.Clip?.Bounds ?? VisualTreeHelper.GetDescendantBounds(target);
            Point point = target.TranslatePoint(targetBounds.IsEmpty ?
                new Point(target.ActualWidth / 2, target.ActualHeight / 2) :
                new Point(targetBounds.Left + targetBounds.Width / 2, targetBounds.Top + targetBounds.Height / 2), oCanvas);
            oScrollViewer.ScrollToHorizontalOffset(point.X * oSlider.Value - oScrollViewer.ViewportWidth / 2);
            oScrollViewer.ScrollToVerticalOffset(point.Y * oSlider.Value - oScrollViewer.ViewportHeight / 2);
            return true;
        }

        private void SelectMatch(int direction)
        {
            if (searchMatches.Count == 0) return;
            searchIndex = searchIndex < 0 ? (direction > 0 ? 0 : searchMatches.Count - 1) :
                (searchIndex + direction + searchMatches.Count) % searchMatches.Count;
            var selected = searchMatches[searchIndex];
            var previous = IsPersonView(SelectedLayout) || selected.User != null && IsDepartmentSummary(SelectedLayout)
                ? CaptureView() : null;
            bool changed = false;
            if (ShowingOverview && selected.User != null && !selected.Level.oManagers.Contains(selected.User))
            {
                // Reveal an employee without losing the search scope or the current match.
                SelectLayout(nameof(OrgLayoutStyle.DepartmentColumns));
                changed = true;
            }
            else if (selected.User != null && IsDepartmentSummary(SelectedLayout))
                SelectLayout(nameof(OrgLayoutStyle.PersonFocus));
            else if (selected.User == null && IsPersonView(SelectedLayout))
            {
                SelectLayout(nameof(OrgLayoutStyle.Outline));
                changed = true;
            }
            if (IsPersonView(SelectedLayout))
            {
                focusedPositionId = selected.User.PositionId;
                changed = true;
            }
            else if (visibleLevels != int.MaxValue || selected.Path.Any(level => level.IsCollapsed))
            {
                // Reveal results hidden by collapsed branches or the level limit.
                SetCustomLevels();
                foreach (var level in selected.Path) level.IsCollapsed = false;
                changed = true;
            }
            if (changed) GenerateLayout();
            if (!HighlightSearch(true) && selected.User == null && IsDepartmentSummary(SelectedLayout))
            {
                // Empty or very small containers may have no selectable area in an aggregate chart.
                SelectLayout(nameof(OrgLayoutStyle.Outline));
                GenerateLayout();
                HighlightSearch(true);
            }
            RecordFocusChange(previous);
            oSearchStatus.Text = (searchIndex + 1) + " Of " + searchMatches.Count;
        }

        private void SearchNext_Click(object sender, RoutedEventArgs e) => SelectMatch(1);
        private void SearchPrevious_Click(object sender, RoutedEventArgs e) => SelectMatch(-1);
        private void ClearSearch_Click(object sender, RoutedEventArgs e)
        {
            oSearch.Clear();
            oSearch.Focus();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (bBusy || activeMove != null) return;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.N)
                NewProject_Click(oNewProjectMenu, e);
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.O)
                OpenProject_Click(oOpenProjectMenu, e);
            else if ((Keyboard.Modifiers == ModifierKeys.Control ||
                Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) && e.Key == Key.S)
                SaveProject_Click((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? oSaveProjectAsMenu : oSaveProjectMenu, e);
            else if (oActiveOrgLevel == null) return;
            else if (key == Key.BrowserBack || key == Key.BrowserForward ||
                Keyboard.Modifiers == ModifierKeys.Alt && (key == Key.Left || key == Key.Right))
                NavigateFocus(key == Key.BrowserForward || key == Key.Right);
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                oSearch.Focus();
                oSearch.SelectAll();
            }
            else if (e.Key == Key.F3 || (e.Key == Key.Enter && oSearch.IsKeyboardFocusWithin))
                SelectMatch((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
            else if (e.Key == Key.Escape && oSearch.IsKeyboardFocusWithin) oSearch.Clear();
            else return;
            e.Handled = true;
        }

        internal BitmapSource CreateChartBitmap()
        {
            Rect bounds = GetChartBounds();
            if (bounds.IsEmpty) return null;

            // Bound both the longest side and the total pixel count of the export bitmap.
            const double exportScale = 1.5, maxSide = 16_384, maxPixels = 32_000_000;
            double scale = Math.Min(exportScale, Math.Min(maxSide / Math.Max(bounds.Width, bounds.Height),
                Math.Sqrt(maxPixels / (bounds.Width * bounds.Height))));
            int width = Math.Max(1, (int)Math.Ceiling(bounds.Width * scale));
            int height = Math.Max(1, (int)Math.Ceiling(bounds.Height * scale));
            var visual = CreatePrintVisual(new Size(width, height), bounds);
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }

        internal static void SavePng(BitmapSource bitmap, string path)
        {
            OrganizationFile.WriteExport(path, temporary =>
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                    encoder.Save(stream);
            });
        }

        private void ExportImage_Click(object sender, RoutedEventArgs e)
        {
            if (bBusy || oActiveOrgLevel == null) return;
            try
            {
                string path = null;
                if (sender == oSaveImageMenu)
                {
                    path = PromptSaveFile("Save Chart", "PNG Image (*.png)|*.png", ".png");
                    if (path == null) return;
                }
                ShowPublishingProgress(path == null ? "Copying chart..." : "Saving chart...");
                var bitmap = CreateChartBitmap();
                if (bitmap == null) return;
                if (path == null) Clipboard.SetImage(bitmap);
                else SavePng(bitmap, path);
                oStatusText.Text = path == null ? "Chart copied to the clipboard." : "Chart saved.";
            }
            catch (Exception exception)
            {
                Trace.WriteLine(exception);
                oStatusText.Text = "The chart could not be exported.";
                MessageDialog.Show(this, "The chart could not be exported. Check the destination and try again.");
            }
            finally
            {
                if (!bClosing) SetBusy(false);
            }
        }
    }
}
