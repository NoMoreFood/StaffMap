using StaffMap;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Ribbon;
using System.Windows.Input;
using System.Windows.Threading;

internal static partial class StaffMapChecks
{
    private static void SaveEntry(MainWindow window, ChartEntryDialog dialog)
    {
        Require(dialog.PrepareChange(), "The authoring form rejected valid input: " +
            ((TextBlock)dialog.FindName("oError")).Text);
        var task = window.SaveEntryAsync(dialog);
        Complete(task);
        Require(task.Result, "The authoring form could not update the chart.");
        dialog.Close();
    }

    private static Task<bool> AuthoringChange(MainWindow window, Func<OrganizationDocument, bool> change)
    {
        return window.EditDocumentAsync(change, "Editing...", "Updated.");
    }

    private static void CheckAuthoring(string output)
    {
        string directory = System.IO.Path.Combine(output, "Authoring");
        Directory.CreateDirectory(directory);
        WithWindow(window =>
        {
            WindowField("recoveryDirectory").SetValue(window, System.IO.Path.Combine(directory, "Recovery"));
            window.Show();
            Layout((FrameworkElement)window.Content, 1180, 780);
            CheckUserLookup(window, output);
            Complete(window.NewDocumentAsync());
            Guid root = window.Document.RootDepartmentId;
            ((RibbonTab)window.FindName("oBuildTab")).IsSelected = true;
            Require(((RibbonButton)window.FindName("oRemoveDepartment")).Visibility == Visibility.Collapsed &&
                ((RibbonButton)window.FindName("oEditPosition")).Visibility == Visibility.Collapsed,
                "The empty chart offers removal of its root or editing a missing position.");

            // Author the root through the ribbon command and modal Save button.
            string[] notes = { "Planning meets on Monday.", "Contact the operations team to schedule a review " +
                "before changing the reporting structure for a shared service." };
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                var form = Application.Current.Windows.OfType<ChartEntryDialog>().Single();
                ((TextBox)form.FindName("oDepartmentName")).Text = "Northwind";
                ((TextBox)form.FindName("oNotes")).Text = string.Join("\r\n \r\n", notes);
                Click(form, "oSave");
            }));
            Click(window, "oEditDepartment");
            WaitForEdit(window);
            Require(window.Document.Name == "Northwind" && window.Title.Contains("Northwind"),
                "Renaming the root does not name the project.");

            var department = new ChartEntryDialog(window.Document, root, (OrganizationDepartment)null);
            ((TextBox)department.FindName("oDepartmentName")).Text = "Engineering";
            ((TextBox)department.FindName("oNotes")).Text = "Owns the service catalog.";
            Guid engineering = department.EntryId;
            SaveEntry(window, department);
            department = new ChartEntryDialog(window.Document, root, (OrganizationDepartment)null);
            ((TextBox)department.FindName("oDepartmentName")).Text = "Operations";
            Guid operations = department.EntryId;
            SaveEntry(window, department);
            var departmentSelection = (ComboBox)window.FindName("oBuildDepartment");
            var canvas = (Canvas)window.FindName("oCanvas");
            Require((Guid)departmentSelection.SelectedValue == root &&
                Descendants<OrgLevelControl>(canvas).Any(item => item.Organization.DocumentId == root),
                "Adding child containers changes the selected container or focused chart.");
            CheckContainerNotes(window, directory, notes);
            departmentSelection.SelectedValue = engineering;
            department = new ChartEntryDialog(window.Document, engineering, (OrganizationDepartment)null);
            ((TextBox)department.FindName("oDepartmentName")).Text = "Platform";
            Guid platform = department.EntryId;
            SaveEntry(window, department);
            Require((Guid)departmentSelection.SelectedValue == engineering &&
                Descendants<OrgLevelControl>(canvas).Any(item => item.Organization.DocumentId == engineering),
                "Adding a child to a focused container navigates into the child.");

            var person = new ChartEntryDialog(window.Document, engineering, null, false);
            Require(!person.PrepareChange(), "A person can be added without a name.");
            ((TextBox)person.FindName("oPersonName")).Text = "Alice Nguyen";
            ((TextBox)person.FindName("oJobTitle")).Text = "Director";
            ((TextBox)person.FindName("oEmail")).Text = "alice@example.test;other@example.test";
            Require(!person.PrepareChange() && window.Document.People.Count == 0,
                "An invalid email is accepted or a rejected form changes the chart.");
            ((TextBox)person.FindName("oEmail")).Text = "alice@example.test";
            ((TextBox)person.FindName("oTelephone")).Text = "+1 555 0100";
            ((TextBox)person.FindName("oCompany")).Text = "Northwind";
            ((TextBox)person.FindName("oSite")).Text = "Boston";
            ((TextBox)person.FindName("oLocation")).Text = "Room 201";
            ((CheckBox)person.FindName("oDepartmentManager")).IsChecked = true;
            Guid alice = person.EntryId;
            SaveEntry(window, person);
            person = new ChartEntryDialog(window.Document, engineering,
                window.Document.Positions.Single(item => item.Id == alice), false);
            ((TextBox)person.FindName("oPersonName")).Text = "Alice Chen";
            SaveEntry(window, person);
            Require(window.Document.People.Single().DisplayName == "Alice Chen",
                "Editing a person's name leaves their automatic chart label unchanged.");
            Complete(window.UndoEditAsync());

            var vacancy = new ChartEntryDialog(window.Document, platform, null, true);
            Require(!vacancy.PrepareChange(), "A vacant position can be added without a job title.");
            ((TextBox)vacancy.FindName("oJobTitle")).Text = "Engineer";
            ((ComboBox)vacancy.FindName("oManager")).SelectedValue = alice;
            Guid engineer = vacancy.EntryId;
            SaveEntry(window, vacancy);
            Require(window.Document.Positions.Single(item => item.Id == engineer).ManagerPositionId == alice &&
                window.Document.Departments.Single(item => item.Id == engineering).Managers.Contains(alice),
                "Manual positions cannot report across departments or appear as department managers.");
            Require(Descendants<OrgIndividual>(canvas).Any(item => item.UserStructSource.IsVacant &&
                item.UserStructSource.ReportingManager == "Alice Nguyen"), "The vacancy is missing from the chart.");
            var positions = (ComboBox)window.FindName("oBuildPosition");
            window.UpdateLayout();
            Require((Guid)positions.SelectedValue == engineer && Descendants<TextBlock>(positions)
                .Any(text => text.Text == "Engineer (Vacant)" && text.FontStyle == FontStyles.Italic),
                "The selected vacancy in the Build position picker is missing its italic label.");
            positions.IsDropDownOpen = true;
            DrainPresenceEvents();
            var option = (ComboBoxItem)positions.ItemContainerGenerator.ContainerFromItem(positions.SelectedItem);
            Require(option != null && Descendants<TextBlock>(option)
                .Any(text => text.Text == "Engineer (Vacant)" && text.FontStyle == FontStyles.Italic),
                "The vacancy in the open Build position picker is missing its italic label.");
            positions.IsDropDownOpen = false;

            // A canceled form must not change the active document or its undo history.
            byte[] before = OrganizationFile.Serialize(window.Document);
            var canceled = new ChartEntryDialog(window.Document, engineering, null, false) { Owner = window };
            ((TextBox)canceled.FindName("oPersonName")).Text = "Canceled Person";
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                new Action(() => canceled.Close()));
            Require(canceled.ShowDialog() != true && before.SequenceEqual(OrganizationFile.Serialize(window.Document)),
                "Canceling an authoring form changes the project.");

            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                var dialog = window.OwnedWindows.OfType<MessageDialog>().Single();
                var no = (Button)dialog.FindName("oNo");
                Require(no.IsVisible && no.IsDefault && no.IsCancel && FocusManager.GetFocusedElement(dialog) == no,
                    "Removal does not default to No.");
                Click(dialog, "oNo");
            }));
            Click(window, "oRemovePosition");
            Require(before.SequenceEqual(OrganizationFile.Serialize(window.Document)),
                "Declining removal changes the project.");

            vacancy = new ChartEntryDialog(window.Document, platform,
                window.Document.Positions.Single(item => item.Id == engineer), true);
            ((CheckBox)vacancy.FindName("oVacant")).IsChecked = false;
            ((TextBox)vacancy.FindName("oPersonName")).Text = "Sam Rivera";
            ((TextBox)vacancy.FindName("oDisplayName")).Text = "Sam R.";
            SaveEntry(window, vacancy);
            Require(window.Document.People.Count == 2 && window.Document.Positions.Count == 2 &&
                !Descendants<OrgIndividual>(canvas).Single().UserStructSource.IsVacant,
                "Filling a vacancy duplicates the position or fails to display its occupant.");

            var search = (TextBox)window.FindName("oSearch");
            search.Text = "Rivera";
            Click(window, "oSearchNext");
            Require(((TextBlock)window.FindName("oSearchStatus")).Text == "1 Of 1" &&
                Descendants<OrgIndividual>(canvas).Single().UserStructSource.NameText == "Sam R.",
                "Find misses a person's full name when the chart uses a shorter display name.");
            search.Clear();

            // Form choices exclude cycles, while the transaction also rejects invalid changes from other callers.
            person = new ChartEntryDialog(window.Document, engineering,
                window.Document.Positions.Single(item => item.Id == alice), false);
            var managers = (ComboBox)person.FindName("oManager");
            Require(!managers.Items.Cast<ChartEntryDialog.PositionChoice>()
                .Any(item => item.Id == alice || item.Id == engineer),
                "The manager picker offers the position itself or one of its reports.");
            person.Close();
            before = OrganizationFile.Serialize(window.Document);
            var rejected = AuthoringChange(window, candidate =>
            {
                candidate.Positions.Single(item => item.Id == alice).ManagerPositionId = engineer;
                return true;
            });
            Complete(rejected);
            Require(!rejected.Result && before.SequenceEqual(OrganizationFile.Serialize(window.Document)),
                "A rejected reporting cycle changes the active chart.");

            department = new ChartEntryDialog(window.Document, engineering,
                window.Document.Departments.Single(item => item.Id == platform));
            ((ComboBox)department.FindName("oParentDepartment")).SelectedValue = operations;
            SaveEntry(window, department);
            Require(window.Document.Departments.Single(item => item.Id == operations).Children.Contains(platform) &&
                window.Document.Positions.Single(item => item.Id == engineer).ManagerPositionId == alice,
                "Changing a department's parent loses its reports or changes explicit reporting lines.");

            person = new ChartEntryDialog(window.Document, platform,
                window.Document.Positions.Single(item => item.Id == engineer), false);
            ((ComboBox)person.FindName("oPositionDepartment")).SelectedValue = operations;
            ((CheckBox)person.FindName("oDepartmentManager")).IsChecked = true;
            SaveEntry(window, person);
            Require(window.Document.Departments.Single(item => item.Id == operations).Managers.Contains(engineer) &&
                !window.Document.Departments.Single(item => item.Id == platform).Members.Contains(engineer) &&
                window.Document.Positions.Single(item => item.Id == engineer).ManagerPositionId == alice,
                "Editing a position's department or role loses reporting or duplicates its placement.");
            Complete(window.UndoEditAsync());

            string path = System.IO.Path.Combine(directory, "Manual.staffmap");
            Complete(window.SaveDocumentAsync(true, path));
            person = new ChartEntryDialog(window.Document, platform,
                window.Document.Positions.Single(item => item.Id == engineer), false);
            Require(person.PrepareChange(), "An unchanged form cannot be accepted.");
            var unchanged = window.SaveEntryAsync(person);
            Complete(unchanged);
            Require(!unchanged.Result && !window.DocumentDirty,
                "An unchanged form creates an undo step or dirty state.");
            person.Close();

            person = new ChartEntryDialog(window.Document, platform,
                window.Document.Positions.Single(item => item.Id == engineer), false);
            ((CheckBox)person.FindName("oVacant")).IsChecked = true;
            SaveEntry(window, person);
            Require(window.Document.People.Count == 1 && window.Document.Positions.Count == 2,
                "Making a position vacant leaves an unreachable person or deletes the position.");
            Complete(window.UndoEditAsync());
            Require(!window.DocumentDirty && window.Document.People.Count == 2,
                "Undo does not restore the occupant and saved state.");
            Complete(window.UndoEditAsync(true));
            Complete(window.UndoEditAsync());

            CheckAuthoringMenusAndLayout(window, output, root, platform, engineer);

            // Keep a shared position and shared subtree while pruning records exclusive to a removed department.
            Complete(AuthoringChange(window, candidate =>
            {
                candidate.Departments.Single(item => item.Id == engineering).Children.Add(platform);
                candidate.Departments.Single(item => item.Id == operations).Members.Add(alice);
                return true;
            }));
            department = new ChartEntryDialog(window.Document, platform,
                window.Document.Departments.Single(item => item.Id == platform), engineering);
            ((ComboBox)department.FindName("oCurrentParent")).SelectedValue = operations;
            Require((Guid)((ComboBox)department.FindName("oParentDepartment")).SelectedValue == operations,
                "Choosing a shared department's current parent changes its destination unexpectedly.");
            var parent = (ComboBox)department.FindName("oParentDepartment");
            parent.SelectedValue = engineering;
            Require(!department.PrepareChange(),
                "Moving a shared container onto another existing parent silently drops a placement.");
            ((ComboBox)department.FindName("oCurrentParent")).SelectedValue = engineering;
            parent.SelectedValue = root;
            SaveEntry(window, department);
            Require(window.Document.Departments.Single(item => item.Id == root).Children.Contains(platform) &&
                window.Document.Departments.Single(item => item.Id == operations).Children.Contains(platform) &&
                !window.Document.Departments.Single(item => item.Id == engineering).Children.Contains(platform),
                "Editing one parent of a shared department changes its other placement.");
            Complete(window.UndoEditAsync());
            Complete(AuthoringChange(window, candidate => candidate.RemoveDepartment(engineering)));
            Require(window.Document.Departments.Count == 3 && window.Document.People.Count == 2 &&
                window.Document.Positions.Single(item => item.Id == engineer).ManagerPositionId == alice,
                "Removing a department deletes shared positions or subdepartments.");
            Complete(AuthoringChange(window, candidate => candidate.RemovePosition(alice)));
            Require(window.Document.People.Count == 1 && window.Document.Positions.Count == 1 &&
                window.Document.Positions[0].ManagerPositionId == null &&
                window.Document.Departments.All(item => !item.Managers.Concat(item.Members).Contains(alice)),
                "Removing a manager leaves a dangling person, membership, or reporting reference.");
            Complete(window.UndoEditAsync());
            Complete(window.UndoEditAsync());
            Complete(AuthoringChange(window, candidate => candidate.RemoveDepartment(operations)));
            Require(window.Document.Departments.Any(item => item.Id == platform),
                "Removing one parent deletes a department still connected through another parent.");
            Complete(AuthoringChange(window, candidate => candidate.RemoveDepartment(engineering)));
            Require(window.Document.Departments.Count == 1 && window.Document.Positions.Count == 0 &&
                window.Document.People.Count == 0, "Removing the last subtree leaves unreachable manual records.");
            Complete(window.UndoEditAsync());
            Complete(window.UndoEditAsync());

            Complete(window.SaveDocumentAsync());
            Complete(window.NewDocumentAsync());
            Complete(window.OpenDocumentAsync(path));
            Require(window.Document.Name == "Northwind" && window.Document.Departments.Count == 4 &&
                window.Document.People.Count == 2 && window.Document.Positions.Count == 2 &&
                window.Document.People.All(item => item.DirectoryId == Guid.Empty && item.SourcePath == "") &&
                window.Document.Departments.All(item => item.DirectoryId == Guid.Empty && item.SourcePath == ""),
                "The manually authored project loses records on reopen or acquires directory dependencies.");
            Require(window.Document.Departments.Single(item => item.Id == root).Notes.SequenceEqual(notes) &&
                window.Document.Departments.Single(item => item.Id == engineering).Notes.Single() ==
                    "Owns the service catalog.", "Reopening a chart loses notes or assigns them to another container.");
        });
    }

    private static void CheckContainerNotes(MainWindow window, string output, string[] notes)
    {
        var canvas = (Canvas)window.FindName("oCanvas");
        foreach (string layout in StandardLayouts)
        {
            ((RibbonToggleButton)window.FindName(layout)).IsChecked = true;
            Layout((FrameworkElement)window.Content, 1180, 780);
            var nested = canvas.Children.OfType<OrgLevelNested>().SingleOrDefault();
            FrameworkElement block = (FrameworkElement)nested ??
                canvas.Children.OfType<OrgLevelControl>().Single(card => card.ParentDepartment == null);
            var above = (FrameworkElement)block.FindName(nested == null ? "oBranchButton" : "oStack");
            double contentBottom = above.TranslatePoint(new Point(0, above.ActualHeight), block).Y;
            var rows = Descendants<TextBlock>(canvas).Where(row => row.IsVisible && notes.Contains(row.Text)).ToArray();
            Require(rows.Select(row => row.Text).SequenceEqual(notes) &&
                rows[0].TranslatePoint(new Point(), block).Y >= contentBottom &&
                rows[1].TranslatePoint(new Point(0, rows[1].ActualHeight), block).Y <= block.ActualHeight,
                "Container notes are duplicated, out of order, clipped, or above the bottom of the block.");
            foreach (var row in rows) CheckSingleLine(row, block);
            Render(block, Path.Combine(output, "Notes-" + layout + ".png"), 144);
        }

        // Clearing the notes is an undoable edit independent of the container's name and children.
        var root = window.Document.Departments.Single(item => item.Id == window.Document.RootDepartmentId);
        var dialog = new ChartEntryDialog(window.Document, root.Id, root) { Owner = window };
        dialog.Show();
        var input = (TextBox)dialog.FindName("oNotes");
        Require(input.AcceptsReturn && input.Text == string.Join(Environment.NewLine, notes),
            "The container editor does not reopen with one note per line.");
        Render(dialog, Path.Combine(output, "Container-Editor.png"), 144);
        dialog.SizeToContent = SizeToContent.Manual;
        dialog.Width = dialog.MinWidth;
        dialog.Height = dialog.MinHeight;
        dialog.FontSize = 18;
        dialog.UpdateLayout();
        var save = (Button)dialog.FindName("oSave");
        var content = (FrameworkElement)dialog.Content;
        Require(input.IsVisible && save.TranslatePoint(new Point(0, save.ActualHeight), content).Y <=
            content.ActualHeight, "The notes editor clips Save at its smallest size with large text.");
        input.Clear();
        SaveEntry(window, dialog);
        var footer = Descendants<OrgLevelControl>(canvas).Single(card => card.Organization.DocumentId == root.Id)
            .NotesFooter;
        Require(footer.Visibility == Visibility.Collapsed && !footer.HasItems,
            "Clearing all notes leaves stale text or a gap in the container.");
        Complete(window.UndoEditAsync());
        Require(window.Document.Departments.Single(item => item.Id == root.Id).Notes.SequenceEqual(notes),
            "Undo did not restore the removed container notes.");
    }

    private static void CheckUserLookup(MainWindow window, string output)
    {
        var document = OrganizationDocument.Create();
        var manual = RoundTrip(document);
        var form = new ChartEntryDialog(document, document.RootDepartmentId, null, false) { Owner = window };
        var user = new UserStruct
        {
            DirectoryId = Guid.NewGuid(), SourcePath = "CN=Alex,DC=example,DC=test", Name = "Alex [Contractor] Lee",
            DisplayName = "Alex Lee", Title = "Engineer", Email = "alex@example.test", Telephone = "555-0100",
            Company = "Northwind", Site = "Boston", Location = "Room 201", UserPrincipalName = "alee@example.test",
            SipAddress = "sip:alex@example.test", ManagerSourcePath = "CN=Manager,DC=example,DC=test"
        };
        int uiThread = Environment.CurrentManagedThreadId;
        int searches = 0;
        int reads = 0;
        var matches = new[]
        {
            new KeyValuePair<string, string>("LDAP://Alex", "Alex Lee — alex@example.test"),
            new KeyValuePair<string, string>("LDAP://Other", "Alex Lee — other@example.test")
        };
        form.FindDirectoryUsers = (query, email) =>
        {
            Require(Environment.CurrentManagedThreadId != uiThread && query == (email ? user.Email : "Alex"),
                "Directory search blocks the UI thread or uses the wrong input field.");
            searches++;
            return email ? matches.Take(1).ToArray() : matches;
        };
        form.ReadDirectoryUser = path =>
        {
            Require(Environment.CurrentManagedThreadId != uiThread && path == "LDAP://Alex",
                "The selected directory record is loaded on the UI thread or has the wrong path.");
            reads++;
            return user;
        };
        try
        {
            form.Show();
            var name = (TextBox)form.FindName("oPersonName");
            var email = (TextBox)form.FindName("oEmail");
            var choices = (ComboBox)form.FindName("oDirectoryMatches");
            var save = (Button)form.FindName("oSave");
            Complete(form.LookupUserAsync(false));
            email.Text = "alex@example.test;other@example.test";
            Complete(form.LookupUserAsync(true));
            Require(searches == 0 && reads == 0 && document.People.Count == 0,
                "Empty names or invalid email addresses reach Active Directory or change the document.");
            email.Clear();
            name.Text = "Alex";
            var pending = form.LookupUserAsync(false);
            Require(!save.IsEnabled && ((Button)form.FindName("oCancel")).IsEnabled && !form.PrepareChange() &&
                ((TextBlock)form.FindName("oDirectoryStatus")).Text.Contains("Searching"),
                "A directory search lacks immediate feedback or permits saving incomplete lookup results.");
            Complete(pending);
            Require(choices.Items.Count == 2 && choices.SelectedIndex == -1 && reads == 0 && name.Text == "Alex",
                "An ambiguous name silently chooses the first user.");
            foreach (string mode in new[] { "Light", "Dark" })
            {
                ((ComboBox)window.FindName("oThemeSelection")).SelectedValue = mode;
                form.Width = mode == "Light" ? 580 : 420;
                form.Height = mode == "Light" ? 740 : 360;
                form.FontSize = mode == "Light" ? 13 : 18;
                name.BringIntoView();
                form.UpdateLayout();
                Render(form, System.IO.Path.Combine(output, "Lookup-" + mode + ".png"), 192);
                Require(choices.IsVisible && save.TranslatePoint(new Point(save.ActualWidth, save.ActualHeight),
                    (UIElement)form.Content).Y <= ((FrameworkElement)form.Content).ActualHeight + .5,
                    "Directory choices or Save are hidden in a resized editor. Choices: " + choices.IsVisible +
                    "; bottom: " + save.TranslatePoint(new Point(save.ActualWidth, save.ActualHeight),
                        (UIElement)form.Content).Y + "; height: " + ((FrameworkElement)form.Content).ActualHeight);
            }
            name.Text = "Changed";
            Require(choices.Items.Count == 0 && choices.Visibility == Visibility.Collapsed,
                "Changing the lookup input leaves stale users available for selection.");
            name.Text = "Alex";
            Complete(form.LookupUserAsync(false));
            choices.SelectedIndex = 0;
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (!save.IsEnabled && DateTime.UtcNow < deadline) DrainPresenceEvents();
            Require(reads == 1 && name.Text == user.Name && email.Text == user.Email &&
                ((TextBox)form.FindName("oJobTitle")).Text == user.Title && document.People.Count == 0,
                "Choosing a user does not fill the form or changes the chart before Save.");
            ((TextBox)form.FindName("oJobTitle")).Text = "Proposed Role";
            Complete(form.LookupUserAsync(true));
            Require(reads == 2 && ((TextBox)form.FindName("oJobTitle")).Text == "Proposed Role",
                "Email resolution loses a manually entered job title.");
            Require(form.PrepareChange(), "A resolved user cannot be saved.");
            form.Change(document);
            document = RoundTrip(document);
            var person = document.People.Single();
            Require(person.DirectoryId == user.DirectoryId && person.SourcePath == user.SourcePath &&
                person.Name == user.Name && person.DisplayName == user.DisplayName && person.Email == user.Email &&
                person.Telephone == user.Telephone && person.Company == user.Company && person.Site == user.Site &&
                person.Location == user.Location && person.UserPrincipalName == user.UserPrincipalName &&
                person.SipAddress == user.SipAddress &&
                document.Positions.Single().SourceManagerPath == user.ManagerSourcePath,
                "Saving a resolved user loses directory identity or contact details.");
            var edit = new ChartEntryDialog(document, document.RootDepartmentId, document.Positions.Single(), false);
            Require(((Button)edit.FindName("oFindUser")).Visibility == Visibility.Collapsed &&
                ((Button)edit.FindName("oResolveEmail")).Visibility == Visibility.Collapsed && edit.PrepareChange(),
                "Existing occupants offer replacement lookup or cannot be edited.");
            ((TextBox)edit.FindName("oTelephone")).Text = "555-0199";
            Require(edit.PrepareChange(), "Contact details cannot be edited after resolving a user.");
            edit.Change(document);
            Require(document.People.Single().DirectoryId == user.DirectoryId &&
                document.People.Single().SourcePath == user.SourcePath &&
                document.Positions.Single().SourceManagerPath == user.ManagerSourcePath,
                "Editing a resolved user's details erases their directory identity.");
            ((CheckBox)edit.FindName("oVacant")).IsChecked = true;
            Require(edit.PrepareChange() && edit.Change(document) &&
                string.IsNullOrEmpty(document.Positions.Single().SourceManagerPath),
                "A vacancy retains the former occupant's directory manager.");
            edit.Close();

            // Failures, empty results, and closing a pending lookup must leave entered values intact.
            name.Text = "Another Person";
            email.Text = "another@example.test";
            ((TextBox)form.FindName("oTelephone")).Text = "555-0150";
            form.FindDirectoryUsers = (query, byEmail) => Array.Empty<KeyValuePair<string, string>>();
            Complete(form.LookupUserAsync(true));
            Require(name.Text == "Another Person" && choices.Items.Count == 0 && save.IsEnabled &&
                ((TextBlock)form.FindName("oDirectoryStatus")).Text.Contains("No matching"),
                "An empty search clears entered details or leaves a stale selection.");
            form.FindDirectoryUsers = (query, byEmail) => throw new IOException("Offline");
            Complete(form.LookupUserAsync(true));
            Require(name.Text == "Another Person" && save.IsEnabled &&
                ((TextBlock)form.FindName("oError")).Text.Contains("could not be reached"),
                "A failed search prevents manual entry or destroys entered details.");
            Require(form.PrepareChange() && form.Change(manual), "Manual entry after a failed lookup was rejected.");
            var manualPerson = manual.People.Single();
            Require(manualPerson.Label == "Another Person" && manualPerson.DirectoryId == Guid.Empty &&
                string.IsNullOrEmpty(manualPerson.SourcePath) && string.IsNullOrEmpty(manualPerson.UserPrincipalName) &&
                string.IsNullOrEmpty(manualPerson.SipAddress) && manualPerson.Telephone == "555-0150" &&
                manual.Positions.Single().Title == "Proposed Role",
                "Saving manual details after a failed lookup assigns the previous person's directory identity.");
            using (var release = new ManualResetEventSlim())
            {
                form.FindDirectoryUsers = (query, byEmail) =>
                {
                    release.Wait(TimeSpan.FromSeconds(5));
                    return matches.Take(1).ToArray();
                };
                pending = form.LookupUserAsync(true);
                form.Close();
                release.Set();
                Complete(pending);
                Require(reads == 2, "Closing the dialog allows a pending lookup to load and apply a user.");
            }
            var vacant = new ChartEntryDialog(document, document.RootDepartmentId, null, true);
            Require(((StackPanel)vacant.FindName("oPersonFields")).Visibility == Visibility.Collapsed,
                "Vacancies offer an inapplicable person lookup.");
            vacant.Close();
        }
        finally { form.Close(); }
    }

    private static void CheckAuthoringMenusAndLayout(MainWindow window, string output, Guid root, Guid department,
        Guid position)
    {
        var canvas = (Canvas)window.FindName("oCanvas");
        ((ComboBox)window.FindName("oBuildDepartment")).SelectedValue = department;
        Layout((FrameworkElement)window.Content, 1180, 780);
        var person = Descendants<OrgIndividual>(canvas).Single(item => item.UserStructSource.PositionId == position);
        person.ContextMenu.PlacementTarget = person;
        person.ContextMenu.IsOpen = true;
        Require(person.ContextMenu.Items.OfType<MenuItem>().Any(item => (string)item.Header == "Edit Position...") &&
            person.ContextMenu.Items.OfType<MenuItem>().Any(item => (string)item.Header == "View Details"),
            "The person menu loses contact actions or lacks manual editing.");
        person.ContextMenu.IsOpen = false;
        ((ComboBox)window.FindName("oBuildDepartment")).SelectedValue = root;
        Layout((FrameworkElement)window.Content, 1180, 780);
        var card = Descendants<OrgLevelControl>(canvas).FirstOrDefault(item => item.Organization.DocumentId == root);
        Require(card != null, "Selecting the root did not navigate there. Selection: " +
            ((ComboBox)window.FindName("oBuildDepartment")).SelectedValue + "; root: " + root + "; displayed: " +
            string.Join(", ", Descendants<OrgLevelControl>(canvas).Select(item => item.Organization.Description)));
        card.ContextMenu.PlacementTarget = card;
        card.ContextMenu.IsOpen = true;
        Require(card.ContextMenu.Items.OfType<MenuItem>().Any(item => (string)item.Header == "Add Container...") &&
            !card.ContextMenu.Items.OfType<MenuItem>().Any(item => (string)item.Header == "Remove Container..."),
            "The root menu lacks creation actions or permits root removal.");
        card.ContextMenu.IsOpen = false;
        ((ComboBox)window.FindName("oBuildDepartment")).SelectedValue = department;

        foreach (string mode in new[] { "Light", "Dark" })
        {
            ((ComboBox)window.FindName("oThemeSelection")).SelectedValue = mode;
            foreach (int width in new[] { 1180, 760 })
            {
                window.Width = width;
                window.Height = width == 760 ? 460 : 780;
                window.UpdateLayout();
                Click(window, "oFit");
                DrainPresenceEvents();
                Render((FrameworkElement)window.Content,
                    System.IO.Path.Combine(output, "Build-" + mode + "-" + width + ".png"), 144);
            }
            var dialog = new ChartEntryDialog(window.Document, department,
                window.Document.Positions.Single(item => item.Id == position), false) { Owner = window };
            dialog.Show();
            dialog.UpdateLayout();
            Require(Descendants<TextBlock>((ComboBox)dialog.FindName("oManager"))
                .Any(text => text.Text == "Alice Nguyen — Director" && text.FontStyle == FontStyles.Normal),
                "The manager picker displays record identities instead of readable names.");
            Render(dialog, System.IO.Path.Combine(output, "Editor-" + mode + ".png"), 144);
            dialog.Width = 420;
            dialog.Height = 360;
            dialog.UpdateLayout();
            var save = (Button)dialog.FindName("oSave");
            Require(save.TranslatePoint(new Point(save.ActualWidth, save.ActualHeight),
                (UIElement)dialog.Content).Y <= ((FrameworkElement)dialog.Content).ActualHeight,
                "The editor hides Save when its window is resized.");
            Render(dialog,
                System.IO.Path.Combine(output, "Editor-" + mode + "-Small.png"), 192);
            dialog.Close();
        }
        foreach (string layout in StandardLayouts)
        {
            ((RibbonToggleButton)window.FindName(layout)).IsChecked = true;
            Require(window.CreateChartBitmap() != null && window.CreatePrintVisual(new Size(800, 600)) != null,
                "A manually created chart cannot be exported or printed.");
        }
    }
}
