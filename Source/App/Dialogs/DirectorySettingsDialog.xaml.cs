using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml;

namespace StaffMap
{
    internal partial class DirectorySettingsDialog : Window
    {
        private readonly DirectoryConfiguration settings;
        private readonly Dictionary<XmlElement, TreeViewItem> items = new Dictionary<XmlElement, TreeViewItem>();
        private XmlElement current;
        private Func<string> preview;
        private readonly Dictionary<string, string> editedSamples = new Dictionary<string, string>();
        private Action updateSamples;
        private Action revealInvalidMapping;
        private bool rebuilding;
        private bool dirty;
        private const string ReadOnlyMessage = "The configuration is read-only. Use Save Copy to export your settings.";

        internal DirectorySettingsDialog(DirectoryConfiguration configuration)
        {
            settings = configuration;
            InitializeComponent();
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            oPath.Text = settings.FileName;
            oPath.ToolTip = oPath.Text;
            oSave.IsEnabled = settings.CanUpdate();
            Status(oSave.IsEnabled ? "Changes apply to everyone using this copy of Staff Map." : ReadOnlyMessage);
            BuildTree(settings.Root["adAttributeMappings"]);
        }

        private void Status(string text, bool error = false)
        {
            oMessage.Text = text;
            oMessage.SetResourceReference(ForegroundProperty, error ? "ChartBusyBrush" : "ChartSecondaryTextBrush");
        }

        private static bool Flag(XmlElement element, string name, bool fallback = true) =>
            bool.TryParse(element.GetAttribute(name), out bool result) ? result : fallback;

        private static string Caption(XmlElement element)
        {
            string Value(string name, string fallback) => string.IsNullOrWhiteSpace(element.GetAttribute(name)) ?
                fallback : element.GetAttribute(name);
            switch (element.Name)
            {
                case "appSettings": return "Directory Import";
                case "adAttributeMappings": return "Attribute Mappings";
                case "displayNameRules": return "Display Names";
                case "displayTextRules": return "Chart Text";
                case "customRibbons": return "Custom Fields";
                case "configuration": return "XML Preview";
                case "annotation": return element["description"]?.InnerText.Trim() is string text && text.Length > 0 ?
                    text : Value("attribute", Value("group", "Annotation"));
                case "ribbon": return element.HasAttribute("group") ? "Home · Information" : Value("label", "New Tab");
                case "field": return Value("label", Value("key", "New Field"));
                case "replace":
                    if (element.ParentNode.Name == "displayNameRules") return "Name Cleanup";
                    string field = element.GetAttribute("field");
                    string prefix = element.ParentNode.Name == "displayTextRules" ?
                        (field == "" || field == "*" ? "All Fields" : field) + " · " : "";
                    return prefix + Value("pattern", "Replacement");
                default: return element.Name;
            }
        }

        private static IEnumerable<XmlElement> Children(XmlElement element) =>
            element.ChildNodes.OfType<XmlElement>().Where(child => child.Name == "ribbon" ||
                child.Name == "field" || child.Name == "annotation" || child.Name == "replace");

        private void UpdateHeader(XmlElement element)
        {
            var item = items[element];
            bool off = !Flag(element, "enabled");
            string name = Caption(element);
            if (AutomationProperties.GetName(item) == name && item.Header is DockPanel old &&
                old.Children.Count == (off ? 2 : 1)) return;
            bool section = element == settings.Root || element.ParentNode == settings.Root;
            var header = new DockPanel { Margin = new Thickness(4, section ? 8 : 5, 6, section ? 8 : 5) };
            if (off)
            {
                var badge = new TextBlock { Text = "Off", Margin = new Thickness(6, 0, 0, 0) };
                badge.SetResourceReference(ForegroundProperty, "ChartSecondaryTextBrush");
                DockPanel.SetDock(badge, Dock.Right);
                header.Children.Add(badge);
            }
            var label = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = name, FontWeight = section ? FontWeights.SemiBold : FontWeights.Normal };
            header.Children.Add(label);
            item.Header = header;
            AutomationProperties.SetName(item, name);
        }

        private void BuildTree(XmlElement selected)
        {
            // Keep expansion and selection stable when a rule moves or a sibling is added.
            var expanded = new HashSet<XmlElement>(items.Where(pair => pair.Value.IsExpanded).Select(pair => pair.Key));
            bool initial = items.Count == 0;
            rebuilding = true;
            items.Clear();
            oTree.Items.Clear();
            void Add(ItemsControl parent, XmlElement node)
            {
                var item = new TreeViewItem
                {
                    Tag = node, Style = (Style)FindResource("OutlineTreeItem"),
                    IsExpanded = expanded.Contains(node) || initial && parent == oTree
                };
                parent.Items.Add(item);
                items.Add(node, item);
                UpdateHeader(node);
                if (node != settings.Root)
                    foreach (var child in Children(node)) Add(item, child);
            }
            foreach (string key in new[] { "appSettings", "adAttributeMappings", "displayNameRules",
                "displayTextRules", "customRibbons" })
                Add(oTree, settings.Root[key]);
            Add(oTree, settings.Root);
            rebuilding = false;
            SelectNode(selected);
        }

        private void SelectNode(XmlElement node)
        {
            for (var parent = node.ParentNode as XmlElement; parent != null && parent != settings.Root;
                parent = parent.ParentNode as XmlElement)
                items[parent].IsExpanded = true;
            items[node].IsSelected = true;
            // Scroll to the header itself after expanding its parents, even when the branch is taller than the tree.
            var header = (FrameworkElement)items[node].Header;
            Dispatcher.InvokeAsync(() => header.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (rebuilding || !(e.NewValue is TreeViewItem item)) return;
            if (current != item.Tag)
            {
                editedSamples.Clear();
                oScroll.ScrollToTop();
            }
            current = (XmlElement)item.Tag;
            ShowPage();
        }

        private void Changed()
        {
            if (!dirty) Title += " *";
            dirty = true;
            Status(oSave.IsEnabled ? "Unsaved changes. Validate the settings or save to apply them." : ReadOnlyMessage);
            UpdateHeader(current);
            updateSamples?.Invoke();
            RefreshPreview();
        }

        private void ShowPage()
        {
            oForm.Children.Clear();
            oActions.Children.Clear();
            oSamples.Children.Clear();
            oRelated.Children.Clear();
            revealInvalidMapping = null;
            updateSamples = null;
            preview = null;
            oPreview.Visibility = Visibility.Collapsed;
            oHeading.Text = Caption(current);
            oHelp.Text = "";
            switch (current.Name)
            {
                case "appSettings": ImportOptions(); break;
                case "adAttributeMappings": Mappings(); break;
                case "displayNameRules":
                    oHelp.Text = "Clean up imported names, then append markers in order. Import or review AD " +
                        "updates to change saved names. A fresh import builds the legend from descriptions.";
                    if (current["replace"] == null)
                        ActionButton("Add Cleanup", () => AddNode("replace"));
                    ActionButton("Add Annotation", () => AddNode("annotation"));
                    ListChildren("Rules");
                    break;
                case "displayTextRules":
                    oHelp.Text = "Customize team labels or shorten chart text. Rules run in order and leave " +
                        "saved data, contact addresses and CSV values intact.";
                    Heading("Team Labels");
                    Setting("One Manager", settings.ManagerLabel);
                    Setting("Multiple Managers", settings.ManagersLabel);
                    Hint("These labels appear in Overview and Rosters. Leave a field blank to hide its label.");
                    ActionButton("Add Rule", () => AddNode("replace"));
                    ListChildren("Replacements");
                    break;
                case "customRibbons":
                    oHelp.Text = "Add tabs with labels, badges and filters, or add checkboxes to Home → Information. " +
                        "Choose a tab below to edit its fields.";
                    ActionButton("Add Tab", () => AddNode("ribbon"));
                    ActionButton("Add Home Group", () => AddNode("ribbon", true));
                    ListChildren("Tabs and Groups");
                    break;
                case "ribbon": RibbonOptions(); break;
                case "field": FieldOptions(); break;
                case "annotation": AnnotationOptions(); break;
                case "replace": ReplacementOptions(); break;
                case "configuration":
                    oHelp.Text = "Review the complete file before saving. Select a section on the left to edit it.";
                    var xml = new TextBox
                    {
                        IsReadOnly = true, FontFamily = new FontFamily("Consolas"), Text = settings.Preview(),
                        VerticalContentAlignment = VerticalAlignment.Top, TextWrapping = TextWrapping.Wrap,
                        IsReadOnlyCaretVisible = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
                    };
                    AutomationProperties.SetName(xml, "Configuration XML");
                    oForm.Children.Add(xml);
                    break;
            }
            oHeading.ToolTip = oHeading.Text;
            if (current.ParentNode != settings.Root && current != settings.Root) RuleActions();
            RefreshPreview();
        }

        private void ActionButton(string label, Action action, bool enabled = true)
        {
            var button = new Button { Content = label, Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(0, 4, 6, 2), IsEnabled = enabled };
            button.Click += (sender, e) => action();
            oActions.Children.Add(button);
        }

        private void ListChildren(string title)
        {
            var children = Children(current).ToArray();
            oRelated.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 12, 0, 5) });
            if (children.Length == 0)
                oRelated.Children.Add(new TextBlock { Text = "Use Add above to create the first entry.",
                    Style = (Style)FindResource("Hint") });
            foreach (var child in children)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var toggle = new CheckBox
                {
                    IsChecked = Flag(child, "enabled"), VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0), ToolTip = "Enabled"
                };
                AutomationProperties.SetName(toggle, "Enable " + Caption(child));
                OnToggle(toggle, enabled =>
                {
                    child.SetAttribute("enabled", enabled ? "true" : "false");
                    UpdateHeader(child);
                    Changed();
                });
                row.Children.Add(toggle);
                var link = new Button
                {
                    Content = new TextBlock { Text = Caption(child), TextTrimming = TextTrimming.CharacterEllipsis },
                    HorizontalContentAlignment = HorizontalAlignment.Left
                };
                AutomationProperties.SetName(link, "Edit " + Caption(child));
                link.Click += (sender, e) => SelectNode(child);
                row.Children.Add(link);
                oRelated.Children.Add(row);
            }
        }

        private void RuleActions()
        {
            var node = current;
            var parent = (XmlElement)node.ParentNode;
            bool cleanup = parent.Name == "displayNameRules" && node.Name == "replace";
            if (!cleanup)
            {
                var siblings = Children(parent).Where(child => child.Name == node.Name).ToList();
                int index = siblings.IndexOf(node);
                void Move(bool up)
                {
                    if (up) parent.InsertBefore(node, siblings[index - 1]);
                    else parent.InsertAfter(node, siblings[index + 1]);
                    Changed();
                    BuildTree(node);
                }
                if (siblings.Count > 1)
                {
                    ActionButton("Move Up", () => Move(true), index > 0);
                    ActionButton("Move Down", () => Move(false), index + 1 < siblings.Count);
                }
                ActionButton("Duplicate", () =>
                {
                    var clone = (XmlElement)node.CloneNode(true);
                    parent.InsertAfter(clone, node);
                    foreach (XmlElement field in clone.SelectNodes("descendant-or-self::field"))
                        field.SetAttribute("key", UniqueKey(field.GetAttribute("key")));
                    if (clone.HasAttribute("label"))
                        clone.SetAttribute("label", clone.GetAttribute("label") + " Copy");
                    Changed();
                    BuildTree(clone);
                });
            }
            ActionButton("Remove", () =>
            {
                parent.RemoveChild(node);
                BuildTree(parent);
                Changed();
            });
        }

        private string UniqueKey(string key)
        {
            var keys = new HashSet<string>(settings.Root.SelectNodes("customRibbons/ribbon/field")
                .Cast<XmlElement>().Select(field => field.GetAttribute("key")), StringComparer.OrdinalIgnoreCase);
            int number = 2;
            string result = key;
            while (keys.Contains(result)) result = key + number++;
            return result;
        }

        private void AddNode(string name, bool home = false)
        {
            // Start new entries with working examples and distinct keys, ready to customize.
            var child = current.OwnerDocument.CreateElement(name);
            switch (name)
            {
                case "annotation":
                    child.SetAttribute("attribute", "employeeType");
                    child.SetAttribute("pattern", @"\AContractor\z");
                    child.SetAttribute("suffix", " (EXT)");
                    break;
                case "replace":
                    if (current.Name == "displayTextRules") child.SetAttribute("field", "Office");
                    bool cleanup = current.Name == "displayNameRules";
                    child.SetAttribute("pattern", cleanup ? @"\s*\[[^\]]*\]" : @"\bBuilding\b");
                    child.SetAttribute("replacement", cleanup ? "" : "Bldg.");
                    break;
                case "ribbon":
                    child.SetAttribute(home ? "group" : "label", home ? "Information" : "Organization");
                    break;
                case "field":
                    child.SetAttribute("key", UniqueKey("AdDepartment"));
                    child.SetAttribute("label", "Department");
                    child.SetAttribute("attribute", "department");
                    break;
            }
            if (current.Name == "displayNameRules" && name == "replace") current.PrependChild(child);
            else current.AppendChild(child);
            Changed();
            BuildTree(child);
        }

        private void Heading(string text)
        {
            oForm.Children.Add(new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 12, 0, 5) });
        }

        private void Hint(string text)
        {
            oForm.Children.Add(new TextBlock { Text = text, Style = (Style)FindResource("Hint"),
                Margin = new Thickness(0, 3, 0, 8) });
        }

        private void Row(string label, Control control, Panel container = null)
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var caption = new Label
            {
                Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
                Target = control, Width = 143, Padding = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(control, label);
            row.Children.Add(caption);
            row.Children.Add(control);
            (container ?? oForm).Children.Add(row);
        }

        private TextBox Input(string label, string value, Action<string> set = null, Panel container = null)
        {
            var box = new TextBox { Text = value, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden };
            Row(label, box, container);
            box.TextChanged += (sender, e) =>
            {
                if (set == null) RefreshPreview();
                else set(box.Text);
            };
            return box;
        }

        private TextBox SampleInput(string label, Func<string> suggest)
        {
            // Keep typed examples when the same rule switches between AD and chart sources.
            bool updating = false;
            var box = Input(label, editedSamples.TryGetValue(label, out string sample) ? sample : suggest(), text =>
            {
                if (updating) return;
                editedSamples[label] = text;
                RefreshPreview();
            }, oSamples);
            updateSamples += () =>
            {
                if (editedSamples.ContainsKey(label)) return;
                updating = true;
                box.Text = suggest();
                updating = false;
            };
            return box;
        }

        private void Attribute(string label, string name, bool optional = false)
        {
            var node = current;
            Input(label, node.GetAttribute(name), value =>
            {
                if (optional && value.Length == 0) node.RemoveAttribute(name);
                else node.SetAttribute(name, value);
                Changed();
            });
        }

        private ComboBox Choice(string label, IEnumerable<string> values, string selected, Action<string> set)
        {
            var choices = values.ToArray();
            var combo = new ComboBox
            {
                ItemsSource = choices, SelectedItem = choices.FirstOrDefault(value =>
                    string.Equals(value, selected, StringComparison.OrdinalIgnoreCase))
            };
            Row(label, combo);
            combo.SelectionChanged += (sender, e) =>
            {
                if (combo.SelectedItem is string value)
                {
                    set(value);
                    Changed();
                }
            };
            return combo;
        }

        private static void OnToggle(CheckBox box, Action<bool> update)
        {
            // Assistive technology can change the checked state without raising Click.
            box.Checked += StateChanged;
            box.Unchecked += StateChanged;
            void StateChanged(object sender, RoutedEventArgs e) => update(box.IsChecked == true);
        }

        private CheckBox Toggle(string label, string name, Panel container = null)
        {
            var node = current;
            var box = new CheckBox { Content = label, IsChecked = Flag(node, name),
                Margin = new Thickness(0, 5, 14, 5) };
            OnToggle(box, enabled =>
            {
                node.SetAttribute(name, enabled ? "true" : "false");
                Changed();
            });
            (container ?? oForm).Children.Add(box);
            return box;
        }

        private void Setting(string label, XmlElement entry)
        {
            Input(label, entry.GetAttribute("value"), value =>
            {
                entry.SetAttribute("value", value);
                Changed();
            });
        }

        private void ImportOptions()
        {
            oHelp.Text = "Choose which groups appear in Import From AD and which members appear as " +
                "container managers. These settings do not change reporting relationships.";
            Heading("Group Discovery");
            Setting("Account Prefix", settings.Prefix);
            Hint("Use a literal prefix such as Org. Leave it blank to list all groups with members in the forest.");
            Heading("Container Managers");
            Setting("Title Keywords", settings.Keywords);
            Hint("Separate phrases with semicolons. A match anywhere in a job title counts, ignoring case. " +
                "Leave this blank to match nobody.");
            var account = Input("Group Account", "Org.Engineering", container: oSamples);
            var job = Input("Job Title", "Engineering Manager", container: oSamples);
            preview = () =>
            {
                bool listed = account.Text.StartsWith(settings.Prefix.GetAttribute("value"),
                    StringComparison.OrdinalIgnoreCase);
                bool manager = OrgLevelConstruction.ManagerTitleFilter(settings.Keywords.GetAttribute("value"))(
                    new UserStruct { Title = job.Text });
                return (listed ? "Group matches" : "Group excluded") + "   ·   " +
                    (manager ? "Container Manager" : "Member");
            };
        }

        private void Mappings()
        {
            oHelp.Text = "Set the LDAP attribute for each built-in field. Select a default to restore it. " +
                "Import or review AD updates to collect new values. Use Custom Fields to add another attribute.";
            var search = Input("Find a Field", "");
            var inputs = new List<TextBox>();
            var node = current;
            var properties = new DirectoryAttributes().ElementInformation.Properties.Cast<PropertyInformation>();
            var advanced = new HashSet<string> { "DirectoryId", "DistinguishedName", "ObjectCategory",
                "ObjectClass", "Manager", "Members" };

            // Keep columns aligned even when long LDAP names or larger text need more space.
            Grid Columns(FrameworkElement label, FrameworkElement value, FrameworkElement reset)
            {
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(143) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.9, GridUnitType.Star) });
                Grid.SetColumn(value, 1);
                Grid.SetColumn(reset, 2);
                reset.Margin = new Thickness(8, 0, 0, 0);
                row.Children.Add(label);
                row.Children.Add(value);
                row.Children.Add(reset);
                return row;
            }
            TextBlock Header(string text) => new TextBlock { Text = text, Style = (Style)FindResource("Hint") };
            foreach (bool identity in new[] { false, true })
            {
                var section = new StackPanel();
                section.Children.Add(new TextBlock
                {
                    Text = identity ? "Identity and Relationships" : "People and Groups",
                    FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 12, 0, 5)
                });
                if (identity)
                    section.Children.Add(Header("Directory ID must be a stable 16-byte GUID. Manager, Members and " +
                        "Distinguished Name must contain distinguished names. These mappings affect directory links."));
                section.Children.Add(Columns(Header("Staff Map Field"), Header("LDAP Attribute"),
                    Header("Restore Default")));
                oForm.Children.Add(section);
                var rows = new List<(Grid Row, string Names, TextBox Box)>();
                var fields = properties.Where(p => advanced.Contains(p.Name) == identity).OrderBy(p => p.Name);
                foreach (var property in fields)
                {
                    string key = property.Name;
                    string title = Regex.Replace(key, "(?<=[a-z])(?=[A-Z])", " ")
                        .Replace("Sip ", "SIP ").Replace(" Id", " ID");
                    string standard = (string)property.DefaultValue;
                    var input = new TextBox { Text = node.HasAttribute(key) ? node.GetAttribute(key) : standard };
                    inputs.Add(input);
                    AutomationProperties.SetName(input, key);
                    var caption = new Label { Target = input, Padding = new Thickness(0, 0, 6, 0), ToolTip = key,
                        VerticalAlignment = VerticalAlignment.Center,
                        Content = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap } };
                    var reset = new Button
                    {
                        Content = new TextBlock { Text = standard, TextTrimming = TextTrimming.CharacterEllipsis },
                        ToolTip = standard, Padding = new Thickness(7, 3, 7, 3),
                        HorizontalContentAlignment = HorizontalAlignment.Left
                    };
                    AutomationProperties.SetName(reset, "Restore " + key);
                    void Highlight()
                    {
                        bool valid = DirectoryAttributes.IsAttributeName(input.Text);
                        input.SetResourceReference(BorderBrushProperty, valid ? "ChartBorderBrush" : "ChartBusyBrush");
                        input.ToolTip = valid ? input.Text : "Start with a letter. Use letters, digits or hyphens.";
                        reset.IsEnabled = input.Text != standard;
                    }
                    input.TextChanged += (sender, e) =>
                    {
                        node.SetAttribute(key, input.Text);
                        Highlight();
                        Changed();
                    };
                    reset.Click += (sender, e) => input.Text = standard;
                    Highlight();
                    var row = Columns(caption, input, reset);
                    section.Children.Add(row);
                    rows.Add((row, key + " " + standard, input));
                }

                // Search both sides without losing edits to filtered rows.
                search.TextChanged += (sender, e) =>
                {
                    string query = search.Text.Replace(" ", "");
                    bool any = false;
                    foreach (var row in rows)
                    {
                        bool found = (row.Names + " " + row.Box.Text)
                            .IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
                        row.Row.Visibility = found ? Visibility.Visible : Visibility.Collapsed;
                        any |= found;
                    }
                    section.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
                };
            }
            var noResults = Header("No fields match. Try a field name or LDAP attribute.");
            noResults.Visibility = Visibility.Collapsed;
            oForm.Children.Add(noResults);
            search.TextChanged += (sender, e) => noResults.Visibility =
                oForm.Children.OfType<StackPanel>().Any(panel => panel.Visibility == Visibility.Visible) ?
                    Visibility.Collapsed : Visibility.Visible;

            // A search can hide a bad mapping. Reveal the input and select its value for correction.
            revealInvalidMapping = () =>
            {
                var invalid = inputs.FirstOrDefault(input => !DirectoryAttributes.IsAttributeName(input.Text));
                if (invalid == null) return;
                search.Clear();
                invalid.Focus();
                invalid.SelectAll();
                invalid.BringIntoView();
            };
        }

        private static void UseHomeOptions(XmlElement field)
        {
            field.RemoveAttribute("filter");
            if (field.GetAttribute("display") == "none") field.RemoveAttribute("display");
        }

        private void RibbonOptions()
        {
            var node = current;
            bool home = node.HasAttribute("group");
            oHeading.Text = home ? "Home Information Group" : "Custom Tab";
            oHelp.Text = "Choose a field to edit its source, appearance and replacements. Items appear in order. " +
                "Turning off a tab or group skips all of its fields.";
            ActionButton("Add Field", () => AddNode("field"));
            Toggle("Enabled", "enabled");
            Choice("Location", new[] { "Custom Tab", "Home → Information" }, home ?
                "Home → Information" : "Custom Tab", value =>
            {
                if (value == "Custom Tab")
                {
                    node.RemoveAttribute("group");
                    node.SetAttribute("label", "Organization");
                }
                else
                {
                    node.RemoveAttribute("label");
                    node.SetAttribute("group", "Information");
                    foreach (var field in Children(node)) UseHomeOptions(field);
                }
                ShowPage();
            });
            if (!home) Attribute("Tab Label", "label");
            Hint("Home supports labels and badges only. Moving here removes filters and turns filter-only fields " +
                "into labels.");
            ListChildren("Fields");
        }

        private void FieldOptions()
        {
            var field = current;
            bool home = ((XmlElement)field.ParentNode).HasAttribute("group");
            bool directory = field.HasAttribute("attribute");
            oHeading.Text = "Custom Field";
            oHelp.Text = "Use a unique key starting with a letter. Keep it stable for saved views.";
            ActionButton("Add Replacement", () => AddNode("replace"));
            Toggle("Enabled", "enabled");
            if (!Flag((XmlElement)field.ParentNode, "enabled"))
                Hint("The parent tab or group is off. Enable it to use this field on the chart.");
            var tabs = Children(settings.Root["customRibbons"]).ToList();
            if (tabs.Count > 1)
            {
                string[] labels = tabs.Select((tab, index) => (index + 1) + ". " + Caption(tab)).ToArray();
                Choice("Tab or Group", labels, labels[tabs.IndexOf((XmlElement)field.ParentNode)], label =>
                {
                    var target = tabs[Array.IndexOf(labels, label)];
                    if (target.HasAttribute("group")) UseHomeOptions(field);
                    target.AppendChild(field);
                    BuildTree(field);
                }).ToolTip = "Moving to Home removes filtering and turns filter-only fields into labels.";
            }
            Attribute("Field Key", "key");
            Attribute("Label", "label");
            Choice("Read From", new[] { "AD Attribute", "Chart Field" }, directory ? "AD Attribute" :
                "Chart Field", value =>
            {
                field.RemoveAttribute(directory ? "attribute" : "source");
                if (value == "AD Attribute") field.SetAttribute("attribute", "department");
                else field.SetAttribute("source", "Office");
                ShowPage();
            });
            if (directory)
            {
                Attribute("LDAP Attribute", "attribute");
                Hint("Import or review AD updates to collect this attribute. Projects and CSV exports include " +
                    "the original values even when hidden.");
            }
            else
                Choice("Chart Field", CustomRibbons.SourceNames, field.GetAttribute("source"),
                    value => field.SetAttribute("source", value));

            // Keep the preview, focus and scroll position while switching presentation styles.
            string display = field.GetAttribute("display");
            var options = new WrapPanel { Visibility = display == "none" ? Visibility.Collapsed : Visibility.Visible };
            var filter = home ? null : Toggle("Include Filter", "filter", options);
            Toggle("Show by Default", "defaultChecked", options);
            string[] choices = home ? new[] { "Label", "Badge" } : new[] { "Label", "Badge", "Filter Only" };
            Choice("Display", choices, display == "none" ? "Filter Only" : display == "" ? "Label" : display, value =>
            {
                field.SetAttribute("display", value == "Filter Only" ? "none" : value.ToLowerInvariant());
                options.Visibility = value == "Filter Only" ? Visibility.Collapsed : Visibility.Visible;
                if (value == "Filter Only") filter.IsChecked = true;
            });
            oForm.Children.Add(options);
            Attribute("Match Pattern", "match", true);
            Hint("Optional .NET regex. Matching ignores case and runs before replacements.");

            // Run the selected field on an editable example even when its tab is disabled.
            var sample = SampleInput("Sample Value", () =>
                SampleValue(field.GetAttribute(directory ? "attribute" : "source")));
            preview = () =>
            {
                var section = field.OwnerDocument.CreateElement("customRibbons");
                var tab = (XmlElement)field.ParentNode.CloneNode(false);
                tab.SetAttribute("enabled", "true");
                var copy = (XmlElement)field.CloneNode(true);
                copy.SetAttribute("enabled", "true");
                section.AppendChild(tab).AppendChild(copy);
                var rule = CustomRibbons.Parse(section).Fields.Single();
                string value = rule.Transform(sample.Text);
                if (value.Length == 0) return "No matching value";
                if (rule.Display == "badge")
                {
                    oResultFrame.SetResourceReference(Border.BackgroundProperty, "ChartSelectedBrush");
                    oResultFrame.Padding = new Thickness(5, 1, 5, 1);
                    oResult.SetResourceReference(ForegroundProperty, "ChartSelectedTextBrush");
                    return value;
                }
                return rule.Display == "label" ? rule.Label + ": " + value : "Filter only   ·   " + value;
            };
            if (Children(field).Any()) ListChildren("Replacements");
        }

        private static string SampleValue(string source)
        {
            switch (source.ToUpperInvariant())
            {
                case "OFFICE":
                case "PHYSICALDELIVERYOFFICENAME": return "Headquarters - Building 12";
                case "MAIL":
                case "USERPRINCIPALNAME":
                case "EMAIL": return "alex@example.org";
                case "MSRTCSIP-PRIMARYUSERADDRESS":
                case "SIPADDRESS": return "sip:alex@example.org";
                case "PRESENCE": return "Available";
                case "LEGEND": return "Advisor";
                case "TELEPHONE":
                case "TELEPHONENUMBER": return "555-0100";
                case "EMPLOYEEID":
                case "EMPLOYEENUMBER": return "0042";
                case "L":
                case "SITE": return "Seattle";
                case "TITLE": return "Senior Advisor";
                case "NAME":
                case "DISPLAYNAME": return "Alex Morgan [West]";
                case "EMPLOYEETYPE": return "FTE";
                case "ROOMNUMBER": return "210";
                case "COMPANY": return "Northwind Studio";
                default: return "Design";
            }
        }

        private void ReplacementOptions()
        {
            var node = current;
            bool cleanup = node.ParentNode.Name == "displayNameRules";
            bool chart = node.ParentNode.Name == "displayTextRules";
            oHeading.Text = cleanup ? "Name Cleanup" : chart ? "Chart Text Rule" : "Field Replacement";
            oHelp.Text = (cleanup ? "Clean up imported names before adding annotations. " :
                "Replacements run in the order shown. ") + "Use a case-insensitive .NET regular expression. " +
                "Use $1 for the first capture or leave the replacement blank to remove a match.";
            Toggle("Enabled", "enabled");
            string field = node.GetAttribute("field");
            if (chart)
                Choice("Apply To", DisplayNameRules.DisplayFields.Select(name => name == "*" ? "All Fields" : name),
                    field == "" || field == "*" ? "All Fields" : field,
                    value => node.SetAttribute("field", value == "All Fields" ? "*" : value));
            Attribute("Pattern", "pattern");
            Attribute("Replacement", "replacement");
            Hint("Preview tests this rule by itself, including when disabled.");
            var sample = SampleInput("Sample Text", () =>
            {
                if (cleanup) return SampleValue("DisplayName");
                var parent = (XmlElement)node.ParentNode;
                string source = chart ? node.GetAttribute("field") :
                    parent.GetAttribute(parent.HasAttribute("attribute") ? "attribute" : "source");
                return SampleValue(source == "*" || source == "" ? "Office" : source);
            });
            preview = () =>
            {
                if (!cleanup && !chart)
                    return DisplayNameRules.ReadPattern(node).Replace(sample.Text, node.GetAttribute("replacement"));
                var rules = PreviewRule(node);
                return cleanup ? rules.Apply(sample.Text, key => Array.Empty<string>()) :
                    rules.Format(node.GetAttribute("field"), sample.Text);
            };
        }

        private void AnnotationOptions()
        {
            var node = current;
            bool group = node.HasAttribute("group");
            oHeading.Text = "Name Annotation";
            oHelp.Text = "Append a literal suffix once for each matching rule. Include a leading space if needed. " +
                "The description appears in the legend on import.";
            Toggle("Enabled", "enabled");
            Choice("Match By", new[] { "AD Attribute", "Direct Group Membership" },
                group ? "Direct Group Membership" : "AD Attribute", value =>
            {
                if (value == "AD Attribute")
                {
                    node.RemoveAttribute("group");
                    node.SetAttribute("attribute", "title");
                    node.SetAttribute("pattern", "Advisor");
                }
                else
                {
                    node.RemoveAttribute("attribute");
                    node.RemoveAttribute("pattern");
                    node.SetAttribute("group", "");
                }
                ShowPage();
            });
            if (group)
            {
                Attribute("Group DN", "group");
                Hint("Use a full distinguished name such as CN=First Aid,OU=Groups,DC=example,DC=com. " +
                    "The group must be readable during AD imports and updates.");
            }
            else
            {
                Attribute("LDAP Attribute", "attribute");
                Attribute("Match Pattern", "pattern");
                Hint("Match any value using a case-insensitive .NET regular expression.");
            }
            Attribute("Suffix", "suffix");
            Input("Legend Description", node["description"]?.InnerText ?? "", value =>
            {
                var description = node["description"];
                if (value.Length == 0)
                {
                    if (description != null) node.RemoveChild(description);
                }
                else
                {
                    if (description == null)
                        description = (XmlElement)node.AppendChild(node.OwnerDocument.CreateElement("description"));
                    description.InnerText = value;
                }
                Changed();
            });
            Hint("Preview tests this rule alone with sample data. It does not contact AD.");
            var name = SampleInput("Sample Name", () => "Alex Morgan");
            var sample = group ? null : SampleInput("Sample Value", () =>
            {
                string attribute = node.GetAttribute("attribute");
                return string.Equals(attribute, "employeeType", StringComparison.OrdinalIgnoreCase) ?
                    "Contractor" : SampleValue(attribute);
            });
            var member = new CheckBox { Content = "Direct Member", IsChecked = true,
                Margin = new Thickness(0, 5, 0, 5) };
            if (group)
            {
                oSamples.Children.Add(member);
                OnToggle(member, enabled => RefreshPreview());
            }
            preview = () =>
            {
                const string person = "CN=Sample,DC=example,DC=com";
                var rules = PreviewRule(node).WithGroupMembers(dn => member.IsChecked == true ?
                    new HashSet<string> { person } : new HashSet<string>());
                return rules.Apply(name.Text, key => new[] { sample?.Text ?? "" }, person);
            };
        }

        private static DisplayNameRules PreviewRule(XmlElement node)
        {
            var section = node.OwnerDocument.CreateElement(node.ParentNode.Name);
            var copy = (XmlElement)node.CloneNode(true);
            copy.SetAttribute("enabled", "true");
            section.AppendChild(copy);
            return DisplayNameRules.Parse(section);
        }

        private void RefreshPreview()
        {
            if (preview == null) return;
            oPreview.Visibility = Visibility.Visible;
            try
            {
                oResultFrame.ClearValue(Border.BackgroundProperty);
                oResultFrame.Padding = new Thickness(0);
                oResult.SetResourceReference(ForegroundProperty, "ChartAccentBrush");
                string value = preview();
                oResult.Text = string.IsNullOrWhiteSpace(value) ? "Empty result" : value;
            }
            catch (Exception error) when (error is ConfigurationErrorsException || error is RegexMatchTimeoutException)
            {
                oResult.Text = error is RegexMatchTimeoutException ? "Simplify this pattern." : error.Message;
                oResult.SetResourceReference(ForegroundProperty, "ChartBusyBrush");
            }
        }

        private void Validate_Click(object sender, RoutedEventArgs e) => Apply(null, true);

        private void Save_Click(object sender, RoutedEventArgs e) => Apply(null, false);

        private void SaveCopy_Click(object sender, RoutedEventArgs e)
        {
            var picker = new SaveFileDialog
            {
                FileName = Path.GetFileName(settings.FileName), Title = "Save Configuration Copy",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                DefaultExt = ".config", Filter = "Configuration Files (*.config)|*.config"
            };
            if (picker.ShowDialog(this) == true) Apply(picker.FileName, false);
        }

        internal void Apply(string copy, bool checkOnly)
        {
            try
            {
                if (checkOnly)
                {
                    settings.Validate();
                    Status("Settings are valid. AD availability and permissions are checked at import.");
                    return;
                }
                settings.Save(copy);
                if (copy == null) DialogResult = true;
                else Status("Copy saved to " + copy + ". The active configuration is unchanged.");
            }
            catch (Exception error)
            {
                if (settings.Checking != null)
                {
                    // Take the user to the failing rule even when a different page is open.
                    var node = settings.Checking;
                    if (items.ContainsKey(node)) SelectNode(node);
                    revealInvalidMapping?.Invoke();
                    while (node.ParentNode != settings.Root) node = (XmlElement)node.ParentNode;
                    Status(Caption(node) + " — " + error.Message, true);
                }
                else if (error is UnauthorizedAccessException)
                    Status("Access denied. Use Save Copy to choose a writable folder.", true);
                else Status("Could not save the configuration. " + error.Message, true);
            }
        }
    }
}
