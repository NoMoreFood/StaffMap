using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Configuration;
using System.Diagnostics;
using System.Linq;
using System.Net.Mail;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace StaffMap
{
    public class UserStruct : INotifyPropertyChanged
    {
        public Guid DirectoryId { get; set; }
        internal Guid PositionId { get; set; }
        internal UserStruct Manager { get; set; }
        internal UserStruct[] SecondaryManagers { get; set; } = Array.Empty<UserStruct>();
        public string DottedLineManagers => SecondaryManagers.Length == 0 ? "" :
            string.Join("; ", SecondaryManagers.Select(user => user.NameText));
        internal string SourcePath { get; set; }
        internal string ManagerSourcePath { get; set; }
        public string ReportingManager { get; set; }
        public string UserPrincipalName { get; set; }
        internal string DirectoryAddress => string.IsNullOrWhiteSpace(UserPrincipalName) ? Email : UserPrincipalName;
        private string email = "";
        public string Email
        {
            get => email;
            set => email = ValidateAddress(value);
        }
        public string Telephone { get; set; }
        public string EmployeeNumber { get; set; }
        public string Name { get; set; }
        public bool IsVacant { get; set; }
        public FontStyle PositionFontStyle => IsVacant ? FontStyles.Italic : FontStyles.Normal;
        internal bool CanChat => !IsVacant && InstantMessageAddress.Length > 0;
        internal bool CanEmail => !IsVacant && Email.Length > 0;
        public string DisplayName { get; set; }
        public string Title { get; set; }
        public string Company { get; set; }
        public string Site { get; set; }
        public string Location { get; set; }
        public string SipAddress { get; set; }
        internal Dictionary<string, string[]> AdditionalAttributes;
        internal Dictionary<string, string[]> CustomValues;
        internal IReadOnlyList<CustomRibbons.Field> RibbonFields;
        internal IReadOnlyDictionary<string, bool> FieldVisibility;

        internal string[] FieldValues(string key) =>
            CustomValues != null && CustomValues.TryGetValue(key, out var values) ? values : Array.Empty<string>();

        private DisplayNameRules textRules;
        private string nameText, titleText, companyText, siteText, locationText, telephoneText, emailText;
        public string NameText => DisplayNameRules.SingleLine(nameText ?? DisplayName);
        public string TitleText => DisplayNameRules.SingleLine(titleText ?? Title);
        public string CompanyText => DisplayNameRules.SingleLine(companyText ?? Company);
        public string SiteText => DisplayNameRules.SingleLine(siteText ?? Site);
        public string LocationText => DisplayNameRules.SingleLine(locationText ?? Location);
        public string TelephoneText => DisplayNameRules.SingleLine(telephoneText ?? Telephone);
        public string EmailText => DisplayNameRules.SingleLine(emailText ?? Email);
        public string ContactDetails => string.Join(Environment.NewLine, new (string Label, string Value)[]
        {
            ("Title", TitleText), ("Company", CompanyText), ("Site", SiteText), ("Office", LocationText),
            ("Email", EmailText), ("Phone", TelephoneText),
            ("Reports To", Manager?.NameText ?? DisplayNameRules.SingleLine(ReportingManager))
        }.Where(field => !string.IsNullOrWhiteSpace(field.Value)).Select(field => field.Label + ": " + field.Value));

        internal void FormatForDisplay(DisplayNameRules rules)
        {
            if (!rules.HasDisplayReplacements) return;

            // Prepare labels once per position. Directory identity, filter keys and contact actions keep the raw values.
            textRules = rules;
            titleText = rules.Format("Title", Title);
            nameText = IsVacant ? OrganizationPosition.VacantLabel(TitleText) :
                rules.Format("DisplayName", DisplayName);
            companyText = rules.Format("Company", Company);
            siteText = rules.Format("Site", Site);
            locationText = rules.Format("Office", Location);
            telephoneText = rules.Format("Telephone", Telephone);
            emailText = rules.Format("Email", Email);
            UpdatePresenceLabels();
        }

        private static readonly PropertyChangedEventArgs VisibilityChanged =
            new PropertyChangedEventArgs(nameof(PresenceDotVisibility));
        private static readonly PropertyChangedEventArgs BrushChanged =
            new PropertyChangedEventArgs(nameof(PresenceBrush));
        private static readonly PropertyChangedEventArgs StatusChanged =
            new PropertyChangedEventArgs(nameof(PresenceText));
        private static readonly PropertyChangedEventArgs DurationChanged =
            new PropertyChangedEventArgs(nameof(AwayDurationText));
        private int availability;
        private string activity = "";
        private string awayDuration;
        public string AwayDurationText { get; private set; }
        public string PresenceText { get; private set; } = "Status Unavailable";
        public event PropertyChangedEventHandler PropertyChanged;

        public string InstantMessageAddress
        {
            get
            {
                const string scheme = "sip:";
                string address = SipAddress;
                if (address?.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) == true)
                    address = address.Substring(scheme.Length);
                address = ValidateAddress(address);
                if (address.Length == 0) address = Email;
                if (address.Length == 0) address = ValidateAddress(UserPrincipalName);
                return address.Length == 0 ? "" : scheme + address;
            }
        }

        public string TeamsAddress
        {
            get
            {
                string address = ValidateAddress(UserPrincipalName);
                return address.Length == 0 ? Email : address;
            }
        }

        internal static string ValidateAddress(string address)
        {
            if (string.IsNullOrEmpty(address)) return "";
            foreach (char ch in address)
                if (char.IsWhiteSpace(ch) || ch == ',' || ch == ';' || ch == '<' || ch == '>') return "";
            try
            {
                return string.Equals(new MailAddress(address).Address, address, StringComparison.OrdinalIgnoreCase) ?
                    address : "";
            }
            catch (FormatException) { return ""; }
        }

        // MS-PRES defines each availability range by its lower bound.
        private const int Online = 3000, Idle = 4500, Busy = 6000, DoNotDisturb = 9000, Away = 12000, Offline = 18000;

        internal bool IsAvailable => availability >= Online && availability < Idle;

        internal static bool IsAway(int value) =>
            (value >= Idle && value < Busy) || (value >= Away && value < Offline);

        // Reserve the same space for unknown and vacant positions so live updates never move the names.
        public Visibility PresenceDotVisibility => !IsVacant && availability >= Online ?
            Visibility.Visible : Visibility.Hidden;

        public Brush PresenceBrush
        {
            get
            {
                string key;
                if (availability < Online || availability >= Offline) key = "ChartUnavailableBrush";
                else if (IsAvailable) key = "ChartAvailableBrush";
                else if (IsAway(availability)) key = "ChartAwayBrush";
                else key = "ChartBusyBrush";
                return (Brush)Application.Current.FindResource(key);
            }
        }

        private void UpdatePresenceLabels()
        {
            // Format the complete readouts once per update, including fallback statuses supplied by Staff Map.
            bool away = IsAway(availability);
            string status = activity;
            if (string.IsNullOrWhiteSpace(status))
            {
                if (away) status = "Away";
                else if (availability >= Offline) status = "Offline";
                else if (availability >= DoNotDisturb) status = "Do Not Disturb";
                else if (availability >= Busy) status = "Busy";
                else status = availability >= Online ? "Available" : "Status Unavailable";
            }
            PresenceText = away && awayDuration != null ? status + " (" + awayDuration + ")" : status;
            AwayDurationText = awayDuration == null ? null : "Away " + DisplayNameRules.SingleLine(awayDuration);
            if (textRules == null) return;
            try
            {
                PresenceText = textRules.Format("Presence", PresenceText);
                AwayDurationText = DisplayNameRules.SingleLine(textRules.Format("Presence", AwayDurationText));
            }
            catch (ConfigurationErrorsException exception) { Trace.WriteLine(exception); }
        }

        public void SetPresence(int value, string description, string duration = null)
        {
            bool availabilityChanged = availability != value;
            bool durationChanged = awayDuration != duration;
            if (!availabilityChanged && !durationChanged && activity == description) return;
            var visibility = PresenceDotVisibility;
            activity = description;
            availability = value;
            awayDuration = duration;
            UpdatePresenceLabels();
            if (visibility != PresenceDotVisibility) PropertyChanged?.Invoke(this, VisibilityChanged);
            if (availabilityChanged) PropertyChanged?.Invoke(this, BrushChanged);
            PropertyChanged?.Invoke(this, StatusChanged);
            if (durationChanged) PropertyChanged?.Invoke(this, DurationChanged);
        }

        public static event EventHandler<PropertyChangedEventArgs> StaticPropertyChanged;
        internal void RefreshTheme() => PropertyChanged?.Invoke(this, BrushChanged);

        public static void SendEmail(IEnumerable<UserStruct> members) =>
            SendEmail(members, OpenEmailLink, recipients =>
            {
                string prompt = $"Copy the recipient list ({recipients.Length:N0}) to the clipboard " +
                    "so you can paste it into a new message?";
                if (MessageDialog.Show(Application.Current.MainWindow, prompt, "Email Recipients",
                    MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                    CopyText(string.Join("; ", recipients));
            });

        internal static void SendEmail(IEnumerable<UserStruct> members, Func<string, bool> openLink,
            Action<string[]> offerCopy)
        {
            var recipients = members.Where(user => user.CanEmail).Select(user => user.Email)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (recipients.Length == 0) return;

            // Mail handlers have different URI limits. Keep the entire list available when a link cannot carry it.
            const int maxMailtoLength = 2048;
            if (recipients.Sum(address => (long)address.Length) <= maxMailtoLength)
            {
                string link = "mailto:" + string.Join(";", recipients.Select(Uri.EscapeDataString));
                if (link.Length <= maxMailtoLength && openLink(link)) return;
            }
            offerCopy(recipients);
        }

        private static bool OpenEmailLink(string link)
        {
            try
            {
                Process.Start(new ProcessStartInfo(link) { UseShellExecute = true })?.Dispose();
                return true;
            }
            catch (Exception exception)
            {
                Trace.WriteLine(exception);
                return false;
            }
        }

        internal static void CopyText(string text)
        {
            try { Clipboard.SetText(text); }
            catch (Exception exception)
            {
                Trace.WriteLine(exception);
                MessageDialog.Show(Application.Current.MainWindow, "The clipboard could not be updated. Try again.");
            }
        }

        private static Visibility _SiteVisible = Visibility.Collapsed;
        private static Visibility _LocationVisible = Visibility.Collapsed;
        private static Visibility _TelephoneVisible = Visibility.Collapsed;
        private static Visibility _ContactVisible = Visibility.Visible;
        private static Visibility _AwayDurationVisible = Visibility.Collapsed;
        private static Visibility _TitleVisible = Visibility.Collapsed;
        private static Visibility _EmployeeNumberVisible = Visibility.Collapsed;
        private static Visibility _ToolsVisible = Visibility.Visible;

        private static void SetVisibility(ref Visibility field, Visibility value, [CallerMemberName] string name = null)
        {
            if (field == value) return;
            field = value;
            StaticPropertyChanged?.Invoke(null, new PropertyChangedEventArgs(name));
        }

        public static Visibility SiteVisible
        {
            get => _SiteVisible;
            set => SetVisibility(ref _SiteVisible, value);
        }

        public static Visibility LocationVisible
        {
            get => _LocationVisible;
            set => SetVisibility(ref _LocationVisible, value);
        }

        public static Visibility TelephoneVisible
        {
            get => _TelephoneVisible;
            set => SetVisibility(ref _TelephoneVisible, value);
        }

        public static Visibility ContactVisible
        {
            get => _ContactVisible;
            set => SetVisibility(ref _ContactVisible, value);
        }

        public static Visibility AwayDurationVisible
        {
            get => _AwayDurationVisible;
            set => SetVisibility(ref _AwayDurationVisible, value);
        }

        public static Visibility TitleVisible
        {
            get => _TitleVisible;
            set => SetVisibility(ref _TitleVisible, value);
        }

        public static Visibility EmployeeNumberVisible
        {
            get => _EmployeeNumberVisible;
            set => SetVisibility(ref _EmployeeNumberVisible, value);
        }

        public static Visibility ToolsVisible
        {
            get => _ToolsVisible;
            set => SetVisibility(ref _ToolsVisible, value);
        }
    }

    public partial class OrgLevelControl : UserControl
    {
        public static readonly RoutedEvent BranchChangedEvent = EventManager.RegisterRoutedEvent(
            "BranchChanged", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(OrgLevelControl));
        public static readonly RoutedEvent FocusRequestedEvent = EventManager.RegisterRoutedEvent(
            "FocusRequested", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(OrgLevelControl));
        public OrgLevelConstruction.OrgLevel Organization { get; private set; }
        internal OrgLevelControl ParentDepartment { get; set; }
        internal ItemsControl NotesFooter { get; set; }
        private bool isCollapsed;
        private int headcount;
        private List<UserStruct> directReports = new List<UserStruct>();
        private IEnumerable<UserStruct> levelRecipients = Array.Empty<UserStruct>();
        private IEnumerable<UserStruct> branchRecipients = Array.Empty<UserStruct>();
        internal Action<IEnumerable<UserStruct>> StartConversation = OfficePresence.StartConversation;
        internal Action<IEnumerable<UserStruct>> ComposeEmail = UserStruct.SendEmail;

        public OrgLevelControl()
        {
            InitializeComponent();
            NotesFooter = oNotes;
            Focusable = true;
            IsTabStop = true;
            ContextMenu = new ContextMenu();
            ContextMenu.Opened += (sender, args) =>
            {
                ContextMenu.Items.Clear();
                AddAvailableChat(ContextMenu, "Chat With Available People");
                (Window.GetWindow(this) as MainWindow)?.AddAuthoringMenuItems(ContextMenu, this);
            };
        }

        public Brush BorderColor
        {
            get => oMainBorder.BorderBrush;
            set => oMainBorder.BorderBrush = value;
        }

        public void SetOrganization(OrgLevelConstruction.OrgLevel organization, bool limitCollapsed = false,
            bool treeView = false, Func<UserStruct, bool> filter = null, bool summary = false, bool columns = false,
            bool vacancies = false)
        {
            bool reuseRows = Organization != null && Organization != organization &&
                Organization.DocumentId == organization.DocumentId && organization.DocumentId != Guid.Empty;
            Organization = organization;

            // Reserve a short heading while measuring shared widths. The root has a row of its own.
            oOrgLevelLabel.MaxWidth = FontSize * (ParentDepartment == null ? 12 : 7);

            // Keep unfiltered rosters on the direct list-copy path.
            IEnumerable<UserStruct> Filtered(IEnumerable<UserStruct> users) =>
                filter == null ? users : users.Where(filter);
            SetMembers(organization.Caption, Filtered(organization.oManagers).ToList(),
                Filtered(organization.oReports).ToList(),
                Filtered(OrgLevelConstruction.UniqueMembers(organization, vacancies: vacancies)),
                summary, reuseRows, columns);
            NotesFooter.ItemsSource = organization.Notes;
            oOrgGrid.ToolTip = organization.DocumentId == Guid.Empty ? null :
                ParentDepartment == null ? "Drop Organizations Or People Here To Move Them Into This Organization" :
                    "Drag This Heading To Move The Organization And Its Subtree";

            int childCount = organization.oSubs.Count;
            oHeadcount.ToolTip = vacancies ? "Vacant Positions, Including Nested Containers" :
                "Unique People, Including Managers. Total Includes Nested Containers.";
            if (vacancies) oHeadcount.Text = headcount == 1 ? "1 vacancy" : $"{headcount:N0} vacancies";
            else if (!columns && childCount > 0)
            {
                int direct = Filtered(OrgLevelConstruction.UniqueMembers(organization, false)).Count();
                oHeadcount.Text = $"{direct:N0} This Level · {headcount:N0} Total";
            }
            else oHeadcount.Text = headcount == 1 ? "1 person" : $"{headcount:N0} people";
            oHeadcount.Visibility = Visibility.Visible;
            oFocusButton.Visibility = ParentDepartment == null ? Visibility.Collapsed : Visibility.Visible;

            // Put the tree disclosure below the members and label the affected branch.
            isCollapsed = organization.IsCollapsed || limitCollapsed;
            oBranchButton.Visibility = childCount == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (treeView) Place(oBranchButton, 5, 0, 5);
            else Place(oBranchButton, 0, 4);
            oBranchButton.Style = (Style)FindResource(treeView ? "TreeBranchButton" : "ContactToolButton");
            oBranchButton.Margin = treeView ? new Thickness(4, 8, 4, 0) : new Thickness(4, 0, 0, 0);
            oBranchIcon.Data = (Geometry)FindResource((treeView ? "Tree" : "") +
                (isCollapsed ? "ExpandIconGeometry" : "CollapseIconGeometry"));
            string action = (isCollapsed ? "Show " : "Hide ") + childCount.ToString("N0") +
                (childCount == 1 ? " Container" : " Containers");
            oBranchLabel.Text = action;
            oBranchLabel.Visibility = treeView ? Visibility.Visible : Visibility.Collapsed;
            oBranchButton.ToolTip = isCollapsed ? "Show Child Containers" : "Hide Nested Containers";
            System.Windows.Automation.AutomationProperties.SetName(oBranchButton,
                action + " Under " + organization.Caption);
        }

        internal void FitHeading(double cardWidth)
        {
            // Leave room for controls and any other fields beside the name.
            var margin = oOrgLevelLabel.Margin;
            double width = cardWidth - (ActualWidth - oOrgGrid.ActualWidth) - margin.Left - margin.Right;
            if (width > oOrgLevelLabel.MaxWidth) oOrgLevelLabel.MaxWidth = Math.Min(width, 320);
        }

        private void Branch_Click(object sender, RoutedEventArgs e)
        {
            Organization.IsCollapsed = !isCollapsed;
            RaiseEvent(new RoutedEventArgs(BranchChangedEvent, this));
        }

        private void Focus_Click(object sender, RoutedEventArgs e)
        {
            RaiseEvent(new RoutedEventArgs(FocusRequestedEvent, this));
        }

        public void SetMembers(string name, List<UserStruct> managers, List<UserStruct> reports) =>
            SetMembers(name, managers, reports, null, false);

        private void SetMembers(string name, List<UserStruct> managers, List<UserStruct> reports,
            IEnumerable<UserStruct> branchMembers, bool summary, bool reuseRows = false, bool columns = false)
        {
            oOrgLevelLabel.Text = name ?? "";
            oHeadcount.Visibility = Visibility.Collapsed;
            directReports = reports;

            void UpdateRows(StackPanel panel, List<UserStruct> users, bool hidden)
            {
                var rows = panel.Children;
                if (hidden || !reuseRows) rows.Clear();
                if (hidden) return;

                // Moving one person usually inserts or removes a single row between two unchanged runs.
                int first = 0, oldEnd = rows.Count, newEnd = users.Count;
                while (first < oldEnd && first < newEnd &&
                    ((OrgIndividual)rows[first]).UserStructSource == users[first]) first++;
                while (oldEnd > first && newEnd > first &&
                    ((OrgIndividual)rows[oldEnd - 1]).UserStructSource == users[newEnd - 1])
                {
                    oldEnd--;
                    newEnd--;
                }
                if (oldEnd > first) rows.RemoveRange(first, oldEnd - first);
                for (int index = first; index < newEnd; index++)
                    rows.Insert(index, new OrgIndividual(users[index]));
            }

            // Column layouts place reports directly into their roster grid.
            UpdateRows(oManagerStackPanel, managers, summary);
            UpdateRows(oReportsStackPanel, reports, summary || columns);
            oManagers.Visibility = oManagerStackPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            oReportsLabel.Visibility = oReportsStackPanel.Visibility = oReportsStackPanel.Children.Count > 0 ?
                Visibility.Visible : Visibility.Collapsed;

            // Count the whole filtered branch and check contact availability in the same pass.
            levelRecipients = managers.Concat(reports);
            branchRecipients = branchMembers ?? levelRecipients;
            bool canEmail = false, canChat = false;
            int count = 0;
            foreach (var user in branchRecipients)
            {
                count++;
                if (!canEmail) canEmail = user.CanEmail;
                if (!canChat) canChat = user.CanChat;
                if (branchMembers == null && canEmail && canChat) break;
            }
            if (branchMembers != null) headcount = count;
            oEmailButton.Visibility = canEmail ? Visibility.Visible : Visibility.Collapsed;
            oMessageButton.Visibility = canChat ? Visibility.Visible : Visibility.Collapsed;
        }

        private void AddAvailableChat(ContextMenu menu, string header)
        {
            // Keep the query live so presence changes while the menu is open affect the conversation.
            var available = branchRecipients.Where(user => user.IsAvailable && user.CanChat);
            if (!available.Any()) return;
            menu.Items.Add(CreateContactItem(header, available, StartConversation,
                "Chat with everyone marked green in this organization and its nested organizations. " +
                "Current filters apply."));
        }

        private void ContactMenu_Click(object sender, RoutedEventArgs e)
        {
            var button = (Button)sender;
            bool email = button == oEmailButton;
            var contact = email ? ComposeEmail : StartConversation;
            var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
            var bySite = new MenuItem { Header = "By Site" };
            var byCompany = new MenuItem { Header = "By Company" };

            // Use the same recipients for a scope and its site and company choices.
            void AddScope(string header, IEnumerable<UserStruct> recipients, string toolTip = null)
            {
                var members = recipients.Where(user => email ? user.CanEmail : user.CanChat).ToList();
                if (members.Count == 0) return;
                menu.Items.Add(CreateContactItem(header, members, contact, toolTip));
                foreach (var category in new[] { bySite, byCompany })
                {
                    bool site = category == bySite;
                    var options = email ? new MenuItem { Header = header, ToolTip = toolTip } : category;
                    var groups = members.GroupBy(user => site ? user.Site : user.Company,
                        StringComparer.OrdinalIgnoreCase);
                    foreach (var group in groups.Where(group => !string.IsNullOrWhiteSpace(group.Key))
                        .OrderBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase))
                    {
                        var first = group.First();
                        string label = site ? first.SiteText : first.CompanyText;
                        if (!string.IsNullOrWhiteSpace(label))
                            options.Items.Add(CreateContactItem(label, group, contact));
                    }
                    if (email && options.HasItems) category.Items.Add(options);
                }
            }

            if (email)
            {
                AddScope("This Level", levelRecipients, "Email matching managers and members in this organization.");
                AddScope("All Descendants", branchRecipients,
                    "Email matching managers and members in this organization and its nested organizations.");
            }
            else AddAvailableChat(menu, "All Available");
            AddScope("All Direct Reports", directReports);
            if (bySite.HasItems) menu.Items.Add(bySite);
            if (byCompany.HasItems) menu.Items.Add(byCompany);
            if (!menu.HasItems) menu.Items.Add(new MenuItem { Header = "No One Available", IsEnabled = false });

            // Release the roster after the closing animation unless another menu has already opened.
            menu.Closed += (source, args) =>
            {
                if (button.ContextMenu == menu) button.ContextMenu = null;
            };
            button.ContextMenu = menu;
            menu.IsOpen = true;
        }

        private static MenuItem CreateContactItem(string header, IEnumerable<UserStruct> members,
            Action<IEnumerable<UserStruct>> contact, string toolTip = null)
        {
            var item = new MenuItem { Header = header, ToolTip = toolTip };
            item.Click += (sender, args) =>
            {
                args.Handled = true;
                if (members.Any()) contact(members);
            };
            return item;
        }
    }
}
