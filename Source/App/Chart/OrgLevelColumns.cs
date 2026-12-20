using System;
using System.Configuration;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using Level = StaffMap.OrgLevelConstruction.OrgLevel;

namespace StaffMap
{
    public partial class MainWindow
    {
        private void RenderColumns(double spacing)
        {
            var root = oActiveOrgLevel;
            bool overview = ShowingOverview;
            var settings = ConfigurationManager.AppSettings;
            var labels = (settings["ManagerLabel"] ?? "Manager", settings["ManagersLabel"] ?? "Managers");
            double minimumWidth = Math.Ceiling(FontSize * (overview ? 20.3 : 26));
            double gap = Math.Round(14 * spacing);
            var chart = new StackPanel { UseLayoutRounding = true };
            oCanvas.Children.Add(chart);

            // Keep the parent chain independent of the visual panels for focus, editing and shared departments.
            OrgLevelControl Card(Level level, OrgLevelControl parent, int depth)
            {
                var card = new OrgLevelControl
                {
                    ParentDepartment = parent, FontSize = FontSize, Margin = new Thickness(0)
                };
                card.SetOrganization(level, depth + 1 >= visibleLevels, filter: MatchesFilter, columns: true,
                    vacancies: filterOccupancy == VacantPositions);
                card.PrepareRoster(overview);
                return card;
            }

            // Keep the root independent of the shared department width.
            var top = Card(root, null, 0);
            top.FormatRoot(minimumWidth, overview);
            chart.Children.Add(top);
            if (root.IsCollapsed || visibleLevels <= 1 || root.oSubs.Count == 0) return;
            int focusedBranch = focusPath.Count > 1 && root.DepthBelow == 1 ?
                focusPath[0].oSubs.IndexOf(focusPath[1]) : -1;
            bool focused = focusedBranch >= 0;
            int count = root.oSubs.Count;

            // Balance focused teams across short columns so five rosters still fit at a readable size.
            int columns = count;
            if (focused && count > 3) columns = count == 4 ? 2 : 3;
            double length = Math.Round((overview ? 32 : 22) * spacing);
            var links = new Canvas { Height = length, IsHitTestVisible = false };
            chart.Children.Add(links);
            var departments = new UniformGrid
            {
                Rows = 1, Columns = columns, HorizontalAlignment = HorizontalAlignment.Center
            };
            chart.Children.Add(departments);

            // Give the leftmost columns one extra team when the teams don't divide evenly.
            int perColumn = count / columns, extra = count % columns;
            int nextChild = 0;
            for (int index = 0; index < columns; index++)
            {
                var stack = new StackPanel();
                var column = new Border
                {
                    MinWidth = minimumWidth, Child = stack, VerticalAlignment = VerticalAlignment.Top,
                    CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1),
                    Margin = new Thickness(gap / 2, 0, gap / 2, 0)
                };
                column.SetResourceReference(Border.BackgroundProperty, "ChartSurfaceBrush");
                column.SetResourceReference(Border.BorderBrushProperty, "ChartBorderBrush");
                departments.Children.Add(column);
                string branch = "ChartBranch" + (focused ? focusedBranch : index) % 5;
                void AddBranch(Level level, OrgLevelControl parent, int depth)
                {
                    var card = Card(level, parent, depth);
                    bool separator = stack.Children.Count > (focused ? 0 : 1);
                    card.FormatBranch(focused ? 2 : depth, branch, overview, spacing, separator, labels);
                    stack.Children.Add(card);
                    if (!level.IsCollapsed && depth + 1 < visibleLevels)
                        foreach (var child in level.oSubs) AddBranch(child, card, depth + 1);
                }

                // Stack each department's teams in source order. Indent any deeper descendants within the same column.
                int inColumn = perColumn + (index < extra ? 1 : 0);
                for (int child = 0; child < inColumn; child++) AddBranch(root.oSubs[nextChild++], top, 1);
            }

            // Use the arranged centers so a wider root and rounded spacing keep their connectors aligned.
            chart.UpdateLayout();
            double Center(FrameworkElement item) => item.TranslatePoint(new Point(item.ActualWidth / 2, 0), links).X;
            void Connect(double x1, double y1, double x2, double y2)
            {
                var line = new Line
                {
                    X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, StrokeThickness = 1.5,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
                };
                line.SetResourceReference(Shape.StrokeProperty, "ChartConnectorBorderBrush");
                links.Children.Add(line);
            }
            double middle = links.ActualHeight / 2;
            double rootCenter = Center(top);
            var centers = departments.Children.Cast<Border>().Select(Center).ToArray();
            Connect(rootCenter, 0, rootCenter, middle);
            OrgLevelConstruction.AddArrowhead(links, new Point(rootCenter, 0), new Vector(0, 1),
                Math.Min(7, middle), "ChartConnectorBorderBrush");
            if (columns > 1) Connect(centers[0], middle, centers.Last(), middle);
            foreach (double center in centers) Connect(center, middle, center, links.ActualHeight);
        }

        private PointCollection ColumnReportingPath(OrgIndividual report, OrgIndividual manager)
        {
            // Connect a full-width row beside the name and paired rows through their respective margins.
            Rect Bounds(FrameworkElement item) => new Rect(item.TranslatePoint(new Point(), oCanvas), item.RenderSize);
            (FrameworkElement Column, PointCollection Points) ToMargin(OrgIndividual row)
            {
                var card = Ancestor<OrgLevelControl>(row);
                var column = card.ParentDepartment == null ? card : (FrameworkElement)card.Parent;
                var bounds = Bounds(column);
                var person = Bounds(row);
                bool lead = card.Organization.oManagers.Contains(row.UserStructSource);
                bool left = lead ? card == column || Grid.GetColumn(card.oManagers) == 0 :
                    Grid.GetColumn(row) == 0;
                double y = person.Top + person.Height / 2;
                var points = new PointCollection { new Point(left ? person.Left - 2 : person.Right + 2, y) };
                if (lead && (card == column || !left))
                {
                    // Exit above the root title or team badge before reaching the column margin.
                    double x = left ? person.Left - 8 : person.Right + 7;
                    points.Add(new Point(x, y));
                    y = Bounds(card).Top + (left ? 3 : 1);
                    points.Add(new Point(x, y));
                }
                points.Add(new Point(left ? bounds.Left + 4 : bounds.Right - 4, y));
                return (column, points);
            }

            // Cross at the team divider within a column, or above the headings between columns.
            var from = ToMargin(report);
            var to = ToMargin(manager);
            double x1 = from.Points.Last().X, x2 = to.Points.Last().X;
            if (x1 != x2)
            {
                double y = from.Column == to.Column ? Bounds(Ancestor<OrgLevelControl>(report)).Top :
                    Math.Max(Bounds(from.Column).Top, Bounds(to.Column).Top) - 4;
                from.Points.Add(new Point(x1, y));
                from.Points.Add(new Point(x2, y));
            }
            for (int index = to.Points.Count - 1; index >= 0; index--) from.Points.Add(to.Points[index]);
            return from.Points;
        }
    }

    public partial class OrgLevelControl
    {
        private static void Place(FrameworkElement element, int row, int column, int span = 1)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            Grid.SetColumnSpan(element, span);
        }

        internal void PrepareRoster(bool overview)
        {
            oOrgGrid.Margin = oOrgLevelLabel.Margin = oManagers.Margin = oHeadcount.Margin = new Thickness(0);
            oBranchButton.Style = (Style)FindResource("CardContactButton");
            oManagers.VerticalAlignment = VerticalAlignment.Center;
            oHeadcount.FontSize = FontSize;
            foreach (OrgIndividual manager in oManagerStackPanel.Children) manager.UseCardLayout(true);

            // Each pair shares a row and each column reserves space for its widest field.
            if (overview || directReports.Count == 0) return;
            oReportsStackPanel.Visibility = Visibility.Visible;
            oReportsStackPanel.Margin = new Thickness(0, 2, 0, 0);
            var roster = new Grid();
            oReportsStackPanel.Children.Add(roster);
            roster.ColumnDefinitions.Add(new ColumnDefinition());
            if (directReports.Count > 1) roster.ColumnDefinitions.Add(new ColumnDefinition());
            for (int index = 0; index < directReports.Count; index++)
            {
                var person = new OrgIndividual(directReports[index]);
                roster.Children.Add(person);
                person.UseCardLayout(true);
                if (index % 2 == 0)
                {
                    roster.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    person.Margin = new Thickness(0, 0, 6, 0);
                }
                Place(person, index / 2, index % 2);
            }
        }

        internal void FormatRoot(double minimumWidth, bool overview)
        {
            // Keep the organization, its leaders and the total together above the department connectors.
            HorizontalAlignment = HorizontalAlignment.Center;
            MinWidth = minimumWidth;
            bool hasBody = oReportsStackPanel.Visibility == Visibility.Visible || oNotes.HasItems;
            var header = new Border { CornerRadius = hasBody ? new CornerRadius(6, 6, 0, 0) : new CornerRadius(6) };
            header.SetResourceReference(Border.BackgroundProperty, "ChartRootBrush");
            Grid.SetColumnSpan(header, 5);
            oCardGrid.Children.Insert(0, header);
            oMainBorder.BorderThickness = new Thickness(hasBody ? 1 : 0);
            oMainBorder.Padding = new Thickness(0);
            oReportsStackPanel.Margin = new Thickness(14, 8, 14, 10);
            oNotes.Margin = new Thickness(18, 6, 12, 8);
            oOrgGrid.SetResourceReference(TextElement.ForegroundProperty, "ChartRootTextBrush");
            oManagers.SetResourceReference(TextElement.ForegroundProperty, "ChartRootTextBrush");
            var details = new SolidColorBrush { Opacity = 0.88 };
            BindingOperations.SetBinding(details, SolidColorBrush.ColorProperty,
                new Binding("Foreground.Color") { Source = oHeadcount });
            oManagers.Resources["ChartSecondaryTextBrush"] = details;
            double inset = overview ? 10 : 6;
            oOrgGrid.Margin = new Thickness(18, inset, 0, inset);
            oContactTools.Margin = new Thickness(0, 0, 12, 0);
            oBranchButton.Margin = new Thickness(0, 0, 12, 0);
            Place(oOrgGrid, 0, 0);
            Place(oManagers, 0, 1);
            Place(oHeadcount, 0, 2);
            Place(oContactTools, 0, 3);
            oOrgLevelLabel.FontSize = FontSize + 4;
            oHeadcount.FontSize = FontSize + 1;
            TextElement.SetFontSize(oManagers, FontSize + 1);
            oManagers.Margin = new Thickness(18, inset, 0, inset);
            oHeadcount.Margin = new Thickness(18, inset, 12, inset);
            oHeadcount.SetResourceReference(TextBlock.ForegroundProperty, "ChartRootTextBrush");
            foreach (var button in new[] { oBranchButton, oMessageButton, oEmailButton })
                button.SetResourceReference(ForegroundProperty, "ChartRootTextBrush");
            if (Organization.DepthBelow == 2)
            {
                int teams = Organization.TeamCount;
                oHeadcount.Text = (teams == 1 ? "1 team" : $"{teams:N0} teams") + "  ·  " + oHeadcount.Text;
            }
        }

        internal void FormatBranch(int depth, string branch, bool overview, double spacing, bool separator,
            (string Singular, string Plural) labels)
        {
            string accent = branch + "TextBrush", tint = branch + "Brush";
            double margin = overview ? 14 : 11;
            oFocusButton.HorizontalAlignment = HorizontalAlignment.Right;
            oFocusButton.SetResourceReference(ForegroundProperty, accent);
            if (depth == 1)
            {
                // Keep each department's total and Focus action visible even when the branch is collapsed.
                SetResourceReference(BackgroundProperty, tint);
                oMainBorder.SetResourceReference(Border.BorderBrushProperty, accent);
                oMainBorder.BorderThickness = new Thickness(0, 3, 0, 0);
                oMainBorder.CornerRadius = new CornerRadius(6, 6, 0, 0);
                oMainBorder.Padding = new Thickness(margin, overview ? 8 : 5, margin, overview ? 10 : 6);
                oOrgLevelLabel.FontSize = FontSize + 3;
                Place(oOrgGrid, 0, 0, 2);
                Place(oHeadcount, 0, 2, 2);
                oHeadcount.Margin = new Thickness(8, 0, 0, 0);
                oHeadcount.HorizontalAlignment = HorizontalAlignment.Right;
                oHeadcount.FontWeight = FontWeights.SemiBold;
                oHeadcount.SetResourceReference(TextBlock.ForegroundProperty, accent);
                Place(oManagers, 1, 0, 2);
                Place(oContactTools, 1, 2);
                Place(oFocusButton, 1, 3, 2);
                oFocusButton.Width = oFocusButton.Height = 20;
                oFocusButton.Padding = new Thickness(2);
                return;
            }

            // The headcount doubles as the team's Focus button in either layout.
            double inset = Math.Round((overview ? 11 : 4) * spacing);
            Margin = new Thickness(margin + Math.Min(depth - 2, 4) * 9, 0, margin, 0);
            oMainBorder.CornerRadius = new CornerRadius(0);
            Background = Brushes.Transparent;
            oMainBorder.SetResourceReference(Border.BorderBrushProperty, "ChartDividerBorderBrush");
            oMainBorder.BorderThickness = new Thickness(0, separator ? 1 : 0, 0, 0);
            oMainBorder.Padding = new Thickness(0, inset, 0, inset + 1);
            oOrgLevelLabel.FontSize = FontSize + (overview ? 2 : 1);
            oOrgLevelLabel.FontWeight = FontWeights.Bold;
            oHeadcount.Visibility = Visibility.Collapsed;
            oFocusButton.ClearValue(StyleProperty);
            oFocusButton.FontWeight = FontWeights.SemiBold;
            oFocusButton.BorderThickness = new Thickness(0);
            oFocusButton.Cursor = System.Windows.Input.Cursors.Hand;
            oFocusButton.Content = headcount.ToString("N0");
            oFocusButton.ContentStringFormat = "{0} ›";
            oFocusButton.MinWidth = Math.Ceiling(FontSize * 2.65);
            oFocusButton.Padding = new Thickness(4, 1, 4, 1);
            oFocusButton.SetResourceReference(BackgroundProperty, tint);
            string action = "Focus on " + Organization.Caption + " (" + oHeadcount.Text + ")";
            oFocusButton.ToolTip = action;
            AutomationProperties.SetName(oFocusButton, action);
            oManagerLabel.Text = DisplayNameRules.SingleLine(oManagerStackPanel.Children.Count == 1 ?
                labels.Singular : labels.Plural);
            oManagerLabel.FontSize = FontSize - (overview ? 1 : 2);
            oManagerLabel.Visibility = string.IsNullOrWhiteSpace(oManagerLabel.Text) ?
                Visibility.Collapsed : Visibility.Visible;
            Place(oFocusButton, 0, 3);
            if (overview)
            {
                Place(oManagers, 1, 0, 3);
                Place(oContactTools, 1, 3, 2);
                TextElement.SetFontSize(oManagers, FontSize + 1);
            }
            else
            {
                oOrgGrid.SetResourceReference(TextElement.ForegroundProperty, accent);
                oFocusButton.Margin = new Thickness(10, 0, 0, 0);
                oManagerLabel.Margin = new Thickness(0, 1, 1, 0);
                Place(oOrgGrid, 0, 0);
                Place(oContactTools, 0, 1);
                Place(oManagers, 0, 2);
                oManagers.Margin = new Thickness(6, 0, 0, 0);
            }
        }
    }
}
