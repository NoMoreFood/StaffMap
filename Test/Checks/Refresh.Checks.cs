using StaffMap;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Ribbon;
using System.Windows.Input;
using System.Windows.Threading;

internal static partial class StaffMapChecks
{
    private static OrganizationDocument RefreshFixture(bool directory)
    {
        var alpha = new OrgLevelConstruction.OrgLevel
        {
            Description = directory ? "Alpha From AD" : "Alpha Local Name", Path = "LDAP://CN=Alpha",
            DirectoryId = Guid.Parse("10000000-0000-0000-0000-000000000001")
        };
        var beta = new OrgLevelConstruction.OrgLevel
        {
            Description = "Beta", Path = "LDAP://CN=Beta",
            DirectoryId = Guid.Parse("10000000-0000-0000-0000-000000000002")
        };
        var ada = new UserStruct
        {
            Name = "Ada", DisplayName = "Ada", Title = "Director", SourcePath = "CN=Ada",
            DirectoryId = Guid.Parse("20000000-0000-0000-0000-000000000001")
        };
        var ben = new UserStruct
        {
            Name = "Ben", DisplayName = "Ben", Title = directory ? "Directory Engineer" : "Proposed Lead",
            SourcePath = "CN=Ben", Email = directory ? "ben.new@example.test" : "ben.local@example.test",
            DirectoryId = Guid.Parse("20000000-0000-0000-0000-000000000002"), ManagerSourcePath = "CN=Ada"
        };
        alpha.oManagers.Add(ada);
        if (directory)
        {
            beta.oReports.Add(ben);
            var gamma = new OrgLevelConstruction.OrgLevel
            {
                Description = "Gamma", Path = "LDAP://CN=Gamma",
                DirectoryId = Guid.Parse("10000000-0000-0000-0000-000000000003")
            };
            gamma.oReports.Add(new UserStruct
            {
                Name = "Cara", DisplayName = "Cara", Title = "Analyst", SourcePath = "CN=Cara",
                DirectoryId = Guid.Parse("20000000-0000-0000-0000-000000000003"), ManagerSourcePath = "CN=Ada"
            });
            alpha.oSubs.Add(gamma);
            var combined = new OrgLevelConstruction.OrgLevel { Description = "Combined", IsVirtualRoot = true };
            combined.oSubs.AddRange(new[] { alpha, beta });
            return OrganizationDocument.FromChart(combined);
        }
        alpha.oSubs.Add(beta);
        alpha.oReports.Add(ben);
        var source = OrganizationDocument.FromChart(alpha);
        var local = new OrganizationDepartment { Name = "Local Plan" };
        source.Departments.Add(local);
        source.Departments.Single(item => item.Name == "Beta").Children.Add(local.Id);
        var vacancy = new OrganizationPosition { Title = "Proposed Manager" };
        source.Positions.Add(vacancy);
        local.Managers.Add(vacancy.Id);
        source.Positions.Single(item => item.Title == "Proposed Lead").ManagerPositionId = vacancy.Id;
        source.Validate();
        return source;
    }

    private static void CheckMixedDirectoryIdentities()
    {
        var source = RefreshFixture(false);
        var incoming = RefreshFixture(false);
        var ada = source.People.Single(item => item.Name == "Ada");
        var ben = source.People.Single(item => item.Name == "Ben");
        var incomingAda = incoming.People.Single(item => item.Name == "Ada");
        var incomingBen = incoming.People.Single(item => item.Name == "Ben");
        ada.SourcePath = ben.SourcePath = @"LDAP://CN=Team\/Office";
        incomingAda.SourcePath = incomingBen.SourcePath = "cn=team/office";
        ben.DirectoryId = incomingAda.DirectoryId = Guid.Empty;
        incomingAda.Email = "ada.updated@example.test";
        incomingBen.Email = "ben.updated@example.test";

        // A reused path must not override an exact directory ID elsewhere in the saved chart.
        var later = new OrganizationPerson { Name = "Later", DirectoryId = incomingBen.DirectoryId };
        var position = new OrganizationPosition { PersonId = later.Id };
        source.People.Add(later);
        source.Positions.Add(position);
        source.Departments.Single(item => item.Id == source.RootDepartmentId).Members.Add(position.Id);
        var review = new OrganizationRefresh(source, incoming);
        var emails = review.Changes.Where(item => item.Field == "Email").ToArray();
        var candidate = RoundTrip(source);
        Require(emails.Length == 2 && review.Apply(candidate, emails) &&
            candidate.People.Single(item => item.Id == ada.Id).Email == incomingAda.Email &&
            candidate.People.Single(item => item.Id == ben.Id).Email == ben.Email &&
            candidate.People.Single(item => item.Id == later.Id).Email == incomingBen.Email,
            "Refreshing mixed directory IDs and paths assigns email changes to the wrong people.");
        var targeted = new OrganizationRefresh(source, incoming, DirectoryRefreshScope.Users, ben.Id);
        Require(!targeted.Changes.Any(item => item.Field == "Email" && item.Incoming == incomingBen.Email),
            "Targeting a path-only record overrides another person's directory ID.");

        source.Departments.Single(item => item.Id == source.RootDepartmentId).Members.Remove(position.Id);
        source.Positions.Remove(position);
        review = new OrganizationRefresh(source, incoming, DirectoryRefreshScope.Groups);
        candidate = RoundTrip(source);
        var placement = review.Changes.Single(item => item.Field == "Membership" && item.Item.Contains("Ben") &&
            item.Incoming == "Member");
        Require(review.Apply(candidate, new[] { placement }) &&
            candidate.Positions.Count(item => item.PersonId == later.Id) == 1 &&
            candidate.Positions.Count(item => item.PersonId == ben.Id) == 1,
            "Adding a placement assigns an unplaced directory user's position to a reused path.");

        // Importing a new root must use the same identity precedence for a shared department.
        var beta = source.Departments.Single(item => item.Name == "Beta");
        var alias = new OrganizationDepartment { Name = "Reused Path", SourcePath = "LDAP://CN=Reused" };
        source.Departments.Add(alias);
        source.Departments.Single(item => item.Id == source.RootDepartmentId).Children.Add(alias.Id);
        var imported = OrganizationDocument.Create();
        var importedRoot = imported.Departments.Single();
        var shared = new OrganizationDepartment { Name = "Beta", DirectoryId = beta.DirectoryId,
            SourcePath = alias.SourcePath };
        imported.Departments.Add(shared);
        importedRoot.Children.Add(shared.Id);
        Require(source.AddOrganizations(imported) == 1 && source.Departments.Single(item => item.Id == importedRoot.Id)
            .Children.Single() == beta.Id, "Importing a group at a reused path links the wrong department.");
    }

    private static void CheckPathOnlyImport()
    {
        var source = RefreshFixture(false);
        var beta = source.Departments.Single(group => group.Name == "Beta");
        beta.DirectoryId = Guid.Empty;
        beta.SourcePath = @"LDAP://CN=Beta\/West";
        var ben = source.People.Single(person => person.Name == "Ben");
        ben.DirectoryId = Guid.Empty;
        ben.SourcePath = @"LDAP://CN=Ben\/West";
        var original = source.Positions.Single(position => position.PersonId == ben.Id);
        var branch = new OrgLevelConstruction.OrgLevel { Description = "New", Path = "LDAP://CN=New" };
        branch.oSubs.Add(new OrgLevelConstruction.OrgLevel
        {
            DirectoryId = Guid.NewGuid(), Description = "Beta", Path = "cn=beta/west"
        });
        branch.oReports.Add(new UserStruct
        {
            DirectoryId = Guid.NewGuid(), SourcePath = "cn=ben/west", DisplayName = "Ben from AD"
        });
        branch.oReports.Add(new UserStruct
        {
            DirectoryId = Guid.NewGuid(), SourcePath = "CN=New Person", DisplayName = "New Person",
            ManagerSourcePath = "CN=Ben/West"
        });
        source.AddOrganizations(OrganizationDocument.FromChart(branch));
        var added = source.Departments.Single(group => group.Name == "New");
        Require(added.Children.Single() == beta.Id && added.Members.Contains(original.Id) &&
            source.People.Count == 3 && original.Title == "Proposed Lead",
            "Import duplicates a path-only group or person instead of retaining local changes.");
        Require(source.Positions.Single(item => item.PersonId ==
            source.People.Single(person => person.Name == "New Person").Id).ManagerPositionId == original.Id,
            "An imported report does not resolve its manager to the existing position.");
    }

    private static void CheckUnassignedDirectoryUser()
    {
        var source = OrganizationDocument.Create();
        var person = new OrganizationPerson
        {
            Name = "Sam", DisplayName = "Sam", DirectoryId = Guid.NewGuid(), Email = "old@example.test"
        };
        source.People.Add(person);
        var directory = OrganizationDocument.Create();
        var updated = new OrganizationPerson
        {
            Name = person.Name, DisplayName = person.Name, DirectoryId = person.DirectoryId,
            Email = "new@example.test", AdditionalAttributes = new Dictionary<string, string[]>
            {
                ["employeeType"] = new[] { "Advisor" }
            }
        };
        directory.People.Add(updated);
        var position = new OrganizationPosition { Title = "Engineer", PersonId = updated.Id };
        directory.Positions.Add(position);
        directory.Departments.Single().Members.Add(position.Id);

        var review = new OrganizationRefresh(source, directory, DirectoryRefreshScope.Users, person.Id);
        var candidate = RoundTrip(source);
        Require(review.Changes.Count == 2 && review.Apply(candidate, review.Changes) &&
            candidate.People.Single().Id == person.Id && candidate.People.Single().Email == updated.Email &&
            candidate.People.Single().AttributeValues("EmployeeType").Single() == "Advisor" &&
            candidate.Positions.Count == 0 && person.Email == "old@example.test",
            "A user refresh skips an unassigned person, creates a position, or changes the original chart.");
        Require(new OrganizationRefresh(source, directory, DirectoryRefreshScope.Groups).Changes.Count == 0,
            "A groups-only review offers changes to an unassigned person's details.");
    }

    private static void CheckDirectoryReportingGroups()
    {
        var source = MergerFixture();
        var first = source.Departments.Single(item => item.Name == "Company A");
        var second = source.Departments.Single(item => item.Name == "Company B");
        var local = new OrganizationDepartment { Name = "Local Plan" };
        source.Departments.Add(local);
        first.Children.Add(local.Id);
        second.DirectoryId = Guid.NewGuid();
        second.SourcePath = "";
        var casey = source.Positions.Single(item => item.Title == "Engineer");
        var blake = source.Positions.Single(item => second.Managers.Contains(item.Id));
        blake.ManagerPositionId = first.Managers.Single();
        casey.SecondaryManagerPositionIds.Add(blake.Id);
        second.Members.Add(casey.Id);
        local.Members.Add(casey.Id);

        // Neither a dotted-line manager nor a primary manager in a parent group qualifies a placement.
        byte[] before = OrganizationFile.Serialize(source);
        var chart = source.ToChart();
        var levels = OrgLevelConstruction.Levels(chart).ToDictionary(level => level.DocumentId);
        Require(levels[first.Id].oReports.Single().PositionId == casey.Id &&
            levels[local.Id].oReports.Single().PositionId == casey.Id &&
            OrgLevelConstruction.UniqueMembers(levels[second.Id]).Single().PositionId == blake.Id &&
            !levels.Values.Any(level => level.Description == "Shared Services") &&
            before.SequenceEqual(OrganizationFile.Serialize(source)),
            "The chart counts permission-only memberships, hides a manager or local placement, or edits saved data.");

        // A primary manager can be an ordinary member who reports outside the group.
        second.Managers.Clear();
        second.Members.Add(blake.Id);
        casey.SetPrimaryManager(blake.Id);
        levels = OrgLevelConstruction.Levels(source.ToChart(chart)).ToDictionary(level => level.DocumentId);
        Require(levels[first.Id].oReports.Count == 0 && levels[second.Id].oReports.Count == 2 &&
            levels[second.Id].oReports.Single(user => user.PositionId == casey.Id).Manager.PositionId == blake.Id,
            "Changing the primary manager leaves a stale placement or hides a supervisor without a manager role.");

        // Missing and unresolved directory managers leave every membership visible.
        casey.SetPrimaryManager(null);
        int memberships = source.Departments.Count(item => item.Members.Contains(casey.Id));
        foreach (string path in new[] { "", "CN=Outside" })
        {
            casey.SourceManagerPath = path;
            Require(OrgLevelConstruction.Levels(source.ToChart()).Count(level =>
                level.oReports.Any(user => user.PositionId == casey.Id)) == memberships,
                "A missing or unresolved manager hides a directory member.");
        }
    }

    private static void CheckSharedPlacementRemovals()
    {
        var source = RefreshFixture(false);
        var ben = source.Positions.Single(item => item.Title == "Proposed Lead");
        var director = source.Positions.Single(item => item.Title == "Director");
        source.Departments.Single(item => item.Name == "Beta").Managers.Add(ben.Id);
        director.SecondaryManagerPositionIds.Add(ben.Id);
        byte[] before = OrganizationFile.Serialize(source);
        var incoming = OrganizationFile.Deserialize(before);

        // Shared placements are unordered. A role change applies only to the affected container.
        incoming.Departments.Reverse();
        Require(OrganizationComparison.Compare(source, incoming).Count == 0,
            "Reordering containers produces a transfer for a shared position.");
        var beta = incoming.Departments.Single(item => item.Name == "Beta");
        beta.Managers.Remove(ben.Id);
        beta.Members.Add(ben.Id);
        var roles = new OrganizationRefresh(source, incoming, DirectoryRefreshScope.Groups);
        var updated = OrganizationFile.Deserialize(before);
        Require(OrganizationComparison.Compare(source, incoming).Single().Change == "Transfer / Role" &&
            roles.Changes.Single().Incoming == "Member" && roles.Apply(updated, roles.Changes) &&
            OrganizationComparison.Compare(updated, incoming).Count == 0,
            "A shared position loses a placement or retains its old role after a group refresh.");

        incoming.RemovePosition(ben.Id);
        var review = new OrganizationRefresh(source, incoming);
        var removals = review.Changes.Where(item => item.Incoming == "Remove From Container").ToArray();

        // A partial selection preserves the remaining placement and reporting links.
        var candidate = OrganizationFile.Deserialize(before);
        var deletions = new List<OrganizationChange>();
        Require(removals.Length == 2 && review.Apply(candidate, removals.Take(1), deletions) && deletions.Count == 0 &&
            candidate.Departments.Count(item => item.Managers.Contains(ben.Id) ||
                item.Members.Contains(ben.Id)) == 1 &&
            candidate.Positions.Single(item => item.Id == director.Id).SecondaryManagerPositionIds.Contains(ben.Id),
            "Removing one of two placements deletes a shared position or its reporting links.");
        candidate = OrganizationFile.Deserialize(before);
        Require(review.Apply(candidate, removals.Reverse(), deletions) && deletions.Count == 1 &&
            deletions[0].Item == "Ben" && deletions[0].Before == ben.Title && deletions[0].After == "CN=Ben" &&
            candidate.Positions.All(item => item.Id != ben.Id) &&
            candidate.People.All(item => item.Id != ben.PersonId) &&
            !candidate.Positions.Single(item => item.Id == director.Id).SecondaryManagerPositionIds.Contains(ben.Id),
            "Removing every placement leaves the position, occupant, or a reporting link behind.");
    }

    private static void CheckNestedGroupMove()
    {
        var source = RefreshFixture(false);
        var root = source.Departments.Single(item => item.Id == source.RootDepartmentId);
        var beta = source.Departments.Single(item => item.Name == "Beta");
        var destination = new OrganizationDepartment { Name = "Destination", DirectoryId = Guid.NewGuid() };
        root.Children.Add(destination.Id);
        source.Departments.Add(destination);
        var incoming = RoundTrip(source);
        incoming.Departments.Single(item => item.Id == root.Id).Children.Remove(beta.Id);
        incoming.Departments.Single(item => item.Id == destination.Id).Children.Add(beta.Id);
        var review = new OrganizationRefresh(source, incoming);
        var move = review.Changes.Where(item => item.Field == "Nested Container").ToArray();
        foreach (var selected in new[] { move, move.Reverse().ToArray() })
        {
            var candidate = RoundTrip(source);
            Require(move.Length == 2 && review.Apply(candidate, selected) && candidate.RootDepartmentId == root.Id &&
                candidate.Departments.Single(item => item.Children.Contains(beta.Id)).Id == destination.Id,
                "Moving a nested group also places it at the root or creates an unnecessary combined organization.");
        }
    }

    private static void CheckDirectoryRefresh(string output)
    {
        CheckMixedDirectoryIdentities();
        CheckPathOnlyImport();
        CheckUnassignedDirectoryUser();
        CheckDirectoryReportingGroups();
        CheckSharedPlacementRemovals();
        CheckNestedGroupMove();
        var queried = new OrgLevelConstruction.OrgLevel { Description = "Queried Groups", IsVirtualRoot = true };
        var branch = new OrgLevelConstruction.OrgLevel { Description = "Parent", Path = "LDAP://CN=Parent" };
        var nested = new OrgLevelConstruction.OrgLevel { Description = "Nested", Path = "LDAP://CN=Nested" };
        branch.oSubs.Add(nested);
        queried.oSubs.AddRange(new[] { branch, nested });
        var snapshot = OrganizationRefresh.FromDirectoryChart(queried);
        Require(snapshot.Departments.Single(item => item.Id == snapshot.RootDepartmentId).Children.Count == 1 &&
            snapshot.Departments.Count == 3,
            "Querying a group and its parent repeats the nested group at the refresh snapshot root.");
        var source = RefreshFixture(false);
        var incoming = RefreshFixture(true);
        CheckRefreshScopes(source, incoming);
        byte[] before = OrganizationFile.Serialize(source);
        var review = new OrganizationRefresh(source, incoming);
        Require(OrganizationRefresh.CanRefresh(source) && !OrganizationRefresh.CanRefresh(OrganizationDocument.Create()),
            "Refresh is unavailable for linked records or offered on a wholly local organization.");
        var candidate = OrganizationFile.Deserialize(before);
        // A fresh reflection cache can discover fields in a different order between preview and acceptance.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        typeof(OrganizationPosition).GetField(nameof(OrganizationPosition.Title));
        Require(!review.Apply(candidate, new DirectoryChange[0]) && before.SequenceEqual(OrganizationFile.Serialize(candidate)),
            "An empty AD selection changes local data.");
        var email = review.Changes.Single(item => item.Field == "Email");
        Require(review.Apply(candidate, new[] { email }) &&
            candidate.People.Single(item => item.Name == "Ben").Email == "ben.new@example.test" &&
            candidate.Positions.Any(item => item.Title == "Proposed Lead") && candidate.Name == "Alpha Local Name" &&
            before.SequenceEqual(OrganizationFile.Serialize(source)),
            "Applying a selected contact field overwrites unselected local edits or mutates the source document.");

        // A transfer must preserve the original position even when the remove row is selected first.
        candidate = OrganizationFile.Deserialize(before);
        Guid ben = candidate.Positions.Single(item => item.Title == "Proposed Lead").Id;
        Guid localManager = candidate.Positions.Single(item => item.Title == "Proposed Manager").Id;
        var transfer = review.Changes.Where(item => item.Field == "Membership" && item.Item.Contains("Ben"))
            .OrderByDescending(item => item.Incoming.StartsWith("Remove", StringComparison.Ordinal)).ToArray();
        var deletions = new List<OrganizationChange>();
        Require(transfer.Length == 2 && review.Apply(candidate, transfer, deletions) && deletions.Count == 0 &&
            candidate.Departments.Single(item => item.Name == "Beta").Members.Contains(ben) &&
            !candidate.Departments.Single(item => item.Id == source.RootDepartmentId).Members.Contains(ben) &&
            candidate.Positions.Single(item => item.Id == ben).ManagerPositionId == localManager &&
            candidate.Positions.Single(item => item.Id == ben).Title == "Proposed Lead",
            "An AD transfer recreates the person, loses a local reporting line, or changes an unselected title.");

        candidate = OrganizationFile.Deserialize(before);
        var detached = review.Changes.Single(item => item.Field == "Nested Container" && item.Item.EndsWith("Beta"));
        Require(review.Apply(candidate, new[] { detached }) && candidate.IsVirtualRoot &&
            candidate.Departments.Single(item => item.Id == candidate.RootDepartmentId).Children.Count == 2 &&
            candidate.Departments.Any(item => item.Name == "Local Plan") &&
            candidate.Positions.Any(item => item.Id == localManager),
            "Detaching an AD group deletes a local descendant or makes the group unreachable.");
        candidate = OrganizationFile.Deserialize(before);
        Require(review.Apply(candidate, new[] { review.Changes.Single(item =>
                item.Field == "Nested Container" && item.Item.EndsWith("Gamma")) }) &&
            candidate.Departments.Single(item => item.Name == "Gamma").Members.Count == 1 &&
            candidate.People.Any(item => item.Name == "Cara") &&
            candidate.Positions.Single(item => item.Title == "Analyst").ManagerPositionId ==
                candidate.Positions.Single(item => item.Title == "Director").Id,
            "Adding a directory branch loses its members or reporting relationships.");
        candidate = OrganizationFile.Deserialize(before);
        Require(review.Apply(candidate, review.Changes) && candidate.Name == "Alpha From AD" &&
            candidate.Positions.Single(item => item.Id == ben).Title == "Directory Engineer" &&
            candidate.Departments.Any(item => item.Name == "Local Plan") &&
            candidate.Positions.Any(item => item.Id == localManager),
            "A complete reviewed refresh does not apply AD changes or discards local-only records.");
        candidate = OrganizationFile.Deserialize(before);
        candidate.Name = "Edited After Review";
        RequireThrows<InvalidOperationException>(() => review.Apply(candidate, new[] { email }),
            "A stale review can be applied after a local edit.");
        Require(candidate.People.Single(item => item.Name == "Ben").Email == "ben.local@example.test",
            "A stale review overwrites more recent work.");

        CheckRefreshDialog(review, output);
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var window = new MainWindow(false)
        {
            ConfirmSaveChanges = () => MessageBoxResult.No, ShowInTaskbar = false, Left = -2000, Top = -2000
        };
        string directory = Path.Combine(output, "Refresh");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "Refresh.staffmap");
        File.WriteAllBytes(path, before);
        try
        {
            window.Show();
            Complete(window.OpenDocumentAsync(path));
            Require(window.Document != null, "The refresh fixture could not be opened.");
            CheckRefreshCommands(window, output);
            review = new OrganizationRefresh(window.Document, incoming);
            var apply = window.ApplyDirectoryRefreshAsync(review, review.Changes.Where(item => item.Field == "Email").ToArray());
            Complete(apply);
            Require(apply.Result && window.DocumentDirty &&
                window.Document.People.Single(item => item.Name == "Ben").Email == "ben.new@example.test",
                "Reviewed AD changes do not commit as an edit.");
            Complete(window.UndoEditAsync());
            Require(before.SequenceEqual(OrganizationFile.Serialize(window.Document)), "Undo cannot restore a directory refresh.");
            Complete(window.UndoEditAsync(true));
            Require(window.Document.People.Single(item => item.Name == "Ben").Email == "ben.new@example.test",
                "Redo does not reapply the selected directory changes.");
            apply = window.ApplyDirectoryRefreshAsync(review, review.Changes.ToArray());
            Complete(apply);
            Require(!apply.Result, "A review from an earlier document instance is accepted.");

            // Directory failure and invalid combinations must leave both data and edit history intact.
            byte[] unchanged = OrganizationFile.Serialize(window.Document);
            window.ReadDirectoryChanges = (document, scope, target) =>
                throw new IOException("Directory unavailable");
            var failed = window.RefreshDirectoryAsync();
            Complete(failed);
            Require(!failed.Result && unchanged.SequenceEqual(OrganizationFile.Serialize(window.Document)) &&
                ((TextBlock)window.FindName("oStatusText")).Text.Contains("unchanged"),
                "A failed AD read replaces or partially updates the open chart.");
            var cycle = AuthoringChange(window, document =>
            {
                Guid ada = document.Positions.Single(item => item.Title == "Director").Id;
                document.Positions.Single(item => item.Id == ben).ManagerPositionId = null;
                document.Positions.Single(item => item.Id == ada).ManagerPositionId = ben;
                return true;
            });
            Complete(cycle);
            Require(cycle.Result, "The reporting conflict fixture was rejected.");
            review = new OrganizationRefresh(window.Document, incoming);
            unchanged = OrganizationFile.Serialize(window.Document);
            apply = window.ApplyDirectoryRefreshAsync(review,
                review.Changes.Where(item => item.Field == "Primary Manager" && item.Item.StartsWith("Ben")).ToArray());
            Complete(apply);
            Require(!apply.Result && unchanged.SequenceEqual(OrganizationFile.Serialize(window.Document)),
                "A selectively accepted reporting cycle partially updates the chart.");

            // Cancel and accept the same last-placement selection through the actual review window.
            Complete(AuthoringChange(window, document =>
            {
                document.Departments.Single(item => item.Name == "Beta").Members.Add(ben);
                return true;
            }));
            unchanged = OrganizationFile.Serialize(window.Document);
            var withoutBen = RoundTrip(window.Document);
            withoutBen.RemovePosition(ben);
            review = new OrganizationRefresh(window.Document, withoutBen);
            var removals = review.Changes.Where(item => item.Incoming == "Remove From Container").ToArray();
            Require(removals.Length == 2, "The shared position is missing a placement in the review.");
            foreach (bool accept in new[] { false, true })
            {
                OrganizationChange[] shown = null;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
                timer.Tick += (sender, args) =>
                {
                    var dialog = window.OwnedWindows.OfType<ExchangeReviewDialog>().FirstOrDefault();
                    if (dialog == null) return;
                    timer.Stop();
                    shown = ((DataGrid)dialog.FindName("oChanges")).Items.Cast<OrganizationChange>().ToArray();
                    if (accept) Click(dialog, "oAccept");
                    else dialog.DialogResult = false;
                };
                timer.Start();
                try
                {
                    apply = window.ApplyDirectoryRefreshAsync(review, removals);
                    Complete(apply);
                }
                finally { timer.Stop(); }
                Require(shown?.Length == 1 && shown[0].Item == "Ben" && shown[0].Before == "Proposed Lead" &&
                    apply.Result == accept && (accept ? window.Document.Positions.All(item => item.Id != ben) :
                        unchanged.SequenceEqual(OrganizationFile.Serialize(window.Document))),
                    "The removal confirmation omits an affected position or fails to honor the decision.");
            }
            Complete(window.UndoEditAsync());
            Require(unchanged.SequenceEqual(OrganizationFile.Serialize(window.Document)),
                "Undo after confirming last-placement removal does not restore the chart and reporting links.");
        }
        finally
        {
            window.Close();
            DrainPresenceEvents();
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private static void CheckRefreshScopes(OrganizationDocument source, OrganizationDocument incoming)
    {
        var ben = source.People.Single(person => person.Name == "Ben");
        var beta = source.Departments.Single(group => group.Name == "Beta");
        var selected = new OrganizationRefresh(source, incoming, DirectoryRefreshScope.Groups, beta.Id);
        var candidate = RoundTrip(source);
        Require(selected.Changes.Single().Field == "Membership" && selected.Apply(candidate, selected.Changes) &&
            candidate.Departments.Single(group => group.Id == beta.Id).Members.Count == 1 &&
            candidate.Departments.Single(group => group.Id == source.RootDepartmentId).Members.Count == 1 &&
            candidate.People.Single(person => person.Id == ben.Id).Email == ben.Email,
            "Refreshing one group changes another placement or overwrites existing user details.");
        var groups = new OrganizationRefresh(source, incoming, DirectoryRefreshScope.Groups);
        candidate = RoundTrip(source);
        Require(groups.Apply(candidate, groups.Changes) && candidate.People.Any(person => person.Name == "Cara") &&
            candidate.Departments.Single(group => group.Id == source.RootDepartmentId).Members.Count == 0 &&
            candidate.Positions.Any(position => position.Title == "Proposed Lead"),
            "Refreshing all groups loses membership additions, removals, or a retained user's position.");

        // A one-person directory read can identify a manager in another charted group by distinguished name.
        var single = new OrgLevelConstruction.OrgLevel { Description = "User Data" };
        single.oReports.Add(new UserStruct { DirectoryId = ben.DirectoryId, SourcePath = ben.SourcePath,
            Name = ben.Name, DisplayName = ben.DisplayName, Email = "ben.personal@example.test",
            ManagerSourcePath = "CN=Ada", Title = "Engineer" });
        var users = new OrganizationRefresh(source, OrganizationDocument.FromChart(single),
            DirectoryRefreshScope.Users, ben.Id);
        candidate = RoundTrip(source);
        Require(users.Apply(candidate, users.Changes) &&
            candidate.Positions.Single(position => position.PersonId == ben.Id).ManagerPositionId ==
                candidate.Positions.Single(position => position.Title == "Director").Id &&
            candidate.People.Single(person => person.Id == ben.Id).Email == "ben.personal@example.test" &&
            candidate.Departments.Count == source.Departments.Count && candidate.People.Count == source.People.Count &&
            !candidate.Departments.Single(group => group.Id == beta.Id).Members.Any(),
            "Refreshing one user loses an existing manager outside the snapshot or changes group membership.");
        var allUsers = new OrganizationRefresh(source, incoming, DirectoryRefreshScope.Users);
        Require(allUsers.Changes.Any(change => change.Field == "Job Title") &&
            allUsers.Changes.All(change => change.Field != "Membership" && change.Field != "Nested Container" &&
                change.Field != "Container Name"), "The user review includes changes to groups.");
    }

    private static void CheckRefreshCommands(MainWindow window, string output)
    {
        var chart = window.Document;
        var ben = chart.People.Single(person => person.Name == "Ben");
        Guid positionId = chart.Positions.Single(position => position.PersonId == ben.Id).Id;
        ((ComboBox)window.FindName("oBuildPosition")).SelectedValue = positionId;
        var groupButton = (RibbonButton)window.FindName("oRefreshGroup");
        var userButton = (RibbonButton)window.FindName("oRefreshUser");
        var build = (RibbonTab)window.FindName("oBuildTab");
        build.IsSelected = true;
        window.WindowState = WindowState.Normal;
        window.Width = 1180;
        window.UpdateLayout();
        CheckRibbonCaptions(build);
        Render((Ribbon)window.FindName("oRibbon"), Path.Combine(output, "Refresh-Selection.png"), 144);
        Require(groupButton.Visibility == Visibility.Visible && userButton.Visibility == Visibility.Visible &&
            ((RibbonMenuButton)window.FindName("oRefreshData")).Visibility == Visibility.Visible,
            "Linked chart selections do not expose the group and user refresh commands.");

        // Exercise the toolbar and person-card actions without contacting AD or applying any changes.
        DirectoryRefreshScope? requested = null;
        Guid? requestedId = null;
        window.ReadDirectoryChanges = (source, scope, id) =>
        {
            requested = scope;
            requestedId = id;
            return OrganizationDocument.Create();
        };
        void CheckClick(FrameworkElement command, RoutedEvent click, DirectoryRefreshScope scope, Guid? id)
        {
            requested = null;
            command.RaiseEvent(new RoutedEventArgs(click, command));
            WaitForEdit(window);
            Require(requested == scope && requestedId == id && ReferenceEquals(chart, window.Document),
                "A refresh command read the wrong record or changed the chart without a selection.");
        }
        CheckClick(groupButton, RibbonButton.ClickEvent, DirectoryRefreshScope.Groups, chart.RootDepartmentId);
        CheckClick(userButton, RibbonButton.ClickEvent, DirectoryRefreshScope.Users, ben.Id);
        CheckClick((RibbonMenuItem)window.FindName("oRefreshAllGroups"), MenuItem.ClickEvent,
            DirectoryRefreshScope.Groups, null);
        CheckClick((RibbonMenuItem)window.FindName("oRefreshAllUsers"), MenuItem.ClickEvent,
            DirectoryRefreshScope.Users, null);
        var canvas = (Canvas)window.FindName("oCanvas");
        var personCard = Descendants<OrgIndividual>(canvas)
            .Single(card => card.UserStructSource.PositionId == positionId);
        var menu = new ContextMenu();
        window.AddAuthoringMenuItems(menu, personCard);
        CheckClick(menu.Items.OfType<MenuItem>().Single(item => (string)item.Header == "Refresh User..."),
            MenuItem.ClickEvent, DirectoryRefreshScope.Users, ben.Id);
        var group = Descendants<OrgLevelControl>(canvas)
            .Single(card => card.Organization.DocumentId == chart.RootDepartmentId);
        menu = new ContextMenu();
        window.AddAuthoringMenuItems(menu, group);
        CheckClick(menu.Items.OfType<MenuItem>().Single(item => (string)item.Header == "Refresh Group..."),
            MenuItem.ClickEvent, DirectoryRefreshScope.Groups, chart.RootDepartmentId);

        var chooser = (ComboBox)window.FindName("oBuildDepartment");
        chooser.SelectedValue = chart.Departments.Single(item => item.Name == "Local Plan").Id;
        Require(groupButton.Visibility == Visibility.Collapsed && userButton.Visibility == Visibility.Collapsed,
            "A local container or vacant position offers an AD refresh.");
        chooser.SelectedValue = chart.RootDepartmentId;
    }

    private static void CheckRefreshDialog(OrganizationRefresh review, string output)
    {
        foreach (string mode in new[] { "Light", "Dark" })
        {
            AppTheme.Apply(mode, false, false);
            var dialog = new RefreshReviewDialog(review.Changes)
                { WindowStartupLocation = WindowStartupLocation.Manual, Left = -2000, Top = -2000 };
            dialog.Loaded += (sender, args) => dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
            new Action(() =>
            {
                var list = (ListBox)dialog.FindName("oChanges");
                var filter = (TextBox)dialog.FindName("oFilter");
                var apply = (Button)dialog.FindName("oApply");
                Require(dialog.SelectedChanges.Length == 0 && !apply.IsEnabled,
                    "AD changes are automatically accepted without a baseline or empty selection is enabled.");
                var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
                row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
                Require(dialog.SelectedChanges.Length == 1 && apply.IsEnabled &&
                    Descendants<CheckBox>(row).Single().IsChecked == true,
                    "Clicking an AD change does not check the row and enable Apply.");
                filter.Text = "No matching change";
                Require(list.Items.Count == 0 && dialog.SelectedChanges.Length == 1 && apply.IsEnabled,
                    "Filtering discards a reviewed selection.");
                filter.Clear();
                DrainPresenceEvents();
                Require(list.SelectedItems.Count == 1, "Clearing the review filter loses its checked state.");
                var first = dialog.SelectedChanges.Single();
                filter.Text = "Membership";
                var expected = list.Items.Cast<DirectoryChange>().Concat(new[] { first }).Distinct().ToArray();
                Click(dialog, "oSelectShown");
                Require(list.Items.Count > 0 && dialog.SelectedChanges.Length == expected.Length &&
                    expected.All(dialog.SelectedChanges.Contains),
                    "Selecting the displayed changes loses earlier selections or skips a visible membership.");
                filter.Clear();
                dialog.UpdateLayout();
                Render(dialog, Path.Combine(output, mode + "-Refresh.png"), 96);
                dialog.FontSize = 18;
                dialog.Width = dialog.MinWidth;
                dialog.Height = dialog.MinHeight;
                DrainPresenceEvents();
                var content = (FrameworkElement)dialog.Content;
                Point bottom = apply.TranslatePoint(new Point(apply.ActualWidth, apply.ActualHeight), content);
                Require(bottom.X <= content.ActualWidth && bottom.Y <= content.ActualHeight && list.ActualHeight > 0,
                    "Larger text or a narrow review window clips its actions.");
                Click(dialog, "oApply");
            }));
            try { Require(dialog.ShowDialog() == true, "The review dialog does not return its explicit selection."); }
            finally { dialog.Close(); }
        }
        AppTheme.Apply("Light", false, false);
    }
}
