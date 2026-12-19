using StaffMap;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Ribbon;
using System.Windows.Threading;
using System.Xml;

internal static partial class StaffMapChecks
{
    private static void CheckDocuments(string output)
    {
        string directory = System.IO.Path.Combine(output, "Documents");
        Directory.CreateDirectory(directory);
        var root = new OrgLevelConstruction.OrgLevel { Description = "Research & Development", Path = "Root" };
        var left = new OrgLevelConstruction.OrgLevel { Description = "Engineering", Path = "Left" };
        var right = new OrgLevelConstruction.OrgLevel { Description = "Operations", Path = "Right" };
        var shared = new OrgLevelConstruction.OrgLevel { Description = "Shared Services", Path = "Shared" };
        root.oSubs.AddRange(new[] { left, right });
        left.oSubs.Add(shared);
        right.oSubs.Add(shared);
        var person = User("Renée 李 (ADV)", "Company", "Site");
        person.Name = "Renée 李 [West]";
        person.DirectoryId = Guid.NewGuid();
        person.Title = "Advisor";
        person.Location = "Office 201";
        person.SetPresence(6500, "Busy");
        root.oManagers.Add(person);
        shared.oReports.Add(new UserStruct
        {
            DirectoryId = person.DirectoryId, DisplayName = person.DisplayName, Title = person.Title
        });
        root.NameRules = NameRules(@"<displayNameRules>
            <annotation attribute='title' pattern='Advisor' suffix=' (ADV)'>
                <description>Advisor</description>
            </annotation>
        </displayNameRules>");
        var document = OrganizationDocument.FromChart(root);
        Require(document.People.Count == 1 && document.Positions.Count == 1 && document.Departments.Count == 4,
            "Capturing shared memberships duplicates people, positions, or departments.");
        Require(document.People[0].Name == person.Name && document.People[0].DisplayName == person.DisplayName &&
            document.People[0].Location == person.Location,
            "Capturing a chart loses the raw name or display annotations.");
        var vacancy = new OrganizationPosition { Title = "Director", ManagerPositionId = document.Positions[0].Id };
        document.Positions.Add(vacancy);
        document.Departments[0].Members.Add(vacancy.Id);
        var unassigned = new OrganizationPerson { Name = "Unassigned Person", DisplayName = "Unassigned Person" };
        document.People.Add(unassigned);
        string path = System.IO.Path.Combine(directory, "Round Trip.staffmap");
        using (var file = OrganizationFile.Create(path)) file.Save(document);

        OrganizationDocument opened;
        using (OrganizationFile.Open(path, out opened))
        {
            Require(opened.RootDepartmentId == document.RootDepartmentId && opened.People.Count == 2 &&
                opened.ToChart().oManagers.Single().Location == person.Location &&
                opened.Positions.Single(item => item.Id == vacancy.Id).PersonId == null &&
                opened.Positions.Single(item => item.Id == vacancy.Id).ManagerPositionId == document.Positions[0].Id,
                "A project loses identities, unassigned people, vacancies, or reporting relationships.");
            var chart = opened.ToChart();
            Require(ReferenceEquals(chart.oSubs[0].oSubs[0], chart.oSubs[1].oSubs[0]) &&
                ReferenceEquals(chart.oManagers[0], chart.oSubs[0].oSubs[0].oReports[0]),
                "Reopening a project loses shared department or person identity.");
            Require(OrgLevelConstruction.UniqueMembers(chart).Count() == 1 && chart.oReports[0].IsVacant &&
                chart.oReports[0].DisplayName.Contains("Vacant"),
                "Reopening a vacancy displays it as an occupied position or counts it as a person.");
            Require(chart.DepthBelow == 2 && chart.Legend.Single().Value == "Advisor" &&
                ReferenceEquals(chart.Legend, chart.oSubs[0].Legend) &&
                chart.oManagers[0].PresenceText == "Status Unavailable",
                "The offline chart loses its hierarchy or legend, or persists live presence.");

            // Both paths to a saved directory group follow its current contents.
            var updated = RoundTrip(opened);
            var team = updated.Departments.Single(item => item.Name == shared.Description);
            team.Members.Clear();
            var empty = updated.ToChart();
            Require(empty.oSubs.Count == 0 && empty.DepthBelow == 0 && updated.Departments.Count == 4,
                "A saved empty directory branch occupies chart space or loses its directory record.");
            team.Notes = new[] { "Hiring opens in January." };
            chart = updated.ToChart();
            Require(chart.oSubs.Count == 2 &&
                chart.oSubs.All(branch => branch.oSubs.Single().Notes.SequenceEqual(team.Notes)),
                "A directory branch with only a note is hidden.");
            team.Notes = Array.Empty<string>();
            team.Members.Add(vacancy.Id);
            Require(updated.ToChart().oSubs[0].oSubs.Single().oReports.Single().IsVacant,
                "A directory branch containing only a vacancy is hidden.");
        }
        string json = File.ReadAllText(path);
        byte[] withoutNotes = Encoding.UTF8.GetBytes(json.Replace("\"Notes\":[],", ""));
        Require(OrganizationFile.Deserialize(withoutNotes).Departments.All(item => item.Notes.Length == 0),
            "Opening a project without container notes fails to initialize empty footers.");
        foreach (Encoding encoding in new Encoding[]
            { new UTF8Encoding(true), Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF32,
                new UTF32Encoding(true, true) })
        {
            byte[] encoded = encoding.GetPreamble().Concat(encoding.GetBytes(json)).ToArray();
            Require(OrganizationFile.Deserialize(encoded).People[0].Name == person.Name,
                "A Unicode project loses names or cannot be opened with its byte-order mark.");
        }
        Require(!json.Contains("Presence") && !json.Contains("IsCollapsed") && !json.Contains("Brush") &&
            !json.Contains("FontFamily"), "A project persists live or machine-specific presentation state.");

        byte[] damaged = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(json)).ToArray();
        int nameOffset = 2 + json.IndexOf("Unassigned Person", StringComparison.Ordinal) * 2;
        damaged[nameOffset] = 0;
        damaged[nameOffset + 1] = 0xd8;
        ExpectDocumentFailure(() => OrganizationFile.Deserialize(damaged),
            "A damaged UTF-16 name is silently replaced and accepted.");

        // Reject malformed files and graph damage at the storage boundary.
        foreach (string invalid in new[]
        {
            "", "null", "{}", json.Substring(0, json.Length / 2), json + "{}",
            Regex.Replace(json, "\"FormatVersion\"\\s*:\\s*1", "\"FormatVersion\":99"),
            Regex.Replace(json, "\"PersonId\":\"[^\"]+\",", ""),
            Regex.Replace(json, "\"ManagerPositionId\":\"[^\"]+\",", ""),
            json.Replace("\"Id\":\"" + unassigned.Id + "\",", "")
        })
            ExpectDocumentFailure(() => OrganizationFile.Deserialize(Encoding.UTF8.GetBytes(invalid)),
                "An incomplete, concatenated, or unsupported project is accepted.");
        var duplicate = new OrganizationPosition { PersonId = opened.Positions[0].PersonId };
        opened.Positions.Add(duplicate);
        ExpectDocumentFailure(() => OrganizationFile.Serialize(opened), "One person can occupy two positions.");
        opened.Positions.Remove(duplicate);
        opened.Positions[0].ManagerPositionId = vacancy.Id;
        ExpectDocumentFailure(() => OrganizationFile.Serialize(opened), "Circular reporting is accepted.");
        opened.Positions[0].ManagerPositionId = null;
        opened.Departments.Single(item => item.Name == "Shared Services").Children.Add(opened.RootDepartmentId);
        ExpectDocumentFailure(() => OrganizationFile.Serialize(opened), "A circular department graph is accepted.");
        opened.Departments.Single(item => item.Name == "Shared Services").Children.Clear();
        opened.Departments[0].Members.Add(Guid.NewGuid());
        ExpectDocumentFailure(() => OrganizationFile.Serialize(opened), "A dangling position reference is accepted.");
        opened.Departments[0].Members.RemoveAt(opened.Departments[0].Members.Count - 1);
        opened.People.Add(new OrganizationPerson { Id = opened.People[0].Id });
        ExpectDocumentFailure(() => OrganizationFile.Serialize(opened), "Duplicate person identities are accepted.");
        opened.People.RemoveAt(opened.People.Count - 1);

        opened.People.Add(new OrganizationPerson { Name = "Duplicate Person", DirectoryId = person.DirectoryId });
        ExpectDocumentFailure(() => OrganizationFile.Serialize(opened),
            "A directory user can be duplicated under a different project identity and inflate headcounts.");
        opened.People.RemoveAt(opened.People.Count - 1);

        var amplified = OrganizationDocument.Create();
        var sharedDepartment = new OrganizationDepartment { Name = "Shared" };
        amplified.Departments.Add(sharedDepartment);
        for (int index = 0; index < 200; index++)
        {
            var branch = new OrganizationDepartment { Name = "Branch " + index };
            branch.Children.Add(sharedDepartment.Id);
            amplified.Departments.Add(branch);
            amplified.Departments[0].Children.Add(branch.Id);
            var position = new OrganizationPosition { Title = "Vacancy " + index };
            amplified.Positions.Add(position);
            sharedDepartment.Members.Add(position.Id);
        }
        ExpectDocumentFailure(() => OrganizationFile.Serialize(amplified),
            "Shared memberships can multiply a small file into an excessive number of displayed rows.");

        // Sharing descendants with the root does not make a detached parent reachable.
        var detached = RoundTrip(opened);
        var orphan = new OrganizationDepartment { Name = "Detached" };
        orphan.Children.Add(detached.Departments.Single(item => item.Name == "Shared Services").Id);
        detached.Departments.Add(orphan);
        ExpectDocumentFailure(() => OrganizationFile.Serialize(detached),
            "A disconnected container with a shared child can be saved.");

        // Reporting depth includes paths that alternate between primary and dotted-line managers.
        var chain = OrganizationDocument.Create();
        var manager = new OrganizationPosition { Title = "Director" };
        chain.Positions.Add(manager);
        for (int level = 1; level <= OrganizationDocument.MaximumDepth; level++)
        {
            var report = new OrganizationPosition { Title = "Lead" };
            if (level % 2 == 0) report.ManagerPositionId = manager.Id;
            else report.SecondaryManagerPositionIds.Add(manager.Id);
            chain.Positions.Add(report);
            manager = report;
        }
        chain.Validate();
        chain.Positions.Add(new OrganizationPosition { Title = "Analyst", ManagerPositionId = manager.Id });
        ExpectDocumentFailure(() => OrganizationFile.Serialize(chain),
            "A mixed reporting chain can exceed the nested level limit.");

        var annotated = OrganizationDocument.Create();
        annotated.Departments[0].Notes = new[] { "Container note" };
        annotated.Legend.AddRange(Enumerable.Range(0, 19999).Select(index =>
            new OrganizationLegendEntry { Key = index.ToString(), Value = "Annotation" }));
        ExpectDocumentFailure(() => OrganizationFile.Serialize(annotated),
            "Legend rows or container notes bypass the displayed-entry limit.");

        CheckDocumentStorage(directory, document);
        CheckDocumentWindow(directory, path, output);
        CheckLargeDocuments(directory);
    }

    private static void ExpectDocumentFailure(Action action, string message)
    {
        bool rejected = false;
        try { action(); }
        catch (InvalidDataException) { rejected = true; }
        catch (IOException) { rejected = true; }
        catch (SerializationException) { rejected = true; }
        catch (XmlException) { rejected = true; }
        Require(rejected, message);
    }

    private static void CheckDocumentStorage(string directory, OrganizationDocument document)
    {
        string path = System.IO.Path.Combine(directory, "Reliable.staffmap");
        using (var file = OrganizationFile.Create(path))
        {
            file.Save(document);
            byte[] original = File.ReadAllBytes(path);
            ExpectDocumentFailure(() =>
            {
                OrganizationDocument other;
                using (OrganizationFile.Open(path, out other)) { }
            }, "A second editor can own the same project.");

            // A locked destination must retain both the saved bytes and the active save session.
            document.Name = "Reorganization Proposal";
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                ExpectDocumentFailure(() => file.Save(document), "Saving succeeds over a locked destination.");
            Require(File.ReadAllBytes(path).SequenceEqual(original) &&
                !Directory.EnumerateFiles(directory, ".*.tmp").Any(),
                "A failed save damages the old project or leaves temporary files.");
            file.Save(document);
            Require(File.ReadAllBytes(path + ".bak").SequenceEqual(original),
                "Replacing a project does not retain its previous complete copy.");
            OrganizationDocument backup;
            using (OrganizationFile.Open(path + ".bak", out backup))
            {
                ExpectDocumentFailure(() => file.Save(document), "Saving overwrites a backup owned by another editor.");
                Require(File.ReadAllBytes(path + ".bak").SequenceEqual(original),
                    "A failed save changes an open backup.");
            }

            // Detect outside edits by content, including a replacement with the same size and timestamp.
            byte[] external = File.ReadAllBytes(path);
            string externalText = Encoding.UTF8.GetString(external).Replace("Proposal", "External");
            DateTime written = File.GetLastWriteTimeUtc(path);
            File.WriteAllText(path, externalText, new UTF8Encoding(false));
            File.SetLastWriteTimeUtc(path, written);
            ExpectDocumentFailure(() => file.Save(document), "Saving overwrites an external modification.");
            Require(File.ReadAllText(path) == externalText &&
                File.ReadAllBytes(path + ".bak").SequenceEqual(original),
                "A conflict damages the outside edit or previous backup.");
            File.WriteAllBytes(path, external);
            file.Save(document);
        }
        Require(!File.Exists(path + ".lock"), "Closing a project leaves its ownership lock behind.");
        OrganizationDocument restored;
        using (OrganizationFile.Open(path + ".bak", out restored))
            Require(restored.Name == document.Name, "The saved backup cannot be opened as a project.");

        string broken = System.IO.Path.Combine(directory, "Broken.staffmap");
        File.WriteAllText(broken, "{broken");
        ExpectDocumentFailure(() =>
        {
            OrganizationDocument other;
            using (OrganizationFile.Open(broken, out other)) { }
        }, "An invalid file opens successfully.");
        Require(!File.Exists(broken + ".lock"), "A failed open retains the file's ownership lock.");

        // The name of a sidecar alone does not make an existing file ours to delete.
        File.WriteAllText(broken + ".lock", "Existing data");
        ExpectDocumentFailure(() =>
        {
            using (OrganizationFile.Open(broken, out var ignored)) { }
        }, "An invalid project with an existing lock file opens successfully.");
        Require(File.Exists(broken + ".lock") && File.ReadAllText(broken + ".lock") == "Existing data",
            "Attempting to open a project deletes a pre-existing sidecar.");
        File.Delete(broken + ".lock");

        string recovery = System.IO.Path.Combine(directory, "Autosave.staffmap");
        using (var file = OrganizationFile.Create(recovery))
        {
            file.Save(document);
            file.Save(document);
            File.WriteAllText(recovery, "External copy");
            file.DeleteRecovery();
            Require(File.ReadAllText(recovery) == "External copy" && File.Exists(recovery + ".bak"),
                "Discarding recovery deletes an outside edit or its backup.");
        }
        using (var file = OrganizationFile.Create(recovery))
        {
            file.Save(document);
            File.WriteAllText(recovery + ".bak", "Outside backup");
            file.DeleteRecovery();
            Require(!File.Exists(recovery) && File.ReadAllText(recovery + ".bak") == "Outside backup",
                "Recovery cleanup deletes a backup replaced by another application.");
        }
        using (var file = OrganizationFile.Create(recovery))
        {
            file.Save(document);
            file.Save(document);
        }
        using (var file = OrganizationFile.Open(recovery, out restored, recovery: true)) file.DeleteRecovery();
        Require(!File.Exists(recovery) && !File.Exists(recovery + ".bak"),
            "An unchanged recovery and its backup survive an explicit discard.");
    }

    private static void CheckDocumentWindow(string directory, string path, string output)
    {
        // Launching with a project should work offline and leave the start screen usable after a failed open.
        foreach (string project in new[] { path, System.IO.Path.Combine(directory, "Broken.staffmap") })
        {
            var startup = new MainWindow(false, startupProject: project,
                findOrganizations: prefix => throw new IOException("Directory unavailable"))
            {
                ShowActivated = false, ShowInTaskbar = false,
                WindowState = WindowState.Normal, Left = -2000, Top = -2000
            };
            try
            {
                startup.Show();
                WaitForEdit(startup);
                bool opened = project == path;
                Require(((FrameworkElement)startup.FindName("oStartScreen")).IsVisible != opened &&
                    ((FrameworkElement)startup.FindName("oErrorBanner")).IsVisible != opened &&
                    ((Ribbon)startup.FindName("oRibbon")).IsEnabled && !startup.DocumentDirty &&
                    (opened ? startup.Document?.People.Count == 2 && File.Exists(path + ".lock") &&
                        startup.Title.Contains(System.IO.Path.GetFileName(path)) : startup.Document == null),
                    "Opening a startup project lost its title, ownership or error recovery.");
            }
            finally { startup.Close(); }
        }

        WithWindow(window =>
        {
            string recovery = System.IO.Path.Combine(directory, "Recovery");
            string appTitle = window.Title;
            WindowField("recoveryDirectory").SetValue(window, recovery);
            Layout((FrameworkElement)window.Content, 1180, 780);
            var load = window.OpenDocumentAsync(path);
            Complete(load);
            Require(load.Result && !window.DocumentDirty && window.Document.People.Count == 2 &&
                ((RibbonApplicationMenuItem)window.FindName("oSaveProjectMenu")).IsEnabled,
                "Opening a saved project does not enable the offline document workflow.");
            var canvas = (Canvas)window.FindName("oCanvas");
            var document = window.Document;
            object chart = canvas.Children[0];
            Complete(window.OpenDocumentAsync(System.IO.Path.Combine(directory, "Broken.staffmap")));
            Require(ReferenceEquals(document, window.Document) && ReferenceEquals(chart, canvas.Children[0]),
                "A failed file open discards the active document or chart.");
            var banner = (Border)window.FindName("oErrorBanner");
            Layout((FrameworkElement)window.Content, 1180, 780);
            Require(banner.Visibility == Visibility.Visible && banner.ActualHeight > 0 &&
                ((TextBlock)window.FindName("oErrorSummary")).Text.Contains("could not be opened") &&
                ((TextBlock)window.FindName("oErrorDetail")).Text.Length > 0,
                "A failed operation does not keep its reason visible.");
            Render((FrameworkElement)window.Content, System.IO.Path.Combine(output, "Error-Banner.png"), 96);
            Complete(window.OpenDocumentAsync(path));
            Require(banner.Visibility == Visibility.Collapsed, "A stale error remains after the next operation.");

            var invalidChart = new OrgLevelConstruction.OrgLevel();
            invalidChart.oReports.Add(null);
            bool rejectedChart = false;
            try
            {
                typeof(MainWindow).GetMethod("SetDocumentAsync", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(window, new object[]
                        { OrganizationDocument.Create(), null, invalidChart, "Replacing project...", null, false });
            }
            catch (TargetInvocationException) { rejectedChart = true; }
            Require(rejectedChart && ReferenceEquals(document, window.Document) && !window.DocumentDirty &&
                File.Exists(path + ".lock") && canvas.Children.Count > 0,
                "A display failure releases the original project or commits its replacement.");

            var invalidEdit = window.EditDocumentAsync(candidate =>
            {
                candidate.Name = "\ud800";
                return true;
            }, "Testing edit...", "Unexpected success.");
            Complete(invalidEdit);
            Require(!invalidEdit.Result && ReferenceEquals(document, window.Document) && !window.DocumentDirty &&
                !((RibbonButton)window.FindName("oUndo")).IsEnabled,
                "An unserializable edit leaves a project that cannot be saved or undone.");

            // Saving from a focused branch must include the full project, including unassigned records.
            var branch = Descendants<OrgLevelControl>(canvas).First(card => card.ParentDepartment != null);
            Click(branch, "oFocusButton");
            string copy = System.IO.Path.Combine(directory, "FocusedCopy.staffmap");
            var save = window.SaveDocumentAsync(true, copy);
            Complete(save);
            Require(save.Result && window.Title == "FocusedCopy.staffmap - " + appTitle &&
                !File.Exists(path + ".lock"), "Save As does not adopt the new file or release the original.");
            var competitor = new MainWindow(false);
            try
            {
                Complete(competitor.OpenDocumentAsync(copy));
                Require(competitor.Document == null, "Two windows can open the same project for editing.");
                Complete(competitor.OpenDocumentAsync(path));
                Require(competitor.Document.Departments.Count == 4, "Save As retains the original file lock.");
            }
            finally { competitor.Close(); }

            Complete(window.NewDocumentAsync());
            Require(window.DocumentDirty && window.Title == window.Document.Name + " * - " + appTitle &&
                Directory.EnumerateFiles(recovery, "*.staffmap").Count() == 1,
                "A new project lacks its dirty indicator or recovery copy.");
            window.Show();
            window.ConfirmSaveChanges = null;
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                var dialog = window.OwnedWindows.OfType<MessageDialog>().Single();
                var cancel = (Button)dialog.FindName("oCancel");
                Require(cancel.IsVisible && cancel.IsCancel, "The save prompt has no Cancel action.");
                dialog.FontSize = 18;
                dialog.UpdateLayout();
                Render(dialog, System.IO.Path.Combine(output, "Save-Organization.png"), 144);
                dialog.Close();
            }));
            window.Close();
            DrainPresenceEvents();
            Require(window.IsVisible && window.DocumentDirty, "Canceling close discards an unsaved project.");
            window.ConfirmSaveChanges = () => MessageBoxResult.Cancel;
            document = window.Document;
            Complete(window.OpenDocumentAsync(path));
            Require(ReferenceEquals(document, window.Document) && !File.Exists(path + ".lock"),
                "Canceling replacement changes the current project or retains the rejected file lock.");
            window.ConfirmSaveChanges = () => MessageBoxResult.No;
            Complete(window.OpenDocumentAsync(copy));
            Require(window.Document.Departments.Count == 4 && window.Document.People.Count == 2 &&
                !Directory.EnumerateFiles(recovery, "*.staffmap").Any(),
                "A focused save loses hidden content, or an explicit discard retains obsolete recovery data.");

            // A recovery file is adopted as unsaved work and remains recoverable when its Save As fails.
            string recoveredPath = System.IO.Path.Combine(recovery, "Interrupted.staffmap");
            using (var recoveryFile = OrganizationFile.Create(recoveredPath)) recoveryFile.Save(window.Document);
            Complete(window.OpenDocumentAsync(recoveredPath, true));
            using (var blocked = OrganizationFile.Create(System.IO.Path.Combine(directory, "Blocked.staffmap")))
            {
                save = window.SaveDocumentAsync(true, blocked.Path);
                Complete(save);
                Require(!save.Result && window.DocumentDirty && File.Exists(recoveredPath),
                    "A failed Save As loses the recovered document or marks it saved.");
            }
            save = window.SaveDocumentAsync(true, System.IO.Path.Combine(directory, "Recovered.staffmap"));
            Complete(save);
            Require(save.Result && !window.DocumentDirty && !File.Exists(recoveredPath),
                "Saving recovered work does not clear its recovery state.");

            // Recovery cleanup must respect a backup adopted by this window or another editor.
            using (var recoveryFile = OrganizationFile.Create(recoveredPath)) recoveryFile.Save(window.Document);
            Complete(window.OpenDocumentAsync(recoveredPath, true));
            save = window.SaveDocumentAsync(true, recoveredPath + ".bak");
            Complete(save);
            Require(save.Result && File.Exists(recoveredPath + ".bak") && !File.Exists(recoveredPath),
                "Recovery cleanup deletes the destination of a successful Save As.");
            using (var recoveryFile = OrganizationFile.Create(recoveredPath))
                recoveryFile.Save(window.Document);
            Complete(window.OpenDocumentAsync(recoveredPath, true));
            using (OrganizationFile.Open(recoveredPath + ".bak", out document))
            {
                Complete(window.OpenDocumentAsync(copy));
                Require(File.Exists(recoveredPath + ".bak") && !File.Exists(recoveredPath),
                    "Discarding recovery deletes a backup held by another editor.");
            }
            Layout((FrameworkElement)window.Content, 760, 460);
            Render((FrameworkElement)window.Content, System.IO.Path.Combine(output, "Document-Offline.png"), 144);
            foreach (string layout in StandardLayouts)
            {
                ((RibbonToggleButton)window.FindName(layout)).IsChecked = true;
                Require(window.CreateChartBitmap() != null && window.CreatePrintVisual(new Size(800, 600)) != null,
                    "A reopened project cannot use the existing export or print path.");
            }
        });
    }

    private static void CheckLargeDocuments(string directory)
    {
        foreach (int size in new[] { 1000, 5000 })
        {
            var document = OrganizationDocument.Create();
            for (int index = 0; index < size; index++)
            {
                var person = new OrganizationPerson { Name = "Person " + index, DisplayName = "Person " + index };
                var position = new OrganizationPosition { PersonId = person.Id, Title = "Engineer" };
                document.People.Add(person);
                document.Positions.Add(position);
                document.Departments[0].Members.Add(position.Id);
            }
            string path = System.IO.Path.Combine(directory, "People-" + size + ".staffmap");
            var watch = Stopwatch.StartNew();
            using (var file = OrganizationFile.Create(path)) file.Save(document);
            long saved = watch.ElapsedMilliseconds;
            watch.Restart();
            OrganizationDocument opened;
            using (OrganizationFile.Open(path, out opened))
                Require(opened.People.Count == size && opened.Positions.Count == size &&
                    OrgLevelConstruction.UniqueMembers(opened.ToChart()).Count() == size,
                    "A large project loses people or positions during save and reopen.");
            Console.WriteLine("Project {0:N0} people: save {1} ms, open/project {2} ms, {3:N0} bytes.",
                size, saved, watch.ElapsedMilliseconds, new FileInfo(path).Length);
            var chart = opened.ToChart();
            watch.Restart();
            Require(OrganizationDocument.FromChart(chart).People.Count == size,
                "Capturing a large imported chart loses people.");
            Console.WriteLine("Capture {0:N0} people: {1} ms.", size, watch.ElapsedMilliseconds);

            var previousContext = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var window = new MainWindow(false);
            try
            {
                Layout((FrameworkElement)window.Content, 1180, 780);
                watch.Restart();
                var load = window.OpenDocumentAsync(path);
                Complete(load);
                Layout((FrameworkElement)window.Content, 1180, 780);
                Require(load.Result && Descendants<OrgIndividual>((Canvas)window.FindName("oCanvas")).Count() == size,
                    "Opening a large chart does not display all people.");
                Console.WriteLine("Open and lay out {0:N0} people: {1} ms, process private memory {2:N0} MB.",
                    size, watch.ElapsedMilliseconds, Process.GetCurrentProcess().PrivateMemorySize64 / 1048576);
            }
            finally
            {
                window.Close();
                SynchronizationContext.SetSynchronizationContext(previousContext);
            }
        }
    }
}
