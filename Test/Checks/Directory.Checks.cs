using StaffMap;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.DirectoryServices;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Xml;

internal static partial class StaffMapChecks
{
    private static void CheckManagerTitles()
    {
        string path = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile;
        byte[] original = File.ReadAllBytes(path);
        try
        {
            var matches = OrgLevelConstruction.LoadManagerTitleFilter();
            Require(matches(new UserStruct { Title = "Engineering MANAGER" }) &&
                matches(new UserStruct { Title = "Shift Supervisor" }) &&
                !matches(new UserStruct { Title = "Technical Lead" }) && !matches(new UserStruct()),
                "The default manager title filter does not limit managers to the configured title keywords.");
            var config = new XmlDocument();
            config.Load(path);
            var setting = (XmlElement)config.SelectSingleNode(
                "/configuration/appSettings/add[@key='ManagerTitleKeywords']");
            setting.SetAttribute("value", " ; Lead ; DIRECTOR; ;");
            config.Save(path);
            var changed = OrgLevelConstruction.LoadManagerTitleFilter();
            Require(changed(new UserStruct { Title = "Technical Lead" }) &&
                changed(new UserStruct { Title = "Director of Engineering" }) &&
                !changed(new UserStruct { Title = "Manager" }) && matches(new UserStruct { Title = "Manager" }),
                "Reloading configured title keywords loses case handling, trimming, or the active import snapshot.");
            setting.SetAttribute("value", "; ;");
            config.Save(path);
            Require(!OrgLevelConstruction.LoadManagerTitleFilter()(new UserStruct { Title = "Manager" }),
                "An empty title keyword list classifies everyone as a manager.");
        }
        finally
        {
            File.WriteAllBytes(path, original);
            ConfigurationManager.RefreshSection("appSettings");
        }
    }

    private static void CheckParallelDirectoryLoading()
    {
        int active = 0;
        int peak = 0;
        var gate = new object();
        var calls = new Dictionary<string, int>();
        Func<string, OrgLevelConstruction.OrgLevel> read = path =>
        {
            lock (gate)
            {
                active++;
                peak = Math.Max(peak, active);
                calls[path] = calls.ContainsKey(path) ? calls[path] + 1 : 1;
            }
            try
            {
                // Model network latency while siblings converge on one shared subgroup.
                Thread.Sleep(60);
                var group = new OrgLevelConstruction.OrgLevel { Path = path, Description = path };
                if (path == "Root")
                    foreach (int index in Enumerable.Range(0, 8).Reverse())
                        group.oSubs.Add(new OrgLevelConstruction.OrgLevel { Path = "Group" + index });
                else if (path != "Shared")
                    group.oSubs.Add(new OrgLevelConstruction.OrgLevel { Path = "Shared" });
                else group.oManagers.Add(new UserStruct { DisplayName = "Shared Manager" });
                return group;
            }
            finally { lock (gate) active--; }
        };

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var pending = new Stack<string>(new[] { "Root" });
        while (pending.Count > 0)
        {
            string path = pending.Pop();
            if (calls.ContainsKey(path)) continue;
            foreach (var child in read(path).oSubs) pending.Push(child.Path);
        }
        long serial = watch.ElapsedMilliseconds;
        calls.Clear();
        peak = 0;
        watch.Restart();
        var organization = OrgLevelConstruction.LoadOrganization("Root", read);
        long parallel = watch.ElapsedMilliseconds;
        Require(peak > 1 && peak <= 4 && active == 0, "Directory lookups are serial or exceed the concurrency limit.");
        Require(calls.Count == 10 && calls.Values.All(count => count == 1),
            "Concurrent discovery loads a shared subgroup more than once.");
        Require(organization.DepthBelow == 2 && organization.oSubs.Select(group => group.Description)
            .SequenceEqual(Enumerable.Range(0, 8).Select(index => "Group" + index)) &&
            organization.oSubs.Select(group => group.oSubs.Single()).Distinct().Count() == 1,
            "Concurrent loading loses sorting, depth, or the shared subgroup identity.");
        Console.WriteLine("Directory latency fixture: serial {0} ms, parallel {1} ms, peak {2} lookups.",
            serial, parallel, peak);

        calls.Clear();
        var combined = OrgLevelConstruction.LoadOrganizations(new[] { "Root", "Group1", "Root" }, read);
        Require(combined.IsVirtualRoot && combined.oSubs.Count == 2 && calls.Values.All(count => count == 1) &&
            ReferenceEquals(combined.oSubs[1], combined.oSubs[0].oSubs.Single(item => item.Path == "Group1")),
            "A batch import duplicates overlapping roots or fetches shared AD groups repeatedly.");

        // A refresh needs empty charted groups to reconcile removals and identify existing nested memberships.
        var snapshot = OrgLevelConstruction.LoadOrganizations(new[] { "Parent", "Cleared" }, path =>
        {
            var group = new OrgLevelConstruction.OrgLevel { Path = path, Description = path };
            if (path == "Parent")
                foreach (string child in new[] { "Known", "Unused" })
                    group.oSubs.Add(new OrgLevelConstruction.OrgLevel { Path = child });
            return group;
        }, knownGroupName: group => group.Path == "Known" || group.Path == "Cleared" ? group.Path : null);
        Require(snapshot.oSubs.Count == 2 && snapshot.oSubs[0].oSubs.Single().Path == "Known" &&
            snapshot.oSubs[1].Path == "Cleared" && snapshot.DepthBelow == 2,
            "A refresh drops an existing group or proposes a new empty group.");

        bool rejected = false;
        int deepReads = 0;
        try
        {
            OrgLevelConstruction.LoadOrganization("0", path =>
            {
                deepReads++;
                int depth = int.Parse(path);
                var group = new OrgLevelConstruction.OrgLevel { Path = path };
                if (depth < 200)
                    group.oSubs.Add(new OrgLevelConstruction.OrgLevel { Path = (depth + 1).ToString() });
                return group;
            });
        }
        catch (InvalidOperationException) { rejected = true; }
        Require(rejected, "An excessive directory hierarchy reaches recursive chart construction.");
        Require(deepReads == 128, "Directory discovery reads beyond the displayable nesting limit.");

        // A previously visited group can be reached again through a much longer branch.
        var root = new OrgLevelConstruction.OrgLevel { Description = "Root" };
        var shared = new OrgLevelConstruction.OrgLevel { Description = "Shared" };
        shared.oReports.Add(new UserStruct { DisplayName = "Member" });
        root.oSubs.Add(shared);
        var parent = root;
        for (int index = 0; index < 127; index++)
        {
            var next = new OrgLevelConstruction.OrgLevel { Description = "Branch " + index };
            parent.oSubs.Add(next);
            parent = next;
        }
        parent.oSubs.Add(shared);
        OrgLevelConstruction.PruneEmptyGroups(root, group => false);
        Require(root.DepthBelow == 128, "A shared branch at the nesting limit is rejected or miscounted.");
        shared.oSubs.Add(new OrgLevelConstruction.OrgLevel { Description = "Beyond limit" });
        RequireThrows<InvalidOperationException>(() => OrgLevelConstruction.PruneEmptyGroups(root, group => true),
            "The nesting limit ignores descendants of a previously visited group.");

        rejected = false;
        try
        {
            OrgLevelConstruction.LoadOrganization("Root", path =>
            {
                if (path == "Group3") throw new IOException("Directory unavailable.");
                return read(path);
            });
        }
        catch (InvalidOperationException exception)
        {
            rejected = exception.InnerException is IOException && exception.Message.Contains("Group3") &&
                exception.Message.Contains("nested in Root") && exception.Message.Contains("Directory unavailable.");
        }
        Require(rejected && active == 0, "A failed parallel lookup leaves workers running, returns a partial " +
            "chart, or does not name the unreadable group, its parent, and the cause.");

        // Reporting loops are legal in AD, including an executive who is their own manager.
        var looped = new OrgLevelConstruction.OrgLevel { Description = "Loops" };
        foreach (var pair in new[] { new[] { "Chief", "Chief" }, new[] { "First", "Second" },
            new[] { "Second", "First" }, new[] { "Report", "Chief" } })
            looped.oReports.Add(new UserStruct
            {
                DirectoryId = Guid.NewGuid(), DisplayName = pair[0], SourcePath = "CN=" + pair[0],
                ManagerSourcePath = "CN=" + pair[1]
            });
        var loopDocument = OrganizationDocument.FromChart(looped);
        Func<string, Guid?> managerOf = name => loopDocument.Positions.Single(position => position.PersonId ==
            loopDocument.People.Single(person => person.DisplayName == name).Id).ManagerPositionId;
        Require(managerOf("Chief") == null && managerOf("Report") != null &&
            (managerOf("First") == null) != (managerOf("Second") == null),
            "A self-managed or mutually managed directory user prevents the chart from being built.");
        var merged = OrganizationDocument.Create();
        Require(merged.AddOrganizations(loopDocument) == 1 && merged.Positions.Count(position =>
            position.ManagerPositionId.HasValue) == 2, "Merging an import restores a circular reporting line.");

        string cycle = "";
        try
        {
            OrgLevelConstruction.LoadOrganization("A", path =>
            {
                var group = new OrgLevelConstruction.OrgLevel { Path = path, Description = "Team " + path };
                group.oSubs.Add(new OrgLevelConstruction.OrgLevel { Path = path == "A" ? "B" : "A" });
                return group;
            });
        }
        catch (InvalidOperationException exception) { cycle = exception.Message; }
        Require(cycle.Contains("Team A › Team B › Team A"), "A circular membership error does not name its groups.");

        Require(OrgLevelConstruction.DescribeDirectoryError(new System.DirectoryServices.ActiveDirectory
                .ActiveDirectoryOperationException("Raw")).Contains("not connected to an Active Directory domain") &&
            OrgLevelConstruction.DescribeDirectoryError(new System.Runtime.InteropServices.COMException("Raw",
                unchecked((int)0x8007203A))).Contains("domain controller could not be reached") &&
            OrgLevelConstruction.DescribeDirectoryError(new IOException("Readable")) == "Readable",
            "Directory failures are reported as raw provider errors.");
    }

    private static void CheckDirectory(string path)
    {
        string name = "Org." + new string(Guid.NewGuid().ToByteArray().Select(value => (char)('A' + value % 26)).ToArray());
        using (var domain = new DirectoryEntry(path))
        using (var fixture = domain.Children.Add("OU=StaffMapChecks-" + Guid.NewGuid().ToString("N"),
            "organizationalUnit"))
        {
            fixture.CommitChanges();
            try
            {
                CheckDirectoryUserLookup(fixture);
                var groups = new Dictionary<string, string>();
                foreach (string suffix in new[] { "", ".LARGE", ".ALTERNATE", ".CYCLEA", ".CYCLEB", ".LIVE" })
                {
                    using (var group = fixture.Children.Add("CN=" + name + suffix, "group"))
                    {
                        group.Properties["sAMAccountName"].Value = name + suffix;
                        group.Properties["groupType"].Value = unchecked((int)0x80000002);
                        group.CommitChanges();
                        groups.Add(suffix, Convert.ToString(group.Properties["distinguishedName"].Value));
                    }
                }

                // Exercise paging, missing optional attributes, and malformed recipient data against a real directory.
                string managerName = "";
                string memberName = "";
                var reportNames = new List<string>();
                using (var large = new DirectoryEntry("LDAP://" + groups[".LARGE"]))
                {
                    for (int index = 0; index < 1605; index++)
                    {
                        using (var person = fixture.Children.Add("CN=Beta Person " + index, "contact"))
                        {
                            if (index > 0) person.Properties["displayName"].Value = index == 4 ?
                                "Person [Contractor] 4" : "Person " + index;
                            person.Properties["mail"].Value = index == 1604 ?
                                "alice@example.test;mallory@example.test" : "person" + index + "@example.test";
                            person.Properties["title"].Value = index == 1 ? "Technical Lead" :
                                index == 3 ? "Engineering Manager" : index == 4 ? "Senior Advisor" : "Engineer";
                            person.Properties["physicalDeliveryOfficeName"].Value = "Office " + index;
                            if (index >= 2) person.Properties["manager"].Value = managerName;
                            if (index == 5)
                                person.Properties["otherTelephone"].AddRange(new[] { "555-0100", "555-7777" });
                            person.CommitChanges();
                            if (index == 1)
                            {
                                // Executives are commonly recorded as their own manager.
                                managerName = Convert.ToString(person.Properties["distinguishedName"].Value);
                                person.Properties["manager"].Value = managerName;
                                person.CommitChanges();
                            }
                            if (index == 2) memberName = Convert.ToString(person.Properties["distinguishedName"].Value);
                            if (index >= 2)
                                reportNames.Add(Convert.ToString(person.Properties["distinguishedName"].Value));
                            large.Properties["member"].Add(person.Properties["distinguishedName"].Value);
                        }
                    }
                    large.CommitChanges();
                }
                foreach (var pair in new[] { Tuple.Create("", ".LARGE"), Tuple.Create("", ".ALTERNATE"),
                    Tuple.Create("", ".LIVE"), Tuple.Create(".ALTERNATE", ".LARGE"),
                    Tuple.Create(".CYCLEA", ".CYCLEB"), Tuple.Create(".CYCLEB", ".CYCLEA") })
                {
                    using (var group = new DirectoryEntry("LDAP://" + groups[pair.Item1]))
                    {
                        group.Properties["member"].Add(groups[pair.Item2]);
                        group.CommitChanges();
                    }
                }

                var discovered = OrgLevelConstruction.FindOrganizations().Where(group => group.Name.StartsWith(name))
                    .ToList();
                Require(discovered.Count == 5 && discovered.All(group => group.Name != name + ".LIVE"),
                    "Directory discovery includes an empty group or loses populated groups.");
                Require(discovered.All(group => group.Description == group.Name),
                    "An organization without a description has no usable label.");
                Require(discovered.All(group => group.Path == "LDAP://" + groups[group.Name.Substring(name.Length)]),
                    "Group discovery does not return owning-domain LDAP paths.");
                CheckDirectoryDiscovery(fixture, memberName);
                var organization = OrgLevelConstruction.CreateOrgLevelFromGroup(discovered.Single(group =>
                    group.Name == name).Path);
                Require(organization.oSubs.Count == 2, "Import retains an empty Active Directory subgroup.");
                var direct = organization.oSubs.Single(group => group.Description == name + ".LARGE");
                Require(organization.NameRules.Legend.Single().Value == "Advisor" &&
                    ReferenceEquals(organization.NameRules, direct.NameRules),
                    "The directory hierarchy loses its shared annotation and legend snapshot.");
                Require(direct.oReports.Count + direct.oManagers.Count == 1605,
                    "Directory paging silently omits department members.");
                Require(direct.oManagers.Count == 1 && direct.oReports.Count == 1604,
                    "Directory member classification loses or duplicates people.");
                Require(OrgLevelConstruction.UniqueMembers(organization).Count() == 1605 &&
                    direct.oReports.All(user => user.DirectoryId != Guid.Empty),
                    "Directory identities do not deduplicate shared memberships.");
                Require(direct.oManagers.Single().DisplayName == "Person 3" &&
                    direct.oReports.Any(user => user.DisplayName == "Person 1"),
                    "Manager classification uses direct reports instead of the configured title keywords.");
                Require(direct.oReports.Select(user => user.DisplayName).SequenceEqual(direct.oReports
                    .Select(user => user.DisplayName).OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase)),
                    "Directory members appear in an unpredictable order.");
                Require(direct.oReports.Any(user => user.DisplayName == "Beta Person 0"),
                    "A person without a display name or UPN becomes a blank row.");
                Require(direct.oManagers.Single().Location == "Office 3" &&
                    direct.oReports.Single(user => user.Email == "person1@example.test").Location == "Office 1",
                    "Directory office locations are missing from managers or members.");
                Require(direct.oReports.Single(user => user.DisplayName == "Person 1604").Email == "",
                    "Malformed directory data enables unexpected email recipients.");
                Require(direct.oReports.Single(user => user.Email == "person4@example.test").DisplayName ==
                    "Person 4 (ADV)", "Directory names do not use the configured cleanup and title annotation.");
                Require(organization.oSubs.Single(group => group.Description == name + ".ALTERNATE")
                    .oSubs.Single().oReports.Count == 1604, "A shared subgroup is mistaken for a membership cycle.");

                // Members held by another domain are read from that domain; both routes must agree.
                var attributes = DirectoryAttributes.Load();
                foreach (string suffix in new[] { "", ".LARGE" })
                {
                    string groupPath = "LDAP://" + groups[suffix];
                    var scoped = OrgLevelConstruction.ReadGroup(groupPath, organization.NameRules, attributes);
                    var resolved = OrgLevelConstruction.ReadGroup(groupPath, organization.NameRules, attributes, false);
                    Require(scoped.oSubs.Count + scoped.oManagers.Count + scoped.oReports.Count > 1 &&
                        scoped.oSubs.Select(group => group.Path).OrderBy(value => value).SequenceEqual(
                            resolved.oSubs.Select(group => group.Path).OrderBy(value => value)) &&
                        scoped.oManagers.Select(user => user.DirectoryId + user.DisplayName).SequenceEqual(
                            resolved.oManagers.Select(user => user.DirectoryId + user.DisplayName)) &&
                        scoped.oReports.Select(user => user.DirectoryId + user.DisplayName).SequenceEqual(
                            resolved.oReports.Select(user => user.DirectoryId + user.DisplayName)),
                        "Members read from their own domains differ from members read through the group.");
                }
                bool rejected = false;
                try { OrgLevelConstruction.CreateOrgLevelFromGroup("LDAP://" + groups[".CYCLEA"]); }
                catch (InvalidOperationException exception)
                {
                    rejected = exception.Message.Contains(name + ".CYCLEA › " + name + ".CYCLEB › " + name + ".CYCLEA");
                }
                Require(rejected, "A membership cycle is not rejected with the names of its groups.");
                CheckDirectoryNameRules("LDAP://" + groups[".LARGE"], managerName, reportNames, groups[".ALTERNATE"]);

                // Import several roots once, then retain proposed changes through subsequent imports.
                using (var live = new DirectoryEntry("LDAP://" + groups[".LIVE"]))
                {
                    live.Properties["member"].Add(memberName);
                    live.CommitChanges();
                    var liveGroup = OrgLevelConstruction.FindOrganizations().Single(item =>
                        item.Name == name + ".LIVE");
                    var window = new MainWindow(false)
                    {
                        ConfirmSaveChanges = () => MessageBoxResult.No, WindowState = WindowState.Normal,
                        ShowInTaskbar = false, Left = -2000, Top = -2000
                    };
                    var previousContext = SynchronizationContext.Current;
                    SynchronizationContext.SetSynchronizationContext(
                        new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                    try
                    {
                        window.Show();
                        Layout((FrameworkElement)window.Content, 1180, 780);
                        var select = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
                        select.Tick += (sender, args) =>
                        {
                            var dialog = Application.Current.Windows.OfType<OrganizationImportDialog>().FirstOrDefault();
                            if (dialog == null) return;
                            select.Stop();
                            var list = (ListBox)dialog.FindName("oGroups");
                            var options = list.Items.Cast<OrgLevelConstruction.OrganizationGroup>().Where(group =>
                                group.Name == name + ".LIVE" || group.Name == name + ".ALTERNATE").ToArray();
                            Require(options.Length == 2, "The import picker is missing organization roots.");
                            foreach (var option in options) list.SelectedItems.Add(option);
                            Require(((Button)dialog.FindName("oImport")).IsEnabled,
                                "Selected organization roots do not enable Import.");
                            Click(dialog, "oImport");
                        };
                        select.Start();
                        try
                        {
                            Complete(window.ImportFromDirectoryAsync());
                        }
                        finally { select.Stop(); }
                        Require(window.Document.IsVirtualRoot && window.Document.People.Count == 1605 &&
                            window.Document.Departments.Single(item => item.Id == window.Document.RootDepartmentId)
                                .Children.Count == 2, "Multiple AD roots are not combined or duplicate shared people.");
                        var manager = window.Document.People.Single(item => item.DisplayName == "Person 1");
                        Guid managerPosition = window.Document.Positions.Single(item => item.PersonId == manager.Id).Id;
                        Require(window.Document.Positions.Count(item =>
                            item.ManagerPositionId == managerPosition) == 1603,
                            "AD manager relationships are not imported across organization roots.");
                        var large = window.Document.Departments.Single(item => item.Name == name + ".LARGE");
                        var target = window.Document.Departments.Single(item => item.Name == name + ".LIVE");
                        Guid personId = window.Document.People.Single(item => item.DisplayName == "Person 1604").Id;
                        var moved = window.Document.Positions.Single(item => item.PersonId == personId);
                        Guid targetManager = target.Members.Single();
                        Complete(window.MoveChartItemAsync(new MainWindow.ChartMove
                        {
                            Document = window.Document, DepartmentId = large.Id, PositionId = moved.Id
                        }, target.Id, targetManager));
                        var retained = window.Document;
                        live.Properties["member"].Clear();
                        live.Properties["member"].Add(managerName);
                        live.CommitChanges();
                        Complete(window.ImportOrganizationsAsync(new[] { liveGroup }));
                        Require(ReferenceEquals(window.Document, retained) &&
                            window.Document.Positions.Single(item => item.Id == moved.Id)
                                .ManagerPositionId == targetManager,
                            "Importing an existing organization overwrites proposed reporting changes.");
                        using (var destination = fixture.Children.Add("OU=Moved", "organizationalUnit"))
                        {
                            destination.CommitChanges();
                            live.MoveTo(destination);
                            var movedGroup = OrgLevelConstruction.FindOrganizations().Single(item =>
                                item.Name == name + ".LIVE");
                            Complete(window.ImportOrganizationsAsync(new[] { movedGroup }));
                            Require(ReferenceEquals(window.Document, retained),
                                "Moving an AD group causes a duplicate organization import.");
                        }
                        Complete(window.ImportOrganizationsAsync(new[]
                        {
                            discovered.Single(item => item.Name == name),
                            new OrgLevelConstruction.OrganizationGroup
                            {
                                Description = "Missing",
                                Path = "LDAP://CN=Missing," + fixture.Properties["distinguishedName"].Value
                            }
                        }));
                        Require(ReferenceEquals(window.Document, retained) &&
                            ((TextBlock)window.FindName("oStatusText")).Text.Contains("unchanged"),
                            "A failed batch import commits a partial organization.");
                        string reason = ((TextBlock)window.FindName("oErrorDetail")).Text;
                        Require(((Border)window.FindName("oErrorBanner")).Visibility == Visibility.Visible &&
                            reason.Contains("CN=Missing,") && reason.Contains("no longer exists"),
                            "A failed import does not name the unreadable group and the cause: " + reason);
                    }
                    finally
                    {
                        window.Close();
                        DrainPresenceEvents();
                        SynchronizationContext.SetSynchronizationContext(previousContext);
                    }
                }
            }
            finally
            {
                fixture.DeleteTree();
            }
        }
    }

    private static void CheckDirectoryUserLookup(DirectoryEntry fixture)
    {
        string prefix = "Lookup" + Guid.NewGuid().ToString("N").Substring(0, 10);
        string address = prefix + "@example.test";
        string signIn = prefix + "@craft.lab";
        string firstPath = "";
        Guid firstId = Guid.Empty;
        for (int index = 0; index < 51; index++)
        {
            using (var person = fixture.Children.Add(index == 0 ? @"CN=Lookup\/Person" :
                "CN=" + prefix + index, "user"))
            {
                person.Properties["sAMAccountName"].Value = prefix + index;
                person.Properties["displayName"].Value = index < 2 ? prefix + " (Ops)" : prefix + " " + index;
                if (index == 0)
                {
                    person.Properties["mail"].Value = address;
                    person.Properties["userPrincipalName"].Value = signIn;
                    person.Properties["telephoneNumber"].Value = "555-0123";
                    person.Properties["employeeId"].Value = "001234";
                    person.Properties["company"].Value = "Northwind";
                    person.Properties["title"].Value = "Senior Advisor";
                }
                else if (index < 3) person.Properties["mail"].Value = prefix + ".shared@example.test";
                person.CommitChanges();
                if (index == 0)
                {
                    firstPath = "LDAP://" + Convert.ToString(person.Properties["distinguishedName"].Value)
                        .Replace("/", "\\/");
                    firstId = person.Guid;
                }
            }
        }
        using (var contact = fixture.Children.Add("CN=" + prefix + " Contact", "contact"))
        {
            contact.Properties["mail"].Value = address;
            contact.CommitChanges();
        }
        foreach (string query in new[] { address.ToUpperInvariant(), signIn })
        {
            var matches = OrgLevelConstruction.FindUsers(query, true);
            Require(matches.Length == 1 && matches[0].Key == firstPath,
                "Email or sign-in address resolution loses case-insensitive matches or includes contacts. " +
                query + "; expected: " + firstPath + "; found: " + string.Join(", ", matches.Select(item => item.Key)));
        }
        Require(OrgLevelConstruction.FindUsers(prefix + " (Ops)", false).Length == 2 &&
            OrgLevelConstruction.FindUsers(prefix + "0", false).Single().Key == firstPath &&
            OrgLevelConstruction.FindUsers(prefix + ".shared@example.test", true).Length == 2,
            "Name and account searches lose matches, or duplicate email addresses silently resolve to one user.");
        foreach (string suffix in new[] { "*", "\\", "\0", ")(|(objectClass=*))(" })
            Require(OrgLevelConstruction.FindUsers(prefix + suffix, false).Length == 0,
                "User lookup treats entered text as LDAP filter syntax.");
        Require(OrgLevelConstruction.FindUsers(prefix + ".missing@example.test", true).Length == 0,
            "Email resolution returns a partial address match.");
        bool limited = false;
        try { OrgLevelConstruction.FindUsers(prefix, false); }
        catch (InvalidOperationException exception) { limited = exception.Message.Contains("more specific"); }
        Require(limited, "A broad user search returns an unmarked partial list.");
        var user = OrgLevelConstruction.ReadDirectoryUser(firstPath);
        Require(user.DirectoryId == firstId && user.Name == prefix + " (Ops)" &&
            user.DisplayName == prefix + " (Ops) (ADV)" && user.Email == address &&
            user.UserPrincipalName == signIn && user.Telephone == "555-0123" && user.Company == "Northwind" &&
            user.EmployeeNumber == "001234" && user.Title == "Senior Advisor" && !string.IsNullOrEmpty(user.SourcePath),
            "The selected user loses full directory details, identity, or configured display-name rules.");
        CheckAttributeMappings(fixture, firstPath, prefix);
        CheckLiveScopedRefresh(fixture, prefix);
        Console.WriteLine("AD user lookup: names, accounts, email, ambiguity, limits, and escaping passed.");
    }

    private static void CheckLiveScopedRefresh(DirectoryEntry fixture, string prefix)
    {
        using (var group = fixture.Children.Add("CN=" + prefix + " Refresh", "group"))
        using (var nested = fixture.Children.Add("CN=" + prefix + " Nested", "group"))
        using (var retained = fixture.Children.Find("CN=" + prefix + "3", "user"))
        using (var departed = fixture.Children.Find("CN=" + prefix + "4", "user"))
        using (var hire = fixture.Children.Find("CN=" + prefix + "5", "user"))
        using (var nestedMember = fixture.Children.Find("CN=" + prefix + "6", "user"))
        using (var supervisor = fixture.Children.Find("CN=" + prefix + " Contact", "contact"))
        {
            string Dn(DirectoryEntry entry) => (string)entry.Properties["distinguishedName"].Value;
            nested.Properties["sAMAccountName"].Value = prefix + "Sub";
            nested.Properties["groupType"].Value = unchecked((int)0x80000002);
            nested.Properties["member"].Add(Dn(nestedMember));
            nested.CommitChanges();
            group.Properties["sAMAccountName"].Value = prefix + "Rf";
            group.Properties["groupType"].Value = unchecked((int)0x80000002);
            group.Properties["member"].AddRange(new[] { Dn(retained), Dn(departed), Dn(supervisor), Dn(nested) });
            group.CommitChanges();
            var source = OrganizationDocument.FromChart(OrgLevelConstruction.CreateOrgLevelFromGroup(group.Path));
            var person = source.People.Single(item => item.DirectoryId == retained.Guid);
            var former = source.People.Single(item => item.DirectoryId == departed.Guid);
            var manager = source.People.Single(item => item.DirectoryId == supervisor.Guid);
            Guid hireId = hire.Guid;
            retained.Properties["mail"].Value = "refreshed@example.test";
            retained.Properties["manager"].Value = Dn(supervisor);
            retained.CommitChanges();
            group.Properties["description"].Value = "Updated Group";
            group.Properties["member"].Remove(Dn(departed));
            group.Properties["member"].Add(Dn(hire));
            group.CommitChanges();
            fixture.Children.Remove(departed);
            group.Rename("CN=" + prefix + " Renamed Group");
            retained.Rename("CN=" + prefix + " Renamed User");

            // A deleted account can leave a group even though it can no longer be looked up individually.
            var snapshot = OrganizationRefresh.ReadDirectory(source, DirectoryRefreshScope.Groups,
                source.RootDepartmentId);
            Require(snapshot.People.All(item => item.DirectoryId != nestedMember.Guid),
                "Refreshing a group rereads members of an existing nested group.");
            var review = new OrganizationRefresh(source, snapshot, DirectoryRefreshScope.Groups,
                source.RootDepartmentId);
            var candidate = RoundTrip(source);
            Require(review.Apply(candidate, review.Changes) && candidate.Name == "Updated Group" &&
                candidate.Departments.Single(item => item.Id == source.RootDepartmentId)
                    .SourcePath.Contains("Renamed Group,") &&
                candidate.People.Any(item => item.DirectoryId == hireId) &&
                candidate.People.Any(item => item.DirectoryId == nestedMember.Guid) &&
                candidate.People.All(item => item.Id != former.Id) &&
                candidate.People.Single(item => item.Id == person.Id).Email == person.Email,
                "Group refresh fails to add or remove members independently of user detail updates.");
            var combined = OrganizationRefresh.ReadDirectory(source);
            Require(combined.People.Any(item => item.DirectoryId == hireId) &&
                combined.People.All(item => item.DirectoryId != former.DirectoryId),
                "A deleted former member blocks the whole-chart directory review.");

            // Reading one user also works when another linked group has disappeared from the directory.
            var stale = new OrganizationDepartment { Name = "Missing Group", DirectoryId = Guid.NewGuid() };
            source.Departments.Add(stale);
            source.Departments.Single(item => item.Id == source.RootDepartmentId).Children.Add(stale.Id);
            snapshot = OrganizationRefresh.ReadDirectory(source, DirectoryRefreshScope.Users, person.Id);
            Require(snapshot.People.Single().DirectoryId == retained.Guid,
                "A single-user directory read includes unrelated records.");
            review = new OrganizationRefresh(source, snapshot, DirectoryRefreshScope.Users, person.Id);
            candidate = RoundTrip(source);
            Require(review.Apply(candidate, review.Changes) &&
                candidate.People.Single(item => item.Id == person.Id).Email == "refreshed@example.test" &&
                candidate.People.Single(item => item.Id == person.Id).SourcePath.Contains("Renamed User,") &&
                candidate.Positions.Single(item => item.PersonId == person.Id).ManagerPositionId ==
                    candidate.Positions.Single(item => item.PersonId == manager.Id).Id &&
                candidate.People.Any(item => item.Id == former.Id) &&
                candidate.People.All(item => item.DirectoryId != hireId),
                "A user refresh loses an external reporting link or reconciles group membership.");
            snapshot = OrganizationRefresh.ReadDirectory(source, DirectoryRefreshScope.Users);
            Require(snapshot.People.Count == 3 && snapshot.People.Any(item => item.DirectoryId == manager.DirectoryId),
                "Refreshing all users skips a charted contact or counts a departed account.");
            RequireThrows<InvalidDataException>(() =>
                OrganizationRefresh.ReadDirectory(source, DirectoryRefreshScope.Users, former.Id),
                "A missing selected user is reported as up to date.");
        }
    }

    private static void CheckAttributeMappings(DirectoryEntry fixture, string userPath, string prefix)
    {
        string path = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile;
        byte[] original = File.ReadAllBytes(path);
        string label = prefix + " Given", email = prefix + ".mapped@example.test", groupName = prefix + " Team";
        Guid personId = Guid.NewGuid(), groupId = Guid.NewGuid();
        using (var person = new DirectoryEntry(userPath))
        using (var group = fixture.Children.Add("CN=" + groupName, "group"))
        try
        {
            // Use sources whose values differ from the standard search, membership and identity attributes.
            person.Properties["givenName"].Value = label;
            person.Properties["displayName"].Value = email;
            person.Properties["department"].Value = "Operations Manager";
            person.Properties["description"].Value = "Person";
            person.Properties["sn"].Value = "user";
            person.Properties["o"].Value = "Mapped Company";
            person.Properties["mobile"].Value = "555-0199";
            person.Properties["employeeType"].Value = "FTE";
            person.Properties["seeAlso"].Value = fixture.Properties["distinguishedName"].Value;
            person.Properties["msDS-PrimaryComputer"].Value = person.Properties["distinguishedName"].Value;
            person.Properties["mS-DS-ConsistencyGuid"].Value = personId.ToByteArray();
            person.CommitChanges();
            group.Properties["sAMAccountName"].Value = prefix + "Grp";
            group.Properties["displayName"].Value = "Mapped Team";
            group.Properties["managedBy"].Value = person.Properties["distinguishedName"].Value;
            group.Properties["mS-DS-ConsistencyGuid"].Value = groupId.ToByteArray();
            group.CommitChanges();
            group.Properties["description"].Value = group.Properties["objectCategory"].Value;
            group.Properties["msDS-PrimaryComputer"].Value = group.Properties["distinguishedName"].Value;
            group.CommitChanges();

            var config = new XmlDocument();
            config.Load(path);
            var mappings = config.DocumentElement["adAttributeMappings"];
            mappings.SetAttribute("DisplayName", "givenName");
            mappings.SetAttribute("Name", "sAMAccountName");
            mappings.SetAttribute("Email", "displayName");
            mappings.SetAttribute("Title", "department");
            mappings.SetAttribute("Company", "o");
            mappings.SetAttribute("Site", "company");
            mappings.SetAttribute("Office", "COMPANY");
            mappings.SetAttribute("Telephone", "mobile");
            mappings.SetAttribute("UserPrincipalName", "mail");
            mappings.SetAttribute("SipAddress", "userPrincipalName");
            mappings.SetAttribute("AccountName", "cn");
            mappings.SetAttribute("GroupDescription", "displayName");
            mappings.SetAttribute("Members", "managedBy");
            mappings.SetAttribute("Manager", "seeAlso");
            mappings.SetAttribute("DirectoryId", "mS-DS-ConsistencyGuid");
            mappings.SetAttribute("DistinguishedName", "msDS-PrimaryComputer");
            mappings.SetAttribute("ObjectCategory", "description");
            mappings.SetAttribute("ObjectClass", "sn");
            config.DocumentElement["customRibbons"]["ribbon"].SetAttribute("enabled", "true");
            config.Save(path);

            // Search results, selected records and both group membership queries must use the same sources.
            var match = OrgLevelConstruction.FindUsers(email, true).Single();
            Require(match.Key == userPath && match.Value == label + " — " + prefix + "@example.test" &&
                OrgLevelConstruction.FindUsers(label, false).Single().Key == userPath &&
                OrgLevelConstruction.FindUsers(prefix + "0", false).Single().Key == userPath,
                "User lookup does not filter and display the configured attributes.");
            var selected = OrgLevelConstruction.ReadDirectoryUser(match.Key);
            Require(selected.DisplayName == label + " (ADV)" && selected.Site == "Northwind" &&
                selected.Location == selected.Site && selected.Company == "Mapped Company" &&
                selected.DirectoryId == personId && selected.ManagerSourcePath ==
                    Convert.ToString(fixture.Properties["distinguishedName"].Value),
                "Mapped user fields, shared LDAP sources or literal annotation attributes are lost.");
            Require(selected.Email == email && selected.Telephone == "555-0199" &&
                selected.UserPrincipalName == prefix + "@example.test" && selected.SipAddress == prefix + "@craft.lab",
                "The selected user loses mapped contact addresses.");
            var attributes = DirectoryAttributes.Load();
            var found = OrgLevelConstruction.FindOrganizations(groupName, attributes).Single();
            var chart = OrgLevelConstruction.CreateOrgLevelFromGroup(found.Path);
            var resolved = OrgLevelConstruction.ReadGroup(found.Path, chart.NameRules, attributes, scoped: false);
            Require(found.Name == groupName && found.Description == "Mapped Team" &&
                chart.Description == found.Description && chart.DirectoryId == groupId &&
                chart.oManagers.Single().DirectoryId == personId &&
                resolved.oManagers.Single().Title == "Operations Manager",
                "Group discovery, import or fallback membership resolution bypasses the configured sources.");

            // Refresh by alternate IDs after both saved paths change and the person leaves the group.
            var document = OrganizationDocument.FromChart(chart);
            Require(selected.AdditionalAttributes["employeeType"].Single() == "FTE" &&
                document.ToChart().oManagers.Single().FieldValues("EmploymentType").Single() == "Full Time",
                "Directory lookup or import loses the raw attribute or its refined badge.");
            person.Properties["employeeType"].Clear();
            person.CommitChanges();
            group.Properties["managedBy"].Clear();
            group.CommitChanges();
            group.Rename("CN=" + groupName + " Moved");
            person.Rename("CN=" + prefix + " Moved");
            var refreshed = OrganizationRefresh.ReadDirectory(document);
            var review = new OrganizationRefresh(document, refreshed);
            var cleared = review.Changes.Single(change => change.Field == "employeeType");
            var updated = RoundTrip(document);
            Require(cleared.Current == "FTE" && cleared.Incoming == "" && review.Apply(updated, new[] { cleared }) &&
                updated.People.Single().AttributeValues("employeeType").Length == 0,
                "Directory review does not apply a cleared custom attribute independently.");
            Require(refreshed.Departments.Single(item => item.DirectoryId == groupId).SourcePath.Contains("Moved,") &&
                refreshed.People.Single().DirectoryId == personId && refreshed.People[0].SourcePath.Contains("Moved,"),
                "Directory refresh cannot locate a renamed group or person by its mapped GUID.");

            mappings.SetAttribute("AccountName", "cn)(name=*");
            config.Save(path);
            RequireThrows<ConfigurationErrorsException>(() => OrgLevelConstruction.FindUsers(label, false),
                "Malformed mapped attribute names reach the directory search.");
        }
        finally
        {
            File.WriteAllBytes(path, original);
            ConfigurationManager.RefreshSection("adAttributeMappings");
            ConfigurationManager.RefreshSection("customRibbons");
        }
    }

    private static void CheckDirectoryDiscovery(DirectoryEntry fixture, string memberName)
    {
        string configPath = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile;
        byte[] original = File.ReadAllBytes(configPath);
        string prefix = "Merger(" + Guid.NewGuid().ToString("N").Substring(0, 12) + ") ";
        var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            // Cross a search page with names that include mixed case, punctuation, digits, and extra components.
            for (int index = 0; index < 503; index++)
            {
                string name = prefix + "Sales-east1.Team.a.b.c." + index;
                string rdn = index == 0 ? @"CN=Discovery\/Team\, 0" : "CN=" + name;
                using (var group = fixture.Children.Add(rdn, "group"))
                {
                    group.Properties["sAMAccountName"].Value = name;
                    group.Properties["groupType"].Value = unchecked((int)0x80000002);
                    group.Properties["member"].Add(memberName);
                    group.CommitChanges();
                    expected.Add(name, "LDAP://" + Convert.ToString(group.Properties["distinguishedName"].Value)
                        .Replace("/", "\\/"));
                }
            }
            var config = new XmlDocument();
            config.Load(configPath);
            var setting = (XmlElement)config.SelectSingleNode(
                "/configuration/appSettings/add[@key='OrganizationGroupPrefix']");
            setting.SetAttribute("value", prefix.ToLowerInvariant());
            config.Save(configPath);
            var found = OrgLevelConstruction.FindOrganizations();
            Require(found.Count == expected.Count && found.All(group => expected.TryGetValue(group.Name,
                out string path) && path == group.Path),
                "Configured group discovery loses pages, case-insensitive matches, or LDAP import paths.");
            var organization = OrgLevelConstruction.CreateOrgLevelFromGroup(found.Single(group =>
                group.Name == prefix + "Sales-east1.Team.a.b.c.0").Path);
            Require(organization.oReports.Count == 1 && organization.oReports[0].SourcePath == memberName,
                "A group discovery result cannot import its membership.");

            // Configuration changes are reloaded, and filter syntax remains literal user input.
            foreach (string suffix in new[] { "*", "\\", ")(|(objectClass=*))(" })
            {
                setting.SetAttribute("value", prefix + suffix);
                config.Save(configPath);
                Require(OrgLevelConstruction.FindOrganizations().Count == 0,
                    "A prefix change is cached or interpreted as LDAP filter syntax.");
            }
            setting.SetAttribute("value", "");
            config.Save(configPath);
            Require(OrgLevelConstruction.FindOrganizations().Count(group => expected.ContainsKey(group.Name)) ==
                expected.Count, "An empty prefix does not discover groups across the forest.");
            setting.ParentNode.RemoveChild(setting);
            config.Save(configPath);
            bool rejected = false;
            try { OrgLevelConstruction.FindOrganizations(); }
            catch (ConfigurationErrorsException exception)
            {
                rejected = exception.Message.Contains("OrganizationGroupPrefix");
            }
            Require(rejected, "A missing prefix setting silently searches an unintended set of groups.");
            Console.WriteLine("Forest group discovery: {0} custom-prefix groups; " +
                "reload, escaping, and import passed.", expected.Count);
        }
        finally
        {
            File.WriteAllBytes(configPath, original);
            ConfigurationManager.RefreshSection("appSettings");
        }
    }

    private static void CheckDirectoryNameRules(string path, string managerName, List<string> reportNames,
        string roleGroup)
    {
        string configPath = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile;
        byte[] original = File.ReadAllBytes(configPath);
        using (var role = new DirectoryEntry(OrgLevelConstruction.LdapPath(roleGroup)))
        try
        {
            // Select a real backlink beyond the first range so the annotation must retrieve another page.
            string laterReport;
            using (var manager = new DirectoryEntry("LDAP://" + managerName))
            using (var searcher = new DirectorySearcher(manager))
            {
                searcher.SearchScope = SearchScope.Base;
                searcher.ClientTimeout = TimeSpan.FromSeconds(30);
                searcher.PropertiesToLoad.Add("directReports;range=0-1499");
                var result = searcher.FindOne();
                var firstPage = new HashSet<string>(result.Properties.PropertyNames.Cast<string>()
                    .Where(attribute => attribute.StartsWith("directReports", StringComparison.OrdinalIgnoreCase))
                    .SelectMany(attribute => result.Properties[attribute].Cast<string>()),
                    StringComparer.OrdinalIgnoreCase);
                Require(firstPage.Count > 0 && firstPage.Count < reportNames.Count,
                    "The directory fixture does not exercise ranged attribute retrieval.");
                laterReport = reportNames.First(report => !firstPage.Contains(report));
            }
            var document = new XmlDocument();
            document.Load(configPath);
            var section = document.SelectSingleNode("/configuration/displayNameRules");
            foreach (var rule in new[]
            {
                new[] { "otherTelephone", "7777$", " ☎" },
                new[] { "displayName", @"\[Contractor\]", " ★" },
                new[] { "directReports", "^" + Regex.Escape(laterReport) + "$", " (MGR)" }
            })
            {
                var element = document.CreateElement("annotation");
                element.SetAttribute("attribute", rule[0]);
                element.SetAttribute("pattern", rule[1]);
                element.SetAttribute("suffix", rule[2]);
                section.AppendChild(element);
            }
            foreach (var rule in new[] { (Group: path.Substring(7), Suffix: " ✦", Description: "Team Member"),
                (Group: roleGroup, Suffix: " ✚", Description: "First Aid") })
            {
                var element = document.CreateElement("annotation");
                element.SetAttribute("group", rule.Group);
                element.SetAttribute("suffix", rule.Suffix);
                var description = document.CreateElement("description");
                description.InnerText = rule.Description;
                element.AppendChild(description);
                section.AppendChild(element);
            }
            document.Save(configPath);

            // The external role group contains the entire charted group and one direct member.
            string markedMember = reportNames[0];
            role.Properties["member"].Add(markedMember);
            role.CommitChanges();
            var organization = OrgLevelConstruction.CreateOrgLevelFromGroup(path);
            Require(organization.oReports.Single(user => user.Email == "person5@example.test").DisplayName ==
                "Person 5 ☎ ✦",
                "A configured attribute outside the normal projection is not loaded or fully matched.");
            Require(organization.oReports.Single(user => user.Email == "person4@example.test").DisplayName ==
                "Person 4 (ADV) ★ ✦", "Annotation matching uses the formatted name instead of the original AD value.");
            Require(organization.oReports.Single(user => user.Email == "person1@example.test").DisplayName ==
                "Person 1 (MGR) ✦",
                "A name annotation misses values beyond the first AD attribute range.");
            var members = organization.oManagers.Concat(organization.oReports).ToArray();
            Require(members.All(user => user.DisplayName.Contains(" ✦")) &&
                members.Where(user => user.DisplayName.EndsWith(" ✚", StringComparison.Ordinal))
                    .Single().SourcePath == markedMember,
                "Group annotations miss members beyond the first range or include indirect members.");

            // A saved glyph is visible offline, and the next directory review reads current membership.
            var project = RoundTrip(OrganizationDocument.FromChart(organization));
            var person = project.People.Single(item => item.SourcePath == markedMember);
            Require(project.ToChart().oReports.Single(user => user.DirectoryId == person.Id).NameText ==
                "Person 2 ✦ ✚" && project.Legend.Any(item => item.Key == "✚" && item.Value == "First Aid"),
                "The saved chart loses the group glyph or its legend entry.");
            role.Properties["member"].Remove(markedMember);
            role.CommitChanges();
            var refreshed = OrganizationRefresh.ReadDirectory(project, DirectoryRefreshScope.Users, person.Id);
            var review = new OrganizationRefresh(project, refreshed, DirectoryRefreshScope.Users, person.Id);
            var change = review.Changes.Single(item => item.Field == "Display Name");
            Require(review.Apply(project, new[] { change }) && person.DisplayName == "Person 2 ✦",
                "Reviewing directory changes keeps a stale group glyph after the person leaves that group.");
        }
        finally
        {
            File.WriteAllBytes(configPath, original);
            DisplayNameRules.Load();
        }
    }
}
