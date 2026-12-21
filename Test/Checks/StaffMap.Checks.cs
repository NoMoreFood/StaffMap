using DrawTree;
using StaffMap;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Controls.Ribbon;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using Path = System.Windows.Shapes.Path;
using System.Windows.Threading;

internal static partial class StaffMapChecks
{
    private static int checks;

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            // Keep bitmap verification active when an unattended Windows session has no connected display.
            AppContext.SetSwitch("Switch.System.Windows.Media.ShouldRenderEvenWhenNoDisplayDevicesAreAvailable", true);
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            application.Resources = new ResourceDictionary
            {
                Source = new Uri("/StaffMap;component/LocalDictionary.xaml", UriKind.Relative)
            };
            CheckNameRules(args[0]);
            CheckCustomRibbons(args[0]);
            CheckDirectorySettings(args[0]);
            CheckVisualizations(args[0]);
            CheckDepartmentColumns(args[0]);
            CheckManagerTitles();
            CheckInformation(args[0]);
            CheckTreePositions();
            CheckMemberReplacementAndMenus();
            CheckOrganizationEmail();
            CheckOrganizationChat();
            CheckContactAddresses();
            CheckOfficePresence();
            CheckContactCards();
            CheckLayouts(args[0]);
            CheckRecalculationAnimation(args[0]);
            CheckLargeChartFit();
            CheckPrinting();
            CheckPublishing(args[0]);
            CheckFeatures(args[0]);
            CheckDepartments(args[0]);
            CheckWorkforceMetrics(args[0]);
            CheckViewsAndReporting(args[0]);
            CheckExchange(args[0]);
            CheckDirectoryRefresh(args[0]);
            CheckParallelDirectoryLoading();
            CheckOrganizationImport(args[0]);
            CheckDocuments(args[0]);
            Console.WriteLine("Checking editing and drag-and-drop...");
            CheckEditing(args[0]);
            Console.WriteLine("Checking authoring...");
            CheckAuthoring(args[0]);
            Console.WriteLine("Checking themes and ribbon...");
            CheckThemes(args[0]);
            if (args.Skip(1).Contains("theme-tracking")) CheckWindowsThemeTracking();
            if (args.Skip(1).Contains("offline")) CheckOfflineStartup();
            string directory = args.Skip(1).FirstOrDefault(argument => argument.StartsWith("directory:"));
            if (directory != null) CheckDirectory(directory.Substring("directory:".Length));
            Console.WriteLine("Passed {0} assertions.", checks);
            application.Shutdown();
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
    }

    private static void Require(bool condition, string message)
    {
        checks++;
        if (!condition) throw new InvalidOperationException(message);
    }

    private static readonly string[] StandardLayouts =
        { "oLayoutVerticalCondensed", "oLayoutTreeVertical", "oLayoutHorizontalCondensed" };

    private static Dictionary<string, RibbonToggleButton> LayoutButtons(MainWindow window) =>
        ((RibbonGroup)window.FindName("oLayoutStyleGroup")).Items.OfType<RibbonToggleButton>()
            .ToDictionary(button => (string)button.Tag);

    private static FieldInfo WindowField(string name) =>
        typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);

    private static OrganizationDocument RoundTrip(OrganizationDocument document) =>
        OrganizationFile.Deserialize(OrganizationFile.Serialize(document));

    private static void RequireThrows<T>(Action action, string message) where T : Exception
    {
        bool threw = false;
        try { action(); }
        catch (T) { threw = true; }
        Require(threw, message);
    }

    private static void WithWindow(Action<MainWindow> check, Func<UserStruct, Rect, bool> tryShowContactCard = null)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            var window = new MainWindow(false, tryShowContactCard: tryShowContactCard)
            {
                ConfirmSaveChanges = () => MessageBoxResult.No, WindowState = WindowState.Normal,
                ShowInTaskbar = false, Left = -2000, Top = -2000
            };
            try { check(window); }
            finally
            {
                window.ConfirmSaveChanges = () => MessageBoxResult.No;
                window.Close();
                DrainPresenceEvents();
            }
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static void CheckTreePositions()
    {
        var random = new Random(1979);
        for (int sample = 0; sample < 150; sample++)
        {
            var root = new TreeNodeModel<string>("Root");
            var nodes = new List<TreeNodeModel<string>> { root };
            for (int index = 0; index < 160; index++)
            {
                var parent = nodes[random.Next(nodes.Count)];
                var child = new TreeNodeModel<string>("Department");
                parent.Children.Add(child);
                nodes.Add(child);
            }
            double spacing = sample % 2 == 0 ? 1 : 8;
            if (spacing == 8)
                foreach (var node in nodes) node.Width = random.Next(40, 801) / 2.0;
            TreeHelpers<string>.CalculateNodePositions(root, spacing);
            foreach (var level in nodes.GroupBy(node => node.Y))
            {
                double previousRight = double.NegativeInfinity;
                foreach (var node in level.OrderBy(node => node.X))
                {
                    double left = node.X - node.Width / 2;
                    Require(left >= -.001 && !double.IsInfinity(node.X), "A department is outside the chart.");
                    Require(left - previousRight >= spacing - .001, "Departments overlap at the same level.");
                    Require(node.Children.Count == 0 || Math.Abs(node.X -
                        (node.Children.First().X + node.Children.Last().X) / 2) < .001f,
                        "A parent is not centered over its child containers.");
                    previousRight = node.X + node.Width / 2;
                }
            }
            var positions = nodes.Select(node => node.X).ToArray();
            TreeHelpers<string>.CalculateNodePositions(root, spacing);
            Require(nodes.Select(node => node.X).SequenceEqual(positions), "Repeated layout changes positions.");
        }

        var wide = new TreeNodeModel<string>("Root");
        for (int index = 0; index < 1500; index++)
        {
            var child = new TreeNodeModel<string>("Department");
            child.Children.Add(new TreeNodeModel<string>("Team"));
            wide.Children.Add(child);
        }
        TreeHelpers<string>.CalculateNodePositions(wide);
        for (int index = 1; index < wide.Children.Count; index++)
        {
            Require(wide.Children[index].X - wide.Children[index - 1].X >= .999f &&
                wide.Children[index].Children[0].X - wide.Children[index - 1].Children[0].X >= .999f,
                "A wide hierarchy overlaps departments or teams.");
        }
    }

    private static UserStruct User(string name, string company, string site, bool telephone = true)
    {
        return new UserStruct
        {
            DisplayName = name, Title = "Engineer", Email = name.Replace(" ", ".") + "@example.test",
            UserPrincipalName = name.Replace(" ", ".") + "@example.test", Company = company, Site = site,
            Telephone = telephone ? "+1 555 0100 ext. 123" : ""
        };
    }

    private static void CheckMemberReplacementAndMenus()
    {
        var first = new OrgLevelControl();
        var second = new OrgLevelControl();
        var empty = new List<UserStruct>();
        first.SetMembers(null, empty, new List<UserStruct> { User("Alex Morgan", "First Company", "North") });
        first.SetMembers("First", empty, empty);
        Require(((StackPanel)first.FindName("oReportsStackPanel")).Children.Count == 0, "Stale members remain.");
        first.SetMembers("First", empty, new List<UserStruct> { User("Alex Morgan", "First Company", "North") });
        second.SetMembers("Second", empty, new List<UserStruct> { User("Sam Taylor", "Second Company", "South") });
        Layout(first, 900, 250);
        Require(Math.Abs(((TextBlock)first.FindName("oOrgLevelLabel")).TranslatePoint(new Point(), first).X -
            ((TextBlock)first.FindName("oReportsLabel")).TranslatePoint(new Point(), first).X) < .01,
            "An expanded department title is misaligned with its members.");
        Require(((TextBlock)first.FindName("oReportsLabel")).Visibility == Visibility.Visible,
            "The reports label does not return after replacing members.");
        foreach (var (card, company) in new[] { (first, "First Company"), (second, "Second Company") })
        {
            foreach (string action in new[] { "oEmailButton", "oMessageButton" })
            {
                var button = (Button)card.FindName(action);
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
                var options = button.ContextMenu.Items.OfType<MenuItem>()
                    .Single(item => (string)item.Header == "By Company");
                if (action == "oEmailButton")
                    options = options.Items.OfType<MenuItem>()
                        .Single(item => (string)item.Header == "All Direct Reports");
                Require(options.Items.OfType<MenuItem>().Select(item => (string)item.Header)
                    .SequenceEqual(new[] { company }), "The contact menu shows the wrong department's companies.");
                button.ContextMenu.IsOpen = false;
            }
        }
        var user = new OrgIndividual(User("Jordan Lee", "Company", "Site", false));
        Require(user.Focusable && user.IsTabStop, "A contact cannot receive keyboard focus.");
        var rightClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
        {
            RoutedEvent = Control.PreviewMouseDoubleClickEvent
        };
        user.RaiseEvent(rightClick);
        Require(!rightClick.Handled, "A right-button double-click starts a conversation.");
        var unavailable = new OrgIndividual(new UserStruct { DisplayName = "Unavailable Contact" });
        Require(unavailable.Focusable && unavailable.IsTabStop, "Person details cannot receive keyboard focus.");
        user.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Require(Descendants<TextBlock>(user).All(text => text.Text != "()" || text.Visibility == Visibility.Collapsed),
            "A missing telephone number leaves empty parentheses.");
    }

    private static void CheckOrganizationEmail()
    {
        var root = new OrgLevelConstruction.OrgLevel { Description = "Company" };
        var team = new OrgLevelConstruction.OrgLevel { Description = "Engineering" };
        var child = new OrgLevelConstruction.OrgLevel { Description = "Design" };
        root.oSubs.Add(team);
        team.oSubs.Add(child);
        root.oManagers.Add(User("Outside Manager", "Company", "North"));
        var manager = User("Team Manager", "Company", "North");
        var shared = User("Shared Member", "Partner", "North");
        var designer = User("Designer", "Partner", "West");
        team.oManagers.Add(manager);
        team.oReports.Add(shared);
        child.oManagers.Add(designer);
        child.oReports.AddRange(new[] { shared, User("Filtered Member", "Company", "South"),
            new UserStruct { DisplayName = "No Email", Site = "North" } });

        // Open the child organization's menu while the visible level limit hides its descendants.
        var nodes = new List<TreeNodeModel<OrgLevelControl>>();
        bool Matches(UserStruct user) => user.Site != "South";
        OrgLevelConstruction.CreateTree(root, nodes, visibleLevels: 2, filter: Matches);
        var card = nodes.Single(node => node.Item.Organization == team).Item;
        var button = (Button)card.FindName("oEmailButton");
        UserStruct[] recipients = null;
        card.ComposeEmail = users => recipients = users.ToArray();
        void CheckRecipients(string path, params UserStruct[] expected)
        {
            recipients = null;
            ItemsControl options = button.ContextMenu;
            foreach (string header in path.Split('/'))
                options = options.Items.OfType<MenuItem>().Single(entry => (string)entry.Header == header);
            var item = (MenuItem)options;
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
            Require(recipients?.Length == expected.Length && new HashSet<UserStruct>(recipients).SetEquals(expected),
                path + " includes duplicate or out-of-scope recipients, or misses a matching person.");
        }
        Click(card, "oEmailButton");
        CheckRecipients("This Level", manager, shared);
        CheckRecipients("All Descendants", manager, shared, designer);
        CheckRecipients("All Direct Reports", shared);
        CheckRecipients("By Company/This Level/Company", manager);
        CheckRecipients("By Company/All Descendants/Partner", shared, designer);
        CheckRecipients("By Company/All Direct Reports/Partner", shared);
        CheckRecipients("By Site/This Level/North", manager, shared);
        CheckRecipients("By Site/All Descendants/West", designer);
        CheckRecipients("By Site/All Direct Reports/North", shared);
        button.ContextMenu.IsOpen = false;

        // Radial cards keep the same filtered mail scopes while displaying only the organization heading.
        card.SetOrganization(team, filter: Matches, summary: true);
        Require(button.Visibility == Visibility.Visible &&
            ((Panel)card.FindName("oManagerStackPanel")).Children.Count == 0 &&
            ((Panel)card.FindName("oReportsStackPanel")).Children.Count == 0,
            "A radial summary hides the mail action or renders individual people.");
        Click(card, "oEmailButton");
        CheckRecipients("This Level", manager, shared);
        CheckRecipients("All Descendants", manager, shared, designer);
        CheckRecipients("By Company/All Descendants/Partner", shared, designer);
        button.ContextMenu.IsOpen = false;

        card.SetOrganization(team, filter: user => user == designer, summary: true);
        Require(button.Visibility == Visibility.Visible, "An organization cannot email its only nested recipient.");
        Click(card, "oEmailButton");
        Require(button.ContextMenu.Items.OfType<MenuItem>().Select(item => (string)item.Header)
            .SequenceEqual(new[] { "All Descendants", "By Site", "By Company" }) &&
            button.ContextMenu.Items.OfType<MenuItem>().Where(item => item.HasItems).All(category =>
                category.Items.OfType<MenuItem>().Single().Header.Equals("All Descendants")),
            "The mail menu offers scopes with no matching recipients.");
        CheckRecipients("All Descendants", designer);
        CheckRecipients("By Site/All Descendants/West", designer);
        button.ContextMenu.IsOpen = false;
        card.SetOrganization(team, filter: user => user.Email.Length == 0, summary: true);
        Require(button.Visibility == Visibility.Collapsed, "The organization offers email without a valid recipient.");

        // Exercise the mail-client handoff without starting a real draft or modifying the desktop clipboard.
        var list = new[] { new UserStruct { Email = "first+team@example.test" }, manager,
            new UserStruct { Email = manager.Email.ToUpperInvariant() },
            new UserStruct { IsVacant = true, Email = "vacancy@example.test" }, new UserStruct { Email = "invalid" } };
        string link = null;
        string[] copy = null;
        UserStruct.SendEmail(list, uri => { link = uri; return true; }, addresses => copy = addresses);
        Require(link == "mailto:first%2Bteam%40example.test;" + Uri.EscapeDataString(manager.Email) && copy == null,
            "A short draft loses, duplicates or mis-encodes a recipient.");
        UserStruct.SendEmail(list, uri => false, addresses => copy = addresses);
        Require(copy.SequenceEqual(new[] { list[0].Email, manager.Email }),
            "A failed mail handler loses the original recipient addresses.");
        var everyone = Enumerable.Range(0, 5000).Select(i => new UserStruct
            { Email = $"person+{i}@example.test" }).ToArray();
        link = null;
        copy = null;
        var extras = new[] { new UserStruct { Email = everyone[0].Email.ToUpperInvariant() }, list[3], list[4] };
        UserStruct.SendEmail(everyone.Concat(extras),
            uri => { link = uri; return true; }, addresses => copy = addresses);
        Require(link == null && copy != null && copy.SequenceEqual(everyone.Select(user => user.Email)),
            "A large mailing list is truncated or passed to the shell.");
    }

    private static void CheckOrganizationChat()
    {
        var manager = User("Manager", "Company", "North");
        var shared = User("Shared", "Company", "North");
        var designer = new UserStruct { DisplayName = "Designer", SipAddress = "sip:design@example.test" };
        var filtered = User("Filtered", "Company", "South");
        var outside = User("Outside", "Company", "North");
        var vacancy = new UserStruct { IsVacant = true, Email = "vacancy@example.test" };
        var missing = new UserStruct { DisplayName = "No Address" };
        var child = new OrgLevelConstruction.OrgLevel
        {
            Description = "Design", oManagers = { designer }, oReports = { shared, filtered, vacancy, missing }
        };
        var team = new OrgLevelConstruction.OrgLevel
        {
            Description = "Engineering", oManagers = { manager }, oReports = { shared }, oSubs = { child }
        };
        var root = new OrgLevelConstruction.OrgLevel
        {
            Description = "Company", oReports = { outside }, oSubs = { team }
        };
        var nodes = new List<TreeNodeModel<OrgLevelControl>>();
        OrgLevelConstruction.CreateTree(root, nodes, visibleLevels: 2, filter: user => user.Site != "South");
        var card = nodes.Single(node => node.Item.Organization == team).Item;
        var button = (Button)card.FindName("oMessageButton");
        UserStruct[] recipients = null;
        card.StartConversation = users => recipients = users.ToArray();
        void Choose(ContextMenu menu, string header, params UserStruct[] expected)
        {
            recipients = null;
            var item = menu.Items.OfType<MenuItem>().Single(entry => header.Equals(entry.Header));
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
            menu.IsOpen = false;
            Require(expected.Length == 0 ? recipients == null : recipients?.SequenceEqual(expected) == true,
                header + " opened a chat with stale, duplicate or out-of-scope participants.");
        }

        // Presence arrives after layout. A shared member and a nested SIP-only manager each belong in one chat.
        foreach (var person in new[] { manager, shared, designer, filtered, outside, vacancy, missing })
            person.SetPresence(3000, "Online");
        designer.SetPresence(4499, "");
        Click(card, "oMessageButton");
        Choose(button.ContextMenu, "All Available", manager, shared, designer);

        // Both entry points must follow presence changes, even between opening the menu and choosing the action.
        card.ContextMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, card.ContextMenu));
        manager.SetPresence(4500, "Idle");
        shared.SetPresence(6000, "Busy");
        Choose(card.ContextMenu, "Chat With Available People", designer);
        Click(card, "oMessageButton");
        designer.SetPresence(18000, "Offline");
        manager.SetPresence(3500, "Online");
        Choose(button.ContextMenu, "All Available", manager);
        manager.SetPresence(0, "");
        Click(card, "oMessageButton");
        Require(!button.ContextMenu.Items.OfType<MenuItem>().Any(item => "All Available".Equals(item.Header)),
            "The menu offers a group chat with no available participants.");
        Choose(button.ContextMenu, "All Direct Reports", shared);

        // A summary with no direct contacts still allows chatting with a nested team.
        card.SetOrganization(team, filter: user => user == designer, summary: true);
        designer.SetPresence(3000, "");
        Require(button.Visibility == Visibility.Visible, "A nested contact cannot be reached from a summary.");
        Click(card, "oMessageButton");
        designer.SetPresence(12000, "Away");
        Choose(button.ContextMenu, "All Available");
        Click(card, "oMessageButton");
        card.ContextMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, card.ContextMenu));
        Require(!button.ContextMenu.Items.OfType<MenuItem>().Any(item => item.IsEnabled) &&
            !card.ContextMenu.Items.OfType<MenuItem>().Any(item => "Chat With Available People".Equals(item.Header)),
            "An empty summary retains a chat action after its last available contact goes away.");
        button.ContextMenu.IsOpen = false;
        card.SetOrganization(team, filter: user => user == missing || user == vacancy);
        Require(button.Visibility == Visibility.Collapsed, "Chat is offered without a valid address.");
    }

    private static void CheckContactAddresses()
    {
        var user = User("Alice", "Company", "Site");
        user.SipAddress = "invalid";
        Require(user.InstantMessageAddress == "sip:Alice@example.test",
            "An invalid SIP attribute hides a valid email identity.");
        user.UserPrincipalName = "invalid";
        Require(user.TeamsAddress == "Alice@example.test", "An invalid UPN hides a valid Teams email identity.");
        var control = new OrgLevelControl();
        foreach (string address in new[] { "alice@example.test;mallory@example.test", "alice@example.test,mallory@example.test",
            "Alice <alice@example.test>", "alice@example.test\r\nBcc:mallory@example.test", "invalid" })
        {
            user.Email = address;
            control.SetMembers("Invalid Contact", new List<UserStruct>(), new List<UserStruct> { user });
            Require(((Button)control.FindName("oEmailButton")).Visibility == Visibility.Collapsed,
                "An invalid directory email enables a recipient action.");
        }
    }

    private static OrgLevelConstruction.OrgLevel Organization(int depth, int breadth, ref int identifier)
    {
        int current = identifier++;
        var level = new OrgLevelConstruction.OrgLevel
        {
            Description = current == 0 ? "Research, Engineering and Customer Operations" : "Department " + current,
            DepthBelow = depth
        };
        if (current % 2 == 0) level.oManagers.Add(User("Morgan Williams", "Example", "North"));
        for (int member = 0; member < current % 5; member++)
            level.oReports.Add(User("Alexandra Montgomery " + member, "Example", "South", member % 2 == 0));
        if (depth > 0)
            for (int child = 0; child < breadth; child++)
                level.oSubs.Add(Organization(depth - 1, breadth, ref identifier));
        return level;
    }

    private static void Layout(FrameworkElement content, double width, double height)
    {
        content.Measure(new Size(width, height));
        content.Arrange(new Rect(0, 0, width, height));
        content.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.DataBind, new Action(() => { }));
    }

    private static void CheckOfflineStartup()
    {
        var window = new MainWindow(false)
        {
            WindowState = WindowState.Normal, ShowInTaskbar = false, Left = -2000, Top = -2000
        };
        window.Show();
        try
        {
            WaitForDirectoryDiscovery(window);
            Require(!((ProgressBar)window.FindName("oProgress")).IsIndeterminate &&
                !((FrameworkElement)window.FindName("oErrorBanner")).IsVisible &&
                ((TextBlock)window.FindName("oStatusText")).Text == "Ready",
                "A background directory search interrupts offline startup.");
            Require(((Ribbon)window.FindName("oRibbon")).IsEnabled &&
                ((RibbonApplicationMenuItem)window.FindName("oOpenProjectMenu")).IsEnabled,
                "Offline startup leaves project commands disabled.");
        }
        finally { window.Close(); }
    }

    private static void CheckLayouts(string output)
    {
        Directory.CreateDirectory(output);
        int count = 0;
        var organization = Organization(2, 3, ref count);
        var window = new MainWindow(false);
        var content = (FrameworkElement)window.Content;
        var canvas = (Canvas)window.FindName("oCanvas");
        Require(((RibbonApplicationMenuItem)window.FindName("oPrintMenu")).Visibility == Visibility.Collapsed,
            "Printing is offered without a chart.");
        Require(!((StackPanel)window.FindName("oZoomPanel")).IsEnabled, "Zoom is enabled without a chart.");
        Require(((FrameworkElement)window.FindName("oOrganizationSpacingRow")).Visibility == Visibility.Collapsed,
            "Organization spacing is offered without a chart.");
        WindowField("oActiveOrgLevel").SetValue(window, organization);
        var buttons = LayoutButtons(window);
        ((TextBlock)window.FindName("oStatusText")).Text = organization.Description;
        Layout(content, 1180, 720);
        for (int pass = 0; pass < 3; pass++)
        {
            foreach (string style in new[] { "VerticalCondensed", "VerticalTree", "HorizontalCondensed" })
            {
                buttons[style].IsChecked = true;
                Layout(content, 1180, 720);
                Require(Descendants<OrgLevelControl>(canvas).Count() == count,
                    "Layout retains or duplicates departments.");
                Require(canvas.Width > 0 && canvas.Height > 0, "The chart has no extent.");
                Require(((RibbonApplicationMenuItem)window.FindName("oPrintMenu")).Visibility == Visibility.Visible,
                    "Printing is unavailable for a chart.");
                if (style == "VerticalTree")
                {
                    Require(canvas.Children.OfType<Path>().Count() == 1, "Connectors use multiple visual elements.");
                    var cards = canvas.Children.OfType<OrgLevelControl>().ToList();
                    foreach (var card in cards)
                    {
                        Require(card.ActualWidth > 0 && card.ActualHeight > 0, "A card was not measured.");
                        var rectangle = new Rect(Canvas.GetLeft(card), Canvas.GetTop(card),
                            card.ActualWidth, card.ActualHeight);
                        foreach (var other in cards.Where(other => !ReferenceEquals(card, other)))
                        {
                            Require(!rectangle.IntersectsWith(new Rect(Canvas.GetLeft(other), Canvas.GetTop(other),
                                other.ActualWidth, other.ActualHeight)), "Cards overlap after measurement.");
                        }
                    }
                }
                else
                {
                    var root = (OrgLevelNested)canvas.Children[0];
                    Require(((StackPanel)root.FindName("oStack")).Orientation ==
                        (style == "VerticalCondensed" ? Orientation.Horizontal : Orientation.Vertical),
                        "Compact layouts do not change orientation.");
                }
                if (pass == 0)
                {
                    Render(content, System.IO.Path.Combine(output, style + ".png"), 96);
                    CheckOrganizationSpacing(window, style, 1180, 720);
                }
            }
        }
        var spacing = (ComboBox)window.FindName("oTreeSpacing");
        var spacingRow = (FrameworkElement)window.FindName("oTreeSpacingRow");
        Require((int)spacing.SelectedItem == 8 && spacingRow.Visibility == Visibility.Collapsed,
            "Compact layouts offer an inapplicable tree spacing setting or use the wrong default.");
        foreach (bool horizontal in new[] { true, false })
        {
            buttons[horizontal ? "HorizontalTree" : "VerticalTree"].IsChecked = true;
            foreach (int gap in new[] { 4, 40, 8 })
            {
                spacing.SelectedItem = gap;
                Layout(content, 1180, 720);
                var cards = canvas.Children.OfType<OrgLevelControl>().ToArray();
                var gaps = new List<double>();
                if (horizontal)
                {
                    var columns = cards.GroupBy(Canvas.GetLeft).OrderBy(column => column.Key).ToArray();
                    for (int i = 1; i < columns.Length; i++)
                        gaps.Add(columns[i].Key - columns[i - 1].Max(card => Canvas.GetLeft(card) + card.ActualWidth));
                }
                else
                {
                    var leaves = cards.Where(card => card.Organization.oSubs.Count == 0);
                    foreach (var family in leaves.GroupBy(card => card.ParentDepartment))
                    {
                        var row = family.OrderBy(Canvas.GetLeft).ToArray();
                        for (int i = 1; i < row.Length; i++)
                            gaps.Add(Canvas.GetLeft(row[i]) - Canvas.GetLeft(row[i - 1]) - row[i - 1].ActualWidth);
                    }
                }
                Require(spacingRow.Visibility == Visibility.Visible && gaps.Count > 0 &&
                    gaps.All(actual => Math.Abs(actual - gap) <= 1),
                    "The selected horizontal tree spacing is not the gap between measured card edges.");
            }
        }
        foreach (string option in new[] { "oShowTelephone", "oShowTools", "oShowPresence", "oShowSite", "oShowLocation" })
        {
            var checkbox = (RibbonCheckBox)window.FindName(option);
            bool selected = checkbox.IsChecked == true;
            checkbox.IsChecked = !selected;
            checkbox.IsChecked = selected;
            Layout(content, 1180, 720);
            Require(Descendants<OrgLevelControl>(canvas).Count() == count, "Information toggles retain departments.");
        }
        var fit = (Button)window.FindName("oFit");
        var slider = (Slider)window.FindName("oSlider");
        var scroll = (ScrollViewer)window.FindName("oScrollViewer");
        slider.Value = 1;
        foreach (int delta in new[] { 240, 0, -240 })
        {
            var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
            {
                RoutedEvent = Mouse.PreviewMouseWheelEvent
            };
            scroll.RaiseEvent(wheel);
            Require(wheel.Handled, "A chart zoom also scrolls its viewport.");
            Require(Math.Abs(slider.Value - (delta < 0 ? 1 : 1.3225)) < .0001,
                "Chart zoom ignores the magnitude of mouse-wheel input.");
        }
        fit.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Layout(content, 1180, 720);
        Rect before = VisualTreeHelper.GetDescendantBounds(canvas);
        fit.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Layout(content, 1180, 720);
        Rect after = VisualTreeHelper.GetDescendantBounds(canvas);
        Require(Math.Abs(before.Left - after.Left) < 1 && Math.Abs(before.Top - after.Top) < 1,
            string.Format("Repeated fitting moves the chart: {0} -> {1}.", before, after));
        Layout(content, 760, 460);
        Render(content, System.IO.Path.Combine(output, "Narrow.png"), 144);

        // A name that fits on one long line must not widen every card at the same depth.
        var team = organization.oSubs[0].oSubs[0];
        var widths = new Dictionary<string, double>();
        foreach (string name in new[] { team.Description, "Service Delivery and Market Research" })
        {
            team.Description = name;
            foreach (string style in new[] { "VerticalCondensed", "HorizontalCondensed", "VerticalTree",
                "HorizontalTree", "PairedLeafTree", "RadialTree", "DepartmentColumns", "TeamOverview" })
            {
                buttons[style].IsChecked = true;
                Layout(content, 1180, 720);
                var card = Descendants<OrgLevelControl>(canvas).Single(item => item.Organization == team);
                var heading = (TextBlock)card.FindName("oOrgLevelLabel");
                var focus = (Button)card.FindName("oFocusButton");
                if (!widths.TryGetValue(style, out double width)) widths.Add(style, card.ActualWidth);
                else Require(heading.Text == name && heading.ActualHeight > 2 * heading.FontSize &&
                    card.ActualWidth <= width + 1 &&
                    heading.TranslatePoint(new Point(heading.ActualWidth, 0), focus).X <= 1,
                    $"{style} failed to wrap the group name beside Focus at the original width of {width:F1}.");
            }
        }

        // The title above a visualization must fit the chart even for an unbroken name.
        organization.Description = new string('W', 160);
        buttons["Treemap"].IsChecked = true;
        Layout(content, 1180, 720);
        var title = Descendants<TextBlock>(canvas).Single(text => text.Text.EndsWith(organization.Description));
        Require(title.ActualHeight > 2 * title.FontSize && title.ActualWidth <= Descendants<Canvas>(canvas)
            .Single().ActualWidth, "The organization name stretches the chart title beyond the treemap.");
        window.Close();
    }

    private static void CheckGroupWidths(Canvas canvas, string style)
    {
        // A shared department can appear under different parents and at different depths.
        int Depth(OrgLevelControl card) => card.ParentDepartment == null ? 0 : Depth(card.ParentDepartment) + 1;
        foreach (var level in Descendants<OrgLevelControl>(canvas).GroupBy(Depth))
        {
            double widest = level.Max(card => card.ActualWidth);
            double narrowest = level.Min(card => card.ActualWidth);
            Require(narrowest > 0 && widest - narrowest <= 1,
                $"{style} group widths at level {level.Key} range from {narrowest:F1} to {widest:F1}.");
        }
    }

    private static void CheckOrganizationSpacing(MainWindow window, string style, double width, double height)
    {
        var spacing = (ComboBox)window.FindName("oOrganizationSpacing");
        var canvas = (Canvas)window.FindName("oCanvas");
        var zoom = (Slider)window.FindName("oSlider");
        var baseline = VisualTreeHelper.GetDescendantBounds(canvas);
        double originalZoom = zoom.Value;
        int count = Descendants<OrgLevelControl>(canvas).Count();
        Require((double)spacing.SelectedItem == 1, "Organization spacing does not default to 100%.");
        foreach (double scale in new[] { .25, 1.25, 1.0 })
        {
            spacing.SelectedItem = scale;
            Layout((FrameworkElement)window.Content, width, height);
            CheckGroupWidths(canvas, style);
            var bounds = VisualTreeHelper.GetDescendantBounds(canvas);
            double widthChange = bounds.Width - baseline.Width;
            double heightChange = bounds.Height - baseline.Height;
            // The width of a radial chart can be set by the stationary root card.
            double direction = Math.Sign(scale - 1);
            double extentChange = style == "RadialTree" ? Math.Max(widthChange * direction, heightChange * direction) :
                Math.Min(widthChange * direction, heightChange * direction);
            Require(scale == 1 ? Math.Abs(widthChange) <= 1 && Math.Abs(heightChange) <= 1 :
                extentChange > 0, $"{style} at {scale:P0} spacing changed from {baseline.Size} to {bounds.Size}.");
            Require(zoom.Value == originalZoom && Descendants<OrgLevelControl>(canvas).Count() == count,
                "Changing organization spacing changes zoom or loses cards: " + style + ".");
        }
    }

    private static void CheckLargeChartFit()
    {
        var organization = new OrgLevelConstruction.OrgLevel { Description = "Large Department" };
        organization.oReports.AddRange(Enumerable.Range(0, 650).Select(index => User("Person " + index, "Company", "Site")));
        var window = new MainWindow(false);
        var content = (FrameworkElement)window.Content;
        WindowField("oActiveOrgLevel").SetValue(window, organization);
        Layout(content, 760, 460);
        var canvas = (Canvas)window.FindName("oCanvas");
        var scroll = (ScrollViewer)window.FindName("oScrollViewer");
        var slider = (Slider)window.FindName("oSlider");
        foreach (string style in StandardLayouts)
        {
            ((RibbonToggleButton)window.FindName(style)).IsChecked = true;
            Layout(content, 760, 460);
            ((Button)window.FindName("oFit")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Layout(content, 760, 460);
            Rect bounds = VisualTreeHelper.GetDescendantBounds(canvas);
            Require(bounds.Width * slider.Value <= scroll.ViewportWidth &&
                bounds.Height * slider.Value <= scroll.ViewportHeight, "Fit clips a large department at minimum zoom.");
        }
        window.Close();
    }

    private static void CheckPrinting()
    {
        var window = new MainWindow(false);
        var canvas = (Canvas)window.FindName("oCanvas");
        canvas.Width = 1200;
        canvas.Height = 800;
        var rectangle = new System.Windows.Shapes.Rectangle { Width = 400, Height = 400, Fill = Brushes.Blue };
        Canvas.SetLeft(rectangle, 400);
        Canvas.SetTop(rectangle, 200);
        canvas.Children.Add(rectangle);
        foreach (double zoom in new[] { .2, 1, 3 })
        {
            ((Slider)window.FindName("oSlider")).Value = zoom;
            Layout((FrameworkElement)window.Content, 1180, 720);
            Require(((ScaleTransform)canvas.LayoutTransform).ScaleX == zoom, "The print fixture did not apply zoom.");
            var bitmap = new RenderTargetBitmap(400, 400, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window.CreatePrintVisual(new Size(400, 400)));
            var pixels = new byte[400 * 400 * 4];
            bitmap.CopyPixels(pixels, 400 * 4, 0);
            Require(Enumerable.Range(0, 400 * 400).All(index => pixels[index * 4] == 255 &&
                pixels[index * 4 + 3] == 255), "Printing crops or omits chart content at " + zoom + " zoom.");
        }
        window.Close();
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T) yield return (T)child;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static void Render(FrameworkElement element, string path, double dpi)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth * dpi / 96),
            (int)Math.Ceiling(element.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
        // Render the element in its own coordinates, including cards positioned away from the canvas origin.
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
            drawing.DrawRectangle(new VisualBrush(element), null, new Rect(element.RenderSize));
        bitmap.Render(visual);
        MainWindow.SavePng(bitmap, path);
    }
}
