using StaffMap;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Ribbon;
using System.Windows.Threading;
using System.Xml;

internal static partial class StaffMapChecks
{
    private static DisplayNameRules NameRules(string xml)
    {
        var document = new XmlDocument();
        document.LoadXml(xml);
        return (DisplayNameRules)new DisplayNameRules().Create(null, null, document.DocumentElement);
    }

    private static void CheckNameRules(string output)
    {
        // Use the shipped executable configuration, including its default cleanup and Advisor annotation.
        var rules = DisplayNameRules.Load();
        string name = rules.Apply("Jane [Contractor] Doe [West]",
            attribute => attribute == "title" ? new[] { "Senior advisor" } : new string[0]);
        Require(name == "Jane Doe (ADV)", "The shipped name rules do not clean and annotate a person's name.");
        Require(rules.Apply("[West] Jane Doe", attribute => new string[0]) == "Jane Doe",
            "Removing a leading bracket annotation leaves whitespace.");
        Require(rules.Apply("[West]", attribute => new string[0]) == "[West]",
            "Name cleanup removes the person's entire identity.");
        Require(rules.Apply("Jane [West", attribute => new string[0]) == "Jane [West",
            "Name cleanup removes unmatched bracket text.");
        Require(rules.Attributes.SequenceEqual(new[] { "title" }), "Name rules omit their required AD attributes.");
        Require(rules.Legend.Single().Key == "(ADV)" && rules.Legend.Single().Value == "Advisor",
            "The shipped Advisor annotation has no legend description.");

        const string member = "CN=Jane Doe,DC=example,DC=com";
        int groupReads = 0;
        rules = NameRules(@"<displayNameRules>
            <replace pattern='^([^,]+), (.+)$' replacement='$2 $1'/>
            <annotation attribute='title' pattern='(?-i)Advisor' suffix=' (ADV)'/>
            <annotation group='CN=First Aid,DC=example,DC=com' suffix=' ✚'/>
            <annotation attribute='otherTelephone' pattern='7777$' suffix=' ★'/>
            <annotation group='cn=first aid,dc=example,dc=com' suffix=' ◆'/>
            <annotation attribute='missing' pattern='.*' suffix=' Wrong'/>
            <annotation attribute='title' pattern='[' enabled='false'/>
            <annotation group='Disabled Group' suffix='?' enabled='false'/>
        </displayNameRules>").WithGroupMembers(group =>
        {
            groupReads++;
            return new HashSet<string>(new[] { member }, StringComparer.OrdinalIgnoreCase);
        });
        name = rules.Apply("Doe, Jane", attribute => attribute == "title" ? new[] { "Advisor", "Chief Advisor" } :
            attribute == "otherTelephone" ? new[] { "555-0100", "555-7777" } : new string[0],
            member.ToUpperInvariant());
        Require(name == "Jane Doe (ADV) ✚ ★ ◆" && groupReads == 1,
            "Glyphs are out of order, a shared group is read repeatedly, or a disabled group is queried.");
        var person = User("Jane Doe", "Example", "North");
        person.DisplayName = name;
        Directory.CreateDirectory(output);
        foreach (string theme in new[] { "Light", "Dark" })
        {
            AppTheme.Apply(theme, false, false);
            var card = new OrgLevelControl { Margin = new Thickness(0) };
            card.SetMembers("Configured Names", new List<UserStruct>(), new List<UserStruct> { person });
            Layout(card, 480, 160);
            Require(card.Foreground == Application.Current.FindResource("ChartTextBrush") &&
                Descendants<TextBlock>(card).Any(text => text.Text == name && text.ActualWidth > 0),
                "The chart does not display the formatted name and glyphs.");
            Render(card, Path.Combine(output, "NameRules-" + theme + ".png"), 144);
        }
        Require(rules.Apply("Doe, Jane", attribute => attribute == "title" ? new[] { "advisor" } :
            new string[0], "CN=Someone Else,DC=example,DC=com") == "Jane Doe" && groupReads == 1,
            "Matching a nonmember rereads the group, adds a glyph, or ignores inline regex options.");
        rules = NameRules(@"<displayNameRules>
            <replace enabled='false' pattern='[' replacement=''/>
            <annotation attribute='title' pattern='Advisor' suffix=' $1'/>
        </displayNameRules>");
        Require(rules.Apply("Jane [West]", attribute => new[] { "Advisor" }) == "Jane [West] $1",
            "Disabled cleanup changes the name, or annotation text is treated as a replacement expression.");
        rules = NameRules(@"<displayNameRules>
            <annotation attribute='title' pattern='Advisor' suffix=' ★'>
                <description> Advisor
                    Role </description></annotation>
            <annotation attribute='title' pattern='Consultant' suffix=' ★'>
                <description>Advisor Role</description></annotation>
            <annotation attribute='title' pattern='.*' suffix='!'/>
            <annotation attribute='title' pattern='.*' suffix='?' enabled='false'>
                <description>Hidden</description></annotation>
            <annotation attribute='title' pattern='.*' suffix=' '><description>Empty Marker</description></annotation>
            <annotation attribute='title' pattern='.*' suffix='!'><description> </description></annotation>
        </displayNameRules>");
        Require(rules.Legend.Count() == 1 && rules.Legend.Single().Value == "Advisor Role",
            "The legend retains XML indentation, duplicates a marker, or includes hidden or blank entries.");

        // Reject configuration mistakes before touching the directory or replacing the visible chart.
        foreach (string xml in new[]
        {
            "<replace pattern='[' replacement=''/>",
            "<annotation attribute='title' pattern='Advisor'/>",
            "<annotation attribute='title;range=0-0' pattern='.*' suffix='!'/>",
            "<annotation group='First Aid' suffix='!'/>",
            "<annotation group='CN=First Aid,DC=example,DC=com' pattern='.*' suffix='!'/>",
            "<annotation group='CN=First Aid,DC=example,DC=com' attribute='title' suffix='!'/>",
            "<annotation attribute='title' pattern='.*' suffix='!' enabled='maybe'/>",
            "<annotation attribute='title' pattern='.*' suffix='!' enabled='true' typo='true'/>",
            "<replace pattern='x' replacement=''/><replace pattern='y' replacement=''/>",
            "<replace pattern='x' replacement=''><description>Cleanup</description></replace>",
            "<annotation attribute='title' pattern='.*' suffix='!'>" +
                "<description>A</description><description>B</description></annotation>",
            "<annotation attribute='title' pattern='.*' suffix='!'>" +
                "<description typo='true'>A</description></annotation>",
            "<annotation attribute='title' pattern='.*' suffix='!'><description><b>A</b></description></annotation>",
            "<annotation attribute='title' pattern='.*' suffix='!'><unknown/></annotation>",
            "<annotation attribute='title' pattern='.*' suffix='!'>Unexpected Text</annotation>",
            "<unknown/>"
        })
        {
            bool rejected = false;
            try { NameRules("<displayNameRules>" + xml + "</displayNameRules>"); }
            catch (ConfigurationErrorsException) { rejected = true; }
            Require(rejected, "A malformed name rule is silently accepted: " + xml);
        }
        foreach (string xml in new[] { "<replace pattern='(a+)+$' replacement=''/>",
            "<annotation attribute='title' pattern='(a+)+$' suffix='!'/>" })
        {
            bool bounded = false;
            string input = new string('a', 20000) + "!";
            try
            {
                NameRules("<displayNameRules>" + xml + "</displayNameRules>")
                    .Apply(input, attribute => new[] { input });
            }
            catch (ConfigurationErrorsException exception)
            {
                bounded = exception.Message.Contains("too long");
            }
            Require(bounded, "A costly name regex is not stopped with an actionable configuration error.");
        }
        CheckNameRuleReload();
        CheckDisplayText(output);
    }

    private static void CheckDisplayText(string output)
    {
        string configPath = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile;
        byte[] original = File.ReadAllBytes(configPath);
        var group = new OrgLevelConstruction.OrganizationGroup
        {
            Name = "Org.Headquarters", Description = "Headquarters Group", Path = "LDAP://CN=Headquarters"
        };
        var window = new MainWindow(false, findOrganizations: prefix =>
            new List<OrgLevelConstruction.OrganizationGroup> { group })
        {
            WindowState = WindowState.Normal, ShowInTaskbar = false, Left = -2000, Top = -2000
        };
        var saved = new StaffMap.Properties.Settings();
        window.CapturePreferences(saved);
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));
        try
        {
            // Open a saved project under an ordered global rule and two field-specific rules.
            var config = new XmlDocument();
            config.Load(configPath);
            config.SelectSingleNode("/configuration/displayTextRules").InnerXml =
                @"<replace pattern='Headquarters' replacement='HQ'/>
                  <replace field='Office' pattern='^HQ Building (\d+)$' replacement='Bldg. $1'/>
                  <replace field='Telephone' pattern='.+' replacement=''/>
                  <replace field='Presence' pattern='^Away (?=\d)' replacement='Idle '/>
                  <replace enabled='false' pattern='.' replacement='X'/>";
            config.Save(configPath);
            var root = new OrgLevelConstruction.OrgLevel { Description = "Headquarters Operations" };
            var person = User("Headquarters Person", "Headquarters Company", "Headquarters Site");
            person.Location = "Headquarters Building 12";
            person.Title = "Headquarters Engineer";
            person.Telephone = "555-0123";
            person.Email = "person@headquarters.example";
            root.oReports.Add(person);
            root.Legend = new[] { new KeyValuePair<string, string>("*", "Headquarters Legend") };
            var document = OrganizationDocument.FromChart(root);
            string file = Path.Combine(output, "DisplayText.staffmap");
            using (var project = OrganizationFile.Create(file)) project.Save(document);
            window.ApplyPreferences(new StaffMap.Properties.Settings
                { ShowTitle = true, ShowLocation = true, ShowAwayDuration = true, ShowTelephone = true });
            window.Show();
            WaitForDirectoryDiscovery(window);
            var picker = new OrganizationImportDialog(new[] { group });
            ((TextBox)picker.FindName("oFilter")).Text = "HQ Group";
            Require(((ListBox)picker.FindName("oGroups")).Items.Count == 1 && group.NameText == "Org.HQ" &&
                group.Path == "LDAP://CN=Headquarters", "Shortening a directory group breaks filtering or its LDAP path.");
            picker.Close();
            Complete(window.OpenDocumentAsync(file));
            var canvas = (Canvas)window.FindName("oCanvas");
            var row = Descendants<OrgIndividual>(canvas).Single();
            var user = row.UserStructSource;
            user.SetPresence(15500, null, "8 min");
            Require(user.PresenceText == "Away (8 min)" && user.AwayDurationText == "Idle 8 min",
                "Presence rules skip the away readout when the provider supplies no activity label.");
            user.SetPresence(15500, "Headquarters away", "12 min");
            Require(((TextBlock)row.FindName("oLocation")).Text == "Office: Bldg. 12" &&
                row.TitleField?.Text == "HQ Engineer" &&
                ((TextBlock)row.FindName("oTelephone")).Visibility == Visibility.Collapsed &&
                Descendants<TextBlock>(canvas).Any(text => text.Text == "HQ Operations") &&
                Descendants<TextBlock>(canvas).Any(text => text.Text == "HQ Legend"),
                "The chart does not apply its ordered display rules or hides the wrong fields.");
            var choice = ((ComboBox)window.FindName("oFilterSite")).Items.Cast<KeyValuePair<string, string>>().Last();
            Require(user.NameText == "HQ Person" && user.CompanyText == "HQ Company" &&
                user.EmailText == "person@HQ.example" && user.Email == person.Email &&
                user.Telephone == person.Telephone && choice.Key == person.Site && choice.Value == "HQ Site" &&
                OrganizationCsv.Export(window.Document).Contains(person.Location) &&
                window.Document.People.Single().DisplayName == person.DisplayName,
                "Presentation rules alter contact actions, filter identity, the saved person or CSV exchange.");
            var csvPerson = MainWindow.CsvPreview(window.Document, DisplayNameRules.Load("displayTextRules"))
                .Single(change => change.Change == "Filled Position");
            Require(csvPerson.Item == "HQ Person" && csvPerson.Before == "HQ Operations" &&
                csvPerson.After.Contains("Bldg. 12") && !csvPerson.After.Contains(person.Telephone),
                "The CSV preview bypasses the display rules.");
            Require(user.PresenceText == "HQ away (12 min)", "The activity label bypasses the display rules.");
            DrainPresenceEvents();
            Render(Descendants<OrgLevelControl>(canvas).Single(), Path.Combine(output, "DisplayText.png"), 144);
            var layouts = (RibbonMenuButton)window.FindName("oMoreLayouts");
            foreach (string mode in new[] { "Outline", "PersonFocus" })
            {
                var layout = layouts.Items.OfType<RibbonMenuItem>().Single(item => (string)item.Tag == mode);
                layout.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, layout));
                foreach (bool show in new[] { false, true })
                {
                    ((RibbonCheckBox)window.FindName("oShowTitle")).IsChecked = show;
                    Layout((FrameworkElement)window.Content, 1180, 780);
                    var labels = Descendants<TextBlock>(canvas).Where(text => text.IsVisible).ToArray();
                    Require(labels.Count(text => text.Text == "HQ Engineer") == (show ? 1 : 0) &&
                        labels.Any(text => text.Text == "Idle 12 min"),
                        mode + " ignores the Job Title option or omits the formatted away time.");
                }
            }

            // Reject a misspelled field without invalidating the already displayed project.
            ((XmlElement)config.SelectSingleNode("/configuration/displayTextRules/replace[@field='Office']"))
                .SetAttribute("field", "Locaton");
            config.Save(configPath);
            bool rejected = false;
            try { window.Document.ToChart(); }
            catch (ConfigurationErrorsException error) { rejected = error.ToString().Contains("Locaton"); }
            Require(rejected && user.LocationText == "Bldg. 12",
                "An invalid display field is silently ignored or invalidates the active chart.");
        }
        finally
        {
            File.WriteAllBytes(configPath, original);
            ConfigurationManager.RefreshSection("displayTextRules");
            window.ApplyPreferences(saved);
            window.Close();
            SynchronizationContext.SetSynchronizationContext(context);
        }
    }

    private static void CheckNameRuleReload()
    {
        string path = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile;
        byte[] original = File.ReadAllBytes(path);
        var originalRules = DisplayNameRules.Load();
        var window = new MainWindow(false);
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));
        try
        {
            var document = new XmlDocument();
            document.Load(path);
            var replacement = (XmlElement)document.SelectSingleNode("/configuration/displayNameRules/replace");
            replacement.SetAttribute("enabled", "false");
            document.SelectSingleNode("/configuration/displayNameRules/annotation/description").InnerText =
                "Advisory Role";
            document.Save(path);
            Require(DisplayNameRules.Load().Apply("Jane [West]", attribute => new string[0]) == "Jane [West]",
                "Editing the adjacent configuration requires a restart.");
            Require(DisplayNameRules.Load().Legend.Single().Value == "Advisory Role",
                "Editing a legend description requires a restart.");

            int count = 0;
            var organization = Organization(1, 1, ref count);
            organization.NameRules = originalRules;
            WindowField("oActiveOrgLevel").SetValue(window, organization);
            Layout((FrameworkElement)window.Content, 1180, 780);
            ((RibbonToggleButton)window.FindName("oLayoutVerticalCondensed")).IsChecked = true;
            var canvas = (Canvas)window.FindName("oCanvas");
            object chart = canvas.Children[0];
            replacement.SetAttribute("enabled", "true");
            replacement.SetAttribute("pattern", "[");
            document.Save(path);
            Complete(window.ImportOrganizationsAsync(new[] { new OrgLevelConstruction.OrganizationGroup
            {
                Description = "Configuration Failure", Path = "Not A Directory Path"
            } }));
            var status = (TextBlock)window.FindName("oStatusText");
            Require(ReferenceEquals(chart, canvas.Children[0]) && status.Text.Contains(".config") &&
                Convert.ToString(status.ToolTip).Contains("pattern") &&
                organization.NameRules.Legend.Single().Value == "Advisor",
                "An invalid name rule loses the chart or hides its configuration error.");
            Require(((Ribbon)window.FindName("oRibbon")).IsEnabled,
                "A configuration error leaves refresh disabled.");
        }
        finally
        {
            File.WriteAllBytes(path, original);
            DisplayNameRules.Load();
            window.Close();
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }
}
