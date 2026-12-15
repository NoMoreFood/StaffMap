using StaffMap;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

internal static partial class StaffMapChecks
{
    private static OrganizationDocument ExchangeFixture()
    {
        var document = OrganizationDocument.Create();
        document.Name = "Research, \"Design\"\r\nRenée 李";
        var root = document.Departments[0];
        root.Name = "Research Team ";
        root.DirectoryId = Guid.NewGuid();
        var operations = new OrganizationDepartment { Name = "Operations", DirectoryId = Guid.NewGuid() };
        var shared = new OrganizationDepartment { Name = "Shared Services", DirectoryId = Guid.NewGuid() };
        shared.Notes = new[] { "=Budget for \"R&D\", including equipment", "Contact Renée 李" };
        document.Departments.AddRange(new[] { operations, shared });
        root.Children.AddRange(new[] { operations.Id, shared.Id });
        operations.Children.Add(shared.Id);
        var leader = new OrganizationPerson
        {
            Name = "=Formula Name", DisplayName = "'Quoted Person", DirectoryId = Guid.NewGuid(),
            Email = "name@example.test", Site = "East", Location = "Office 201",
            Company = "Company", Telephone = "+1 555 0100"
        };
        var worker = new OrganizationPerson
        {
            Name = "Renée 李", DisplayName = "Renée 李", DirectoryId = Guid.NewGuid(), Site = "West"
        };
        document.People.AddRange(new[] { leader, worker, new OrganizationPerson { Name = "Unassigned" } });
        var chief = new OrganizationPosition { Title = "Director", PersonId = leader.Id };
        var job = new OrganizationPosition { Title = "Designer", PersonId = worker.Id, ManagerPositionId = chief.Id };
        var vacancy = new OrganizationPosition
        {
            Title = "Advisor", ManagerPositionId = chief.Id, SourceManagerPath = "CN=Director"
        };
        job.SecondaryManagerPositionIds.Add(vacancy.Id);
        document.Positions.AddRange(new[] { chief, job, vacancy });
        root.Managers.Add(chief.Id);
        operations.Managers.Add(vacancy.Id);
        operations.Members.Add(job.Id);
        shared.Members.Add(job.Id);
        document.Legend.Add(new OrganizationLegendEntry { Key = "R&D", Value = "Research, design\n& delivery" });
        document.Validate();
        return document;
    }

    private static void CheckExchange(string output)
    {
        string directory = System.IO.Path.Combine(output, "Exchange");
        Directory.CreateDirectory(directory);
        var original = ExchangeFixture();
        string csv = OrganizationCsv.Export(original);
        var roundtrip = OrganizationCsv.Parse(csv);
        Require(OrganizationComparison.Compare(original, roundtrip).Count == 0 &&
            roundtrip.People.Count == original.People.Count && roundtrip.Positions[1].SecondaryManagerPositionIds
                .SequenceEqual(original.Positions[1].SecondaryManagerPositionIds),
            "CSV roundtrip changes people, vacancies, shared placements, or dotted reporting lines.");
        Require(csv.Contains("\"'=Formula Name\"") && csv.Contains("\"'+1 555 0100\"") &&
            roundtrip.People[0].Name == original.People[0].Name &&
            roundtrip.People[0].DisplayName == "'Quoted Person" &&
            roundtrip.Name == original.Name && roundtrip.Legend.Single().Value == original.Legend.Single().Value &&
            roundtrip.Departments[2].Notes.SequenceEqual(original.Departments[2].Notes),
            "CSV quoting, Unicode, multiline text, or formula escaping is not reversible.");
        Require(OrganizationCsv.Parse(csv.Replace("\"False\"", "\" true \"")).IsVirtualRoot,
            "A valid CSV Boolean with whitespace changes its meaning.");
        var spaced = OrganizationCsv.Parse(csv.Replace("\"Organization\"", "\" Organization \""));
        Require(spaced.People[0].Name == original.People[0].Name &&
            spaced.People[0].Telephone == original.People[0].Telephone,
            "Whitespace in the Organization row type leaves spreadsheet escapes in contact data.");
        string reordered = "NAME,Format,Id,type\r\n'=Team,,root,dEPARTMENT\r\n" +
            "'+Alex,,alex,PERSON\r\n'=Team,StaffMap/1,root,Organization\r\n";
        var lateFormat = OrganizationCsv.Parse(reordered);
        Require(lateFormat.Departments.Single().Name == "=Team" && lateFormat.People.Single().Name == "+Alex",
            "Reordered CSV columns or a trailing format marker leave earlier records escaped.");
        RequireThrows<InvalidDataException>(() => OrganizationCsv.Parse(reordered.Replace(",,alex", ",bad,alex")),
            "Reordered CSV columns let a person supply an organization-only field.");
        var malformedUnicode = RoundTrip(original);
        malformedUnicode.People[0].Name = "\ud800";
        RequireThrows<EncoderFallbackException>(() => OrganizationCsv.Export(malformedUnicode),
            "CSV export silently replaces malformed Unicode characters.");
        string path = System.IO.Path.Combine(directory, "StaffMap.csv");
        OrganizationCsv.Write(path, original);
        OrganizationCsv.Write(path, original);
        Require(OrganizationComparison.Compare(original, OrganizationCsv.Read(path)).Count == 0 &&
            !Directory.EnumerateFiles(directory, "*.tmp").Any(), "CSV overwrite loses data or leaves staging files.");
        string utf16 = System.IO.Path.Combine(directory, "Unicode.csv");
        File.WriteAllText(utf16, csv, Encoding.Unicode);
        Require(OrganizationCsv.Read(utf16).Name == original.Name, "UTF-16 CSV is not detected automatically.");
        string simple = "Type,Id,Name,ChildIds,MemberIds,PersonId,Title,ManagerId\r\n" +
            "Organization,root,Company,,,,,\r\nDepartment,root,Company,,staff,,,\r\n" +
            "Person,alice,Alice,,,,,\r\nPosition,staff,,, ,alice,Engineer,\r\n";

        // Unmarked CSV may come from the Windows code page. A Unicode mark always requires valid Unicode.
        byte[] legacy = Encoding.ASCII.GetBytes(simple);
        legacy[simple.IndexOf("Company", StringComparison.Ordinal)] = 0xe9;
        File.WriteAllBytes(utf16, legacy);
        Require(OrganizationCsv.Read(utf16).Name == Encoding.Default.GetString(new byte[] { 0xe9 }) + "ompany",
            "An unmarked CSV loses names from the Windows code page.");
        File.WriteAllBytes(utf16, Encoding.UTF8.GetPreamble().Concat(legacy).ToArray());
        RequireThrows<DecoderFallbackException>(() => OrganizationCsv.Read(utf16),
            "A damaged Unicode CSV is silently reinterpreted in the Windows code page.");

        var aliases = OrganizationCsv.Parse(simple);
        Require(aliases.Positions.Single().PersonId == aliases.People.Single().Id &&
            aliases.Departments.Single().Members.Single() == aliases.Positions.Single().Id &&
            OrganizationCsv.Parse(simple).RootDepartmentId == aliases.RootDepartmentId,
            "Readable CSV identity aliases are inconsistent between imports or relationships.");
        foreach (string bad in new[]
        {
            csv.Replace("Type,Id,Name", "Type,Type,Name"), csv.Replace("Type,Id,Name", "Type,Id,Unknown"),
            csv.Replace(",Office,", ",Location,"),
            csv.Replace(original.Positions[0].Id.ToString(), Guid.Empty.ToString()), "Type,Id,Name\n\"unterminated",
            "Type,Id,Name\nOrganization,root,\"bad\"text", "Type,Id,Name\nOrganization,root,Name,Extra",
            simple.Replace("Department,root,Company,,staff", "Department,root,Company,root,staff"),
            simple.Replace("MemberIds", "SecondaryManagerIds"), simple.Replace(" ,alice,Engineer", " ,missing,Engineer")
        })
        {
            RequireThrows<InvalidDataException>(() => OrganizationCsv.Parse(bad),
                "Malformed or disconnected CSV was accepted.");
        }
        string excessive = System.IO.Path.Combine(directory, "Oversized.csv");
        using (var stream = File.Create(excessive)) stream.SetLength(64L * 1024 * 1024 + 1);
        try
        {
            RequireThrows<InvalidDataException>(() => OrganizationCsv.Read(excessive),
                "CSV reads are not bounded before allocation.");
        }
        finally { File.Delete(excessive); }

        var relinked = RoundTrip(original);
        relinked.IsVirtualRoot = true;
        relinked.Departments[1].DirectoryId = Guid.Empty;
        relinked.Departments[1].SourcePath = "LDAP://CN=Operations";
        relinked.People[0].DirectoryId = Guid.NewGuid();
        relinked.People[0].SourcePath = "CN=Director";
        relinked.People[0].SipAddress = "sip:director@example.test";
        relinked.Positions[1].SourceManagerPath = "CN=Director";
        var links = OrganizationComparison.Compare(original, relinked);
        Require(links.Select(item => item.Change).OrderBy(value => value).SequenceEqual(
            new[] { "Container Directory ID", "Container Directory Path", "Directory ID", "Directory Manager Path",
                "Directory Path", "SIP Address", "Virtual Root" }.OrderBy(value => value)) &&
            links.Single(change => change.Change == "Directory ID").After == relinked.People[0].DirectoryId.ToString(),
            "Chart comparison misses changes to directory links or the virtual root.");

        var modified = RoundTrip(original);
        modified.Positions[1].Title = "Senior Designer";
        modified.Positions[1].ManagerPositionId = modified.Positions[2].Id;
        modified.Positions[1].SecondaryManagerPositionIds.Clear();
        modified.Departments[1].Members.Clear();
        modified.Departments[0].Members.Add(modified.Positions[1].Id);
        modified.Departments[2].Name = "Shared Studio";
        modified.Departments[2].Notes = new[] { "Review the equipment budget." };
        modified.People[1].Site = "North";
        modified.People[1].Location = "Building B";
        modified.People.RemoveAll(item => item.Name == "Unassigned");
        modified.People.Add(new OrganizationPerson { Name = "Incoming Unassigned" });
        var added = new OrganizationPosition { Title = "Coordinator" };
        modified.Positions.Add(added);
        modified.Departments[0].Members.Add(added.Id);
        var changes = OrganizationComparison.Compare(original, modified);
        foreach (string kind in new[] { "Title", "Reporting Manager", "Dotted-Line Managers", "Transfer / Role",
            "Container Name", "Container Notes", "Site", "Office", "Added Position", "Removed Person", "Added Person" })
            Require(changes.Count(item => item.Change == kind) == 1,
                "Chart comparison omitted or duplicated " + kind + ".");
        Require(changes.Single(item => item.Change == "Added Position").After == "Coordinator (Vacant)" &&
            OrganizationComparison.Compare(modified, original).Single(item => item.Change == "Removed Position")
                .Before == "Coordinator (Vacant)", "Chart comparison omits or repeats a vacant position's title.");
        Require(changes.Single(item => item.Change == "Removed Person").Before == "Unassigned" &&
            changes.Single(item => item.Change == "Added Person").After == "Incoming Unassigned",
            "Chart comparison omits the identities of added or removed unassigned people.");
        var reimported = RoundTrip(original);
        RemapExchangeIds(reimported);
        var importedChanges = OrganizationComparison.Compare(original, reimported);
        Require(importedChanges.All(item => item.Change == "Added Position" ||
            item.Change == "Removed Position" || item.Change == "Dotted-Line Managers" ||
            item.Change == "Reporting Manager" || item.Item == "Unassigned" &&
                (item.Change == "Added Person" || item.Change == "Removed Person")),
            "Independent directory imports produce false person, container, title, or transfer changes.");
        Require(importedChanges.Count(item => item.Item == "Unassigned") == 2,
            "Unassigned people without a shared identity are incorrectly matched across independent imports.");
        // Vacancies have no directory identity; occupied positions still match across independently generated IDs.
        Require(importedChanges.Count(item => item.Change == "Added Position") == 1,
            "Independent directory imports fail to match occupied positions by directory identity.");

        // Matching an ambiguous sign-in name could attribute one person's changes to another.
        var ambiguous = OrganizationDocument.Create();
        ambiguous.People.Add(new OrganizationPerson { Name = "Alex", UserPrincipalName = "alex@example.test" });
        ambiguous.People.Add(new OrganizationPerson { Name = "Pat", UserPrincipalName = "ALEX@example.test" });
        var single = RoundTrip(ambiguous);
        single.People.RemoveAt(1);
        single.People[0].Id = Guid.NewGuid();
        Require(OrganizationComparison.Compare(ambiguous, single).Count(item => item.Change == "Removed Person") == 2 &&
            OrganizationComparison.Compare(single, ambiguous).Count(item => item.Change == "Added Person") == 2,
            "An ambiguous identity matches an unrelated person across imports.");
        CheckExchangeWindows(directory, original, path, changes);
    }

    private static void RemapExchangeIds(OrganizationDocument document)
    {
        var departments = document.Departments.ToDictionary(item => item.Id, item => Guid.NewGuid());
        var people = document.People.ToDictionary(item => item.Id, item => Guid.NewGuid());
        var positions = document.Positions.ToDictionary(item => item.Id, item => Guid.NewGuid());
        document.RootDepartmentId = departments[document.RootDepartmentId];
        foreach (var item in document.Departments)
        {
            item.Id = departments[item.Id];
            item.Children = item.Children.Select(id => departments[id]).ToList();
            item.Managers = item.Managers.Select(id => positions[id]).ToList();
            item.Members = item.Members.Select(id => positions[id]).ToList();
        }
        foreach (var item in document.People) item.Id = people[item.Id];
        foreach (var item in document.Positions)
        {
            item.Id = positions[item.Id];
            if (item.PersonId.HasValue) item.PersonId = people[item.PersonId.Value];
            if (item.ManagerPositionId.HasValue) item.ManagerPositionId = positions[item.ManagerPositionId.Value];
            item.SecondaryManagerPositionIds = item.SecondaryManagerPositionIds.Select(id => positions[id]).ToList();
        }
    }

    private static void CheckExchangeWindows(string output, OrganizationDocument document, string csvPath,
        List<OrganizationChange> changes)
    {
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var window = new MainWindow(false)
        {
            ConfirmSaveChanges = () => MessageBoxResult.No, WindowState = WindowState.Normal,
            ShowInTaskbar = false, ShowActivated = false, Left = -2000, Top = -2000
        };
        try
        {
            window.Show();
            Complete(window.NewDocumentAsync());
            var previous = window.Document;
            var canceled = window.ImportCsvAsync(csvPath, candidate => false);
            Complete(canceled);
            Require(!canceled.Result && ReferenceEquals(previous, window.Document),
                "Canceling CSV preview changes the project.");
            window.ConfirmSaveChanges = () => MessageBoxResult.Cancel;
            var declined = window.ImportCsvAsync(csvPath, candidate => true);
            Complete(declined);
            Require(!declined.Result && ReferenceEquals(previous, window.Document),
                "Canceling the save decision imports CSV.");
            window.ConfirmSaveChanges = () => MessageBoxResult.No;
            string invalid = System.IO.Path.Combine(output, "Invalid.csv");
            File.WriteAllText(invalid, "Not an organization");
            bool reviewedInvalid = false;
            var failed = window.ImportCsvAsync(invalid, candidate => { reviewedInvalid = true; return true; });
            Complete(failed);
            Require(!failed.Result && !reviewedInvalid && ReferenceEquals(previous, window.Document),
                "Invalid CSV reaches preview or changes the open chart.");
            var imported = window.ImportCsvAsync(csvPath, candidate => true);
            Complete(imported);
            Require(imported.Result && window.DocumentDirty &&
                OrganizationComparison.Compare(document, window.Document).Count == 0,
                "Accepted CSV does not open the validated organization as an unsaved project.");
            var root = window.Document.Departments.Single(item => item.Id == window.Document.RootDepartmentId);
            var editor = new ChartEntryDialog(window.Document, root.Id, root);
            ((TextBox)editor.FindName("oNotes")).Text = "Planning";
            SaveEntry(window, editor);
            Require(window.Document.Name == document.Name && window.Document.Departments[0].Name == root.Name &&
                window.Document.Departments[0].Notes.Single() == "Planning",
                "Editing the root's notes overwrites a name imported from CSV.");
            var vacancy = window.Document.Positions.Single(item => !item.PersonId.HasValue);
            var department = window.Document.Departments.Single(item => item.Managers.Contains(vacancy.Id));
            editor = new ChartEntryDialog(window.Document, department.Id, vacancy, true);
            Require(editor.PrepareChange() && editor.Change == null,
                "Saving an untouched CSV vacancy changes its directory manager path.");
            editor.Close();
            foreach (string theme in new[] { "Light", "Dark" })
            {
                AppTheme.Apply(theme, false, false);
                var dialog = new ExchangeReviewDialog("Compare Charts", "Saved chart → current chart", changes)
                {
                    Owner = window, WindowStartupLocation = WindowStartupLocation.Manual,
                    ShowActivated = false, Left = -2000, Top = -2000
                };

                // The dialog focuses its filter on load, even when shown offscreen without activation.
                var filter = (TextBox)dialog.FindName("oFilter");
                filter.Focusable = false;
                dialog.Show();
                DrainPresenceEvents();
                dialog.UpdateLayout();
                var grid = (DataGrid)dialog.FindName("oChanges");
                Require(grid.IsReadOnly && !grid.CanUserAddRows && !grid.CanUserDeleteRows,
                    "Chart comparison permits edits.");
                Require(grid.Items.Count == changes.Count,
                    $"Chart comparison shows {grid.Items.Count} of {changes.Count} changes before filtering.");
                Require(grid.Columns.Sum(column => column.ActualWidth) >= grid.ActualWidth - 30,
                    "The review columns leave unused space and unnecessarily truncate changes.");
                filter.Text = "senior";
                Require(grid.Items.Count == 1, "Chart comparison cannot filter by a changed value.");
                filter.Clear();
                DrainPresenceEvents();
                dialog.UpdateLayout();
                Require(grid.Items.Count == changes.Count, "Clearing the comparison filter did not restore all rows.");
                Render(dialog, System.IO.Path.Combine(output, theme + "-Comparison.png"), 144);
                dialog.FontSize = 18;
                dialog.Width = dialog.MinWidth;
                dialog.Height = dialog.MinHeight;
                dialog.UpdateLayout();
                var close = (Button)dialog.FindName("oCancel");
                var content = (FrameworkElement)dialog.Content;
                Point bottom = close.TranslatePoint(new Point(close.ActualWidth, close.ActualHeight), content);
                Require(bottom.X <= content.ActualWidth && bottom.Y <= content.ActualHeight && grid.ActualHeight > 0,
                    "The comparison dialog clips its Close action or rows at large text sizes.");
                dialog.Close();
            }
            var preview = new ExchangeReviewDialog("Import CSV", "Review the organization before importing.",
                Enumerable.Range(0, 1500).Select(index => changes[index % changes.Count]), ExchangeReviewMode.Import)
            {
                Owner = window, WindowStartupLocation = WindowStartupLocation.Manual, Left = -2000, Top = -2000
            };
            preview.Loaded += (sender, args) => preview.Dispatcher.BeginInvoke(new Action(() =>
            {
                var grid = (DataGrid)preview.FindName("oChanges");
                Require(grid.Items.Count == 1500 && Descendants<DataGridRow>(grid).Count() < 100,
                    "A large CSV preview renders every row instead of virtualizing its list.");
                Click(preview, "oAccept");
            }));
            Require(preview.ShowDialog() == true, "CSV preview does not accept through its Import button.");
        }
        finally
        {
            window.ConfirmSaveChanges = () => MessageBoxResult.No;
            window.Close();
            AppTheme.Apply("Light", false, false);
            SynchronizationContext.SetSynchronizationContext(previousContext);
            DrainPresenceEvents();
        }
    }
}
