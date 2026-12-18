using System;
using System.Collections.Generic;
using System.Configuration;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;

namespace StaffMap
{
    public sealed class DisplayNameRules : IConfigurationSectionHandler
    {
        private sealed class Annotation
        {
            public string Attribute;
            public string Group;
            public Regex Pattern;
            public string Suffix;
            public string Description;
        }

        private Regex replacementPattern;
        private string replacement;
        private readonly List<Annotation> annotations = new List<Annotation>();
        private IReadOnlyDictionary<string, HashSet<string>> groupMembers;
        private readonly List<(string Field, Regex Pattern, string Replacement)> displayReplacements =
            new List<(string, Regex, string)>();
        private static readonly string[] AnnotationAttributes =
            { "enabled", "attribute", "pattern", "group", "suffix" };
        private static readonly string[] NameAttributes = { "enabled", "pattern", "replacement" };
        private static readonly string[] TextAttributes = { "enabled", "field", "pattern", "replacement" };
        internal static readonly string[] DisplayFields = { "*", "DisplayName", "Title", "Company", "Site",
            "Office", "Telephone", "Email", "Department", "Legend", "Presence" };

        internal bool HasDisplayReplacements => displayReplacements.Count != 0;
        internal string Definition { get; private set; }

        // Keep embedded line breaks in imported values and filter keys, but display each field on one line.
        internal static string SingleLine(string value) => value?.Replace("\r\n", " ").Replace('\r', ' ')
            .Replace('\n', ' ').Replace('\u2028', ' ').Replace('\u2029', ' ');

        internal IEnumerable<string> Attributes => annotations.Where(rule => rule.Attribute != null)
            .Select(rule => rule.Attribute)
            .Distinct(StringComparer.OrdinalIgnoreCase);

        internal IEnumerable<KeyValuePair<string, string>> Legend => annotations
            .Where(rule => !string.IsNullOrWhiteSpace(rule.Suffix) && !string.IsNullOrWhiteSpace(rule.Description))
            .Select(rule => new KeyValuePair<string, string>(rule.Suffix.Trim(), rule.Description)).Distinct();

        private const string TextSection = "displayTextRules";
        internal static DisplayNameRules LoadText() => Load(TextSection);

        internal static DisplayNameRules Load(string sectionName = "displayNameRules")
        {
            ConfigurationManager.RefreshSection(sectionName);
            return (DisplayNameRules)ConfigurationManager.GetSection(sectionName) ?? new DisplayNameRules();
        }

        internal DisplayNameRules WithGroupMembers(Func<string, HashSet<string>> readMembers)
        {
            // Reuse one membership set per configured group throughout a directory operation.
            var groups = annotations.Where(rule => rule.Group != null).Select(rule => rule.Group)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (groups.Length == 0) return this;
            var rules = (DisplayNameRules)MemberwiseClone();
            rules.groupMembers = groups.ToDictionary(group => group, readMembers, StringComparer.OrdinalIgnoreCase);
            return rules;
        }

        public object Create(object parent, object configContext, XmlNode section) => Parse(section);

        internal static DisplayNameRules Parse(XmlNode section, Action<XmlElement> inspect = null)
        {
            // Keep a stable rule set throughout an import or chart projection.
            var rules = new DisplayNameRules { Definition = section.OuterXml };
            bool hasReplacement = false;
            bool displayText = section.Name == TextSection;
            if (section.Attributes.Count != 0)
                throw new ConfigurationErrorsException(section.Name + " does not accept attributes.", section);
            foreach (XmlNode node in section.ChildNodes)
            {
                if (node.NodeType == XmlNodeType.Comment || node.NodeType == XmlNodeType.Whitespace) continue;
                if (!(node is XmlElement element) ||
                    (element.Name != "replace" && (displayText || element.Name != "annotation")))
                    throw new ConfigurationErrorsException("Unexpected element in " + section.Name + ".", node);
                inspect?.Invoke(element);
                var allowed = displayText ? TextAttributes : element.Name == "replace" ?
                    NameAttributes : AnnotationAttributes;
                foreach (XmlAttribute attribute in element.Attributes)
                    if (!allowed.Contains(attribute.Name))
                        throw new ConfigurationErrorsException("Unknown setting in " + section.Name + ": " +
                            attribute.Name, node);
                string description = ReadDescription(element);
                bool enabled = true;
                if (element.HasAttribute("enabled") && !bool.TryParse(element.GetAttribute("enabled"), out enabled))
                    throw new ConfigurationErrorsException("Rule enabled must be true or false.", node);
                if (displayText)
                {
                    string field = element.HasAttribute("field") ? element.GetAttribute("field") : "*";
                    if (!DisplayFields.Contains(field, StringComparer.OrdinalIgnoreCase))
                        throw new ConfigurationErrorsException("Unknown display text field: " + field, node);
                    if (enabled)
                        rules.displayReplacements.Add((field, ReadPattern(element), Required(element, "replacement")));
                    continue;
                }
                if (element.Name == "replace")
                {
                    if (hasReplacement)
                        throw new ConfigurationErrorsException("Only one replace element is allowed.", node);
                    hasReplacement = true;
                    if (!enabled) continue;
                    rules.replacementPattern = ReadPattern(element);
                    rules.replacement = Required(element, "replacement");
                    continue;
                }
                if (!enabled) continue;

                // Each annotation matches either one LDAP attribute or one group.
                bool groupRule = element.HasAttribute("group");
                string source = Required(element, groupRule ? "group" : "attribute");
                if (groupRule)
                {
                    if (element.HasAttribute("attribute") || element.HasAttribute("pattern"))
                        throw new ConfigurationErrorsException("Use group alone or attribute with pattern.", node);
                    source = source.Trim();
                    if (!source.StartsWith("CN=", StringComparison.OrdinalIgnoreCase) ||
                        OrgLevelConstruction.DirectoryDomain(source).Length == 0)
                        throw new ConfigurationErrorsException("Use the group's distinguished name for group.", node);
                }
                else if (!DirectoryAttributes.IsAttributeName(source))
                    throw new ConfigurationErrorsException("Use an LDAP attribute name for an annotation.", node);
                rules.annotations.Add(new Annotation
                {
                    Attribute = groupRule ? null : source, Group = groupRule ? source : null,
                    Pattern = groupRule ? null : ReadPattern(element),
                    Suffix = Required(element, "suffix"), Description = description
                });
            }
            return rules;
        }

        private static string ReadDescription(XmlElement element)
        {
            string description = null;
            foreach (XmlNode child in element.ChildNodes)
            {
                if (child.NodeType == XmlNodeType.Comment || child.NodeType == XmlNodeType.Whitespace) continue;
                if (element.Name == "replace")
                    throw new ConfigurationErrorsException(
                        "Replace rules cannot contain child elements or text.", child);
                if (!(child is XmlElement detail) || detail.Name != "description" || description != null ||
                    detail.HasAttributes || detail.ChildNodes.OfType<XmlElement>().Any())
                    throw new ConfigurationErrorsException(
                        "An annotation accepts only one plain-text description element.", child);
                description = Regex.Replace(detail.InnerText, @"\s+", " ").Trim();
            }
            return description;
        }

        internal static string Required(XmlElement element, string name)
        {
            if (!element.HasAttribute(name))
                throw new ConfigurationErrorsException(element.Name + " requires " + name + ".", element);
            return element.GetAttribute(name);
        }

        internal static Regex ReadPattern(XmlElement element, string attribute = "pattern")
        {
            try
            {
                return new Regex(Required(element, attribute), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                    TimeSpan.FromMilliseconds(100));
            }
            catch (ArgumentException exception)
            {
                throw new ConfigurationErrorsException("Invalid rule pattern: " + exception.Message, element);
            }
        }

        internal string Format(string field, string value)
        {
            if (!HasDisplayReplacements || string.IsNullOrEmpty(value)) return value;
            try
            {
                // Apply global and field-specific rules in their configured order to the display value only.
                string text = value;
                foreach (var rule in displayReplacements)
                    if (rule.Field == "*" || string.Equals(rule.Field, field, StringComparison.OrdinalIgnoreCase))
                        text = rule.Pattern.Replace(text, rule.Replacement);

                // Keep a visible name for each person and department even when a rule clears the entire label.
                if (text != value && string.IsNullOrWhiteSpace(text))
                    return field == "DisplayName" || field == "Department" ? value : "";
                return text;
            }
            catch (RegexMatchTimeoutException exception)
            {
                throw new ConfigurationErrorsException("A display text rule took too long for " + field +
                    ". Simplify this pattern: " + exception.Pattern, exception);
            }
        }

        internal string Apply(string displayName, Func<string, IEnumerable<string>> values,
            string distinguishedName = null)
        {
            try
            {
                string name = replacementPattern == null ? displayName :
                    replacementPattern.Replace(displayName, replacement).Trim();

                // A cleanup rule must not leave a person identified only by annotations.
                if (string.IsNullOrWhiteSpace(name)) name = displayName;
                foreach (var rule in annotations)
                {
                    bool matches = rule.Group == null ? values(rule.Attribute).Any(rule.Pattern.IsMatch) :
                        groupMembers != null && groupMembers[rule.Group].Contains(distinguishedName);
                    if (matches) name += rule.Suffix;
                }
                return name;
            }
            catch (RegexMatchTimeoutException exception)
            {
                throw new ConfigurationErrorsException("A name rule took too long. Simplify this pattern: " +
                    exception.Pattern, exception);
            }
        }
    }
}
