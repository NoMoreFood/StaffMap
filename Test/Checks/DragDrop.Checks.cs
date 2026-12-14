using StaffMap;
using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Controls.Ribbon;
using System.Windows.Documents;
using System.Windows.Input;

internal static partial class StaffMapChecks
{
    private static void CheckDragAndDrop(string output)
    {
        // Two destination managers must not block moves or change an existing reporting relationship.
        var document = MergerFixture();
        var source = document.Departments.Single(item => item.Name == "Company A");
        var target = document.Departments.Single(item => item.Name == "Company B");
        var team = document.Departments.Single(item => item.Name == "Product Team");
        var shared = document.Departments.Single(item => item.Name == "Shared Services");
        var person = document.Positions.Single(item => item.Title == "Engineer");
        var vacancy = document.Positions.Single(item => !item.PersonId.HasValue);
        vacancy.ManagerPositionId = source.Managers.Single();
        person.ManagerPositionId = vacancy.Id;
        var extra = new OrganizationPerson { Name = "Kelly Manager", DisplayName = "Kelly Manager" };
        var extraPosition = new OrganizationPosition { Title = "Director", PersonId = extra.Id };
        document.People.Add(extra);
        document.Positions.Add(extraPosition);
        document.Positions.Single(item => item.Id == target.Managers[0]).SecondaryManagerPositionIds.Add(person.Id);
        person.SecondaryManagerPositionIds.Add(extraPosition.Id);
        source.Members.Add(extraPosition.Id);
        target.Managers.Add(extraPosition.Id);
        var localTeam = new OrganizationDepartment { Name = "Local Team" };
        target.Children.Add(localTeam.Id);
        document.Departments.Add(localTeam);
        WithWindow(window =>
        {
            window.ShowActivated = false;
            window.Show();
            Complete(ImportFixture(window, document));

            // One drag can cross a descendant, an invalid reporting line and a valid manager in succession.
            var subtree = new MainWindow.ChartMove
            {
                Document = window.Document, DepartmentId = team.Id, SourceParentId = source.Id
            };
            Require(subtree.TargetError(target.Id, null) == null && subtree.TargetError(shared.Id, null) != null &&
                subtree.TargetError(target.Id, target.Managers[0]) != null &&
                subtree.TargetError(target.Id, extraPosition.Id) == null,
                "Container drag validation loses the subtree or reuses a different manager's result.");
            var canvas = (Canvas)window.FindName("oCanvas");
            var content = (FrameworkElement)window.Content;
            foreach (string layout in StandardLayouts.Concat(new[] { "HorizontalTree", "PairedLeafTree" }))
            {
                if (window.FindName(layout) is RibbonToggleButton toggle) toggle.IsChecked = true;
                else
                {
                    var item = ((RibbonMenuButton)window.FindName("oMoreLayouts")).Items.OfType<RibbonMenuItem>()
                        .Single(view => (string)view.Tag == layout);
                    item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
                }
                Click(window, "oExpandAll");
                Layout(content, 1180, 780);
                var sourceCard = Descendants<OrgLevelControl>(canvas).Single(item =>
                    item.Organization.DocumentId == source.Id);
                var header = (Grid)sourceCard.FindName("oOrgGrid");
                Require(ReferenceEquals(header.InputHitTest(new Point(1, header.ActualHeight / 2)), header),
                    "Blank organization-header space cannot receive mouse input.");
                CheckDragStart(window, header, true);
                var manager = Descendants<OrgIndividual>(sourceCard).Single(item =>
                    item.UserStructSource.PositionId == source.Managers[0]);
                Require(manager.InputHitTest(new Point(manager.ActualWidth - 1, 1)) != null,
                    "The empty part of a person's row cannot receive mouse input.");
                CheckDragStart(window, manager, true);
                CheckDragStart(window, manager, false, 2);
                CheckDragStart(window, (Button)sourceCard.FindName("oFocusButton"), false);
                var rootCard = Descendants<OrgLevelControl>(canvas).Single(item =>
                    item.Organization.DocumentId == window.Document.RootDepartmentId);
                CheckDragStart(window, (Grid)rootCard.FindName("oOrgGrid"), false);

                // Use the outer compact card rather than its small inner heading as the destination.
                var targetCard = Descendants<OrgLevelControl>(canvas).Single(item =>
                    item.Organization.DocumentId == target.Id);
                FrameworkElement destination = targetCard;
                if (!canvas.Children.Contains(targetCard))
                    destination = (Border)Descendants<OrgLevelNested>(canvas).Single(item =>
                        ((OrgLevelControl)item.FindName("OrgLevel")).Organization.DocumentId == target.Id)
                        .FindName("oMainBorder");
                var move = new MainWindow.ChartMove
                {
                    Document = window.Document, DepartmentId = source.Id, PositionId = person.Id
                };
                var nextRow = Descendants<OrgIndividual>(sourceCard).Single(row =>
                    row.UserStructSource.PositionId == extraPosition.Id);
                WindowField("activeMove").SetValue(window, move);
                var hover = ChartDragEvent(destination, DragDrop.DragOverEvent);
                destination.RaiseEvent(hover);
                var outline = (Adorner)WindowField("dropOutline").GetValue(window);
                Require(hover.Effects == DragDropEffects.Move && outline != null &&
                    ReferenceEquals(outline.AdornedElement, destination),
                    "A multiple-manager organization does not accept a move or highlight its visible boundary.");
                window.UpdateLayout();
                Render(window, System.IO.Path.Combine(output, layout + "-OrganizationDrop.png"), 144);
                Require(DropChartItem(window, move, destination) == DragDropEffects.Move &&
                    window.Document.Departments.Single(item => item.Id == target.Id).Members.Contains(person.Id) &&
                    !window.Document.Departments.Single(item => item.Id == source.Id).Members.Contains(person.Id) &&
                    window.Document.Departments.Single(item => item.Id == shared.Id).Members.Contains(person.Id) &&
                    window.Document.Positions.Single(item => item.Id == person.Id).ManagerPositionId == vacancy.Id,
                    "An organization-body drop loses shared memberships or changes the person's manager.");
                Require(canvas.IsAncestorOf(manager) && sourceCard.IsAncestorOf(nextRow) &&
                    canvas.IsAncestorOf(targetCard) &&
                    Descendants<OrgIndividual>(sourceCard).All(row => row.UserStructSource.PositionId != person.Id) &&
                    Descendants<OrgIndividual>(targetCard).Any(row => row.UserStructSource.PositionId == person.Id),
                    "Moving one person replaces unaffected rows or leaves a placement out of date in " + layout);

                var changed = window.Document;
                Require(DropChartItem(window, move, canvas) == DragDropEffects.None &&
                    ReferenceEquals(window.Document, changed), "A stale drag changes the current document.");

                // Promoting a dotted-line manager must update every shared row and its reports' references.
                var newManager = Descendants<OrgIndividual>(targetCard).Single(row =>
                    row.UserStructSource.PositionId == extraPosition.Id);
                Require(DropChartItem(window, new MainWindow.ChartMove
                {
                    Document = changed, DepartmentId = target.Id, PositionId = person.Id
                }, newManager) == DragDropEffects.Move, "Dropping onto a dotted-line manager fails.");
                var rows = Descendants<OrgIndividual>(canvas).Select(row => row.UserStructSource).ToArray();
                var moved = rows.Where(user => user.PositionId == person.Id).Distinct().Single();
                Require(moved.Manager == newManager.UserStructSource && moved.SecondaryManagers.Length == 0 &&
                    rows.Single(user => user.PositionId == target.Managers[0]).SecondaryManagers.Single() == moved &&
                    canvas.Children.OfType<System.Windows.Shapes.Polyline>().Count(line =>
                        Equals(line.Tag, "DottedReportingLine")) == 1,
                    "A manager drop leaves stale people or dotted connectors in " + layout);
                Complete(window.UndoEditAsync());
                Complete(window.UndoEditAsync());
                Require(window.Document.Departments.Single(item => item.Id == source.Id).Members.Contains(person.Id) &&
                    window.Document.Positions.Single(item => item.Id == person.Id).ManagerPositionId == vacancy.Id,
                    "Undo does not restore an organization-body person move.");

                var reporting = window.Document.Positions
                    .ToDictionary(item => item.Id, item => item.ManagerPositionId);
                destination = Descendants<OrgLevelControl>(canvas).Single(item =>
                    item.Organization.DocumentId == target.Id);
                Require(DropChartItem(window, new MainWindow.ChartMove
                {
                    Document = window.Document, DepartmentId = team.Id, SourceParentId = source.Id
                }, destination) == DragDropEffects.Move &&
                    window.Document.Departments.Single(item => item.Id == target.Id).Children.Contains(team.Id) &&
                    !window.Document.Departments.Single(item => item.Id == source.Id).Children.Contains(team.Id) &&
                    window.Document.Positions.All(item => item.ManagerPositionId == reporting[item.Id]),
                    "An organization-body subtree drop changes internal or external reporting lines.");
                Complete(window.UndoEditAsync());

                sourceCard = Descendants<OrgLevelControl>(canvas).Single(item =>
                    item.Organization.DocumentId == source.Id);
                var before = window.Document;
                Require(DropChartItem(window, new MainWindow.ChartMove
                {
                    Document = before, DepartmentId = source.Id, PositionId = person.Id
                }, sourceCard) == DragDropEffects.None && ReferenceEquals(window.Document, before),
                    "Dropping a person back into the same organization changes their reporting relationship.");
                Require(DropChartItem(window, null, sourceCard) == DragDropEffects.None &&
                    ReferenceEquals(window.Document, before), "An external drag changes the organization.");

                // Emptying an imported department removes both placements and expands the destination.
                targetCard = Descendants<OrgLevelControl>(canvas).Single(item =>
                    item.Organization.DocumentId == target.Id);
                Click(targetCard, "oBranchButton");
                targetCard = Descendants<OrgLevelControl>(canvas).Single(item =>
                    item.Organization.DocumentId == target.Id);
                var unaffected = Descendants<OrgIndividual>(targetCard).First();
                Require(targetCard.Organization.IsCollapsed && DropChartItem(window, new MainWindow.ChartMove
                {
                    Document = before, DepartmentId = shared.Id, PositionId = person.Id
                }, targetCard) == DragDropEffects.Move, "A collapsed destination rejects a person.");
                var cards = Descendants<OrgLevelControl>(canvas).ToArray();
                var expanded = cards.Single(item => item.Organization.DocumentId == target.Id);
                Require(!expanded.Organization.IsCollapsed && expanded.IsAncestorOf(unaffected) &&
                    cards.Any(item => item.Organization.DocumentId == localTeam.Id) &&
                    cards.All(item => item.Organization.DocumentId != shared.Id) &&
                    Descendants<OrgIndividual>(expanded).Any(row => row.UserStructSource.PositionId == person.Id),
                    "A move leaves an empty shared department or hides the destination row in " + layout);
                Complete(window.UndoEditAsync());
            }

            // A focused view's breadcrumb provides an organization destination without changing reports.
            var focus = Descendants<OrgLevelControl>(canvas).Single(item => item.Organization.DocumentId == source.Id);
            Click(focus, "oFocusButton");
            var breadcrumb = ((WrapPanel)window.FindName("oBreadcrumbs")).Children.OfType<Button>().First();
            Require(DropChartItem(window, new MainWindow.ChartMove
            {
                Document = window.Document, DepartmentId = source.Id, PositionId = person.Id
            }, breadcrumb) == DragDropEffects.Move && window.Document.Departments.Single(item =>
                item.Id == window.Document.RootDepartmentId).Members.Contains(person.Id) &&
                window.Document.Positions.Single(item => item.Id == person.Id).ManagerPositionId == vacancy.Id,
                "A breadcrumb drop does not preserve the person's reporting relationship.");
        });
    }

    private static void CheckDragStart(MainWindow window, UIElement source, bool expected, int clickCount = 1)
    {
        // Synthetic input checks source eligibility without depending on native mouse capture.
        var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent, Source = source
        };
        typeof(MouseButtonEventArgs).GetProperty("ClickCount").SetValue(args, clickCount);
        bool accepted = window.GetDragSource(args) != null;
        Require(accepted == expected,
            "Drag initiation from " + source.GetType().Name + " " + ((FrameworkElement)source).Name +
            " expected " + expected + ", received " + accepted + ".");
    }

    private static DragEventArgs ChartDragEvent(UIElement target, RoutedEvent routedEvent)
    {
        var args = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs),
            BindingFlags.NonPublic | BindingFlags.Instance, null, new object[]
            {
                new DataObject("StaffMap.Move", "Move"), DragDropKeyStates.LeftMouseButton,
                DragDropEffects.Move, target, new Point(100, 100)
            }, null);
        args.RoutedEvent = routedEvent;
        return args;
    }

    private static DragDropEffects DropChartItem(MainWindow window, MainWindow.ChartMove move, UIElement target)
    {
        var active = WindowField("activeMove");
        active.SetValue(window, move);
        var args = ChartDragEvent(target, DragDrop.DropEvent);
        target.RaiseEvent(args);
        WaitForEdit(window);
        active.SetValue(window, null);
        return args.Effects;
    }
}
