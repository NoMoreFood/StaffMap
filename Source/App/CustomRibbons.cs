using System;
using System.Collections.Generic;
using System.Configuration;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;

namespace StaffMap
{
    public sealed class CustomRibbons : IConfigurationSectionHandler
    {
        internal sealed class Field
        {
            internal string Key, Label, TabLabel, Display, Attribute;
            internal bool Filter, DefaultChecked;
            internal Func<UserStruct, string> Source;
            internal Regex Match;
            internal readonly List<(Regex Pattern, string Replacement)> Replacements =
                new List<(Regex, string)>();

            internal bool IsChecked(IReadOnlyDictionary<string, bool> choices) =>
                choices != null && choices.TryGetValue(Key, out bool value) ? value : DefaultChecked;

            internal string Transform(string value)
            {
                if (string.IsNullOrWhiteSpace(value) || Match != null && !Match.IsMatch(value)) return "";
                foreach (var rule in Replacements) value = rule.Pattern.Replace(value, rule.Replacement);
                return value.Trim();
            }

            internal string[] Project(UserStruct user)
            {
                // Transform each raw value independently so equivalent values share one badge and filter choice.
                try
                {
                    if (Source != null)
                    {
                        string value = Transform(Source(user));
                        return value.Length == 0 ? Array.Empty<string>() : new[] { value };
                    }
                    if (user.AdditionalAttributes == null ||
                        !user.AdditionalAttributes.TryGetValue(Attribute, out var values)) return Array.Empty<string>();
                    return values.Select(Transform).Where(value => value.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                }
                catch (RegexMatchTimeoutException error)
                {
                    throw new ConfigurationErrorsException(
                        $"The rule '{error.Pattern}' took too long for {Label}.", error);
                }
            }
        }

        private static readonly Dictionary<string, Func<UserStruct, string>> Sources =
            new Dictionary<string, Func<UserStruct, string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Name"] = user => user.Name, ["DisplayName"] = user => user.DisplayName,
            ["Title"] = user => user.Title, ["Company"] = user => user.Company,
            ["Site"] = user => user.Site, ["Office"] = user => user.Location,
            ["Telephone"] = user => user.Telephone, ["Email"] = user => user.Email,
            ["EmployeeNumber"] = user => user.EmployeeNumber,
            ["UserPrincipalName"] = user => user.UserPrincipalName, ["SipAddress"] = user => user.SipAddress
        };

        internal static IEnumerable<string> SourceNames => Sources.Keys;
        internal readonly List<Field> Fields = new List<Field>();
        internal string[] Attributes { get; private set; } = Array.Empty<string>();
        internal string Definition { get; private set; }

        internal static CustomRibbons Load()
        {
            const string sectionName = "customRibbons";
            ConfigurationManager.RefreshSection(sectionName);
            return (CustomRibbons)ConfigurationManager.GetSection(sectionName) ?? new CustomRibbons();
        }

        public object Create(object parent, object context, XmlNode section) => Parse(section);

        internal static CustomRibbons Parse(XmlNode section, Action<XmlElement> inspect = null)
        {
            // Only enabled definitions contribute directory requests, controls, or presentation rules.
            if (section.Attributes.Count > 0)
                throw new ConfigurationErrorsException("Unknown customRibbons setting.", section);
            var rules = new CustomRibbons { Definition = section.OuterXml };
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var ribbon in Children(section, "ribbon", "label", "group", "enabled"))
            {
                inspect?.Invoke(ribbon);
                if (!Flag(ribbon, "enabled")) continue;
                bool information = ribbon.HasAttribute("group");
                if (information && (!string.Equals(ribbon.GetAttribute("group"), "Information",
                    StringComparison.OrdinalIgnoreCase) || ribbon.HasAttribute("label")))
                    throw new ConfigurationErrorsException(
                        "Use group=\"Information\" for the Home tab or label for a custom tab.", ribbon);
                string tab = information ? null : Caption(ribbon, "label");
                foreach (var element in Children(ribbon, "field", "key", "label", "source", "attribute",
                    "display", "filter", "defaultChecked", "match", "enabled"))
                {
                    inspect?.Invoke(element);
                    if (!Flag(element, "enabled")) continue;
                    var field = new Field
                    {
                        Key = Caption(element, "key"), Label = Caption(element, "label"), TabLabel = tab,
                        Display = element.HasAttribute("display") ? element.GetAttribute("display") : "label",
                        Filter = Flag(element, "filter", !information), DefaultChecked = Flag(element, "defaultChecked")
                    };
                    if (!Regex.IsMatch(field.Key, @"\A[A-Za-z][A-Za-z0-9_-]*\z") || !keys.Add(field.Key))
                        throw new ConfigurationErrorsException(
                            "Use a unique field key starting with a letter.", element);
                    if (field.Display != "label" && field.Display != "badge" && field.Display != "none")
                        throw new ConfigurationErrorsException("Use label, badge or none for display.", element);
                    if (information && (field.Filter || field.Display == "none"))
                        throw new ConfigurationErrorsException(
                            "Information fields display a label or badge only.", element);
                    if (!field.Filter && field.Display == "none")
                        throw new ConfigurationErrorsException($"Enable a display or filter for {field.Key}.", element);

                    // Each field reads either one chart property or a directory attribute with multiple values.
                    bool hasSource = element.HasAttribute("source");
                    if (hasSource == element.HasAttribute("attribute"))
                        throw new ConfigurationErrorsException("Specify one chart source or LDAP attribute.", element);
                    if (hasSource)
                    {
                        if (!Sources.TryGetValue(element.GetAttribute("source"), out field.Source))
                            throw new ConfigurationErrorsException($"Unknown chart source for {field.Key}.", element);
                    }
                    else
                    {
                        field.Attribute = element.GetAttribute("attribute");
                        if (!DirectoryAttributes.IsAttributeName(field.Attribute))
                            throw new ConfigurationErrorsException(
                                $"Use an LDAP attribute name for {field.Key}.", element);
                    }
                    if (element.HasAttribute("match")) field.Match = DisplayNameRules.ReadPattern(element, "match");
                    foreach (var replace in Children(element, "replace", "pattern", "replacement", "enabled"))
                    {
                        inspect?.Invoke(replace);
                        if (!Flag(replace, "enabled")) continue;
                        if (replace.ChildNodes.Cast<XmlNode>().Any(node => node.NodeType != XmlNodeType.Comment &&
                            node.NodeType != XmlNodeType.Whitespace))
                            throw new ConfigurationErrorsException("A replace rule cannot have children.", replace);
                        field.Replacements.Add((DisplayNameRules.ReadPattern(replace),
                            DisplayNameRules.Required(replace, "replacement")));
                    }
                    rules.Fields.Add(field);
                }
            }
            rules.Attributes = rules.Fields.Select(field => field.Attribute).Where(name => name != null)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            return rules;
        }

        private static IEnumerable<XmlElement> Children(XmlNode parent, string tag, params string[] allowed)
        {
            foreach (XmlNode node in parent.ChildNodes)
            {
                if (node.NodeType == XmlNodeType.Comment || node.NodeType == XmlNodeType.Whitespace) continue;
                if (!(node is XmlElement element) || element.Name != tag)
                    throw new ConfigurationErrorsException("Expected " + tag + " in " + parent.Name + ".", node);
                foreach (XmlAttribute attribute in element.Attributes)
                    if (!allowed.Contains(attribute.Name))
                        throw new ConfigurationErrorsException($"Unknown {tag} setting: {attribute.Name}", element);
                yield return element;
            }
        }

        private static string Caption(XmlElement element, string name)
        {
            string value = DisplayNameRules.Required(element, name).Trim();
            if (value.Length == 0)
                throw new ConfigurationErrorsException($"Enter a {name} for {element.Name}.", element);
            return value;
        }

        private static bool Flag(XmlElement element, string name, bool defaultValue = true)
        {
            if (!element.HasAttribute(name)) return defaultValue;
            if (bool.TryParse(element.GetAttribute(name), out bool value)) return value;
            throw new ConfigurationErrorsException(name + " must be true or false.", element);
        }

        internal void Project(UserStruct user)
        {
            if (user.IsVacant) return;
            foreach (var field in Fields)
            {
                var values = field.Project(user);
                if (values.Length == 0) continue;
                if (user.CustomValues == null)
                    user.CustomValues = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
                user.CustomValues.Add(field.Key, values);
            }
            user.RibbonFields = Fields;
        }
    }
}
