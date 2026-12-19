using StaffMap;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Ribbon;
using System.Xml;

internal static partial class StaffMapChecks
{
    private static void CheckCustomRibbons(string output)
    {
        string path = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile;
        byte[] original = File.ReadAllBytes(path);
        var config = new XmlDocument();
        config.Load(path);
        var ribbon = config.DocumentElement["customRibbons"]["ribbon"];
        try
        {
            Require(CustomRibbons.Load().Fields.Count == 0 && DirectoryAttributes.Load().Ribbons.Attributes.Length == 0,
                "The disabled ribbon examples add controls or directory attributes.");
            ribbon.SetAttribute("enabled", "true");
            config.Save(path);
            var root = new OrgLevelConstruction.OrgLevel { Description = "Workplace Team", Path = "LDAP://Team" };
            var ada = User("Ada", "North", "East");
            ada.Location = "Headquarters - Building 12";
            ada.AdditionalAttributes = new Dictionary<string, string[]>
                { ["employeeType"] = new[] { "FTE", "Full Time", "Contractor" } };
            var ben = User("Ben", "North", "West");
            ben.Location = "Building 7";
            ben.AdditionalAttributes = new Dictionary<string, string[]> { ["employeeType"] = new[] { "Full Time" } };
            var cam = User("Cam", "South", "West");
            cam.Location = "Building 12";
            cam.AdditionalAttributes = new Dictionary<string, string[]> { ["employeeType"] = new[] { "Intern" } };
            root.oReports.AddRange(new[] { ada, ben, cam });
            var document = RoundTrip(OrganizationDocument.FromChart(root));
            var csv = OrganizationCsv.Parse(OrganizationCsv.Export(document));
            Require(csv.People[0].AttributeValues("EMPLOYEETYPE")
                .SequenceEqual(ada.AdditionalAttributes["employeeType"]) &&
                !OrganizationComparison.Compare(document, csv).Any(),
                "Project or CSV loses raw multi-value attributes.");
            csv.People[0].AdditionalAttributes["employeeType"] = Array.Empty<string>();
            Require(OrganizationComparison.Compare(document, csv).Single().Change == "employeeType",
                "Project comparison misses a custom attribute change.");

            WithWindow(window =>
            {
                window.Width = 1180;
                window.Show();
                Complete(ImportFixture(window, document));
                var content = (FrameworkElement)window.Content;
                var toolbar = (Ribbon)window.FindName("oRibbon");
                var canvas = (Canvas)window.FindName("oCanvas");
                RibbonTab Tab() => toolbar.Items.OfType<RibbonTab>().Single(tab => (string)tab.Header == "Workplace");
                RibbonGroup Group(string name) => Tab().Items.OfType<RibbonGroup>()
                    .Single(group => (string)group.Header == name);
                ComboBox Filter(string name) => Group(name).Items.OfType<StackPanel>().Single()
                    .Children.OfType<ComboBox>().Single();
                void Select(string name, string key)
                {
                    var picker = Filter(name);
                    picker.SelectedItem = picker.Items.Cast<KeyValuePair<string, string>>().Single(i => i.Key == key);
                }
                OrgIndividual[] Cards() => Descendants<OrgIndividual>(canvas).ToArray();
                Border[] Badges() => Cards().SelectMany(card => Descendants<Border>(card))
                    .Where(badge => (badge.ToolTip as string)?.StartsWith("Employment Type: ") == true).ToArray();

                // The shipped examples use ordered replacements, capture groups, matching and multi-value attributes.
                Tab().IsSelected = true;
                window.UpdateLayout();
                var toggle = Group("Employment Type").Items.OfType<RibbonCheckBox>().Single();
                CheckRibbonGlyph(toggle, true);
                CheckRibbonCaptions(Tab());
                var employmentFilter = Filter("Employment Type");
                Require(!employmentFilter.IsEditable && employmentFilter.Items.Cast<KeyValuePair<string, string>>()
                    .Select(i => i.Key)
                    .SequenceEqual(new[] { null, "", "Contractor", "Full Time" }) && Badges().Length == 3 &&
                    Cards().Count(card => Descendants<TextBlock>(card).Any(t => t.Text == "Building: Bldg. 12")) == 2,
                    "The ribbon or cards lose refined labels, distinct badges, or unspecified values.");
                foreach (var badge in Badges()) CheckSingleLine((TextBlock)badge.Child, badge);
                var search = (TextBox)window.FindName("oSearch");
                search.Text = "Full Time";
                Require(((TextBlock)window.FindName("oSearchStatus")).Text == "2 Matches",
                    "Search misses people with a refined custom value.");
                search.Clear();
                Render(content, Path.Combine(output, "Custom-Ribbon.png"), 144);

                // A reporting change keeps the active custom tab, its badges and unaffected people in place.
                var retainedTab = Tab();
                var adaRow = Cards().Single(row => row.UserStructSource.DisplayName == "Ada");
                var benRow = Cards().Single(row => row.UserStructSource.DisplayName == "Ben");
                var camRow = Cards().Single(row => row.UserStructSource.DisplayName == "Cam");
                var move = new MainWindow.ChartMove { Document = window.Document,
                    DepartmentId = document.RootDepartmentId, PositionId = benRow.UserStructSource.PositionId };
                Require(DropChartItem(window, move, adaRow) == DragDropEffects.Move && Tab() == retainedTab &&
                    retainedTab.IsSelected && canvas.IsAncestorOf(camRow) && Badges().Length == 3 &&
                    Cards().Single(row => row.UserStructSource.DisplayName == "Ben").UserStructSource.Manager ==
                        adaRow.UserStructSource, "A manager drop loses custom fields, the active tab or its people.");
                Select("Building", "Bldg. 12");
                Select("Employment Type", "Full Time");
                Require(Cards().Single().UserStructSource.DisplayName == "Ada",
                    "Custom filters do not intersect or match individual values.");
                Group("Employment Type").Items.OfType<RibbonCheckBox>().Single().IsChecked = false;
                Require(Cards().Length == 1 && Badges().Length == 0,
                    "Hiding a badge leaves it visible or clears its filter.");
                var preferences = new StaffMap.Properties.Settings();
                window.CapturePreferences(preferences);
                Require(preferences.HiddenCustomFields == "EmploymentType",
                    "The badge visibility preference was lost.");
                Group("Employment Type").Items.OfType<RibbonCheckBox>().Single().IsChecked = true;
                Complete(window.SaveViewAsync("Building Staff"));
                var saved = RoundTrip(window.Document).SavedViews.Single();
                Select("Employment Type", "");
                Require(Cards().Single().UserStructSource.DisplayName == "Cam",
                    "An unspecified filter fails to include a person excluded by the match pattern.");
                window.ApplyView(saved);
                Require(Cards().Single().UserStructSource.DisplayName == "Ada" &&
                    saved.AttributeFilters["Building"] == "Bldg. 12", "A saved view loses the custom filters.");

                // Removing configured fields also releases their saved filters when the chart opens again.
                ribbon.SetAttribute("enabled", "false");
                config.Save(path);
                string project = Path.Combine(output, "Custom-Ribbon.staffmap");
                File.WriteAllBytes(project, OrganizationFile.Serialize(window.Document));
                Complete(window.OpenDocumentAsync(project));
                window.ApplyView(saved);
                Require(toolbar.Items.OfType<RibbonTab>().All(tab => (string)tab.Header != "Workplace") &&
                    Cards().Length == 3 && Badges().Length == 0,
                    "A disabled ribbon leaves stale controls, card badges, or invisible filters.");
            });

            ribbon.SetAttribute("enabled", "true");
            var employment = (XmlElement)ribbon.SelectSingleNode("field[@key='EmploymentType']");
            employment["replace"].SetAttribute("replacement", "Employee");
            employment.SetAttribute("filter", "false");
            var domain = (XmlElement)ribbon.SelectSingleNode("field[@key='EmailDomain']");
            domain.SetAttribute("enabled", "true");
            config.Save(path);
            var chart = document.ToChart();
            Require(chart.oReports[0].FieldValues("EmploymentType").Contains("Employee") &&
                chart.Ribbons.Fields.Single(field => field.Key == "EmploymentType").Filter == false &&
                chart.oReports[0].FieldValues("EmailDomain").Single() == "example.test" &&
                chart.Ribbons.Fields.Single(field => field.Key == "EmailDomain").Display == "none" &&
                document.People[0].AttributeValues("employeeType")[0] == "FTE",
                "Reopening a chart loses new or edited rules, independent displays and filters, or raw data.");
            employment.SetAttribute("key", "building");
            config.Save(path);
            RequireThrows<ConfigurationErrorsException>(() => document.ToChart(),
                "A duplicate custom field key overwrites another filter.");

            ribbon.SetAttribute("enabled", "false");
            CheckConfiguredInformation(config, path, document, output);
        }
        finally
        {
            File.WriteAllBytes(path, original);
            ConfigurationManager.RefreshSection("customRibbons");
        }
    }

    private static void CheckConfiguredInformation(XmlDocument config, string path,
        OrganizationDocument document, string output)
    {
        var information = (XmlElement)config.DocumentElement["customRibbons"]
            .SelectSingleNode("ribbon[@group='Information']");
        information.SetAttribute("enabled", "true");
        config.Save(path);
        document.People.Single(person => person.DisplayName == "Ada").AdditionalAttributes["roomNumber"] =
            new[] { "201", "310" };
        string project = Path.Combine(output, "Configured-Information.staffmap");
        File.WriteAllBytes(project, OrganizationFile.Serialize(document));

        WithWindow(window =>
        {
            window.Width = 1500;
            window.Show();
            Complete(window.OpenDocumentAsync(project));
            var group = (RibbonGroup)window.FindName("oInformationGroup");
            var canvas = (Canvas)window.FindName("oCanvas");
            RibbonCheckBox Toggle(string label) =>
                group.Items.OfType<RibbonCheckBox>().Single(box => box.Label == label);
            string[] Labels(string label) => Descendants<OrgIndividual>(canvas).SelectMany(Descendants<TextBlock>)
                .Select(text => text.Text).Where(value => value.StartsWith(label + ": ")).ToArray();
            void Reopen()
            {
                Complete(window.NewDocumentAsync());
                Complete(window.OpenDocumentAsync(project));
            }

            // Check both configured defaults against rendered cards, including a multi-valued directory attribute.
            Require(Toggle("Company").IsChecked == true && Toggle("Room Number").IsChecked == false &&
                Labels("Company").Length == 3 && Labels("Room Number").Length == 0 &&
                DirectoryAttributes.Load().Ribbons.Attributes.SequenceEqual(new[] { "roomNumber" }),
                "Information defaults, chart labels or the directory attribute request do not match the config.");
            DrainPresenceEvents();
            window.UpdateLayout();
            var companyToggle = Toggle("Company");
            if (group.IsCollapsed)
            {
                group.IsDropDownOpen = true;
                DrainPresenceEvents();
            }
            CheckRibbonGlyph(companyToggle, true);
            Render(group, Path.Combine(output, "Configured-Information.png"), 144);
            group.IsDropDownOpen = false;

            // Configured checkboxes remain reachable in the narrow ribbon's popup at a larger text size.
            ((Ribbon)window.FindName("oRibbon")).FontSize = 18;
            window.Width = 760;
            window.UpdateLayout();
            group.IsDropDownOpen = group.IsCollapsed;
            DrainPresenceEvents();
            var roomToggle = Toggle("Room Number");
            Require(roomToggle.IsVisible && Descendants<TextBlock>(roomToggle)
                .Any(text => text.IsVisible && text.Text == roomToggle.Label), "The Room Number caption is hidden.");
            CheckRibbonCaption(group);
            companyToggle.IsChecked = false;
            roomToggle.IsChecked = true;
            group.IsDropDownOpen = false;
            Require(Labels("Company").Length == 0 &&
                Labels("Room Number").SequenceEqual(new[] { "Room Number: 201, 310" }),
                "Information toggles do not update person cards or suppress missing values.");

            // Restore preferences while a chart is open and carry both explicit choices across a reload.
            var saved = new StaffMap.Properties.Settings();
            window.CapturePreferences(saved);
            Toggle("Company").IsChecked = true;
            Toggle("Room Number").IsChecked = false;
            window.ApplyPreferences(saved);
            Reopen();
            Require(Toggle("Company").IsChecked == false && Toggle("Room Number").IsChecked == true &&
                Labels("Company").Length == 0 && Labels("Room Number").Length == 1,
                "Saved Information choices do not override both configured defaults after reopening.");

            // Reopening picks up the edited default for an untouched key and drops removed controls and values.
            var company = (XmlElement)information.SelectSingleNode("field[@key='Company']");
            company.SetAttribute("key", "Employer");
            company.SetAttribute("defaultChecked", "false");
            information.RemoveChild(information.SelectSingleNode("field[@key='RoomNumber']"));
            config.Save(path);
            Reopen();
            Require(Toggle("Company").IsChecked == false && !group.Items.OfType<RibbonCheckBox>()
                .Any(box => box.Label == "Room Number") && Labels("Room Number").Length == 0,
                "Reopening leaves a removed Information field or uses the wrong default for a new key.");
            company.RemoveAttribute("defaultChecked");
            config.Save(path);
            Reopen();
            Require(Toggle("Company").IsChecked == true && Labels("Company").Length == 3,
                "An untouched field ignores its updated default when the chart reopens.");
            company.SetAttribute("defaultChecked", "sometimes");
            config.Save(path);
            RequireThrows<ConfigurationErrorsException>(() => document.ToChart(),
                "An invalid Information checkbox default was silently accepted.");
        });
    }
}
