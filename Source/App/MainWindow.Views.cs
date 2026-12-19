using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Ribbon;
using System.Windows.Media;
using System.Windows.Shapes;

namespace StaffMap
{
    public partial class MainWindow
    {
        // These indices are also the occupancy values stored in saved views.
        private const int AllPositions = 0, FilledPositions = 1, VacantPositions = 2;
        private bool configuringViews;
        private string filterCompany;
        private string filterSite;
        private int filterOccupancy;
        private Dictionary<string, string> customFilters =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, bool> fieldVisibility =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private readonly List<RibbonCheckBox> fieldToggles = new List<RibbonCheckBox>();
        private readonly List<RibbonTab> customTabs = new List<RibbonTab>();
        private readonly Dictionary<string, ComboBox> fieldPickers =
            new Dictionary<string, ComboBox>(StringComparer.OrdinalIgnoreCase);
        private CustomRibbons ribbonRules;

        private bool MatchesFilter(UserStruct user) =>
            MatchesFilter(user, filterOccupancy, filterCompany, filterSite, customFilters);

        private static bool MatchesFilter(UserStruct user, int occupancy, string company, string site,
            Dictionary<string, string> attributes)
        {
            if (occupancy != AllPositions && user.IsVacant != (occupancy == VacantPositions)) return false;
            if (company != null && !string.Equals(user.Company ?? "", company, StringComparison.OrdinalIgnoreCase) ||
                site != null && !string.Equals(user.Site ?? "", site, StringComparison.OrdinalIgnoreCase)) return false;
            if (attributes == null || attributes.Count == 0) return true;
            foreach (var pair in attributes)
            {
                var values = user.FieldValues(pair.Key);
                if (pair.Value.Length == 0 ? values.Length != 0 :
                    !values.Contains(pair.Value, StringComparer.OrdinalIgnoreCase)) return false;
            }
            return true;
        }

        private void ResetFilters()
        {
            filterCompany = filterSite = null;
            filterOccupancy = AllPositions;
            customFilters.Clear();
        }

        private void ConfigureFilters(OrgLevelConstruction.OrgLevel root, bool reset)
        {
            bool wasConfiguring = configuringViews;
            configuringViews = true;
            try
            {
                if (reset)
                {
                    ResetFilters();
                    oShowDottedLines.IsChecked = true;
                }
                var users = Members(root).ToArray();
                SetFilterChoices(oFilterCompany, users.Select(user => user.Company ?? ""), filterCompany,
                    value => root.TextRules?.Format("Company", value) ?? value);
                SetFilterChoices(oFilterSite, users.Select(user => user.Site ?? ""), filterSite,
                    value => root.TextRules?.Format("Site", value) ?? value);
                ConfigureCustomFields(root.Ribbons, users);
                oFilterOccupancy.SelectedIndex = filterOccupancy;
            }
            finally { configuringViews = wasConfiguring; }
        }

        private static void SetFilterChoices(ComboBox control, IEnumerable<string> values, string selected,
            Func<string, string> format = null)
        {
            if (selected != null) values = values.Concat(new[] { selected });
            var options = values.Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase).Select(value =>
                {
                    string label = DisplayNameRules.SingleLine(format == null ? value : format(value));
                    return new KeyValuePair<string, string>(value,
                        string.IsNullOrWhiteSpace(label) ? "(Not Specified)" : label);
                });
            var choices = new[] { new KeyValuePair<string, string>(null, "All") }.Concat(options).ToArray();
            control.ItemsSource = choices;
            control.SelectedIndex = Array.FindIndex(choices, item =>
                string.Equals(item.Key, selected, StringComparison.OrdinalIgnoreCase));
        }

        private void ConfigureCustomFields(CustomRibbons rules, UserStruct[] users)
        {
            // Keep the selected tab when a project edit reloads its ribbon definitions.
            if (rules != ribbonRules)
            {
                string selected = customTabs.FirstOrDefault(tab => tab.IsSelected)?.Header as string;
                foreach (var tab in customTabs) oRibbon.Items.Remove(tab);
                foreach (var toggle in fieldToggles)
                    if (((CustomRibbons.Field)toggle.Tag).TabLabel == null) oInformationGroup.Items.Remove(toggle);
                customTabs.Clear();
                fieldToggles.Clear();
                fieldPickers.Clear();
                ribbonRules = rules;
                if (rules != null)
                    foreach (var fields in rules.Fields.GroupBy(field => field.TabLabel,
                        StringComparer.OrdinalIgnoreCase))
                    {
                        if (fields.Key == null)
                        {
                            foreach (var field in fields)
                                oInformationGroup.Items.Add(CreateFieldToggle(field, field.Label));
                            continue;
                        }
                        var tab = new RibbonTab { Header = fields.Key };
                        tab.Loaded += (sender, args) => AppTheme.StyleRibbon(tab);
                        foreach (var field in fields) tab.Items.Add(CreateFieldGroup(field));
                        customTabs.Add(tab);
                        oRibbon.Items.Add(tab);
                        if (string.Equals(fields.Key, selected, StringComparison.OrdinalIgnoreCase))
                            tab.IsSelected = true;
                    }
            }

            // A saved view may refer to a field that has since been disabled or removed.
            foreach (var key in customFilters.Keys.Where(key => !fieldPickers.ContainsKey(key)).ToArray())
                customFilters.Remove(key);
            if (rules == null) return;
            foreach (var user in users) user.FieldVisibility = fieldVisibility;
            foreach (var picker in fieldPickers)
            {
                customFilters.TryGetValue(picker.Key, out string selected);
                var values = users.SelectMany(user => user.FieldValues(picker.Key).DefaultIfEmpty(""));
                SetFilterChoices(picker.Value, values, selected);
            }
        }

        private RibbonCheckBox CreateFieldToggle(CustomRibbons.Field field, string label)
        {
            var toggle = new RibbonCheckBox { Label = label, Tag = field, IsChecked = field.IsChecked(fieldVisibility),
                Style = (Style)FindResource("InformationToggle") };
            toggle.SetResourceReference(RibbonControlService.SmallImageSourceProperty, "DetailsIcon");
            AutomationProperties.SetName(toggle, "Show " + field.Label);
            toggle.Loaded += (sender, args) => AppTheme.StyleRibbon(toggle);
            fieldToggles.Add(toggle);
            return toggle;
        }

        private RibbonGroup CreateFieldGroup(CustomRibbons.Field field)
        {
            var group = new RibbonGroup
            {
                Header = field.Label, Tag = field, LargeImageSource = (ImageSource)FindResource("DetailsIcon"),
                GroupSizeDefinitions = (RibbonGroupSizeDefinitionBaseCollection)FindResource("ThreeRowGroup")
            };
            TrackRibbonGroup(group);
            if (field.Display != "none")
                group.Items.Add(CreateFieldToggle(field, field.Display == "badge" ? "Show Badge" : "Show Label"));
            if (field.Filter)
            {
                var picker = new ComboBox { Width = 150, MaxDropDownHeight = 300, IsEditable = false,
                    DisplayMemberPath = "Value" };
                AutomationProperties.SetName(picker, field.Label + " Filter");
                picker.SelectionChanged += Filter_Changed;
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new Label { Content = "Filter", Target = picker });
                row.Children.Add(picker);
                group.Items.Add(row);
                fieldPickers.Add(field.Key, picker);
            }
            return group;
        }

        private void UpdateCustomFieldVisibility(bool details)
        {
            foreach (var tab in customTabs)
            {
                bool visible = false;
                foreach (RibbonGroup group in tab.Items)
                {
                    var field = (CustomRibbons.Field)group.Tag;
                    if (field.Display != "none")
                        ((RibbonCheckBox)group.Items[0]).Visibility =
                            details ? Visibility.Visible : Visibility.Collapsed;
                    group.Visibility = details || field.Filter ? Visibility.Visible : Visibility.Collapsed;
                    visible |= group.Visibility == Visibility.Visible;
                }
                tab.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void UpdateViewCommands()
        {
            if (oViewTab == null) return;
            oViewTab.Visibility = Document == null ? Visibility.Collapsed : Visibility.Visible;
            string selected = (oSavedViews.SelectedItem as OrganizationView)?.Name;
            oSavedViews.ItemsSource = Document?.SavedViews.OrderBy(view => view.Name,
                StringComparer.CurrentCultureIgnoreCase).ToArray();
            oSavedViews.SelectedItem = Document?.SavedViews.FirstOrDefault(view => view.Name == selected);
            UpdateViewSelection();
        }

        // A null key selects all rows. An empty key selects rows without a value for this field.
        private static string SelectedFilter(ComboBox picker) =>
            picker.SelectedItem is KeyValuePair<string, string> choice ? choice.Key : null;

        private void Filter_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (configuringViews || oActiveOrgLevel == null || bBusy) return;
            var previous = IsPersonView(SelectedLayout) ? CaptureView() : null;
            filterCompany = SelectedFilter(oFilterCompany);
            filterSite = SelectedFilter(oFilterSite);
            filterOccupancy = Math.Max(AllPositions, oFilterOccupancy.SelectedIndex);
            foreach (var picker in fieldPickers)
            {
                string value = SelectedFilter(picker.Value);
                if (value == null) customFilters.Remove(picker.Key);
                else customFilters[picker.Key] = value;
            }
            UpdateSearch();
            GenerateLayout();
            RecordFocusChange(previous);
            int count = Members(oActiveOrgLevel).Count(MatchesFilter);
            oStatusText.Text = count.ToString("N0") + " matching positions. Containers remain visible for context.";
        }

        private void ClearFilters_Click(object sender, RoutedEventArgs e)
        {
            if (oActiveOrgLevel == null || bBusy) return;
            var previous = IsPersonView(SelectedLayout) ? CaptureView() : null;
            ResetFilters();
            ConfigureFilters(focusPath[0], reset: false);
            UpdateSearch();
            GenerateLayout();
            RecordFocusChange(previous);
            oStatusText.Text = "Filters cleared.";
        }

        private void DottedLines_Changed(object sender, RoutedEventArgs e)
        {
            if (!configuringViews && IsInitialized && !bBusy)
                GenerateLayout(fit: false, dottedLinesOnly: true);
        }

        private void ViewSelection_Changed(object sender, SelectionChangedEventArgs e) => UpdateViewSelection();

        private void UpdateViewSelection()
        {
            if (oApplyView == null) return;
            var view = oSavedViews.SelectedItem as OrganizationView;
            oApplyView.IsEnabled = oDeleteView.IsEnabled = view != null;
            if (view != null) oViewName.Text = view.Name;
        }

        private OrganizationView CaptureView(string name = "")
        {
            if (Document == null) return null;
            oCanvas.UpdateLayout();
            Rect bounds = VisualTreeHelper.GetDescendantBounds(oCanvas);
            double zoom = oSlider.Value;
            return new OrganizationView
            {
                Name = name, Layout = SelectedLayout.ToString(),
                FocusedPositionId = focusedPositionId,
                FocusPath = focusPath.Select(level => level.DocumentId).ToList(),
                CollapsedDepartments = OrgLevelConstruction.Levels(focusPath.First()).Where(level => level.IsCollapsed)
                    .Select(level => level.DocumentId).ToList(),
                VisibleLevels = visibleLevels, Company = filterCompany, Site = filterSite, Occupancy = filterOccupancy,
                AttributeFilters = customFilters.Count == 0 ? null : new Dictionary<string, string>(customFilters),
                ShowDottedLines = oShowDottedLines.IsChecked == true, Zoom = zoom,
                // Anchor to chart content and ignore rounding noise from restoring the viewport at fractional zoom.
                HorizontalOffset = Math.Round(oScrollViewer.HorizontalOffset / zoom - bounds.Left, 6),
                VerticalOffset = Math.Round(oScrollViewer.VerticalOffset / zoom - bounds.Top, 6)
            };
        }

        internal Task<bool> SaveViewAsync(string name)
        {
            name = (name ?? "").Trim();
            if (bBusy || Document == null || name.Length == 0 || name.Length > OrganizationView.MaximumNameLength)
            {
                oStatusText.Text = $"Enter a view name of 1–{OrganizationView.MaximumNameLength} characters.";
                return Task.FromResult(false);
            }
            var view = CaptureView(name);
            return EditDocumentAsync(candidate =>
            {
                int index = candidate.SavedViews.FindIndex(item =>
                    string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
                if (index < 0) candidate.SavedViews.Add(view);
                else candidate.SavedViews[index] = view;
                return true;
            }, "Saving view...", "View saved in the project. Save the project to keep it.");
        }

        private async void SaveView_Click(object sender, RoutedEventArgs e)
        {
            string name = oViewName.Text.Trim();
            if (await SaveViewAsync(name))
                oSavedViews.SelectedItem = Document.SavedViews.First(view => view.Name == name);
        }

        private async void DeleteView_Click(object sender, RoutedEventArgs e)
        {
            if (!(oSavedViews.SelectedItem is OrganizationView selected)) return;
            await EditDocumentAsync(candidate => candidate.SavedViews.RemoveAll(view => view.Name == selected.Name) > 0,
                "Deleting view...", "View deleted. Use Undo to restore it.");
        }

        private void ApplyView_Click(object sender, RoutedEventArgs e)
        {
            if (oSavedViews.SelectedItem is OrganizationView view) ApplyView(view);
        }

        internal void ApplyView(OrganizationView view)
        {
            if (bBusy || Document == null || oActiveOrgLevel == null) return;
            var previous = CaptureView();
            RestoreView(view);
            RecordFocusChange(previous);
            oStatusText.Text = "View applied: " + view.Name;
        }

        private void RestoreView(OrganizationView view)
        {
            configuringViews = bHandlingLayoutToggle = true;
            try
            {
                var root = focusPath.First();
                SetCollapsedDepartments(root, new HashSet<Guid>(view.CollapsedDepartments));
                RestoreFocusPath(root, view.FocusPath.Where(id => id != Document.RootDepartmentId));
                filterCompany = view.Company;
                filterSite = view.Site;
                filterOccupancy = view.Occupancy;
                customFilters.Clear();
                if (view.AttributeFilters != null)
                    foreach (var filter in view.AttributeFilters) customFilters.Add(filter.Key, filter.Value);
                ConfigureFilters(root, false);
                oShowDottedLines.IsChecked = view.ShowDottedLines;
                focusedPositionId = view.FocusedPositionId;
                SelectLayout(view.Layout);

                // The first two choices represent manual expansion and all levels. Numbered depths follow them.
                if (view.VisibleLevels == int.MaxValue)
                    ConfigureLevels(OrgLevelConstruction.Levels(oActiveOrgLevel)
                        .Any(level => level.IsCollapsed) ? 0 : 1);
                else ConfigureLevels(view.VisibleLevels + 1);
                UpdateSearch();
                oSlider.Minimum = Math.Min(oSlider.Minimum, view.Zoom);
                oSlider.Value = view.Zoom;
                GenerateLayout(false);
                oScrollViewer.UpdateLayout();
                RestoreViewport(view.HorizontalOffset, view.VerticalOffset, view.Zoom);
                oBuildDepartment.SelectedValue = oActiveOrgLevel.DocumentId;
            }
            finally { configuringViews = bHandlingLayoutToggle = false; }
        }

        private void RestoreViewport(double horizontal, double vertical, double zoom)
        {
            fittedView = null;
            Rect bounds = VisualTreeHelper.GetDescendantBounds(oCanvas);
            oScrollViewer.ScrollToHorizontalOffset((bounds.Left + horizontal) * zoom);
            oScrollViewer.ScrollToVerticalOffset((bounds.Top + vertical) * zoom);
        }

        private bool HasDottedLines() => OrgLevelConstruction.Levels(oActiveOrgLevel)
            .Any(level => level.Positions.Any(user => user.SecondaryManagers.Length > 0));

        private void DrawDottedReportingLines(bool columns)
        {
            if (oShowDottedLines.IsChecked != true || !HasDottedLines()) return;
            oCanvas.UpdateLayout();
            var rows = Descendants<OrgIndividual>(oCanvas).ToArray();
            var placements = rows.ToLookup(row => row.UserStructSource);
            Point Right(OrgIndividual row) =>
                row.TranslatePoint(new Point(row.ActualWidth, row.ActualHeight / 2), oCanvas);
            foreach (var row in rows)
                foreach (var manager in row.UserStructSource.SecondaryManagers)
                {
                    Point start = Right(row);

                    // Keep the first visible placement at the shortest distance from this row.
                    OrgIndividual target = null;
                    Point finish = default;
                    double nearest = double.PositiveInfinity;
                    foreach (var other in placements[manager])
                    {
                        Point point = Right(other);
                        double distance = (point - start).LengthSquared;
                        if (distance >= nearest) continue;
                        nearest = distance;
                        target = other;
                        finish = point;
                    }
                    if (target == null) continue;
                    PointCollection points;
                    if (columns) points = ColumnReportingPath(row, target);
                    else
                    {
                        double x = Math.Max(start.X, finish.X) + 14;
                        points = new PointCollection { start, new Point(x, start.Y), new Point(x, finish.Y), finish };
                    }
                    var line = new Polyline
                    {
                        Points = points, StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 3, 3 },
                        IsHitTestVisible = false, Tag = "DottedReportingLine"
                    };
                    line.SetResourceReference(Shape.StrokeProperty, "ChartAccentBrush");
                    oCanvas.Children.Add(line);
                    Point end = points.Last();
                    double tail = end.X + (points[points.Count - 2].X < end.X ? -5 : 5);
                    var arrow = new Polyline
                    {
                        Points = new PointCollection { new Point(tail, end.Y - 3), end, new Point(tail, end.Y + 3) },
                        StrokeThickness = 1.5, IsHitTestVisible = false
                    };
                    arrow.SetResourceReference(Shape.StrokeProperty, "ChartAccentBrush");
                    oCanvas.Children.Add(arrow);
                }
        }
    }
}
