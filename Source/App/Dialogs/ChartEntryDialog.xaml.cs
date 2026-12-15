using System;
using System.Collections.Generic;
using System.Configuration;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace StaffMap
{
    internal partial class ChartEntryDialog : Window
    {
        private readonly OrganizationDocument document;
        private readonly Guid sourceDepartmentId;
        private readonly OrganizationPerson occupant;
        private UserStruct directoryUser;
        private bool directoryUserConfirmed;
        private bool directoryBusy;
        private bool closed;
        internal Func<string, bool, KeyValuePair<string, string>[]> FindDirectoryUsers = OrgLevelConstruction.FindUsers;
        internal Func<string, UserStruct> ReadDirectoryUser = OrgLevelConstruction.ReadDirectoryUser;
        internal Guid EntryId { get; }
        internal Guid DepartmentId { get; private set; }
        internal bool IsDepartment { get; }
        internal Func<OrganizationDocument, bool> Change { get; private set; }

        internal ChartEntryDialog(OrganizationDocument document, Guid parentId, OrganizationDepartment department,
            Guid? sourceParentId = null)
        {
            this.document = document;
            IsDepartment = true;
            EntryId = department?.Id ?? Guid.NewGuid();
            DepartmentId = EntryId;
            InitializeComponent();
            Title = department == null ? "Add Container" : "Edit Container";
            SizeToContent = SizeToContent.Height;
            MaxHeight = SystemParameters.WorkArea.Height;
            oDepartmentFields.Visibility = Visibility.Visible;
            oDepartmentName.Text = department?.Name ?? "";
            oNotes.Text = department?.NotesText ?? "";
            var choices = DepartmentChoices(document);
            var excluded = department == null ? null : document.DepartmentSubtreeIds(EntryId);
            oParentDepartment.ItemsSource = excluded == null ? choices :
                choices.Where(item => !excluded.Contains(item.Key)).ToArray();

            // Keep the first parent in document order even though the picker is sorted by path.
            var parentIds = new HashSet<Guid>();
            if (department != null)
                foreach (var parent in document.Departments)
                {
                    if (!parent.Children.Contains(EntryId)) continue;
                    parentIds.Add(parent.Id);
                    if (!sourceParentId.HasValue) sourceParentId = parent.Id;
                }
            oCurrentParent.ItemsSource = parentIds.Count == 0 ? Array.Empty<KeyValuePair<Guid, string>>() :
                choices.Where(item => parentIds.Contains(item.Key)).ToArray();
            oCurrentParent.SelectedValue = sourceParentId;
            oParentDepartment.SelectedValue = department == null ? parentId : oCurrentParent.SelectedValue;
            oCurrentParent.Visibility = oCurrentParentLabel.Visibility =
                parentIds.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            oParentDepartment.Visibility = oParentLabel.Visibility = EntryId == document.RootDepartmentId ?
                Visibility.Collapsed : Visibility.Visible;
            Loaded += (sender, args) => { oDepartmentName.Focus(); oDepartmentName.SelectAll(); };
        }

        internal ChartEntryDialog(OrganizationDocument document, Guid departmentId, OrganizationPosition position,
            bool vacant)
        {
            this.document = document;
            sourceDepartmentId = departmentId;
            DepartmentId = departmentId;
            EntryId = position?.Id ?? Guid.NewGuid();
            occupant = position?.PersonId is Guid personId ? document.People.Find(item => item.Id == personId) : null;
            InitializeComponent();
            Title = position != null ? "Edit Position" : vacant ? "Add Vacancy" : "Add Person";
            Height = Math.Min(740, SystemParameters.WorkArea.Height);
            oPositionFields.Visibility = Visibility.Visible;
            oPositionDepartment.ItemsSource = DepartmentChoices(document);
            oPositionDepartment.SelectedValue = departmentId;
            oJobTitle.Text = position?.Title ?? "";
            oDepartmentManager.IsChecked = document.Departments.Single(item => item.Id == departmentId)
                .Managers.Contains(EntryId);

            // Only the primary manager picker offers an explicit "(None)" choice.
            var candidates = position == null ? document.Positions : EligibleManagers(document.Positions, EntryId);
            var managers = PositionChoices(document, candidates);
            var primary = new List<PositionChoice>(managers.Length + 1) { new PositionChoice(Guid.Empty, "(None)") };
            primary.AddRange(managers);
            oManager.ItemsSource = primary;
            oManager.SelectedValue = position?.ManagerPositionId ?? Guid.Empty;
            oSecondaryManagers.ItemsSource = managers;
            if (position?.SecondaryManagerPositionIds.Count > 0)
            {
                // Keep the chart's dotted-line order independent of the alphabetized picker.
                var choices = managers.ToDictionary(choice => choice.Id);
                foreach (Guid id in position.SecondaryManagerPositionIds)
                    oSecondaryManagers.SelectedItems.Add(choices[id]);
            }

            oPersonName.Text = occupant?.Name ?? "";
            oDisplayName.Text = occupant?.DisplayName == occupant?.Name ? "" : occupant?.DisplayName ?? "";
            oEmail.Text = occupant?.Email ?? "";
            oTelephone.Text = occupant?.Telephone ?? "";
            oCompany.Text = occupant?.Company ?? "";
            oSite.Text = occupant?.Site ?? "";
            oLocation.Text = occupant?.Location ?? "";
            oSignIn.Text = occupant?.UserPrincipalName ?? "";
            oChat.Text = occupant?.SipAddress ?? "";
            oFindUser.Visibility = oResolveEmail.Visibility = occupant == null ?
                Visibility.Visible : Visibility.Collapsed;
            oVacant.IsChecked = vacant;
            Closed += (sender, args) => closed = true;
            Loaded += (sender, args) =>
            {
                var field = vacant ? oJobTitle : oPersonName;
                field.Focus();
                field.SelectAll();
            };
        }

        private static IEnumerable<OrganizationPosition> EligibleManagers(List<OrganizationPosition> positions,
            Guid entryId)
        {
            // Exclude the position and its reports so the manager picker cannot introduce a reporting cycle.
            IEnumerable<(Guid Manager, Guid Report)> Links()
            {
                foreach (var job in positions)
                {
                    if (job.ManagerPositionId is Guid primary) yield return (primary, job.Id);
                    foreach (Guid manager in job.SecondaryManagerPositionIds) yield return (manager, job.Id);
                }
            }

            var reports = Links().ToLookup(link => link.Manager, link => link.Report);
            var excluded = new HashSet<Guid>();
            var pending = new Stack<Guid>();
            pending.Push(entryId);
            while (pending.Count > 0)
            {
                Guid id = pending.Pop();
                if (!excluded.Add(id)) continue;
                foreach (Guid report in reports[id]) pending.Push(report);
            }
            return positions.Where(job => !excluded.Contains(job.Id));
        }

        internal static KeyValuePair<Guid, string>[] DepartmentChoices(OrganizationDocument document, Guid? root = null)
        {
            var departments = document.Departments.ToDictionary(item => item.Id);
            var names = new Dictionary<Guid, string>();
            var pending = new Queue<(Guid Id, string Prefix)>();
            pending.Enqueue((root ?? document.RootDepartmentId, ""));
            while (pending.Count > 0)
            {
                var (id, prefix) = pending.Dequeue();
                if (names.ContainsKey(id)) continue;
                var department = departments[id];
                string path = prefix + document.DisplayText("Department", department.Name);
                names.Add(id, path);
                if (department.Children.Count == 0) continue;
                string childPrefix = path + " / ";
                foreach (Guid child in department.Children) pending.Enqueue((child, childPrefix));
            }
            return names.OrderBy(item => item.Value, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }

        internal sealed class PositionChoice
        {
            public Guid Id { get; }
            public string NameText { get; }
            public FontStyle PositionFontStyle { get; }

            internal PositionChoice(Guid id, string name, bool vacant = false)
            {
                Id = id;
                NameText = name;
                PositionFontStyle = vacant ? FontStyles.Italic : FontStyles.Normal;
            }
        }

        internal static PositionChoice[] PositionChoices(OrganizationDocument document,
            IEnumerable<OrganizationPosition> positions)
        {
            var people = document.People.ToDictionary(item => item.Id);
            return positions.Select(position =>
            {
                string title = document.DisplayText("Title", position.Title);
                if (!position.PersonId.HasValue)
                    return new PositionChoice(position.Id, OrganizationPosition.VacantLabel(title), vacant: true);
                if (string.IsNullOrWhiteSpace(title)) title = "Position";
                var person = people[position.PersonId.Value];
                return new PositionChoice(position.Id, document.DisplayText("DisplayName", person.Label) +
                    " — " + title);
            }).OrderBy(item => item.NameText, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }

        private void CurrentParent_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (oCurrentParent.SelectedItem is KeyValuePair<Guid, string> selection)
                oParentDepartment.SelectedValue = selection.Key;
        }

        private void Vacant_Changed(object sender, RoutedEventArgs e)
        {
            if (oPersonFields == null) return;
            DirectoryQuery_Changed(sender, null);
            oPersonFields.Visibility = oVacant.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
            oVacancyNote.Visibility = oVacant.IsChecked == true && occupant != null ?
                Visibility.Visible : Visibility.Collapsed;
        }

        private void DirectoryQuery_Changed(object sender, TextChangedEventArgs e)
        {
            if (directoryBusy) return;
            if (e != null) directoryUserConfirmed = false;
            if (oDirectoryMatches == null) return;
            oDirectoryMatches.ItemsSource = null;
            oDirectoryMatches.Visibility = oDirectoryStatus.Visibility = Visibility.Collapsed;
        }

        private async void FindUser_Click(object sender, RoutedEventArgs e)
        {
            await LookupUserAsync(sender == oResolveEmail);
        }

        private async void DirectoryMatches_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (oDirectoryMatches.SelectedItem is KeyValuePair<string, string> selection)
                await LookupUserAsync(false, selection.Key);
        }

        private (TextBox Field, string Value)[] DirectoryFields(UserStruct user) => new[]
        {
            (oPersonName, user.Name), (oDisplayName, user.DisplayName == user.Name ? "" : user.DisplayName),
            (oEmail, user.Email), (oTelephone, user.Telephone), (oCompany, user.Company), (oSite, user.Site),
            (oLocation, user.Location), (oSignIn, user.UserPrincipalName), (oChat, user.SipAddress)
        };

        internal async Task LookupUserAsync(bool email, string path = null)
        {
            if (directoryBusy || closed || IsDepartment || occupant != null || oVacant.IsChecked == true) return;
            var queryField = email ? oEmail : oPersonName;
            string query = queryField.Text.Trim();
            directoryUserConfirmed = false;
            DirectoryQuery_Changed(this, null);
            oError.Visibility = Visibility.Collapsed;
            if (path == null && (query.Length == 0 || (email && UserStruct.ValidateAddress(query).Length == 0)))
            {
                oError.Text = email ? "Enter a valid email address first." : "Enter a name or account name first.";
                oError.Visibility = Visibility.Visible;
                queryField.Focus();
                return;
            }

            directoryBusy = true;
            oPositionFields.IsEnabled = oSave.IsEnabled = oDirectoryMatches.IsEnabled = false;
            oDirectoryStatus.Text = "Searching Active Directory...";
            oDirectoryStatus.Visibility = Visibility.Visible;
            try
            {
                // A different lookup must not carry over fields supplied by the previously resolved account.
                if (directoryUser != null && !string.Equals(query, email ? directoryUser.Email : directoryUser.Name,
                    StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var entry in DirectoryFields(directoryUser))
                        if (entry.Field != queryField && entry.Field.Text == entry.Value) entry.Field.Clear();
                    if (oJobTitle.Text == directoryUser.Title) oJobTitle.Clear();
                    directoryUser = null;
                }

                // Keep directory work off the UI thread, and require a choice before filling ambiguous matches.
                if (path == null)
                {
                    var matches = await Task.Run(() => FindDirectoryUsers(query, email));
                    if (closed) return;
                    if (matches.Length != 1)
                    {
                        oDirectoryStatus.Text = matches.Length == 0 ?
                            "No matching users were found. You can enter the details manually." :
                            "Several users match. Choose a user to fill in their details.";
                        oDirectoryMatches.ItemsSource = matches;
                        oDirectoryMatches.Visibility = matches.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                        return;
                    }
                    path = matches[0].Key;
                }
                var user = await Task.Run(() => ReadDirectoryUser(path));
                if (closed) return;
                if (string.IsNullOrWhiteSpace(oJobTitle.Text) || oJobTitle.Text == directoryUser?.Title)
                    oJobTitle.Text = user.Title;
                foreach (var entry in DirectoryFields(user)) entry.Field.Text = entry.Value;

                // Bind the form only after a successful account read.
                directoryUser = user;
                directoryUserConfirmed = true;
                oDirectoryStatus.Text = "User found. Review the details, then save.";
                oDirectoryStatus.Visibility = Visibility.Visible;
            }
            catch (Exception exception)
            {
                Trace.WriteLine(exception);
                if (closed) return;
                oDirectoryStatus.Visibility = Visibility.Collapsed;
                oError.Text = exception is InvalidOperationException || exception is ArgumentException ||
                    exception is ConfigurationErrorsException ? exception.Message :
                    "Active Directory could not be reached. Check your connection or enter the details manually.";
                oError.Visibility = Visibility.Visible;
            }
            finally
            {
                directoryBusy = false;
                oPositionFields.IsEnabled = oSave.IsEnabled = oDirectoryMatches.IsEnabled = true;
            }
        }

        internal bool PrepareChange()
        {
            if (directoryBusy) return false;
            try
            {
                // Capture form values before the main window runs the edit on its worker thread.
                if (IsDepartment)
                {
                    string name = oDepartmentName.Text;
                    string notes = oNotes.Text;
                    Guid? parent = oParentDepartment.SelectedValue as Guid?;
                    Guid? source = oCurrentParent.SelectedValue as Guid?;
                    Change = candidate => candidate.SaveDepartment(EntryId, name, notes, parent, source);
                }
                else
                {
                    DepartmentId = (Guid?)oPositionDepartment.SelectedValue ?? Guid.Empty;
                    Guid manager = (Guid?)oManager.SelectedValue ?? Guid.Empty;
                    var resolved = directoryUserConfirmed ? directoryUser : null;
                    var position = new OrganizationPosition
                    {
                        Id = EntryId, Title = oJobTitle.Text,
                        SourceManagerPath = resolved?.ManagerSourcePath ?? "",
                        ManagerPositionId = manager == Guid.Empty ? (Guid?)null : manager,
                        SecondaryManagerPositionIds = oSecondaryManagers.SelectedItems
                            .Cast<PositionChoice>().Select(item => item.Id).ToList()
                    };
                    var person = oVacant.IsChecked == true ? null : new OrganizationPerson
                    {
                        Id = occupant?.Id ?? Guid.NewGuid(), Name = oPersonName.Text,
                        DirectoryId = resolved?.DirectoryId ?? Guid.Empty, SourcePath = resolved?.SourcePath ?? "",
                        DisplayName = oDisplayName.Text, Email = oEmail.Text,
                        Telephone = oTelephone.Text, EmployeeNumber = resolved?.EmployeeNumber,
                        Company = oCompany.Text, Site = oSite.Text, Location = oLocation.Text,
                        UserPrincipalName = oSignIn.Text, SipAddress = oChat.Text,
                        AdditionalAttributes = resolved?.AdditionalAttributes
                    };
                    bool departmentManager = oDepartmentManager.IsChecked == true;
                    Change = candidate => candidate.SavePosition(DepartmentId, sourceDepartmentId, position, person,
                        departmentManager);
                }

                // Validate on a copy and keep unchanged forms out of the undo history.
                byte[] before = OrganizationFile.Serialize(document);
                var preview = OrganizationFile.Deserialize(before);
                Change(preview);
                if (OrganizationFile.MatchesSnapshot(preview, before)) Change = null;
                oError.Visibility = Visibility.Collapsed;
                return true;
            }
            catch (Exception exception) when (exception is InvalidOperationException ||
                exception is InvalidDataException || exception is ArgumentException)
            {
                Change = null;
                oError.Text = exception.Message;
                oError.Visibility = Visibility.Visible;
                return false;
            }
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (PrepareChange()) DialogResult = true;
        }
    }
}
