using StaffMap;
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Controls.Ribbon;
using System.Windows.Threading;
using System.Xml;

internal static partial class StaffMapChecks
{
    private static void CheckDirectorySettings(string output)
    {
        string path = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile;
        byte[] original = File.ReadAllBytes(path);
        string folder = System.IO.Path.Combine(output, "DirectorySettings");
        Directory.CreateDirectory(folder);
        string copy = System.IO.Path.Combine(folder, "Copy.config");
        try
        {
            // Exercise the real editor against the check process's companion file, never the installation.
            var config = new DirectoryConfiguration(path);
            var editor = new DirectorySettingsDialog(config)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -2200, Top = -2000
            };
            var tree = (TreeView)editor.FindName("oTree");
            var form = (StackPanel)editor.FindName("oForm");
            string Message() => ((TextBlock)editor.FindName("oMessage")).Text;
            string Result() => ((TextBlock)editor.FindName("oResult")).Text;
            T Control<T>(string name) where T : Control =>
                Descendants<T>(form).Single(c => AutomationProperties.GetName(c) == name);
            void ClickControl(ButtonBase button) =>
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
            void Press(string label)
            {
                var actions = (WrapPanel)editor.FindName("oActions");
                ClickControl(actions.Children.OfType<Button>().Single(button => (string)button.Content == label));
                DrainPresenceEvents();
            }
            void Select(string pathToNode)
            {
                var node = config.Root.SelectSingleNode(pathToNode);
                TreeViewItem Item(XmlNode element)
                {
                    var parent = element.ParentNode == config.Root ? (ItemsControl)tree : Item(element.ParentNode);
                    if (parent is TreeViewItem folderItem) folderItem.IsExpanded = true;
                    return parent.Items.OfType<TreeViewItem>().Single(item => item.Tag == element);
                }
                Item(node).IsSelected = true;
                DrainPresenceEvents();
            }

            // Reject bad LDAP and regex edits without writing the file or dismissing the editor.
            Exception failure = null;
            editor.Loaded += (sender, args) => editor.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
            new Action(() =>
            {
                try
                {
                    var site = Control<TextBox>("Site");
                    site.Text = "Invalid Site";
                    Control<TextBox>("Find a Field").Text = "Company";
                    Require(!site.IsVisible, "The mapping filter leaves unrelated fields visible.");
                    Click(editor, "oSave");
                    Require(editor.IsVisible && site.IsVisible && Message().Contains("Site") &&
                        File.ReadAllBytes(path).SequenceEqual(original),
                        "An invalid mapping was saved or failed to identify the affected field. " + Message());
                    ClickControl(Control<Button>("Restore Site"));
                    Require(site.Text == "postalAddress", "The default site mapping could not be restored.");
                    site.Text = "l";
                    Control<TextBox>("EmployeeNumber").Text = "employeeNumber";
                    DrainPresenceEvents();
                    Render(editor, System.IO.Path.Combine(output, "Directory-Mappings.png"), 96);
                    Select("appSettings");
                    Control<TextBox>("Account Prefix").Text = "Team.";
                    Control<TextBox>("Title Keywords").Text = "Director;Team Lead";
                    Require(Result().Contains("excluded") && Result().EndsWith("Member"),
                        "Changing import settings did not refresh the sample.");
                    Select("displayNameRules");
                    Press("Add Annotation");
                    Control<ComboBox>("Match By").SelectedItem = "Direct Group Membership";
                    Control<TextBox>("Group DN").Text = "CN=First Aid,OU=Groups,DC=example,DC=com";
                    Control<TextBox>("Suffix").Text = " (FA)";
                    Control<TextBox>("Legend Description").Text = "First Aid & Safety";
                    Require(Result() == "Alex Morgan (FA)", "The direct membership sample is incorrect.");
                    var member = Descendants<CheckBox>((Panel)editor.FindName("oSamples")).Single();
                    member.IsChecked = false;
                    Require(Result() == "Alex Morgan", "The group preview ignored a membership change.");
                    Press("Move Up");
                    Select("displayTextRules");
                    Control<TextBox>("One Manager").Text = "Team Coordinator";
                    Control<TextBox>("Multiple Managers").Text = "Team Coordinators";
                    DrainPresenceEvents();
                    Render(editor, System.IO.Path.Combine(output, "Directory-ChartText.png"), 144);
                    Press("Add Rule");
                    Control<ComboBox>("Apply To").SelectedItem = "Department";
                    var pattern = Control<TextBox>("Pattern");
                    pattern.Text = "[";
                    Select("appSettings");
                    Click(editor, "oSave");
                    Require(editor.IsVisible && Message().Contains("Chart Text") &&
                        File.ReadAllBytes(path).SequenceEqual(original) && Control<TextBox>("Pattern").Text == "[",
                        "An invalid expression was saved or not located in the editor.");
                    Control<TextBox>("Pattern").Text = @"\ADepartment of ";
                    Control<TextBox>("Replacement").Text = "";

                    // Build a new tab, a saved field and an additional LDAP attribute with ordered replacements.
                    Select("customRibbons");
                    var fields = (Panel)editor.FindName("oRelated");
                    Descendants<CheckBox>(fields).First().IsChecked = true;
                    Select("customRibbons/ribbon[1]");
                    var enabled = Descendants<CheckBox>(form).Single();
                    Require(enabled.IsChecked == true, "The tab editor lost the selection from Custom Fields.");
                    enabled.IsChecked = false;
                    Select("customRibbons");
                    Require(Descendants<CheckBox>(fields).First().IsChecked == false,
                        "Disabling a tab did not update its configuration.");
                    Press("Add Tab");
                    Control<TextBox>("Tab Label").Text = "Locations";
                    Press("Add Field");
                    Control<TextBox>("Field Key").Text = "WorkSite";
                    Control<TextBox>("Label").Text = "Work Site";
                    Control<ComboBox>("Read From").SelectedItem = "Chart Field";
                    Control<ComboBox>("Chart Field").SelectedItem = "Site";
                    Require(Result() == "Work Site: Seattle", "The preview still shows a different chart field.");
                    var samples = (StackPanel)editor.FindName("oSamples");
                    Descendants<TextBox>(samples).Single().Text = "Portland";
                    Control<ComboBox>("Display").SelectedItem = "Badge";
                    Require(Result() == "Portland", "Changing display style discarded the user's sample.");
                    Control<ComboBox>("Read From").SelectedItem = "AD Attribute";
                    Require(Result() == "Portland", "Switching sources lost the user's sample.");
                    Control<ComboBox>("Read From").SelectedItem = "Chart Field";
                    Control<ComboBox>("Chart Field").SelectedItem = "Site";
                    Press("Add Replacement");
                    Control<TextBox>("Pattern").Text = @"\ASeattle\z";
                    Control<TextBox>("Replacement").Text = "SEA";
                    Require(Result() == "SEA", "The replacement preview ignored its parent field.");
                    Select("customRibbons/ribbon[last()]/field");
                    Require(Result() == "SEA", "The badge preview skipped its replacement. " + Result());
                    Press("Duplicate");
                    Control<ComboBox>("Read From").SelectedItem = "AD Attribute";
                    Control<TextBox>("LDAP Attribute").Text = "extensionAttribute1";
                    Control<TextBox>("Label").Text = "Cost Center";
                    Control<ComboBox>("Display").SelectedItem = "Filter Only";
                    Press("Move Up");
                    Press("Duplicate");
                    var location = Control<ComboBox>("Tab or Group");
                    location.SelectedIndex = 1;
                    Require(Control<ComboBox>("Display").SelectedItem.Equals("Label") &&
                        !Descendants<CheckBox>(form).Any(box => (string)box.Content == "Include Filter"),
                        "Moving a filter to Home left an unsupported display option.");
                    Press("Remove");
                    Select("customRibbons/ribbon[last()]/field[2]");
                    AppTheme.Apply("Dark", false, false);
                    editor.FontSize = 18;
                    editor.Width = editor.MinWidth;
                    editor.Height = editor.MinHeight;
                    DrainPresenceEvents();
                    Render(editor, System.IO.Path.Combine(output, "Directory-Field-Narrow.png"), 144);
                    var content = (FrameworkElement)editor.Content;
                    var actions = new[] { "oCheck", "oSave", "oExport" }.Select(editor.FindName).Cast<Button>();
                    foreach (var button in actions)
                    {
                        var edge = button.TranslatePoint(new Point(button.ActualWidth, button.ActualHeight), content);
                        Require(edge.X <= content.ActualWidth && edge.Y <= content.ActualHeight,
                            "The Attribute Map footer is clipped.");
                    }
                    editor.Apply(copy, false);
                    Require(Message().Contains("Copy saved") && File.ReadAllBytes(path).SequenceEqual(original),
                        "Saving a copy affected live settings. " + Message());
                    Click(editor, "oSave");
                    if (editor.IsVisible) throw new InvalidOperationException(Message());
                }
                catch (Exception error)
                {
                    failure = error;
                    editor.Close();
                }
            }));
            bool applied = editor.ShowDialog() == true;
            if (failure != null) throw failure;
            Require(applied && original.SequenceEqual(File.ReadAllBytes(path + ".bak")) &&
                File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(copy)),
                "The committed configuration, backup or exported copy does not match.");
            AppTheme.Apply("Light", false, false);
            var mappings = DirectoryAttributes.Load();
            Require(mappings.Site == "l" && mappings.EmployeeNumber == "employeeNumber" &&
                OrgLevelConstruction.ReadOrganizationGroupPrefix() == "Team." &&
                OrgLevelConstruction.LoadManagerTitleFilter()(new UserStruct { Title = "Studio Director" }) &&
                DisplayNameRules.Load().Legend.Last().Value == "First Aid & Safety" &&
                DisplayNameRules.LoadText().Format("Department", "Department of Design") == "Design",
                "Directory, name or display rules could not be reloaded after saving.");
            Require(mappings.Ribbons.Fields.Select(f => f.Key).SequenceEqual(new[] { "WorkSite2", "WorkSite" }) &&
                mappings.Ribbons.Attributes.Single() == "extensionAttribute1" &&
                mappings.Ribbons.Fields.First().Display == "none", "Duplicating or moving a field lost its settings.");

            // Reopen a project under its original configuration and redraw it with the saved settings in place.
            File.WriteAllBytes(path, original);
            WithWindow(window =>
            {
                window.Show();
                var department = new OrgLevelConstruction.OrgLevel { Description = "Department of Design" };
                var branch = new OrgLevelConstruction.OrgLevel { Description = "Product" };
                department.oSubs.Add(branch);
                var solo = new OrgLevelConstruction.OrgLevel { Description = "Research" };
                var shared = new OrgLevelConstruction.OrgLevel { Description = "Design" };
                branch.oSubs.AddRange(new[] { solo, shared });
                solo.oManagers.Add(User("Alex", "Northwind", "Seattle"));
                shared.oManagers.Add(User("Sam", "Northwind", "Seattle"));
                shared.oManagers.Add(User("Jo", "Northwind", "Seattle"));
                Complete(ImportFixture(window, OrganizationDocument.FromChart(department)));
                byte[] before = OrganizationFile.Serialize(window.Document);
                var ribbon = (Ribbon)window.FindName("oRibbon");
                var canvas = (Canvas)window.FindName("oCanvas");
                TextBlock Label(string team) => (TextBlock)Descendants<OrgLevelControl>(canvas)
                    .Single(card => card.Organization.Description == team).FindName("oManagerLabel");
                ((RibbonToggleButton)window.FindName("oLayoutOverview")).IsChecked = true;
                Require(Label("Research").Text == "Manager" && Label("Design").Text == "Managers",
                    "The default team labels do not reflect the number of managers.");
                Require(!ribbon.Items.OfType<RibbonTab>().Any(t => (string)t.Header == "Locations"),
                    "The initial chart contains the unsaved ribbon.");
                File.Copy(copy, path, true);
                Complete(window.ApplyDirectorySettingsAsync());
                Require(window.DocumentDirty && before.SequenceEqual(OrganizationFile.Serialize(window.Document)) &&
                    ribbon.Items.OfType<RibbonTab>().Any(t => (string)t.Header == "Locations") &&
                    Descendants<TextBlock>(canvas).Any(text => text.Text == "SEA"),
                    "Refreshing settings lost project edits or did not refresh the chart.");
                foreach (string layout in new[] { "oLayoutOverview", "oLayoutColumns" })
                {
                    ((RibbonToggleButton)window.FindName(layout)).IsChecked = true;
                    window.UpdateLayout();
                    Require(Label("Research").IsVisible && Label("Research").Text == "Team Coordinator" &&
                        Label("Design").IsVisible && Label("Design").Text == "Team Coordinators",
                        "The saved team labels were not applied to " + layout + ".");
                    CheckSingleLine(Label("Design"), canvas);
                }
                var undo = window.UndoEditAsync();
                Complete(undo);
                Require(undo.Result && window.Document.People.Count == 0,
                    "Settings replaced the project undo history.");
            });
            CheckConfigurationWrites(folder, original);
        }
        finally
        {
            File.WriteAllBytes(path, original);
            AppTheme.Apply("Light", false, false);
        }
    }

    private static void CheckConfigurationWrites(string folder, byte[] original)
    {
        string file = System.IO.Path.Combine(folder, "Install.config");
        string copy = System.IO.Path.Combine(folder, "Elsewhere.config");
        var xml = new XmlDocument { XmlResolver = null };
        using (var input = new MemoryStream(original)) xml.Load(input);
        var entry = xml.CreateElement("add");
        entry.SetAttribute("key", "OtherSetting");
        entry.SetAttribute("value", "R&D");
        xml.DocumentElement["appSettings"].AppendChild(entry);
        xml.Save(file);
        var session = new DirectoryConfiguration(file);
        session.Prefix.SetAttribute("value", "Team.");
        File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.ReadOnly);
        try
        {
            var editor = new DirectorySettingsDialog(session);
            Require(!((Button)editor.FindName("oSave")).IsEnabled && ((Button)editor.FindName("oExport")).IsEnabled,
                "The editor does not offer a copy for protected installations.");
            editor.Close();
            session.Save(copy);
            xml.Load(copy);
            Require(xml.SelectSingleNode("configuration/appSettings/add[@key='OtherSetting']/@value").Value == "R&D" &&
                xml.SelectSingleNode("/configuration/runtime/generatePublisherEvidence[@enabled='false']") != null &&
                xml.DocumentElement["startup"] != null && xml.OuterXml.Contains("<!--"),
                "Saving settings removed unrelated configuration data.");
            RequireThrows<UnauthorizedAccessException>(() => session.Save(), "A read-only file was replaced.");
        }
        finally { File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly); }

        // A second writer must be detected even when the name and length are unchanged.
        var other = new DirectoryConfiguration(file);
        other.Prefix.SetAttribute("value", "New.");
        other.Save();
        RequireThrows<IOException>(() => session.Save(), "A stale editor overwrote a newer configuration.");
        Require(new DirectoryConfiguration(file).Prefix.GetAttribute("value") == "New.",
            "The newer settings disappeared after a failed save.");
        string missing = System.IO.Path.Combine(folder, Guid.NewGuid().ToString("N") + ".config");
        var fresh = new DirectoryConfiguration(missing);
        try
        {
            fresh.Save();
            Require(new DirectoryConfiguration(missing).Root["customRibbons"]["ribbon"] != null,
                "A missing configuration did not recover the shipped defaults.");
        }
        finally { File.Delete(missing); }
    }
}
