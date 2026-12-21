using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Ribbon;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Level = StaffMap.OrgLevelConstruction.OrgLevel;

namespace StaffMap
{
    public partial class MainWindow
    {
        private const string AutomaticLayout = "Automatic";
        private Guid? focusedPositionId;
        private bool configuringVisualization;

        private DepartmentColor FocusedColor => focusPath.Count < 2 ? default :
            new DepartmentColor(focusPath[0].oSubs.IndexOf(focusPath[1]), focusPath.Count - 1);

        private sealed class WeightedDepartment
        {
            internal Level Level;
            internal IEnumerable<Level> Path;
            internal DepartmentColor Color;
            internal readonly List<WeightedDepartment> Children = new List<WeightedDepartment>();
            internal int Total;
            internal bool IsDirect;
            internal string Caption => Level.Caption + (IsDirect ? " — This Level" : "") + "\n" + Total.ToString("N0");
        }

        private static OrgLayoutStyle InitialLayout(Level root)
        {
            // A three-tier organization needs horizontal space for departments and vertical space for their teams.
            if (root?.DepthBelow != 2 || root.oSubs.Count < 2) return OrgLayoutStyle.VerticalTree;
            const int columnTeams = 9, overviewTeams = 20, overviewPeople = 200;
            int teams = root.TeamCount;
            if (teams >= overviewTeams || OrgLevelConstruction.UniqueMembers(root)
                .Take(overviewPeople).Count() == overviewPeople)
                return OrgLayoutStyle.TeamOverview;
            return teams >= columnTeams ? OrgLayoutStyle.DepartmentColumns : OrgLayoutStyle.VerticalTree;
        }

        private void InitializeLayoutButtons()
        {
            // Use the same layout commands and glyphs at every ribbon size.
            var items = oLayoutStyleGroup.Items;
            var full = new RibbonGroupSizeDefinition();
            foreach (Control item in items)
            {
                full.ControlSizeDefinitions.Add(RibbonControlService.GetDefaultControlSizeDefinition(item));
                if (!(item is RibbonToggleButton button)) continue;
                if (button.SmallImageSource == null) button.SmallImageSource = button.LargeImageSource;
                button.Checked += Layout_Selected;
                button.Unchecked += Layout_Selected;
            }

            // Stack the large buttons, then hide one column of labels at a time. Keep Auto labeled.
            var sizes = new RibbonGroupSizeDefinitionBaseCollection { full };
            var small = new RibbonControlSizeDefinition { ImageSize = RibbonImageSize.Small, IsLabelVisible = true };
            var icon = new RibbonControlSizeDefinition { ImageSize = RibbonImageSize.Small, IsLabelVisible = false };
            for (int labels = items.Count; labels >= 0; labels -= 3)
            {
                var compact = new RibbonGroupSizeDefinition();
                for (int index = 0; index < items.Count; index++)
                    compact.ControlSizeDefinitions.Add(items[index] == oAutoLayout ?
                        full.ControlSizeDefinitions[index] : index < labels ? small : icon);
                sizes.Add(compact);
            }
            oLayoutStyleGroup.GroupSizeDefinitions = sizes;
        }

        private void SelectLayout(string name)
        {
            if (name == AutomaticLayout)
            {
                SelectedLayout = InitialLayout(focusPath.FirstOrDefault() ?? oActiveOrgLevel);
                name = SelectedLayout.ToString();
            }
            else
            {
                if (!Enum.IsDefined(typeof(OrgLayoutStyle), name ?? "")) name = nameof(OrgLayoutStyle.VerticalTree);
                SelectedLayout = (OrgLayoutStyle)Enum.Parse(typeof(OrgLayoutStyle), name);
            }

            // Keep exactly one layout selected without triggering a second layout change.
            bool previous = bHandlingLayoutToggle;
            bHandlingLayoutToggle = true;
            try
            {
                foreach (var button in oLayoutStyleGroup.Items.OfType<RibbonToggleButton>())
                    button.IsChecked = (string)button.Tag == name;
            }
            finally { bHandlingLayoutToggle = previous; }
        }

        private static bool IsPersonView(OrgLayoutStyle style) =>
            style == OrgLayoutStyle.PersonFocus || style == OrgLayoutStyle.RelationshipNetwork;

        private static bool IsPersonView(string name) =>
            Enum.TryParse(name, out OrgLayoutStyle style) && IsPersonView(style);

        private static bool IsOrthogonalTree(OrgLayoutStyle style) =>
            style == OrgLayoutStyle.VerticalTree || style == OrgLayoutStyle.HorizontalTree ||
            style == OrgLayoutStyle.PairedLeafTree;

        private static bool IsDepartmentSummary(OrgLayoutStyle style) =>
            style == OrgLayoutStyle.Treemap || style == OrgLayoutStyle.Sunburst ||
            style == OrgLayoutStyle.Matrix || style == OrgLayoutStyle.RadialTree;

        private bool ShowingOverview => SelectedLayout == OrgLayoutStyle.TeamOverview &&
            focusPath.Count == 1 && oActiveOrgLevel.oSubs.Count > 0;

        private void ConfigureVisualization(OrgLayoutStyle style)
        {
            bool people = IsPersonView(style);
            oPersonTools.Visibility = people ? Visibility.Visible : Visibility.Collapsed;
            oHierarchyTools.Visibility = people || style == OrgLayoutStyle.Matrix ?
                Visibility.Collapsed : Visibility.Visible;
            bool details = style != OrgLayoutStyle.Outline && !IsDepartmentSummary(style);
            oTreeSpacingRow.Visibility = IsOrthogonalTree(style) ? Visibility.Visible : Visibility.Collapsed;
            UpdateCustomFieldVisibility(details);
            oInformationGroup.Visibility = details ? Visibility.Visible : Visibility.Collapsed;
            oShowDottedLines.Visibility = details && !ShowingOverview && style != OrgLayoutStyle.PersonFocus ?
                Visibility.Visible : Visibility.Collapsed;

            // Clear the picker outside person views while retaining the last focused position.
            configuringVisualization = true;
            try
            {
                var users = people ? Members(oActiveOrgLevel).Where(MatchesFilter)
                    .OrderBy(user => user.NameText, StringComparer.CurrentCultureIgnoreCase).ToArray() :
                    Array.Empty<UserStruct>();
                var selected = users.Length == 0 ? null :
                    users.FirstOrDefault(user => user.PositionId == focusedPositionId) ??
                    users.FirstOrDefault(user => user.Manager == null) ?? users[0];
                oFocusPerson.ItemsSource = users;
                oFocusPerson.SelectedItem = selected;
                if (people) focusedPositionId = selected?.PositionId;
            }
            finally { configuringVisualization = false; }
        }

        private void FocusPerson_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!configuringVisualization && oFocusPerson.SelectedItem is UserStruct user)
                FocusVisualizationPerson(user);
        }

        private void FocusVisualizationPerson(UserStruct user)
        {
            if (bBusy) return;
            var previous = CaptureView();
            focusedPositionId = user.PositionId;
            if (!IsPersonView(SelectedLayout)) SelectLayout(nameof(OrgLayoutStyle.PersonFocus));
            GenerateLayout();
            RecordFocusChange(previous);
        }

        private TextBlock VisualizationText(string text, bool heading = false, bool group = false)
        {
            return new TextBlock
            {
                Text = text, Margin = new Thickness(4, 4, 4, 8),
                TextWrapping = group ? TextWrapping.Wrap : TextWrapping.NoWrap,
                MaxWidth = group ? 320 : double.PositiveInfinity,
                FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal,
                FontSize = FontSize + (heading ? 2 : 0)
            };
        }

        private Button DepartmentButton(Level level, string text, IEnumerable<Level> path, DepartmentColor color,
            FrameworkElement content = null)
        {
            var button = new Button
            {
                Content = content ?? VisualizationText(text, group: true), Tag = level, ToolTip = text,
                CommandParameter = color,
                HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(4)
            };
            color.Apply(button);
            AutomationProperties.SetName(button, text);
            button.Click += (sender, args) => { if (!bBusy && level != oActiveOrgLevel) ShowFocusedDepartment(path); };
            return button;
        }

        private double PersonColumnWidth => Math.Max(240, FontSize * 18);

        private Border PersonCard(UserStruct user, bool selected = false)
        {
            var content = new StackPanel();
            var person = new OrgIndividual(user);
            person.UseCardLayout();
            content.Children.Add(person);
            var focus = new Button
            {
                IsEnabled = !selected, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(4, 8, 4, 0)
            };
            if (selected) focus.Content = "Selected Person";
            else
            {
                focus.Style = (Style)FindResource("FocusButton");
                string action = "Focus On " + user.NameText;
                focus.ToolTip = action;
                AutomationProperties.SetName(focus, action);
                focus.Click += (sender, args) => FocusVisualizationPerson(user);
            }
            content.Children.Add(focus);
            var card = new Border
            {
                Child = content, Padding = new Thickness(10),
                BorderThickness = new Thickness(selected ? 2 : 1), CornerRadius = new CornerRadius(6), Tag = user
            };
            card.SetResourceReference(Border.BackgroundProperty, "ChartSurfaceBrush");
            card.SetResourceReference(Border.BorderBrushProperty, selected ? "ChartAccentBrush" : "ChartBorderBrush");
            AutomationProperties.SetName(card, user.NameText);
            return card;
        }

        private void RenderVisualization(OrgLayoutStyle style)
        {
            var panel = new StackPanel();
            oCanvas.Children.Add(panel);
            RenderVisualizationContent(panel, style);

            // Wrap the organization name to the width of the chart below it.
            string layoutName = style.ToString();
            string title = oLayoutStyleGroup.Items.OfType<RibbonToggleButton>()
                .Single(button => (string)button.Tag == layoutName).ToolTipTitle;
            var heading = VisualizationText(title + " — " + oActiveOrgLevel.Caption, true, group: true);
            heading.HorizontalAlignment = HorizontalAlignment.Left;
            heading.MaxWidth = Math.Max(heading.MaxWidth, GetChartBounds().Right - heading.Margin.Left);
            panel.Children.Insert(0, heading);
        }

        private void RenderVisualizationContent(StackPanel panel, OrgLayoutStyle style)
        {
            if (IsPersonView(style))
            {
                if (!(oFocusPerson.SelectedItem is UserStruct selected))
                {
                    panel.Children.Add(VisualizationText("No Positions Match The Current Filters"));
                    return;
                }
                var users = (UserStruct[])oFocusPerson.ItemsSource;
                if (style == OrgLayoutStyle.PersonFocus) panel.Children.Add(RenderPersonFocus(selected, users));
                else RenderRelationshipNetwork(panel, selected, users);
                return;
            }
            if (style == OrgLayoutStyle.Outline)
            {
                panel.Children.Add(RenderOutline());
                return;
            }

            string metric = filterOccupancy == VacantPositions ? "vacancies" : "people";
            if (style == OrgLayoutStyle.Matrix)
            {
                var description = VisualizationText("Unique " + metric +
                    " by site, including nested containers. Shared memberships can appear in several rows. " +
                    "Blank cells count as zero. Select a count to browse.");
                description.TextWrapping = TextWrapping.Wrap;
                panel.Children.Add(RenderMatrix());
                description.MaxWidth = Math.Max(480, GetChartBounds().Width);
                panel.Children.Insert(0, description);
            }
            else
            {
                var root = BuildWeightedDepartments();
                panel.Children.Add(VisualizationText(root.Total.ToString("N0") + " unique " + metric +
                    ". Shared memberships are counted in their first container. Select a container to focus."));
                if (root.Total == 0)
                    panel.Children.Add(VisualizationText("No " + metric + " match the current filters."));
                else panel.Children.Add(style == OrgLayoutStyle.Treemap ? RenderTreemap(root) : RenderSunburst(root));
            }
        }

        private FrameworkElement RenderPersonFocus(UserStruct selected, UserStruct[] users)
        {
            const double sideMargin = 8;
            const int columns = 3;
            var grid = new Grid();
            for (int index = 0; index < columns; index++)
                grid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = GridLength.Auto, MinWidth = PersonColumnWidth + 2 * sideMargin
                });

            // Share each column's width across the manager, peers and rows of direct reports.
            void Place(FrameworkElement element, int row, int column)
            {
                while (grid.RowDefinitions.Count <= row)
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(element, row);
                Grid.SetColumn(element, column);
                grid.Children.Add(element);
            }
            Border Card(UserStruct user)
            {
                var card = PersonCard(user, user == selected);
                card.HorizontalAlignment = HorizontalAlignment.Left;
                card.VerticalAlignment = VerticalAlignment.Top;
                card.Margin = new Thickness(sideMargin, 0, sideMargin, 12);
                return card;
            }
            void AddSection(string title, IEnumerable<UserStruct> people, int row, int column)
            {
                var section = new StackPanel();
                section.Children.Add(VisualizationText(title, true));
                foreach (var user in people) section.Children.Add(Card(user));
                if (section.Children.Count == 1) section.Children.Add(VisualizationText("None In This View"));
                Place(section, row, column);
            }

            // Only actual primary reporting relationships establish managers, peers, and direct reports.
            var manager = selected.Manager;
            var peers = manager == null ? Array.Empty<UserStruct>() :
                users.Where(user => user != selected && user.Manager == manager).ToArray();
            int leftCount = (peers.Length + 1) / 2;
            AddSection("Manager", users.Where(user => user == manager), 0, 1);
            AddSection("Selected Person", new[] { selected }, 1, 1);
            AddSection("Peers", peers.Take(leftCount), 1, 0);
            if (leftCount < peers.Length) AddSection("Peers", peers.Skip(leftCount), 1, 2);
            Place(VisualizationText("Direct Reports", true), 2, 0);
            int report = 0;
            foreach (var user in users.Where(user => user.Manager == selected))
            {
                Place(Card(user), 3 + report / columns, report % columns);
                report++;
            }
            if (report == 0) Place(VisualizationText("None In This View"), 3, 0);
            return grid;
        }

        private void RenderRelationshipNetwork(Panel panel, UserStruct selected, UserStruct[] users)
        {
            bool secondary = oShowDottedLines.IsChecked == true;
            var neighbors = users.Where(user => user != selected &&
                (user.Manager == selected || selected.Manager == user || secondary &&
                    (user.SecondaryManagers.Contains(selected) || selected.SecondaryManagers.Contains(user))))
                .ToArray();
            var cards = neighbors.Append(selected).ToDictionary(user => user,
                user => PersonCard(user, user == selected));

            // Measure cards in the chart so connectors use the displayed font, text size and layout rounding.
            var legend = VisualizationText("Arrows point to managers. Solid lines show primary reporting. " +
                "Dashed lines show secondary reporting.");
            var canvas = new Canvas();
            panel.Children.Add(legend);
            panel.Children.Add(canvas);
            foreach (var card in cards.Values) canvas.Children.Add(card);
            canvas.UpdateLayout();
            canvas.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

            // Keep primary relationships vertical. Reserve a clear lane beside each stack of dotted-line cards.
            const double gap = 40, inset = 14;
            var bounds = Rect.Empty;
            var ports = new Dictionary<UserStruct, (Point Edge, double Lane)>();
            Rect Place(UserStruct user, double x, double y)
            {
                var card = cards[user];
                var box = new Rect(new Point(x, y), card.DesiredSize);
                Canvas.SetLeft(card, x);
                Canvas.SetTop(card, y);
                bounds.Union(box);
                return box;
            }
            Size size = cards[selected].DesiredSize;
            var focus = Place(selected, -size.Width / 2, -size.Height / 2);
            var managerBox = Rect.Empty;
            if (selected.Manager != null && cards.TryGetValue(selected.Manager, out var managerCard))
            {
                Size above = managerCard.DesiredSize;
                managerBox = Place(selected.Manager, -above.Width / 2, focus.Top - gap - above.Height);
            }
            double lane = bounds.Width / 2 + gap / 2;
            if (!managerBox.IsEmpty)
                ports[selected.Manager] = (new Point(managerBox.Right, managerBox.Top + managerBox.Height / 2), lane);

            void PlaceSide(UserStruct[] people, bool left)
            {
                double y = -(people.Sum(user => cards[user].DesiredSize.Height) + (people.Length - 1) * inset) / 2;
                double edge = (left ? -1 : 1) * (lane + gap / 2);
                foreach (var user in people)
                {
                    var box = Place(user, left ? edge - cards[user].DesiredSize.Width : edge, y);
                    ports[user] = (new Point(edge, y + box.Height / 2), left ? -lane : lane);
                    y = box.Bottom + inset;
                }
            }
            if (secondary)
            {
                PlaceSide(neighbors.Where(user => selected.SecondaryManagers.Contains(user)).ToArray(), true);
                PlaceSide(neighbors.Where(user => user.SecondaryManagers.Contains(selected)).ToArray(), false);
            }

            // Balance larger teams across columns, using each column's own widest card.
            double junction = bounds.Bottom + gap / 2;
            var reports = neighbors.Where(user => user.Manager == selected).ToArray();
            if (reports.Length > 0)
            {
                double aspect = oScrollViewer.ViewportHeight > 0 && oScrollViewer.ViewportWidth > 0 ?
                    oScrollViewer.ViewportWidth / oScrollViewer.ViewportHeight : 2;
                double width = reports.Average(user => cards[user].DesiredSize.Width) + gap;
                double height = reports.Average(user => cards[user].DesiredSize.Height) + inset;
                double best = double.PositiveInfinity;
                int rows = 1;
                for (int count = 1; count <= reports.Length; count++)
                {
                    // Estimate the fit including the manager, title and legend above the reports.
                    double required = bounds.Height + gap + 6 * FontSize + count * height - inset;
                    if (required >= best) break;
                    double span = Math.Ceiling((double)reports.Length / count) * width - gap;
                    double extent = Math.Max(required, Math.Max(bounds.Width, span) / aspect);
                    if (extent >= best) continue;
                    rows = count;
                    best = extent;
                }
                int columns = (reports.Length + rows - 1) / rows;
                var widths = new double[columns];
                for (int i = 0; i < reports.Length; i++)
                    widths[i % columns] = Math.Max(widths[i % columns], cards[reports[i]].DesiredSize.Width);
                double left = -(widths.Sum() + (columns - 1) * gap) / 2;
                double x = left, y = junction + gap / 2;
                for (int i = 0; i < reports.Length; i++)
                {
                    var user = reports[i];
                    var box = Place(user, x, y);
                    double center = x + box.Width / 2;
                    ports[user] = rows == 1 ? (new Point(center, y), center) :
                        (new Point(x, y + box.Height / 2), x - gap / 2);
                    x += widths[i % columns] + gap;
                    if ((i + 1) % columns != 0) continue;
                    x = left;
                    y = bounds.Bottom + inset;
                }
            }

            PointCollection Route(UserStruct report, UserStruct manager)
            {
                var points = new PointCollection();
                void Add(double x, double y)
                {
                    var point = new Point(x, y);
                    if (points.Count == 0 || points[points.Count - 1] != point) points.Add(point);
                    bounds.Union(point);
                }
                if (report == selected && manager == selected.Manager)
                {
                    Add(0, focus.Top);
                    Add(0, managerBox.Bottom);
                    return points;
                }

                // Offset links between neighbors so they cannot cover the selected person's dashed connections.
                bool crossLink = report != selected && manager != selected;
                (Point Edge, double Lane) Port(UserStruct user, UserStruct other)
                {
                    if (crossLink)
                    {
                        var (edge, track) = ports[user];
                        if (edge.X == track) return (new Point(edge.X + 8, edge.Y), track + 8);
                        return (new Point(edge.X, edge.Y - 8), track + (track < 0 ? -8 : 8));
                    }
                    if (user != selected) return ports[user];
                    if (other.Manager == selected) return (new Point(0, focus.Bottom), 0);
                    double side = ports[other].Lane;
                    return (new Point(side < 0 ? focus.Left : focus.Right, 0), side);
                }
                var from = Port(report, manager);
                var to = Port(manager, report);
                Add(from.Edge.X, from.Edge.Y);
                Add(from.Lane, from.Edge.Y);
                if (from.Lane != to.Lane)
                {
                    double y = crossLink ? junction + 8 : junction;
                    Add(from.Lane, y);
                    Add(to.Lane, y);
                }
                Add(to.Lane, to.Edge.Y);
                Add(to.Edge.X, to.Edge.Y);
                return points;
            }

            // Include links among neighbors in the bounds, including those routed outside the cards.
            var links = new List<(PointCollection Points, bool Dotted)>();
            foreach (var user in cards.Keys)
            {
                if (user.Manager != null && cards.ContainsKey(user.Manager))
                    links.Add((Route(user, user.Manager), false));
                if (!secondary) continue;
                foreach (var manager in user.SecondaryManagers)
                    if (cards.ContainsKey(manager)) links.Add((Route(user, manager), true));
            }

            // Translate cards and connector endpoints into the same tightly cropped canvas.
            bounds.Inflate(8, 8);
            canvas.Width = bounds.Width;
            canvas.Height = bounds.Height;
            legend.TextWrapping = TextWrapping.Wrap;
            legend.MaxWidth = Math.Max(canvas.Width, PersonColumnWidth * 2);
            foreach (var card in cards.Values)
            {
                Canvas.SetLeft(card, Canvas.GetLeft(card) - bounds.Left);
                Canvas.SetTop(card, Canvas.GetTop(card) - bounds.Top);
            }
            var offset = new Vector(bounds.Left, bounds.Top);
            var tips = new HashSet<Point>();
            foreach (var (points, dotted) in links)
            {
                for (int i = 0; i < points.Count; i++) points[i] -= offset;
                var line = new Polyline
                {
                    Points = points, StrokeThickness = 1.5, IsHitTestVisible = false,
                    Tag = dotted ? "DottedReportingLine" : "PrimaryReportingLine"
                };
                if (dotted) line.StrokeDashArray = new DoubleCollection { 4, 3 };
                string stroke = dotted ? "ChartAccentBrush" : "ChartSecondaryTextBrush";
                line.SetResourceReference(Shape.StrokeProperty, stroke);
                Panel.SetZIndex(line, dotted ? -1 : -2);
                canvas.Children.Add(line);
                Point end = points[points.Count - 1];
                if (tips.Add(end))
                    OrgLevelConstruction.AddArrowhead(canvas, end, points[points.Count - 2] - end, 9, stroke);
            }
        }

        private FrameworkElement RenderOutline()
        {
            bool showTitle = UserStruct.TitleVisible == Visibility.Visible;
            bool showAway = UserStruct.AwayDurationVisible == Visibility.Visible;
            var reports = Members(oActiveOrgLevel).Where(MatchesFilter).ToLookup(user => user.Manager);
            var totals = new Dictionary<UserStruct, int>();
            var focus = new MenuItem { Header = "Show Person Focus" };
            var personMenu = new ContextMenu { Items = { focus } };
            focus.Click += (sender, args) =>
            {
                if (personMenu.PlacementTarget is Button button && button.Tag is UserStruct user)
                    FocusVisualizationPerson(user);
            };
            int TotalReports(UserStruct user)
            {
                if (!totals.TryGetValue(user, out int count))
                {
                    count = reports[user].Sum(report => 1 + TotalReports(report));
                    totals.Add(user, count);
                }
                return count;
            }

            // The name column absorbs tree indentation while the other columns share their widest visible value.
            Grid Row(FrameworkElement name, string title, string site, string direct, string total, int depth,
                UserStruct user = null)
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = Math.Max(180, 360 - depth * 20) });
                row.Children.Add(name);
                void Cell(string group, double minimum, TextBlock label)
                {
                    Grid.SetColumn(label, row.ColumnDefinitions.Count);
                    row.ColumnDefinitions.Add(new ColumnDefinition
                    {
                        Width = GridLength.Auto, MinWidth = minimum, SharedSizeGroup = group
                    });
                    label.VerticalAlignment = VerticalAlignment.Center;
                    row.Children.Add(label);
                }
                if (showTitle) Cell("Title", 220, VisualizationText(title));
                Cell("Site", 160, VisualizationText(site));
                Cell("Direct", 90, VisualizationText(direct));
                Cell("Total", 90, VisualizationText(total));
                if (showAway)
                {
                    var duration = VisualizationText(depth < 0 ? "Away Duration" : "");
                    if (user != null) duration.SetBinding(TextBlock.TextProperty,
                        new Binding(nameof(UserStruct.AwayDurationText)) { Source = user });
                    Cell("Away", 190, duration);
                }
                return row;
            }
            TreeViewItem Department(Level level, int depth, IEnumerable<Level> path, DepartmentColor color)
            {
                var item = new TreeViewItem
                {
                    Header = Row(DepartmentButton(level, level.Caption, path, color), "Container", "",
                        CountedMembers(level, false).Count().ToString("N0"),
                        CountedMembers(level).Count().ToString("N0"), depth),
                    Tag = level, IsExpanded = !level.IsCollapsed && depth + 1 < visibleLevels,
                    Style = (Style)FindResource("OutlineTreeItem")
                };
                var direct = level.Positions.Where(MatchesFilter);
                if (item.IsExpanded)
                {
                    foreach (var user in direct)
                    {
                        var name = new Button
                        {
                            Content = VisualizationText(user.NameText), Tag = user, CommandParameter = level,
                            HorizontalContentAlignment = HorizontalAlignment.Left, ToolTip = "Show Person Focus"
                        };
                        if (user.IsVacant) name.Click += (sender, args) => FocusVisualizationPerson(user);
                        else
                        {
                            name.ToolTip = "View Contact Card";
                            name.Click += (sender, args) => ShowContactCard(name, user);
                            name.PreviewMouseDoubleClick += (sender, args) =>
                            {
                                if (args.ChangedButton != MouseButton.Left || user.InstantMessageAddress.Length == 0)
                                    return;
                                args.Handled = true;
                                OfficePresence.StartConversation(new[] { user });
                            };
                            name.ContextMenu = personMenu;
                        }
                        item.Items.Add(new TreeViewItem
                        {
                            Header = Row(name, user.TitleText, user.SiteText, reports[user].Count().ToString("N0"),
                                TotalReports(user).ToString("N0"), depth + 1, user),
                            FontStyle = user.PositionFontStyle,
                            Style = (Style)FindResource("OutlineTreeItem")
                        });
                    }
                    int index = 0;
                    foreach (var child in level.oSubs)
                        item.Items.Add(Department(child, depth + 1, path.Append(child), color.Child(index++)));
                }
                // Keep the expander available without building hidden rows.
                else if (level.oSubs.Count > 0 || direct.Any()) item.Items.Add("");
                RoutedEventHandler toggle = (sender, args) =>
                {
                    if (args.OriginalSource != item || bBusy) return;
                    SetCustomLevels();
                    level.IsCollapsed = !item.IsExpanded;
                    var scope = FocusManager.GetFocusScope(item);
                    bool focused = FocusManager.GetFocusedElement(scope) == item;
                    bool selected = item.IsSelected;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (bClosing || !oCanvas.IsAncestorOf(item)) return;
                        GenerateLayout(false);
                        if (!focused && !selected) return;

                        // Restore the same occurrence so arrow keys continue navigating the expanded branch.
                        var row = Descendants<TreeViewItem>(oCanvas).First();
                        foreach (var child in path)
                            row = row?.Items.OfType<TreeViewItem>().FirstOrDefault(entry => entry.Tag == child);
                        if (row == null) return;
                        row.IsSelected = selected;
                        if (focused) FocusManager.SetFocusedElement(scope, row);
                    }));
                };
                item.Expanded += toggle;
                item.Collapsed += toggle;
                return item;
            }
            var tree = new TreeView { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
            tree.SetResourceReference(Control.ForegroundProperty, "ChartTextBrush");
            ScrollViewer.SetHorizontalScrollBarVisibility(tree, ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(tree, ScrollBarVisibility.Disabled);
            tree.Items.Add(Department(oActiveOrgLevel, 0, Array.Empty<Level>(), FocusedColor));
            var panel = new StackPanel();
            Grid.SetIsSharedSizeScope(panel, true);
            panel.Children.Add(Row(VisualizationText("Container / Person", true),
                "Title", "Site", "This Level", "Total", -1));
            panel.Children.Add(tree);
            return panel;
        }

        private IEnumerable<UserStruct> CountedMembers(Level level, bool descendants = true) =>
            OrgLevelConstruction.UniqueMembers(level, descendants, filterOccupancy == VacantPositions)
                .Where(MatchesFilter);

        private FrameworkElement RenderMatrix()
        {
            var sites = CountedMembers(oActiveOrgLevel)
                .GroupBy(user => user.Site ?? "", StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase).ToArray();
            if (sites.Length == 0) return VisualizationText("No Positions Match The Current Filters");

            // Use one logarithmic scale for the visible sites to distinguish small groups in large charts.
            double scale = .42 / Math.Log(1.0 + sites.Max(group => group.Count()));
            var grid = new Grid();
            grid.SetResourceReference(Panel.BackgroundProperty, "ChartCanvasBrush");
            void Cell(FrameworkElement element, int row, int column)
            {
                Grid.SetRow(element, row);
                Grid.SetColumn(element, column);
                grid.Children.Add(element);
            }
            int Header(string label, double minimum)
            {
                int index = grid.ColumnDefinitions.Count;
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = minimum });
                var header = VisualizationText(label, true);
                header.TextAlignment = index == 0 ? TextAlignment.Left : TextAlignment.Center;
                header.Margin = new Thickness(1);
                header.Padding = new Thickness(10, 8, 10, 8);
                header.SetResourceReference(TextBlock.BackgroundProperty, "ChartRootBrush");
                header.SetResourceReference(TextBlock.ForegroundProperty, "ChartRootTextBrush");
                Cell(header, 0, index);
                return index;
            }

            // Use raw site values as keys even when several sites share a display label.
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Header("Container", 220);
            var columns = new Dictionary<string, (int Index, string Label)>(
                sites.Length, StringComparer.OrdinalIgnoreCase);
            foreach (var group in sites)
            {
                string site = group.Key;
                string label = DisplayNameRules.SingleLine(oActiveOrgLevel.TextRules?.Format("Site", site) ?? site);
                if (string.IsNullOrWhiteSpace(label)) label = "Not Specified";
                columns.Add(site, (Header(label, 108), label));
            }
            int totalColumn = Header("Total", 80);
            string unit = filterOccupancy == VacantPositions ? " Vacancies" : " People";
            var visited = new HashSet<Level>();
            void AddRow(Level level, IEnumerable<Level> path, DepartmentColor color, int depth)
            {
                if (!visited.Add(level)) return;
                int row = grid.RowDefinitions.Count;
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                // Guide the eye across empty sites without building a control for every blank cell.
                var divider = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom,
                    Opacity = .6, IsHitTestVisible = false };
                divider.SetResourceReference(Border.BackgroundProperty, "ChartDividerBorderBrush");
                Grid.SetColumnSpan(divider, totalColumn - 1);
                Cell(divider, row, 1);

                // Keep the label background aligned while indenting each level of the hierarchy.
                bool parent = level.oSubs.Count > 0;
                var name = DepartmentButton(level, level.Caption, path, color);
                name.Padding = new Thickness(6 + depth * 16, 2, 6, 2);
                name.Margin = new Thickness(1);
                if (parent) ((TextBlock)name.Content).FontWeight = FontWeights.SemiBold;
                Cell(name, row, 0);
                var users = level == oActiveOrgLevel ? sites :
                    CountedMembers(level).GroupBy(user => user.Site ?? "", StringComparer.OrdinalIgnoreCase);
                int total = 0;
                foreach (var group in users)
                {
                    string site = group.Key;
                    var column = columns[site];
                    int count = group.Count();
                    total += count;
                    string text = count.ToString("N0");
                    var cell = new Grid { Margin = new Thickness(1) };
                    var fill = new Border { Opacity = .06 + Math.Log(1.0 + count) * scale };
                    fill.SetResourceReference(Border.BackgroundProperty, "ChartAccentBrush");
                    cell.Children.Add(fill);
                    var button = new Button
                    {
                        Content = text, Background = Brushes.Transparent,
                        FontWeight = parent ? FontWeights.SemiBold : FontWeights.Normal,
                        BorderThickness = new Thickness(0), Padding = new Thickness(8),
                        ToolTip = level.Caption + " · " + column.Label + Environment.NewLine + "Show in Outline"
                    };
                    AutomationProperties.SetName(button, level.Caption + ", " + column.Label + ": " + text + unit);
                    button.Click += (sender, args) =>
                    {
                        if (bBusy) return;
                        var previous = CaptureView();
                        filterSite = site;
                        if (filterOccupancy == AllPositions) filterOccupancy = FilledPositions;
                        ConfigureFilters(focusPath.First(), false);
                        SelectLayout(nameof(OrgLayoutStyle.Outline));
                        foreach (var child in OrgLevelConstruction.Levels(level)) child.IsCollapsed = false;
                        ShowFocusedDepartment(path, previous);
                    };
                    cell.Children.Add(button);
                    Cell(cell, row, column.Index);
                }

                // Separate totals from the heat scale so only site counts are compared by color.
                var sum = VisualizationText(total.ToString("N0"), parent);
                sum.Padding = new Thickness(4, 8, 4, 8);
                sum.Margin = new Thickness(1);
                sum.TextAlignment = TextAlignment.Center;
                sum.SetResourceReference(TextBlock.BackgroundProperty, color.Fill);
                sum.SetResourceReference(TextBlock.ForegroundProperty, color.Text);
                Cell(sum, row, totalColumn);
                int index = 0;
                foreach (var child in level.oSubs) AddRow(child, path.Append(child), color.Child(index++), depth + 1);
            }
            AddRow(oActiveOrgLevel, Array.Empty<Level>(), FocusedColor, 0);
            MatrixHeaders.Attach(grid, oScrollViewer);
            return grid;
        }

        // Keep pinned labels outside the chart so panning cannot change the exported or printed matrix.
        internal sealed class MatrixHeaders : Adorner
        {
            private readonly Grid matrix;
            private double left, top, width, height;
            private Button pressed;

            private MatrixHeaders(Grid grid) : base(grid) => matrix = grid;

            internal static void Attach(Grid grid, ScrollViewer viewer)
            {
                var headers = new MatrixHeaders(grid);
                AdornerLayer layer = null;
                void Redraw(object sender, ScrollChangedEventArgs args) => headers.InvalidateVisual();
                grid.Loaded += (sender, args) =>
                {
                    layer = AdornerLayer.GetAdornerLayer(grid);
                    layer?.Add(headers);
                    viewer.ScrollChanged += Redraw;
                };
                grid.Unloaded += (sender, args) =>
                {
                    viewer.ScrollChanged -= Redraw;
                    layer?.Remove(headers);
                };
            }

            protected override void OnRender(DrawingContext context)
            {
                var viewport = Ancestor<ScrollContentPresenter>(matrix);
                if (viewport == null) return;
                Point start = viewport.TranslatePoint(new Point(), matrix);
                Point end = viewport.TranslatePoint(new Point(viewport.ActualWidth, viewport.ActualHeight), matrix);
                width = matrix.ColumnDefinitions[0].ActualWidth;
                height = matrix.RowDefinitions[0].ActualHeight;

                // At extreme zoom, let a label scroll away before it can obscure most of the viewport.
                double Pin(double offset, double size, double extent, double available) =>
                    size > available * .6 ? 0 : Math.Max(0, Math.Min(offset, extent - size));
                left = Pin(start.X, width, matrix.ActualWidth, end.X - start.X);
                top = Pin(start.Y, height, matrix.ActualHeight, end.Y - start.Y);
                void Copy(double x, double y, double w, double h)
                {
                    var brush = new VisualBrush(matrix)
                    {
                        Viewbox = new Rect(0, 0, w / matrix.ActualWidth, h / matrix.ActualHeight),
                        AutoLayoutContent = false
                    };
                    context.DrawRectangle(brush, null, new Rect(x, y, w, h));
                }
                if (left > 0) Copy(left, 0, width, matrix.ActualHeight);
                if (top > 0) Copy(0, top, matrix.ActualWidth, height);
                if (left > 0 && top > 0) Copy(left, top, width, height);
            }

            // Map a click on the pinned column back to the original department button.
            internal Button DepartmentAt(Point point)
            {
                if (left == 0 || point.X < left || point.X >= left + width || point.Y < top + height) return null;
                point.X -= left;
                return Ancestor<Button>(matrix.InputHitTest(point) as DependencyObject);
            }

            protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
            {
                pressed = DepartmentAt(e.GetPosition(this));
                if (pressed != null) e.Handled = CaptureMouse();
            }

            protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
            {
                if (!IsMouseCaptured) return;
                ReleaseMouseCapture();
                if (pressed != null && pressed == DepartmentAt(e.GetPosition(this)))
                    pressed.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, pressed));
                pressed = null;
                e.Handled = true;
            }
        }

        private WeightedDepartment BuildWeightedDepartments()
        {
            var departments = new HashSet<Level>();
            var people = new HashSet<UserStruct>();
            // Count shared departments and positions only on their first path through the hierarchy.
            WeightedDepartment Visit(Level level, IEnumerable<Level> path, DepartmentColor color)
            {
                if (!departments.Add(level)) return null;
                int direct = level.Positions.Count(user => MatchesFilter(user) &&
                    (filterOccupancy == VacantPositions || !user.IsVacant) && people.Add(user));
                var node = new WeightedDepartment { Level = level, Path = path, Total = direct, Color = color };
                int index = 0;
                foreach (var child in level.oSubs)
                {
                    var next = Visit(child, path.Append(child), color.Child(index++));
                    if (next == null || next.Total == 0) continue;
                    node.Children.Add(next);
                    node.Total += next.Total;
                }

                // Direct positions need a separate region only when there are also children to draw.
                if (direct > 0 && node.Children.Count > 0)
                    node.Children.Add(new WeightedDepartment
                        { Level = level, Path = path, Total = direct, IsDirect = true, Color = color });
                return node;
            }
            return Visit(oActiveOrgLevel, Array.Empty<Level>(), FocusedColor);
        }

        private FrameworkElement RenderTreemap(WeightedDepartment root)
        {
            var canvas = new Canvas { Width = 1100, Height = 700 };
            void Draw(WeightedDepartment node, Rect bounds, int depth)
            {
                if (bounds.Width <= 2 || bounds.Height <= 2) return;
                var tile = DepartmentButton(node.Level, node.Caption, node.Path, node.Color);
                tile.Width = bounds.Width;
                tile.Height = bounds.Height;
                tile.ClipToBounds = true;
                tile.VerticalContentAlignment = VerticalAlignment.Top;
                var label = (TextBlock)tile.Content;
                label.MaxWidth = Math.Max(0, bounds.Width - 16);
                label.TextWrapping = TextWrapping.NoWrap;
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                Canvas.SetLeft(tile, bounds.X);
                Canvas.SetTop(tile, bounds.Y);
                canvas.Children.Add(tile);
                double header = FontSize * 3 + 14;
                var children = node.Children;
                if (children.Count == 0 || node.Level.IsCollapsed || depth + 1 >= visibleLevels ||
                    bounds.Width < 100 || bounds.Height < header + 40) return;
                var space = new Rect(bounds.X + 4, bounds.Y + header, bounds.Width - 8, bounds.Height - header - 4);
                void Split(int start, int end, int total, Rect area)
                {
                    if (start + 1 == end)
                    {
                        Draw(children[start], area, depth + 1);
                        return;
                    }
                    int middle = start + 1, subtotal = children[start].Total;
                    while (middle < end - 1 && subtotal < total / 2.0) subtotal += children[middle++].Total;
                    double fraction = (double)subtotal / total;
                    bool horizontal = area.Width >= area.Height;
                    double cut = (horizontal ? area.Width : area.Height) * fraction;
                    Split(start, middle, subtotal, new Rect(area.X, area.Y,
                        horizontal ? cut : area.Width, horizontal ? area.Height : cut));
                    Split(middle, end, total - subtotal, new Rect(horizontal ? area.X + cut : area.X,
                        horizontal ? area.Y : area.Y + cut, horizontal ? area.Width - cut : area.Width,
                        horizontal ? area.Height : area.Height - cut));
                }
                Split(0, children.Count, node.Total, space);
            }
            Draw(root, new Rect(0, 0, canvas.Width, canvas.Height), 0);
            return canvas;
        }

        private FrameworkElement RenderSunburst(WeightedDepartment root)
        {
            const double ring = 110, labelWidth = 100;
            int depth = 0;
            void Measure(WeightedDepartment node, int level)
            {
                depth = Math.Max(depth, level);
                if (node.Level.IsCollapsed || level + 1 >= visibleLevels) return;
                foreach (var child in node.Children) Measure(child, level + 1);
            }
            Measure(root, 0);
            double center = (depth + 1) * ring + 12;
            var canvas = new Canvas { Width = center * 2, Height = center * 2 };
            Point Polar(double radius, double angle) => new Point(center + radius * Math.Cos(angle),
                center + radius * Math.Sin(angle));
            void Draw(WeightedDepartment node, double start, double sweep, int level)
            {
                double inner = level * ring, outer = inner + ring - 2;
                Geometry geometry;
                if (sweep >= Math.PI * 2 - .00001)
                    geometry = new CombinedGeometry(GeometryCombineMode.Exclude,
                        new EllipseGeometry(new Point(center, center), outer, outer),
                        new EllipseGeometry(new Point(center, center), inner, inner));
                else
                {
                    // Trace the outer arc clockwise, then return along the inner arc.
                    Point innerStart = Polar(inner, start);
                    double end = start + sweep;
                    bool largeArc = sweep > Math.PI;
                    var wedge = new StreamGeometry();
                    using (var context = wedge.Open())
                    {
                        context.BeginFigure(innerStart, true, true);
                        context.LineTo(Polar(outer, start), true, false);
                        context.ArcTo(Polar(outer, end), new Size(outer, outer), 0, largeArc,
                            SweepDirection.Clockwise, true, false);
                        context.LineTo(Polar(inner, end), true, false);
                        context.ArcTo(innerStart, new Size(inner, inner), 0, largeArc,
                            SweepDirection.Counterclockwise, true, false);
                    }
                    geometry = wedge;
                }
                geometry.Freeze();
                string title = node.Caption;
                var content = new Canvas { Width = canvas.Width, Height = canvas.Height };
                var shape = new Path { Data = geometry, StrokeThickness = 1 };
                var button = DepartmentButton(node.Level, title, node.Path, node.Color, content);
                button.Clip = geometry;
                button.Style = (Style)FindResource("ChartRegionButton");
                shape.SetBinding(Shape.FillProperty, new Binding(nameof(Background)) { Source = button });
                shape.SetBinding(Shape.StrokeProperty, new Binding(nameof(BorderBrush)) { Source = button });
                content.Children.Add(shape);
                double midRadius = (inner + outer) / 2;
                if (level == 0 || sweep * midRadius >= labelWidth)
                {
                    Point middle = level == 0 ? new Point(center, center) : Polar(midRadius, start + sweep / 2);
                    var label = VisualizationText(title, group: true);
                    label.Width = labelWidth;
                    label.MaxHeight = ring - 20;
                    label.TextAlignment = TextAlignment.Center;
                    label.IsHitTestVisible = false;
                    label.Measure(new Size(label.Width, label.MaxHeight));
                    Canvas.SetLeft(label, middle.X - labelWidth / 2);
                    Canvas.SetTop(label, middle.Y - label.DesiredSize.Height / 2);
                    content.Children.Add(label);
                }
                canvas.Children.Add(button);
                if (node.Level.IsCollapsed || level + 1 >= visibleLevels) return;
                double angle = start;
                foreach (var child in node.Children)
                {
                    double childSweep = sweep * child.Total / node.Total;
                    Draw(child, angle, childSweep, level + 1);
                    angle += childSweep;
                }
            }
            Draw(root, -Math.PI / 2, Math.PI * 2, 0);
            return canvas;
        }

        private FrameworkElement HighlightVisualizationSearch(string query, ChartMatch selected)
        {
            FrameworkElement target = null;
            foreach (var button in Descendants<Button>(oCanvas))
            {
                var level = button.Tag as Level;
                var user = button.Tag as UserStruct;
                if (level == null && user == null) continue;
                bool match = DepartmentMatches(level, query) || PersonMatches(user, query);
                bool active = selected != null && (user != null ?
                    user == selected.User && button.CommandParameter == selected.Level :
                    selected.User == null && level == selected.Level);
                if (match)
                {
                    button.SetResourceReference(Control.BackgroundProperty,
                        active ? "ChartSearchSelectedBrush" : "ChartSearchBrush");
                    button.SetResourceReference(Control.ForegroundProperty, "ChartSelectedTextBrush");
                }
                else if (button.CommandParameter is DepartmentColor color) color.Apply(button);
                else
                {
                    button.ClearValue(Control.ForegroundProperty);
                    button.ClearValue(Control.BackgroundProperty);
                }
                if (active && target == null) target = button;
            }
            foreach (var person in Descendants<OrgIndividual>(oCanvas))
            {
                var user = person.UserStructSource;
                bool match = PersonMatches(user, query);
                bool active = selected?.User == user;
                var label = person.oDisplayName;
                label.Background = !match ? null : (Brush)FindResource(active ?
                    "ChartSearchSelectedBrush" : "ChartSearchBrush");
                label.SetResourceReference(TextBlock.ForegroundProperty,
                    match ? "ChartSelectedTextBrush" : "ChartTextBrush");
                if (active) target = person;
            }
            return target;
        }
    }
}
