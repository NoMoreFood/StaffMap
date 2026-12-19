using StaffMap;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Ribbon;
using System.Windows.Threading;

internal static partial class StaffMapChecks
{
    private static OrganizationDocument MergerFixture()
    {
        var root = new OrgLevelConstruction.OrgLevel { Description = "Combined Organizations", IsVirtualRoot = true };
        var first = new OrgLevelConstruction.OrgLevel { Description = "Company A", Path = "LDAP://A" };
        var second = new OrgLevelConstruction.OrgLevel { Description = "Company B", Path = "LDAP://B" };
        var team = new OrgLevelConstruction.OrgLevel { Description = "Product Team", Path = "LDAP://Team" };
        var shared = new OrgLevelConstruction.OrgLevel { Description = "Shared Services", Path = "LDAP://Shared" };
        var alice = new UserStruct
        {
            DirectoryId = Guid.Parse("00000000-0000-0000-0000-000000000001"),
            DisplayName = "Alice Manager", SourcePath = "CN=Alice", Title = "Director"
        };
        var blake = new UserStruct
        {
            DirectoryId = Guid.Parse("00000000-0000-0000-0000-000000000002"),
            DisplayName = "Blake Manager", SourcePath = "CN=Blake", Title = "Director"
        };
        var casey = new UserStruct
        {
            DirectoryId = Guid.Parse("00000000-0000-0000-0000-000000000003"), DisplayName = "Casey Engineer",
            SourcePath = "CN=Casey", ManagerSourcePath = "CN=Alice", Title = "Engineer"
        };
        root.oSubs.AddRange(new[] { first, second });
        first.oSubs.Add(team);
        team.oSubs.Add(shared);
        second.oSubs.Add(shared);
        first.oManagers.Add(alice);
        second.oManagers.Add(blake);
        first.oReports.Add(casey);
        shared.oReports.Add(casey);
        var document = OrganizationDocument.FromChart(root);
        var vacancy = new OrganizationPosition { Title = "Team Lead" };
        document.Positions.Add(vacancy);
        document.Departments.Single(item => item.Name == team.Description).Members.Add(vacancy.Id);
        return document;
    }

    private static void WaitForEdit(MainWindow window)
    {
        var frame = new DispatcherFrame();
        DateTime deadline = DateTime.UtcNow.AddSeconds(30);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (sender, args) =>
        {
            if (!((ProgressBar)window.FindName("oProgress")).IsIndeterminate ||
                DateTime.UtcNow >= deadline) frame.Continue = false;
        };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Require(!((ProgressBar)window.FindName("oProgress")).IsIndeterminate,
            "The edit did not complete before the deadline.");
    }

    private static Task<bool> ImportFixture(MainWindow window, OrganizationDocument imported)
    {
        return window.EditDocumentAsync(candidate => candidate.AddOrganizations(imported) > 0,
            "Importing...", "Imported.", preserveView: false);
    }

    private static void CheckEditing(string output)
    {
        var existing = OrganizationDocument.FromChart(new OrgLevelConstruction.OrgLevel
            { Description = "Original Organization", Path = "LDAP://Original" });
        Guid originalRoot = existing.RootDepartmentId;
        existing.AddOrganizations(MergerFixture());
        existing = RoundTrip(existing);
        Require(existing.IsVirtualRoot && existing.RootDepartmentId != originalRoot &&
            existing.Departments.Single(item => item.Id == existing.RootDepartmentId).Children.Count == 3 &&
            existing.Departments.Single(item => item.Id == originalRoot).Name == "Original Organization",
            "Adding roots to an existing project replaces its original organization.");
        var identified = MergerFixture();
        foreach (var department in identified.Departments.Where(item => !string.IsNullOrEmpty(item.SourcePath)))
            department.DirectoryId = Guid.NewGuid();
        Require(existing.AddOrganizations(identified) == 0,
            "Importing directory identities duplicates departments already matched by source path.");
        string directory = System.IO.Path.Combine(output, "Editing");
        Directory.CreateDirectory(directory);
        WithWindow(window =>
        {
            WindowField("recoveryDirectory").SetValue(window, System.IO.Path.Combine(directory, "Recovery"));

            // Exercise the live scroll viewer so the captures reflect the viewport after each move.
            window.Show();
            DrainPresenceEvents();
            var import = ImportFixture(window, MergerFixture());
            Complete(import);
            Require(import.Result && window.Document.IsVirtualRoot && window.Document.Departments.Count == 5 &&
                window.Document.People.Count == 3 && window.Document.Positions.Count == 4,
                "A multi-root import loses organizations or duplicates shared people.");
            Guid root = window.Document.RootDepartmentId;
            Guid first = window.Document.Departments.Single(item => item.Name == "Company A").Id;
            Guid second = window.Document.Departments.Single(item => item.Name == "Company B").Id;
            Guid team = window.Document.Departments.Single(item => item.Name == "Product Team").Id;
            Guid shared = window.Document.Departments.Single(item => item.Name == "Shared Services").Id;
            Guid alice = window.Document.Positions.Single(item => item.PersonId ==
                window.Document.People.Single(person => person.DisplayName == "Alice Manager").Id).Id;
            Guid blake = window.Document.Positions.Single(item => item.PersonId ==
                window.Document.People.Single(person => person.DisplayName == "Blake Manager").Id).Id;
            Guid casey = window.Document.Positions.Single(item => item.PersonId ==
                window.Document.People.Single(person => person.DisplayName == "Casey Engineer").Id).Id;
            Guid vacancy = window.Document.Positions.Single(item => !item.PersonId.HasValue).Id;
            var reporting = RoundTrip(window.Document);
            reporting.Positions.Single(item => item.Id == vacancy).ManagerPositionId = alice;
            reporting.Positions.Single(item => item.Id == casey).ManagerPositionId = vacancy;
            Require(reporting.MoveDepartment(team, first, second, blake) &&
                reporting.Positions.Single(item => item.Id == vacancy).ManagerPositionId == blake &&
                reporting.Positions.Single(item => item.Id == casey).ManagerPositionId == vacancy,
                "Moving a subtree changes internal reporting lines or retains its external manager.");
            reporting = RoundTrip(window.Document);
            reporting.Positions.Single(item => item.Id == vacancy).ManagerPositionId = alice;
            reporting.Positions.Single(item => item.Id == casey).ManagerPositionId = vacancy;
            reporting.Positions.Single(item => item.Id == blake).ManagerPositionId = casey;
            Require(reporting.DepartmentMoveError(team, first, second, blake) != null &&
                reporting.Positions.Single(item => item.Id == vacancy).ManagerPositionId == alice,
                "A subtree can be moved under someone who reports into it.");
            string path = System.IO.Path.Combine(directory, "Merger.staffmap");
            Complete(window.SaveDocumentAsync(true, path));

            // A move updates one displayed placement and the person's single reporting relationship.
            var move = window.MoveChartItemAsync(new MainWindow.ChartMove
            {
                Document = window.Document, DepartmentId = first, PositionId = casey
            }, second, blake);
            Complete(move);
            Require(move.Result && window.DocumentDirty && File.Exists(path + ".lock") &&
                !window.Document.Departments.Single(item => item.Id == first).Members.Contains(casey) &&
                window.Document.Departments.Single(item => item.Id == second).Members.Contains(casey) &&
                window.Document.Departments.Single(item => item.Id == shared).Members.Contains(casey) &&
                window.Document.Positions.Single(item => item.Id == casey).ManagerPositionId == blake,
                "A person move loses shared placements, ownership, or the new manager.");
            var canvas = (Canvas)window.FindName("oCanvas");
            var placements = Descendants<OrgIndividual>(canvas).Select(person => person.UserStructSource)
                .Where(user => user.PositionId == casey).ToArray();
            Require(placements.Length == 1 && placements[0].ReportingManager == "Blake Manager",
                "The chart loses the new reporting relationship or shows a permission-only placement.");
            var recovery = (OrganizationFile)WindowField("recoveryFile").GetValue(window);
            Require(OrganizationFile.Deserialize(File.ReadAllBytes(recovery.Path)).Positions
                .Single(item => item.Id == casey).ManagerPositionId == blake,
                "Crash recovery contains the organization from before the move.");
            Complete(window.UndoEditAsync());
            Require(!window.DocumentDirty && window.Document.Positions.Single(item => item.Id == casey)
                .ManagerPositionId == alice, "Undo does not return to the saved organization.");
            Complete(window.UndoEditAsync(true));
            Complete(window.SaveDocumentAsync());
            Complete(window.UndoEditAsync());
            Require(window.DocumentDirty, "Undoing a saved move incorrectly marks the project clean.");
            Complete(window.UndoEditAsync(true));
            Require(!window.DocumentDirty, "Redoing the saved state leaves the dirty indicator set.");

            // The subtree keeps its vacancies and shared descendants in every layout.
            foreach (string layout in StandardLayouts)
            {
                ((RibbonToggleButton)window.FindName(layout)).IsChecked = true;
                move = window.MoveChartItemAsync(new MainWindow.ChartMove
                {
                    Document = window.Document, DepartmentId = team, SourceParentId = first
                }, second, blake);
                Complete(move);
                Require(move.Result && !window.Document.Departments.Single(item => item.Id == first)
                    .Children.Contains(team) && window.Document.Departments.Single(item => item.Id == second)
                    .Children.Contains(team) && window.Document.Departments.Single(item => item.Id == team)
                    .Members.Contains(vacancy) && window.Document.Departments.Single(item => item.Id == shared)
                    .Members.Contains(casey) && window.Document.Positions.Single(item => item.Id == vacancy)
                    .ManagerPositionId == blake,
                    "A subtree move loses its descendants, people, vacant positions, or new reporting manager.");
                DrainPresenceEvents();
                window.UpdateLayout();
                CheckGroupWidths(canvas, layout);
                var viewport = (ScrollViewer)window.FindName("oScrollViewer");
                Require(Descendants<OrgLevelControl>(canvas).Any(card => card.TransformToAncestor(viewport)
                    .TransformBounds(new Rect(card.RenderSize)).IntersectsWith(new Rect(viewport.RenderSize))),
                    "Moving a subtree left the chart outside the viewport in " + layout);
                if (layout == "oLayoutTreeVertical")
                {
                    foreach (var card in Descendants<OrgLevelControl>(canvas))
                        foreach (var person in Descendants<OrgIndividual>(card))
                        {
                            Require(person.TranslatePoint(new Point(person.ActualWidth, 0), card).X <= card.ActualWidth,
                                "The tree card clips a person after a move.");
                        }
                }
                Require(window.CreatePrintVisual(new Size(800, 600)) != null && window.CreateChartBitmap() != null,
                    "A merged, edited organization cannot use the existing print and export paths.");
                Render((FrameworkElement)window.Content, System.IO.Path.Combine(output, layout + "-Merger.png"), 144);
                Complete(window.UndoEditAsync());
            }

            var before = window.Document;
            move = window.MoveChartItemAsync(new MainWindow.ChartMove
                { Document = before, DepartmentId = first, SourceParentId = root }, team, null);
            Complete(move);
            Require(!move.Result && ReferenceEquals(before, window.Document),
                "A cyclic department move changes the document.");
            move = window.MoveChartItemAsync(new MainWindow.ChartMove
                { Document = before, DepartmentId = second, PositionId = blake }, second, casey);
            Complete(move);
            Require(!move.Result && ReferenceEquals(before, window.Document),
                "A cyclic reporting move changes the document.");
            move = window.MoveChartItemAsync(new MainWindow.ChartMove
                { Document = before, DepartmentId = second, PositionId = casey }, shared, null);
            Complete(move);
            Require(!move.Result && ReferenceEquals(before, window.Document),
                "A duplicate membership move changes the document.");

            import = ImportFixture(window, MergerFixture());
            Complete(import);
            Require(!import.Result && ReferenceEquals(before, window.Document),
                "Importing an existing root overwrites a planned move or duplicates organizations.");
            var additional = new OrgLevelConstruction.OrgLevel { Description = "Company C", Path = "LDAP://C" };
            additional.oReports.Add(new UserStruct
            {
                DirectoryId = Guid.Parse("00000000-0000-0000-0000-000000000003"), DisplayName = "Changed In AD",
                SourcePath = "CN=Casey", ManagerSourcePath = "CN=Alice"
            });
            Complete(ImportFixture(window, OrganizationDocument.FromChart(additional)));
            Require(window.Document.RootDepartmentId == root && window.Document.Departments.Count == 6 &&
                window.Document.People.Count == 3 && window.Document.Positions.Count == 4 &&
                window.Document.Positions.Single(item => item.Id == casey).ManagerPositionId == blake &&
                window.Document.People.Any(item => item.DisplayName == "Casey Engineer"),
                "Adding another root nests virtual roots or overwrites an existing person's proposed state.");
            Complete(window.SaveDocumentAsync());
            var reopened = OrganizationFile.Deserialize(File.ReadAllBytes(path));
            Require(reopened.IsVirtualRoot && reopened.RootDepartmentId == root && reopened.Departments.Count == 6 &&
                reopened.Positions.Single(item => item.Id == casey).ManagerPositionId == blake,
                "Saving a merger loses its virtual root, added organizations, or reporting changes.");
            CheckDropRouting(window, casey, second, first, alice, root, team, vacancy);
        });
        CheckDragAndDrop(output);
    }

    private static void CheckDropRouting(MainWindow window, Guid person, Guid source, Guid target,
        Guid manager, Guid root, Guid team, Guid vacancy)
    {
        var canvas = (Canvas)window.FindName("oCanvas");
        var card = Descendants<OrgLevelControl>(canvas).Single(item => item.Organization.DocumentId == target);
        var destination = Descendants<OrgIndividual>(card).Single(item => item.UserStructSource.PositionId == manager);
        var personDrop = DropChartItem(window, new MainWindow.ChartMove
        {
            Document = window.Document, DepartmentId = source, PositionId = person
        }, destination);
        Require(personDrop == DragDropEffects.Move && window.Document.Positions.Single(item => item.Id == person)
            .ManagerPositionId == manager && window.Document.Departments.Single(item => item.Id == target)
            .Members.Contains(person), "Dropping onto a person does not move the position and change its manager.");

        // Organization drops preserve reporting lines, including when the destination has no manager.
        foreach (Guid destinationId in new[] { source, root })
        {
            var origin = window.Document.Departments.Single(item => item.Id == target);
            var targetCard = Descendants<OrgLevelControl>(canvas).Single(item =>
                item.Organization.DocumentId == destinationId);
            Guid? expectedManager = window.Document.Positions.Single(item => item.Id == person).ManagerPositionId;
            var departmentDrop = DropChartItem(window, new MainWindow.ChartMove
            {
                Document = window.Document, DepartmentId = origin.Id, PositionId = person
            }, targetCard);
            Require(departmentDrop == DragDropEffects.Move && window.Document.Positions
                .Single(item => item.Id == person).ManagerPositionId == expectedManager,
                "Dropping onto an organization changes the existing reporting manager.");
            target = destinationId;
        }
        var teamParent = window.Document.Departments.Single(item => item.Children.Contains(team));
        var parentCard = Descendants<OrgLevelControl>(canvas).Single(item => item.Organization.DocumentId == source);
        var newManager = Descendants<OrgIndividual>(parentCard).First();
        var subtreeDrop = DropChartItem(window, new MainWindow.ChartMove
        {
            Document = window.Document, DepartmentId = team, SourceParentId = teamParent.Id
        }, newManager);
        Require(subtreeDrop == DragDropEffects.Move && window.Document.Departments
            .Single(item => item.Id == source).Children.Contains(team) && window.Document.Positions
            .Single(item => item.Id == vacancy).ManagerPositionId == newManager.UserStructSource.PositionId,
            "Dropping a subtree onto a person does not move it and change its external reporting links.");
        var before = window.Document;
        var external = DropChartItem(window, null, canvas);
        Require(external == DragDropEffects.None && ReferenceEquals(before, window.Document) &&
            window.Document.DepartmentMoveError(root, root, target, null) != null,
            "An external drag or root move can change the organization.");
    }
}
