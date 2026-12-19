using StaffMap;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Ribbon;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

internal static partial class StaffMapChecks
{
    private static void CheckOrganizationImport(string output)
    {
        var groups = Enumerable.Range(0, 1000).Select(index => new OrgLevelConstruction.OrganizationGroup
        {
            Name = "Org." + index.ToString("D4"), Path = "LDAP://Group" + index,
            Description = "Engineering Team " + index + " — " + new string('W', 100)
        }).ToArray();
        foreach (string mode in new[] { "Light", "Dark" })
        {
            AppTheme.Apply(mode, false, false);
            bool hasMap = mode == "Dark";
            var dialog = new OrganizationImportDialog(groups, hasMap)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -2000, Top = -2000
            };
            dialog.Loaded += (sender, args) => dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
            new Action(() =>
            {
                var list = (ListBox)dialog.FindName("oGroups");
                var filter = (TextBox)dialog.FindName("oFilter");
                var import = (Button)dialog.FindName("oImport");
                var replace = (Button)dialog.FindName("oReplace");
                var scroll = Descendants<ScrollViewer>(list).Single();
                Require(list.Items.Count == groups.Length && dialog.ActualHeight <= 500 &&
                    scroll.ScrollableHeight > 0 && Descendants<ListBoxItem>(list).Count() < 100 && !import.IsEnabled &&
                    !replace.IsEnabled && replace.IsVisible == hasMap,
                    "A long group list expands the import window, renders every row, or enables an empty import.");

                // Exercise the row's mouse and keyboard handlers, including its visible check mark.
                var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
                row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
                DrainPresenceEvents();
                Require(dialog.SelectedGroups.SequenceEqual(new[] { groups[0] }) && import.IsEnabled &&
                    Descendants<CheckBox>(row).Single().IsChecked == true,
                    "Clicking a group does not visibly check it and enable Import.");
                filter.Text = "org.0999";
                DrainPresenceEvents();
                Require(list.Items.Count == 1, "The group name filter is not case insensitive.");
                row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
                row.Focus();
                row.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(dialog), 0,
                    Key.Space) { RoutedEvent = Keyboard.KeyDownEvent });
                Require(dialog.SelectedGroups.Length == 2, "Filtering or keyboard selection loses checked groups.");
                filter.Text = "No Matching Organization";
                Require(list.Items.Count == 0 && dialog.SelectedGroups.Length == 2 && import.IsEnabled,
                    "An empty filter result discards selected groups.");
                filter.Text = "Engineering Team 0";
                DrainPresenceEvents();
                Require(list.Items.Count == 1 && list.SelectedItems.Count == 1,
                    "Filtering by description does not restore the checked row.");
                row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
                row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
                Require(dialog.SelectedGroups.SequenceEqual(new[] { groups[999] }),
                    "Clicking a checked group does not deselect it.");
                filter.Clear();
                list.ScrollIntoView(groups[999]);
                DrainPresenceEvents();
                row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(groups[999]);
                Require(Descendants<CheckBox>(row).Single().IsChecked == true,
                    "Scrolling or recycling rows loses the checked state.");
                Render(dialog, System.IO.Path.Combine(output, mode + "-Import.png"), 96);

                // Keep the actions reachable with larger text and the smallest supported window.
                dialog.FontSize = 18;
                dialog.Width = dialog.MinWidth;
                dialog.Height = dialog.MinHeight;
                DrainPresenceEvents();
                var content = (FrameworkElement)dialog.Content;
                var actions = new[] { import, replace, (Button)dialog.FindName("oCancel") };
                Render(dialog, System.IO.Path.Combine(output, mode + "-Import-Narrow.png"), 144);
                foreach (var button in actions.Where(item => item.IsVisible))
                {
                    Point edge = button.TranslatePoint(new Point(button.ActualWidth, button.ActualHeight), content);
                    Require(edge.X <= content.ActualWidth + 0.01 && edge.Y <= content.ActualHeight + 0.01,
                        $"{button.Content} is clipped at {edge} in the {content.RenderSize} import window.");
                }
                Require(list.ActualHeight > 0 && scroll.ScrollableHeight > 0,
                    "A narrow import window removes the scrolling list.");
                Click(dialog, hasMap ? "oReplace" : "oImport");
            }));
            try
            {
                Require(dialog.ShowDialog() == true && dialog.ReplaceMap == hasMap &&
                    dialog.SelectedGroups.SequenceEqual(new[] { groups[999] }),
                    "Import does not return the checked group.");
            }
            finally { dialog.Close(); }
        }
        var canceled = new OrganizationImportDialog(groups) { Left = -2000, Top = -2000 };
        canceled.Loaded += (sender, args) => canceled.Dispatcher.BeginInvoke(new Action(() => canceled.Close()));
        Require(canceled.ShowDialog() != true, "Closing the picker accepts an import.");
        AppTheme.Apply("Light", false, false);
        CheckStartupDiscovery(groups.Take(2).ToList(), output);
        CheckSingleOrganizationImport(output);
        CheckRecentImports(output);
    }

    private static void WaitForDirectoryDiscovery(MainWindow window)
    {
        var status = (TextBlock)window.FindName("oDirectoryStatus");
        var deadline = DateTime.UtcNow.AddSeconds(40);
        while (status.Text.StartsWith("Looking") && DateTime.UtcNow < deadline)
        {
            DrainPresenceEvents();
            Thread.Sleep(10);
        }
        Require(!status.Text.StartsWith("Looking"), "Directory discovery did not report its result.");
    }

    private static void CheckStartupDiscovery(List<OrgLevelConstruction.OrganizationGroup> groups, string output)
    {
        // Exercise the launch button with a controlled directory and the real modal picker.
        foreach (string scenario in new[] { "Pending", "Ready", "Offline", "Empty",
            "Changed Prefix", "Changed Mapping" })
        using (var started = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        {
            int reads = 0;
            bool populated = false;
            string lastPrefix = null;
            string configPath = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile;
            byte[] original = scenario.StartsWith("Changed") ? File.ReadAllBytes(configPath) : null;
            var window = new MainWindow(false, findOrganizations: prefix =>
            {
                lastPrefix = prefix;
                if (Interlocked.Increment(ref reads) == 1)
                {
                    started.Set();
                    if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
                    if (scenario == "Offline") throw new IOException("Directory unavailable");
                    if (scenario == "Empty") return new List<OrgLevelConstruction.OrganizationGroup>();
                }
                return groups;
            }) { WindowState = WindowState.Normal, ShowInTaskbar = false, Left = -2000, Top = -2000 };
            var select = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            select.Tick += (sender, args) =>
            {
                var dialog = window.OwnedWindows.OfType<OrganizationImportDialog>().FirstOrDefault();
                if (dialog == null) return;
                var list = (ListBox)dialog.FindName("oGroups");
                populated = list.Items.Cast<OrgLevelConstruction.OrganizationGroup>().SequenceEqual(groups);
                dialog.Close();
            };
            try
            {
                window.Show();
                Require(started.Wait(TimeSpan.FromSeconds(5)) && window.Document == null &&
                    ((Button)window.FindName("oStartImport")).IsEnabled &&
                    ((Ribbon)window.FindName("oRibbon")).IsEnabled &&
                    !((ProgressBar)window.FindName("oProgress")).IsIndeterminate,
                    "Directory discovery did not start in the background with project actions available.");
                if (scenario != "Pending")
                {
                    release.Set();
                    WaitForDirectoryDiscovery(window);
                    Require(!((FrameworkElement)window.FindName("oErrorBanner")).IsVisible &&
                        ((TextBlock)window.FindName("oStatusText")).Text == "Ready",
                        "Unrequested directory discovery takes over the main status or displays an error.");
                }
                if (scenario == "Changed Prefix")
                {
                    var config = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.None);
                    config.AppSettings.Settings["OrganizationGroupPrefix"].Value = "NewPrefix.";
                    config.Save();
                }
                if (scenario == "Changed Mapping")
                {
                    var config = new System.Xml.XmlDocument();
                    config.Load(configPath);
                    config.DocumentElement["adAttributeMappings"].SetAttribute("AccountName", "cn");
                    config.Save(configPath);
                }
                if (scenario == "Ready")
                {
                    AppTheme.Apply("Light", false, false);
                    DrainPresenceEvents();
                    Render((FrameworkElement)window.Content, Path.Combine(output, "Launch.png"), 96);
                    AppTheme.Apply("System", false, true);
                    DrainPresenceEvents();
                    var button = (Button)window.FindName("oStartImport");
                    var status = (TextBlock)window.FindName("oDirectoryStatus");
                    Require(((SolidColorBrush)button.Background).Color == SystemColors.WindowTextColor &&
                        ((SolidColorBrush)status.Foreground).Color == SystemColors.HighlightTextColor,
                        "The launch screen ignores Windows high contrast colors.");
                    Render((FrameworkElement)window.Content, Path.Combine(output, "Launch-HighContrast.png"), 96);
                    AppTheme.Apply("Light", false, false);
                }

                select.Start();
                window.Dispatcher.Invoke(DispatcherPriority.Normal, new Action(() => Click(window, "oStartImport")));
                release.Set();
                WaitForEdit(window);
                Require(populated && reads == (scenario == "Pending" || scenario == "Ready" ? 1 : 2) &&
                    (scenario != "Changed Prefix" || lastPrefix == "NewPrefix.") && window.Document == null,
                    "The picker used the wrong directory result or started an extra search: " + scenario);
            }
            finally
            {
                release.Set();
                select.Stop();
                window.Close();
                if (original != null)
                {
                    File.WriteAllBytes(configPath, original);
                    ConfigurationManager.RefreshSection("appSettings");
                }
            }
        }
    }

    private static void CheckSingleOrganizationImport(string output)
    {
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var groups = new[] { "Company A", "Company B", "Empty Branch" }.Select(name =>
            new OrgLevelConstruction.OrganizationGroup { Name = name, Description = name, Path = name }).ToArray();
        int imports = 0;
        bool failImport = false;
        var window = new MainWindow(false, (paths, progress) =>
        {
            imports++;
            if (failImport) throw new IOException("Directory unavailable.");
            return OrgLevelConstruction.LoadOrganizations(paths, path =>
            {
                var level = new OrgLevelConstruction.OrgLevel { Path = path, Description = path };
                if (path == "Company A")
                {
                    level.oSubs.Add(new OrgLevelConstruction.OrgLevel { Path = "Team" });
                    level.oSubs.Add(new OrgLevelConstruction.OrgLevel { Path = "Empty Branch" });
                }
                else if (path == "Empty Branch")
                    level.oSubs.Add(new OrgLevelConstruction.OrgLevel { Path = "Empty Team" });
                else if (path != "Empty Team") level.oReports.Add(new UserStruct { DisplayName = path + " Member" });
                return level;
            }, progress);
        }, prefix => groups.ToList())
        {
            ConfirmSaveChanges = () => MessageBoxResult.No, WindowState = WindowState.Normal,
            ShowInTaskbar = false, Left = -2000, Top = -2000
        };
        void Choose(int index, string action)
        {
            bool hasMap = window.Document != null, correctActions = false;
            var select = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
            select.Tick += (sender, args) =>
            {
                var dialog = window.OwnedWindows.OfType<OrganizationImportDialog>().FirstOrDefault();
                if (dialog == null) return;
                select.Stop();
                ((ListBox)dialog.FindName("oGroups")).SelectedItem = groups[index];
                var add = (Button)dialog.FindName("oImport");
                var replace = (Button)dialog.FindName("oReplace");
                correctActions = add.IsDefault && add.IsEnabled && (string)add.Content == (hasMap ? "_Add to Map" :
                    "_Import") && replace.IsVisible == hasMap && (!hasMap || replace.IsEnabled);
                if (action == null) dialog.Close();
                else Click(dialog, action);
            };
            select.Start();
            try { Complete(window.ImportFromDirectoryAsync()); }
            finally { select.Stop(); }
            Require(correctActions, "The AD picker offers the wrong actions for the current map.");
        }
        try
        {
            window.Show();
            var recent = ((ItemsControl)window.FindName("oRecentImports")).Items;
            Choose(2, "oImport");
            Require(window.Document == null && recent.Count == 0 &&
                ((TextBlock)window.FindName("oStatusText")).Text == "The selected groups are empty.",
                "An empty directory branch creates a map or a recent import.");
            Choose(0, "oImport");
            var canvas = (Canvas)window.FindName("oCanvas");
            var breadcrumbs = (Panel)window.FindName("oBreadcrumbs");
            var content = (FrameworkElement)window.Content;
            Guid company = window.Document.Departments.Single(item => item.Name == "Company A").Id;
            Guid team = window.Document.Departments.Single(item => item.Name == "Team").Id;
            foreach (string layout in new[]
                { "oLayoutTreeVertical", "oLayoutHorizontalCondensed", "oLayoutVerticalCondensed" })
            {
                ((RibbonToggleButton)window.FindName(layout)).IsChecked = true;
                Layout(content, 1180, 780);
                var cards = Descendants<OrgLevelControl>(canvas).ToArray();
                Require(cards.Length == 2 && cards.Single(card => card.ParentDepartment == null)
                    .Organization.DocumentId == company && breadcrumbs.Visibility == Visibility.Collapsed &&
                    ((ComboBox)window.FindName("oVisibleLevels")).Items.Count == 4 &&
                    ((ComboBox)window.FindName("oBuildDepartment")).Items.Count == cards.Length &&
                    (Guid)((ComboBox)window.FindName("oBuildDepartment")).SelectedValue == company,
                    "A single import keeps the combined level in the chart, navigation, or default selection.");
                Render(content, System.IO.Path.Combine(output, "Single-Organization-" + layout + ".png"), 144);
            }

            // Saved focus must survive adding an organization and undoing the resulting wrapper change.
            Click(Descendants<OrgLevelControl>(canvas).Single(card => card.Organization.DocumentId == team),
                "oFocusButton");
            Complete(window.SaveViewAsync("Team"));
            Require(window.Document.SavedViews.Single().FocusPath.SequenceEqual(new[] { company, team }),
                "A single-organization view includes the hidden combined level.");
            Complete(window.ImportOrganizationsAsync(new[] { groups[2], groups[1] }));
            Require(((MainWindow.RecentImport)recent[0]).Groups.SequenceEqual(new[] { groups[1] }) &&
                Descendants<OrgLevelControl>(canvas).Count() == 4 &&
                Descendants<OrgLevelControl>(canvas).Single(card => card.ParentDepartment == null)
                    .Organization.IsVirtualRoot &&
                (Guid)((ComboBox)window.FindName("oBuildDepartment")).SelectedValue == window.Document.RootDepartmentId,
                "Adding a second organization leaves the chart and the authoring selection on different containers.");
            window.ApplyView(window.Document.SavedViews.Single());
            Require(Descendants<OrgLevelControl>(canvas).Single().Organization.DocumentId == team,
                "Adding another organization breaks a saved single-organization focus path.");
            foreach (bool redo in new[] { false, true, false })
            {
                Complete(window.UndoEditAsync(redo));
                Require(Descendants<OrgLevelControl>(canvas).Single().Organization.DocumentId == team &&
                    breadcrumbs.Children.Count == (redo ? 5 : 3),
                    "Undoing or redoing an import loses focus or leaves the hidden wrapper in navigation.");
            }

            string path = System.IO.Path.Combine(output, "Single-Organization.staffmap");
            Complete(window.SaveDocumentAsync(true, path));
            Complete(window.NewDocumentAsync());
            Complete(window.OpenDocumentAsync(path));
            Require(Descendants<OrgLevelControl>(canvas).Count() == 2 &&
                Descendants<OrgLevelControl>(canvas).Single(card => card.ParentDepartment == null)
                    .Organization.DocumentId == company, "Reopening a single organization restores the extra level.");
            // Replacing with a group already on the map must still remove the other groups as one undoable edit.
            byte[] onDisk = File.ReadAllBytes(path);
            Choose(1, "oImport");
            var original = window.Document;
            byte[] beforeReplace = OrganizationFile.Serialize(original);
            Choose(2, "oReplace");
            Require(ReferenceEquals(original, window.Document) && recent.Count == 2,
                "Replacing a map with an empty branch discards the current map or changes its import history.");
            int beforeCancel = imports;
            Choose(1, null);
            Require(imports == beforeCancel && ReferenceEquals(original, window.Document),
                "Canceling the import reads group members or edits the map.");
            failImport = true;
            Choose(1, "oReplace");
            Require(ReferenceEquals(original, window.Document) && window.DocumentDirty,
                "A failed replacement discards the current map or its edits.");
            failImport = false;
            Choose(1, "oReplace");
            var replaced = OrganizationFile.Serialize(window.Document);
            Require(Descendants<OrgLevelControl>(canvas).Single().Organization.Description == "Company B" &&
                window.Document.Departments.All(item => item.Name != "Company A" && item.Name != "Team") &&
                window.Document.SavedViews.Count == 0 && window.DocumentDirty &&
                File.ReadAllBytes(path).SequenceEqual(onDisk),
                "Replacing the map retains previous content or overwrites the saved project.");
            Complete(window.UndoEditAsync());
            Require(OrganizationFile.Serialize(window.Document).SequenceEqual(beforeReplace) && window.DocumentDirty,
                "Undoing a replacement loses pending changes.");
            Complete(window.UndoEditAsync(true));
            Require(OrganizationFile.Serialize(window.Document).SequenceEqual(replaced),
                "Redo does not restore the selected AD groups.");
            Complete(window.UndoEditAsync());
            Complete(window.UndoEditAsync());
            Require(!window.DocumentDirty && window.Title.Contains(Path.GetFileName(path)),
                "Undoing back to the saved revision loses the project file or its save state.");
            var saved = window.Document.SavedViews.Single();
            saved.FocusPath.Insert(0, window.Document.RootDepartmentId);
            window.ApplyView(saved);
            Require(Descendants<OrgLevelControl>(canvas).Single().Organization.DocumentId == team,
                "A saved path containing the combined root cannot focus the single organization.");

            // Hiding a structural wrapper must never hide positions placed directly in that container.
            var document = RoundTrip(window.Document);
            var root = document.Departments.Single(item => item.Id == document.RootDepartmentId);
            var vacancy = new OrganizationPosition { Title = "Director" };
            document.Positions.Add(vacancy);
            root.Members.Add(vacancy.Id);
            Require(document.ToChart().IsVirtualRoot && document.ToChart().oReports.Single().IsVacant,
                "A combined root with a direct position is hidden.");
            root.Members.Clear();
            root.Managers.Add(vacancy.Id);
            Require(document.ToChart().IsVirtualRoot && document.ToChart().oManagers.Single().IsVacant,
                "A combined root with a direct manager is hidden.");
            root.Managers.Clear();
            document.IsVirtualRoot = false;
            Require(document.ToChart().DocumentId == root.Id, "A real container with one child is hidden.");
            document = OrganizationDocument.Create();
            document.IsVirtualRoot = true;
            Require(document.ToChart().DocumentId == document.RootDepartmentId,
                "An empty combined root cannot be displayed.");

            // Removing the last note from a one-child wrapper returns authoring to its visible child.
            root = window.Document.Departments.Single(item => item.Id == window.Document.RootDepartmentId);
            var editor = new ChartEntryDialog(window.Document, root.Id, root);
            ((TextBox)editor.FindName("oNotes")).Text = "Shared planning group.";
            SaveEntry(window, editor);
            Require((Guid?)((ComboBox)window.FindName("oBuildDepartment")).SelectedValue == root.Id &&
                Descendants<TextBlock>(canvas).Any(row => row.IsVisible && row.Text == "Shared planning group."),
                "A note on a combined root with one child cannot be displayed.");
            root = window.Document.Departments.Single(item => item.Id == window.Document.RootDepartmentId);
            editor = new ChartEntryDialog(window.Document, root.Id, root);
            ((TextBox)editor.FindName("oNotes")).Clear();
            SaveEntry(window, editor);
            Require((Guid?)((ComboBox)window.FindName("oBuildDepartment")).SelectedValue == company,
                "Clearing the combined root's last note leaves the Build tab without a selection.");

            // Removing the final position hides the directory branch from both the chart and its navigator.
            Guid member = window.Document.Departments.Single(item => item.Id == team).Members.Single();
            Complete(window.EditDocumentAsync(candidate => candidate.RemovePosition(member),
                "Removing...", "Removed."));
            var picker = (ComboBox)window.FindName("oBuildDepartment");
            Require(Descendants<OrgLevelControl>(canvas).Single().Organization.IsVirtualRoot &&
                picker.Items.Count == 1 && (Guid)picker.SelectedValue == window.Document.RootDepartmentId &&
                window.Document.Departments.Any(item => item.Id == team),
                "An empty directory branch remains visible or loses its saved identity.");
        }
        finally
        {
            window.Close();
            DrainPresenceEvents();
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private static void CheckRecentImports(string output)
    {
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        string settingsPath = ConfigurationManager.OpenExeConfiguration(
            ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath;
        byte[] originalSettings = File.Exists(settingsPath) ? File.ReadAllBytes(settingsPath) : null;
        var groups = Enumerable.Range(0, 13).Select(index => new OrgLevelConstruction.OrganizationGroup
        {
            Name = "Org.Team" + index, Path = "LDAP://CN=Team" + index + ",DC=example,DC=test",
            Description = index == 11 ? "Research & Development — " + new string('W', 100) : "Team " + index
        }).ToArray();
        int directoryReads = 0;
        bool failDirectory = true;
        string[] requestedPaths = null;
        Func<System.Collections.Generic.IEnumerable<string>, Action<int>, OrgLevelConstruction.OrgLevel> load =
        (paths, progress) =>
        {
            directoryReads++;
            requestedPaths = paths.ToArray();
            if (failDirectory) throw new IOException("The directory is unavailable.");
            return OrgLevelConstruction.LoadOrganizations(requestedPaths, path => new OrgLevelConstruction.OrgLevel
            {
                Path = path, Description = groups.Single(group => group.Path == path).Description,
                oReports = { new UserStruct { DisplayName = "Team Member" } }
            }, progress);
        };
        var window = new MainWindow(false, load, prefix => groups.ToList())
        {
            ConfirmSaveChanges = () => MessageBoxResult.No, WindowState = WindowState.Normal,
            ShowInTaskbar = false, Left = -2000, Top = -2000
        };
        try
        {
            window.Show();
            var list = (ItemsControl)window.FindName("oRecentImports");
            var binary = FileVersionInfo.GetVersionInfo(typeof(MainWindow).Assembly.Location);
            var version = typeof(MainWindow).Assembly.GetName().Version;
            Require(binary.FileVersion == version.ToString() && binary.ProductVersion == version.ToString(3),
                "The file and product versions disagree with the application build.");
            string appTitle = "Staff Map " + binary.ProductVersion;
            Require(window.Title == appTitle && Equals(((Ribbon)window.FindName("oRibbon")).Title, appTitle),
                "The title bar does not show the executable's product version at launch.");
            Require(directoryReads == 0 && list.Items.Count == 0 &&
                !((FrameworkElement)window.FindName("oRecentImportsPanel")).IsVisible,
                "The start screen imports members or shows empty history.");
            var failed = window.ImportOrganizationsAsync(new[] { groups[0] });
            Complete(failed);
            Require(!failed.Result && window.Document == null && list.Items.Count == 0,
                "An unsuccessful AD import enters recent history.");
            failDirectory = false;
            for (int index = 0; index < 11; index++)
                Complete(window.ImportOrganizationsAsync(new[] { groups[index] }));
            Require(list.Items.Count == 10 && ((MainWindow.RecentImport)list.Items[0]).Groups[0] == groups[10] &&
                list.Items.Cast<MainWindow.RecentImport>().All(item => item.Groups[0] != groups[0]),
                "Recent imports are not bounded or ordered with the newest first.");
            Complete(window.ImportOrganizationsAsync(new[] { groups[5] }));
            Require(list.Items.Count == 10 && ((MainWindow.RecentImport)list.Items[0]).Groups[0] == groups[5],
                "Reusing an import already in the chart does not promote its recent entry.");
            Complete(window.ImportOrganizationsAsync(groups.Skip(11)));

            // Exercise the real CSV flow; declined previews and missing files must leave history unchanged.
            string csvPath = System.IO.Path.Combine(output, "Recent Import Renée.csv");
            OrganizationCsv.Write(csvPath, ExchangeFixture());
            var declined = window.ImportCsvAsync(csvPath, document => false);
            Complete(declined);
            Require(!declined.Result && list.Items.Cast<MainWindow.RecentImport>().All(item => item.CsvPath == null),
                "Declining CSV import adds a recent source.");
            Complete(window.ImportCsvAsync(csvPath, document => true));
            failed = window.ImportCsvAsync(csvPath + ".missing", document => true);
            Complete(failed);
            Require(!failed.Result && list.Items.Count == 10 &&
                ((MainWindow.RecentImport)list.Items[0]).CsvPath == csvPath &&
                ((MainWindow.RecentImport)list.Items[1]).Groups.Length == 2,
                "CSV history loses the path, replaces a multi-group selection, or records a failed source.");

            // Persist and reload through the application's settings provider without retaining test preferences.
            var saved = new StaffMap.Properties.Settings();
            window.CapturePreferences(saved);
            saved.Save();
            var restored = new StaffMap.Properties.Settings();
            restored.Reload();
            window.Close();
            window = new MainWindow(false, load, prefix => groups.ToList())
            {
                ConfirmSaveChanges = () => MessageBoxResult.No, WindowState = WindowState.Normal,
                ShowInTaskbar = false, Left = -2000, Top = -2000
            };
            int readsBeforeStartup = directoryReads;
            window.ApplyPreferences(restored);
            window.Show();
            DrainPresenceEvents();
            list = (ItemsControl)window.FindName("oRecentImports");
            var start = (ScrollViewer)window.FindName("oStartScreen");
            Require(list.Items.Count == 10 && directoryReads == readsBeforeStartup && start.IsVisible &&
                ((MainWindow.RecentImport)list.Items[0]).CsvPath == csvPath &&
                ((MainWindow.RecentImport)list.Items[1]).Groups.Select(group => group.Path)
                    .SequenceEqual(groups.Skip(11).Select(group => group.Path)),
                "Restarting loses recent paths, splits group selections, or imports members before a click.");
            foreach (string mode in new[] { "Light", "Dark" })
            {
                AppTheme.Apply(mode, false, false);
                window.Width = 1180;
                window.Height = 900;
                window.FontSize = 13;
                start.ScrollToTop();
                DrainPresenceEvents();
                Render((FrameworkElement)window.Content, System.IO.Path.Combine(output, mode + "-Start.png"), 96);
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                window.FontSize = 18;
                DrainPresenceEvents();
                var last = Descendants<Button>(list).Last();
                last.BringIntoView();
                DrainPresenceEvents();
                Point bottom = last.TranslatePoint(new Point(last.ActualWidth, last.ActualHeight), start);

                // BringIntoView can land a floating-point rounding error beyond the viewport at fractional DPI.
                Require(start.ScrollableHeight > 0 && last.ActualWidth > 100 &&
                    bottom.X <= start.ActualWidth && bottom.Y <= start.ActualHeight + .001,
                    "A narrow start screen clips recent imports or cannot scroll to the last entry.");
                start.ScrollToTop();
                DrainPresenceEvents();
                var primary = (Button)window.FindName("oStartImport");
                var status = (TextBlock)window.FindName("oDirectoryStatus");
                Point action = primary.TranslatePoint(new Point(primary.ActualWidth, primary.ActualHeight), start);
                Require(action.X <= start.ActualWidth && action.Y <= start.ActualHeight &&
                    status.TranslatePoint(new Point(), start).Y >= 0,
                    "The directory status or import button is outside the initial narrow viewport.");
                Render((FrameworkElement)window.Content,
                    System.IO.Path.Combine(output, mode + "-Start-Narrow.png"), 144);
            }

            // Click a saved multi-group selection through the start screen, bypassing group discovery.
            var import = Descendants<Button>(list).Single(button =>
                ((MainWindow.RecentImport)button.DataContext).Groups?.Length == 2);
            import.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, import));
            Require(!start.IsEnabled, "Recent imports remain enabled while an import is running.");
            WaitForEdit(window);
            DrainPresenceEvents();
            Require(requestedPaths.SequenceEqual(groups.Skip(11).Select(group => group.Path)) &&
                directoryReads == readsBeforeStartup + 1 && !start.IsVisible && list.Items.Count == 10 &&
                ((MainWindow.RecentImport)list.Items[0]).Groups.Length == 2,
                "Clicking recent AD groups does not import the saved selection and promote its entry.");

            // The CSV shortcut retains its review step and opens the selected source.
            window.Close();
            window = new MainWindow(false, load, prefix => groups.ToList())
            {
                ConfirmSaveChanges = () => MessageBoxResult.No, WindowState = WindowState.Normal,
                ShowInTaskbar = false, Left = -2000, Top = -2000
            };
            window.ApplyPreferences(restored);
            window.Show();
            DrainPresenceEvents();
            list = (ItemsControl)window.FindName("oRecentImports");
            var frame = new DispatcherFrame();
            DateTime deadline = DateTime.UtcNow.AddSeconds(15);
            var accept = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            accept.Tick += (sender, args) =>
            {
                var review = Application.Current.Windows.OfType<ExchangeReviewDialog>().FirstOrDefault();
                if (review != null) Click(review, "oAccept");
                if (window.Document != null || DateTime.UtcNow >= deadline) frame.Continue = false;
            };
            accept.Start();
            try
            {
                import = Descendants<Button>(list).Single(button =>
                    ((MainWindow.RecentImport)button.DataContext).CsvPath == csvPath);
                import.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, import));
                Dispatcher.PushFrame(frame);
                DrainPresenceEvents();
            }
            finally { accept.Stop(); }
            Require(window.Document?.Name == ExchangeFixture().Name &&
                ((MainWindow.RecentImport)list.Items[0]).CsvPath == csvPath && list.Items.Count == 10,
                "The recent CSV shortcut does not open its source or creates a duplicate entry.");
            Complete(window.ImportOrganizationsAsync(groups.Skip(11).Reverse()));
            Require(list.Items.Count == 10 && ((MainWindow.RecentImport)list.Items[0]).Groups.Length == 2 &&
                list.Items.Cast<MainWindow.RecentImport>().Count(item => item.Groups?.Length == 2) == 1,
                "Reimporting a multi-group selection in a different order duplicates its history.");
            foreach (string json in new[] { "invalid JSON", "[null,{\"Groups\":[]},{\"CsvPath\":\"relative.csv\"}]" })
            {
                window.ApplyPreferences(new StaffMap.Properties.Settings { RecentImports = json });
                Require(list.Items.Count == 0, "Damaged recent-import settings prevent a usable start screen.");
            }
        }
        finally
        {
            window.Close();
            if (originalSettings == null) File.Delete(settingsPath);
            else File.WriteAllBytes(settingsPath, originalSettings);
            SynchronizationContext.SetSynchronizationContext(previousContext);
            AppTheme.Apply("Light", false, false);
        }
    }
}
