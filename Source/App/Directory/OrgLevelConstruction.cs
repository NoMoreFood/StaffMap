using DrawTree;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.DirectoryServices;
using System.DirectoryServices.ActiveDirectory;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace StaffMap
{
    public static class OrgLevelConstruction
    {
        public sealed class OrgLevel
        {
            public string Description = "";
            internal string[] Notes = Array.Empty<string>();
            internal string DisplayCaption;
            internal string Caption => DisplayCaption ?? Description;
            public string Path = "";
            public Guid DirectoryId;
            internal Guid DocumentId;
            internal bool IsVirtualRoot;
            public bool IsCollapsed;
            public int DepthBelow;
            internal int TeamCount => oSubs.SelectMany(department => department.oSubs).Distinct().Count();
            internal DisplayNameRules NameRules;
            internal DisplayNameRules TextRules;
            internal CustomRibbons Ribbons;
            internal IReadOnlyList<KeyValuePair<string, string>> Legend = Array.Empty<KeyValuePair<string, string>>();
            internal IReadOnlyList<KeyValuePair<string, string>> DisplayLegend;
            public readonly List<UserStruct> oManagers = new List<UserStruct>();
            public readonly List<UserStruct> oReports = new List<UserStruct>();
            internal IEnumerable<UserStruct> Positions => oManagers.Count == 0 ? oReports :
                oReports.Count == 0 ? oManagers : oManagers.Concat(oReports);
            public readonly List<OrgLevel> oSubs = new List<OrgLevel>();
        }

        public sealed class OrganizationGroup
        {
            public string Name { get; set; }
            public string Description { get; set; }
            public string Path { get; set; }
            private string nameText, descriptionText;
            [System.Web.Script.Serialization.ScriptIgnore]
            public string NameText => nameText ?? Name;
            [System.Web.Script.Serialization.ScriptIgnore]
            public string DescriptionText => descriptionText ?? Description;

            internal void FormatForDisplay(DisplayNameRules rules)
            {
                nameText = rules.Format("Department", Name);
                descriptionText = rules.Format("Department", Description);
            }
        }

        internal static readonly TimeSpan DirectoryTimeout = TimeSpan.FromSeconds(30);
        private const double NodeMarginX = 24;
        private const double NodeMarginY = 40;

        internal static string RetrieveValue(ResultPropertyCollection properties, string key)
        {
            var values = properties[key];
            return values.Count == 0 ? "" : values[0].ToString();
        }

        private static string ReadDistinguishedName(SearchResult result, DirectoryAttributes attributes)
        {
            string name = RetrieveValue(result.Properties, attributes.DistinguishedName);
            if (string.IsNullOrWhiteSpace(name))
                throw new InvalidOperationException($"Missing directory path in '{attributes.DistinguishedName}'.");
            return name;
        }

        private static Guid ReadDirectoryId(object value, DirectoryAttributes attributes)
        {
            if (value is byte[] bytes && bytes.Length == 16) return new Guid(bytes);
            throw new InvalidOperationException($"'{attributes.DirectoryId}' must contain a 16-byte directory GUID.");
        }

        internal static string LdapPath(string name) =>
            DirectorySources.LdapPrefix + name.Replace("/", "\\/");

        internal static string DirectoryDomain(string name) =>
            Regex.Match(name ?? "", "(?<=,)DC=[^,]+(,DC=[^,]+)*$", RegexOptions.IgnoreCase).Value;

        internal static string BindingPath(Guid id, string path, DirectoryAttributes attributes,
            bool allowMissing = false)
        {
            if (id == Guid.Empty)
                return path.StartsWith(DirectorySources.LdapPrefix, StringComparison.OrdinalIgnoreCase) ?
                    path : LdapPath(path);

            // ADSI recognizes the dashed string as a GUID with its standard byte order.
            if (string.Equals(attributes.DirectoryId, DirectoryAttributes.ObjectGuidAttribute,
                StringComparison.OrdinalIgnoreCase))
                return DirectorySources.LdapPrefix + "<GUID=" + id.ToString("D") + ">";

            // ADSI GUID binding uses objectGUID. Resolve alternate IDs in the source domain to follow renamed entries.
            string domain = DirectoryDomain(path);
            using (var root = domain.Length == 0 ? null : new DirectoryEntry(DirectorySources.LdapPrefix + domain))
            using (var searcher = new DirectorySearcher(root))
            {
                string value = "\\" + BitConverter.ToString(id.ToByteArray()).Replace("-", "\\");
                searcher.Filter = $"({attributes.DirectoryId}={value})";
                searcher.SizeLimit = 2;
                searcher.ClientTimeout = DirectoryTimeout;
                searcher.PropertiesToLoad.Add(attributes.DistinguishedName);
                using (var matches = searcher.FindAll())
                {
                    if (allowMissing && matches.Count == 0) return null;
                    if (matches.Count != 1)
                        throw new InvalidOperationException(
                            $"Expected one directory entry with '{attributes.DirectoryId}' equal to {id}.");
                    return LdapPath(ReadDistinguishedName(matches[0], attributes));
                }
            }
        }

        internal static string EscapeDirectoryFilter(string value)
        {
            return value.Replace("\\", "\\5c").Replace("*", "\\2a").Replace("(", "\\28")
                .Replace(")", "\\29").Replace("\0", "\\00");
        }

        internal static string DescribeDirectoryError(Exception exception)
        {
            // ADSI reports most failures as bare COM codes; name the cause and the action that resolves it.
            if (exception is ActiveDirectoryOperationException || exception is ActiveDirectoryObjectNotFoundException)
                return "This computer or account is not connected to an Active Directory domain. " +
                    "Sign in with a domain account on the organization's network, then try again.";
            switch (unchecked((uint)exception.HResult))
            {
                case 0x8007054B: case 0x8007203A: case 0x8007200E: case 0x8007200F: case 0x800706BA:
                    return "A domain controller could not be reached. Check the network or VPN connection, " +
                        "then try again.";
                case 0x80072030: case 0x80072032:
                    return "It no longer exists in Active Directory, or it was moved or renamed.";
                case 0x80070005: case 0x80072098:
                    return "Your account does not have permission to read it.";
                case 0x8007052E: case 0x80072020:
                    return "Active Directory rejected the sign-in. Sign in to Windows with a domain account, " +
                        "then try again.";
                case 0x80072022: case 0x80072023: case 0x800705B4:
                    return "Active Directory took too long to answer. Try again, or import fewer groups at once.";
            }
            return exception.Message;
        }

        internal static KeyValuePair<string, string>[] FindUsers(string query, bool email)
        {
            query = (query ?? "").Trim();
            if (query.Length == 0) throw new ArgumentException("Enter a name or email address first.");
            if (email && UserStruct.ValidateAddress(query).Length == 0)
                throw new ArgumentException("Enter a valid email address first.");
            const int maximumMatches = 50;
            var attributes = DirectoryAttributes.Load();
            var textRules = DisplayNameRules.LoadText();
            string value = EscapeDirectoryFilter(query);
            var users = new List<KeyValuePair<string, string>>();
            using (var forest = Forest.GetCurrentForest())
            using (var catalog = forest.FindGlobalCatalog())
            using (var root = new DirectoryEntry("GC://" + catalog.Name))
            using (var searcher = new DirectorySearcher(root))
            {
                // Resolve addresses exactly; name searches allow partial names without accepting filter syntax.
                string names = email ? "" : $"({attributes.DisplayName}=*{value}*)({attributes.Name}=*{value}*)" +
                    $"({attributes.AccountName}={value}*)";
                searcher.Filter = $"(&{attributes.UserFilter}(|{names}({attributes.Email}={value})" +
                    $"({attributes.UserPrincipalName}={value})))";
                searcher.ReferralChasing = ReferralChasingOption.None;
                searcher.SizeLimit = maximumMatches + 1;
                searcher.ClientTimeout = DirectoryTimeout;
                searcher.PropertiesToLoad.AddRange(new[] { attributes.DisplayName, attributes.Name, attributes.Email,
                    attributes.UserPrincipalName, attributes.DistinguishedName }
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
                using (SearchResultCollection results = searcher.FindAll())
                {
                    foreach (SearchResult result in results)
                    {
                        if (users.Count == maximumMatches)
                            throw new InvalidOperationException("Too many matching users. Enter a more specific name.");
                        string path = ReadDistinguishedName(result, attributes);
                        string name = RetrieveValue(result.Properties, attributes.DisplayName);
                        if (string.IsNullOrWhiteSpace(name)) name = RetrieveValue(result.Properties, attributes.Name);
                        string address = RetrieveValue(result.Properties, attributes.UserPrincipalName);
                        if (string.IsNullOrWhiteSpace(address))
                            address = RetrieveValue(result.Properties, attributes.Email);
                        users.Add(new KeyValuePair<string, string>(LdapPath(path),
                            textRules.Format("DisplayName", name) + " — " +
                            (string.IsNullOrWhiteSpace(address) ? path : textRules.Format("Email", address))));
                    }
                }
            }
            return users.OrderBy(item => item.Value, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }

        internal static UserStruct ReadDirectoryUser(string path) =>
            ReadDirectoryUser(path, DirectoryAttributes.Load());

        internal static UserStruct ReadDirectoryUser(string path, DirectoryAttributes attributes) =>
            FindDirectoryPerson(path, attributes, LoadDirectoryNameRules(attributes), attributes.UserFilter) ??
                throw new InvalidOperationException("The user is no longer available. Search again.");

        internal static UserStruct FindDirectoryPerson(string path, DirectoryAttributes attributes,
            DisplayNameRules rules, string filter)
        {
            // Read the full record from its domain, including attributes absent from the Global Catalog.
            using (var entry = new DirectoryEntry(path))
            using (var searcher = new DirectorySearcher(entry))
            {
                searcher.Filter = filter;
                searcher.SearchScope = SearchScope.Base;
                searcher.ClientTimeout = DirectoryTimeout;
                LoadUserProperties(searcher, attributes, rules);
                var result = searcher.FindOne();
                return result == null ? null : ReadUser(result, attributes, rules);
            }
        }

        internal static string ReadOrganizationGroupPrefix()
        {
            ConfigurationManager.RefreshSection("appSettings");
            return ConfigurationManager.AppSettings["OrganizationGroupPrefix"] ??
                throw new ConfigurationErrorsException("OrganizationGroupPrefix is missing from the configuration.");
        }

        public static List<OrganizationGroup> FindOrganizations() =>
            FindOrganizations(ReadOrganizationGroupPrefix(), DirectoryAttributes.Load());

        internal static List<OrganizationGroup> FindOrganizations(string prefix, DirectoryAttributes attributes)
        {
            // Treat the configured prefix literally, including LDAP filter metacharacters.
            prefix = EscapeDirectoryFilter(prefix);
            string filter = $"(&{attributes.CategoryFilter("group")}({attributes.AccountName}={prefix}*)" +
                $"({attributes.Members}=*))";
            var properties = new[]
            {
                attributes.AccountName, attributes.GroupDescription, attributes.DistinguishedName
            }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var groups = new List<OrganizationGroup>();

            // Check membership in each group's domain because the Global Catalog can omit it.
            using (var forest = Forest.GetCurrentForest())
            foreach (Domain domain in forest.Domains)
            using (domain)
            using (var root = domain.GetDirectoryEntry())
            using (var searcher = new DirectorySearcher(root, filter, properties, SearchScope.Subtree))
            {
                searcher.ReferralChasing = ReferralChasingOption.None;
                searcher.PageSize = 500;
                searcher.ClientTimeout = DirectoryTimeout;
                using (SearchResultCollection results = searcher.FindAll())
                {
                    foreach (SearchResult result in results)
                    {
                        string name = RetrieveValue(result.Properties, attributes.AccountName);
                        string description = RetrieveValue(result.Properties, attributes.GroupDescription);
                        groups.Add(new OrganizationGroup
                        {
                            Name = name,
                            Description = string.IsNullOrWhiteSpace(description) ? name : description,
                            Path = LdapPath(ReadDistinguishedName(result, attributes))
                        });
                    }
                }
            }
            return groups.OrderBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public static OrgLevel CreateOrgLevelFromGroup(string path) =>
            CreateOrgLevelsFromGroups(new[] { path }).oSubs.SingleOrDefault();

        internal static OrgLevel LoadOrganization(string path, Func<string, OrgLevel> readGroup)
        {
            return LoadOrganizations(new[] { path }, readGroup).oSubs.SingleOrDefault();
        }

        internal static OrgLevel CreateOrgLevelsFromGroups(IEnumerable<string> paths, Action<int> progress = null) =>
            CreateOrgLevelsFromGroups(paths, DirectoryAttributes.Load(), progress);

        internal static OrgLevel CreateOrgLevelsFromGroups(IEnumerable<string> paths, DirectoryAttributes attributes,
            Action<int> progress = null, Func<OrgLevel, string> knownGroupName = null)
        {
            var rules = LoadDirectoryNameRules(attributes);
            var isManager = LoadManagerTitleFilter();
            var root = LoadOrganizations(paths, path =>
                ReadGroup(path, rules, attributes, isManager: isManager), progress, knownGroupName);
            root.NameRules = rules;
            return root;
        }

        internal static DisplayNameRules LoadDirectoryNameRules(DirectoryAttributes attributes) =>
            DisplayNameRules.Load().WithGroupMembers(group => ReadAnnotationGroupMembers(group, attributes));

        private static HashSet<string> ReadAnnotationGroupMembers(string group, DirectoryAttributes attributes)
        {
            try
            {
                // Read direct member DNs from the group's own domain, including large membership ranges.
                using (var entry = new DirectoryEntry(LdapPath(group)))
                using (var searcher = new DirectorySearcher(entry, attributes.CategoryFilter("group"),
                    new[] { attributes.Members }, SearchScope.Base))
                {
                    searcher.ClientTimeout = DirectoryTimeout;
                    var result = searcher.FindOne() ?? throw new ConfigurationErrorsException(
                        $"The annotation group '{group}' was not found in Active Directory.");
                    return new HashSet<string>(AttributeValues(result, attributes.Members),
                        StringComparer.OrdinalIgnoreCase);
                }
            }
            catch (COMException error)
            {
                throw new InvalidOperationException($"Could not read annotation group '{group}'. " +
                    DescribeDirectoryError(error), error);
            }
        }

        internal static OrgLevel LoadOrganizations(IEnumerable<string> paths, Func<string, OrgLevel> readGroup,
            Action<int> progress = null, Func<OrgLevel, string> knownGroupName = null)
        {
            // Each worker owns its directory objects. Schedule each shared group only once.
            var options = new ParallelOptions { MaxDegreeOfParallelism = 4 };
            var groups = new Dictionary<string, OrgLevel>(StringComparer.OrdinalIgnoreCase);
            var parents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var roots = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var pending = roots;
            // The combined root is at depth zero. Stop before querying a batch we cannot display.
            for (int depth = 1; pending.Length > 0; depth++)
            {
                if (depth > OrganizationDocument.MaximumDepth) throw ExcessiveNesting(pending[0]);
                var loaded = new OrgLevel[pending.Length];
                try
                {
                    Parallel.For(0, pending.Length, options, index =>
                    {
                        try { loaded[index] = readGroup(pending[index]); }
                        catch (Exception exception) when (!(exception is ConfigurationErrorsException))
                        {
                            // Name the group and the nesting that led to it so the membership can be corrected.
                            string path = pending[index];
                            throw new InvalidOperationException(
                                "The group " + DirectorySources.StripLdapPrefix(path) +
                                (parents.TryGetValue(path, out string parent) ? " (nested in " + parent + ")" : "") +
                                " could not be read. " + DescribeDirectoryError(exception), exception);
                        }
                    });
                }
                catch (AggregateException exception)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(
                        exception.Flatten().InnerExceptions[0]).Throw();
                    throw;
                }
                for (int index = 0; index < pending.Length; index++) groups.Add(pending[index], loaded[index]);
                progress?.Invoke(groups.Count);
                foreach (var group in loaded)
                    foreach (var child in group.oSubs)
                    {
                        if (!parents.ContainsKey(child.Path)) parents.Add(child.Path, group.Description);
                        // A single-group refresh needs only the identity of an already charted subgroup.
                        if (!groups.ContainsKey(child.Path) && knownGroupName?.Invoke(child) is string caption)
                        {
                            child.Description = caption;
                            groups.Add(child.Path, child);
                        }
                    }
                pending = loaded.SelectMany(group => group.oSubs).Select(child => child.Path)
                    .Where(child => !groups.ContainsKey(child)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }

            // Link the completed graph before validating cycles and computing layout depths.
            foreach (var group in groups.Values)
            {
                for (int index = 0; index < group.oSubs.Count; index++)
                    group.oSubs[index] = groups[group.oSubs[index].Path];
                group.oSubs.Sort((first, second) =>
                    StringComparer.CurrentCultureIgnoreCase.Compare(first.Description, second.Description));
            }
            var combined = new OrgLevel { Description = OrganizationDocument.CombinedName, IsVirtualRoot = true };
            combined.oSubs.AddRange(roots.Select(path => groups[path]));
            PruneEmptyGroups(combined, group => knownGroupName?.Invoke(group) != null);
            return combined;
        }

        private static InvalidOperationException ExcessiveNesting(string group) => new InvalidOperationException(
            $"The branch containing '{group}' exceeds the limit of {OrganizationDocument.MaximumDepth} nested levels.");

        internal static void PruneEmptyGroups(OrgLevel root, Predicate<OrgLevel> keepEmpty)
        {
            var ancestors = new List<OrgLevel>();
            var completed = new HashSet<OrgLevel>();
            void Visit(OrgLevel level)
            {
                // The same subtree can fit on the first path and exceed the limit on a later, longer one.
                bool visited = completed.Contains(level);
                if (ancestors.Count + (visited ? level.DepthBelow : 0) > OrganizationDocument.MaximumDepth)
                    throw ExcessiveNesting(level.Description);
                if (visited) return;
                int repeated = ancestors.IndexOf(level);
                if (repeated >= 0)
                    throw new InvalidOperationException("These groups are members of each other: " + string.Join(" › ",
                        ancestors.Skip(repeated).Concat(new[] { level }).Select(group => group.Description)) +
                        ". Remove one of these memberships in Active Directory, then import again.");
                ancestors.Add(level);

                // A branch counts toward chart depth only if something remains after pruning its children.
                level.DepthBelow = 0;
                level.oSubs.RemoveAll(child =>
                {
                    Visit(child);
                    if (child.oSubs.Count == 0 && child.oManagers.Count == 0 && child.oReports.Count == 0 &&
                        child.Notes.Length == 0 && !keepEmpty(child)) return true;
                    level.DepthBelow = Math.Max(level.DepthBelow, child.DepthBelow + 1);
                    return false;
                });
                ancestors.RemoveAt(ancestors.Count - 1);
                completed.Add(level);
            }
            Visit(root);
        }

        internal static Func<UserStruct, bool> LoadManagerTitleFilter()
        {
            // Keep one configuration snapshot for all groups in an import.
            ConfigurationManager.RefreshSection("appSettings");
            return ManagerTitleFilter(ConfigurationManager.AppSettings["ManagerTitleKeywords"] ?? "manager;supervisor");
        }

        internal static Func<UserStruct, bool> ManagerTitleFilter(string value)
        {
            var keywords = value.Split(';').Select(keyword => keyword.Trim())
                .Where(keyword => keyword.Length > 0).ToArray();
            return user =>
            {
                if (string.IsNullOrWhiteSpace(user.Title)) return false;
                foreach (string keyword in keywords)
                    if (user.Title.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                return false;
            };
        }

        internal static OrgLevel ReadGroup(string path, DisplayNameRules nameRules, DirectoryAttributes attributes,
            bool scoped = true, Func<UserStruct, bool> isManager = null)
        {
            isManager = isManager ?? LoadManagerTitleFilter();
            var parent = new OrgLevel { Path = path, NameRules = nameRules };
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddMember(SearchResult result)
            {
                // AD returns schema DNs for objectCategory. Alternate text attributes can store the short class name.
                string category = RetrieveValue(result.Properties, attributes.ObjectCategory);
                bool isGroup = category.StartsWith("CN=Group,", StringComparison.OrdinalIgnoreCase) ||
                    category.Equals("group", StringComparison.OrdinalIgnoreCase);
                if (!isGroup && !category.StartsWith("CN=Person,", StringComparison.OrdinalIgnoreCase) &&
                    !category.Equals("person", StringComparison.OrdinalIgnoreCase)) return;
                string name = ReadDistinguishedName(result, attributes);
                if (!found.Add(name)) return;
                if (isGroup)
                {
                    var ids = result.Properties[attributes.DirectoryId];
                    parent.oSubs.Add(new OrgLevel { Path = LdapPath(name),
                        DirectoryId = ids.Count == 0 ? Guid.Empty : ReadDirectoryId(ids[0], attributes) });
                }
                else
                {
                    var user = ReadUser(result, attributes, nameRules, name);
                    (isManager(user) ? parent.oManagers : parent.oReports).Add(user);
                }
            }
            using (var entry = new DirectoryEntry(path))
            {
                parent.DirectoryId = ReadDirectoryId(entry.Properties[attributes.DirectoryId].Value, attributes);
                parent.Description = Convert.ToString(entry.Properties[attributes.GroupDescription].Value);
                if (string.IsNullOrWhiteSpace(parent.Description))
                    parent.Description = Convert.ToString(entry.Properties[attributes.Name].Value);

                // One scoped query returns every member held by the group's own domain.
                bool complete = false;
                if (scoped)
                {
                    using (var searcher = new DirectorySearcher(entry))
                    {
                        searcher.SearchScope = SearchScope.Base;
                        searcher.AttributeScopeQuery = attributes.Members;
                        searcher.PageSize = 500;
                        searcher.ClientTimeout = DirectoryTimeout;
                        LoadUserProperties(searcher, attributes, nameRules);
                        using (SearchResultCollection results = searcher.FindAll())
                        {
                            // ADSI ends the rows with this status when members belong to other domains.
                            try
                            {
                                foreach (SearchResult result in results) AddMember(result);
                                complete = true;
                            }
                            catch (COMException exception) when (exception.ErrorCode == 0x5011) { }
                        }
                    }
                }
                if (!complete)
                {
                    // Read the members the scoped query could not return from the domains that hold them.
                    string[] missing;
                    using (var searcher = new DirectorySearcher(entry))
                    {
                        searcher.SearchScope = SearchScope.Base;
                        searcher.ClientTimeout = DirectoryTimeout;
                        searcher.PropertiesToLoad.Add(attributes.Members);
                        var group = searcher.FindOne() ??
                            throw new InvalidOperationException("The group's membership could not be read.");
                        missing = AttributeValues(group, attributes.Members)
                            .Where(member => !found.Contains(member)).ToArray();
                    }
                    foreach (var domain in missing.GroupBy(DirectoryDomain, StringComparer.OrdinalIgnoreCase))
                    {
                        using (var root = new DirectoryEntry(DirectorySources.LdapPrefix + domain.Key))
                        using (var searcher = new DirectorySearcher(root))
                        {
                            searcher.PageSize = 500;
                            searcher.ClientTimeout = DirectoryTimeout;
                            LoadUserProperties(searcher, attributes, nameRules);
                            const int batchSize = 50;
                            var names = domain.ToArray();
                            var filter = new StringBuilder();
                            for (int index = 0; index < names.Length; index += batchSize)
                            {
                                filter.Clear().Append("(|");
                                int end = Math.Min(index + batchSize, names.Length);
                                for (int member = index; member < end; member++)
                                    filter.Append('(').Append(attributes.DistinguishedName).Append('=')
                                        .Append(EscapeDirectoryFilter(names[member])).Append(')');
                                searcher.Filter = filter.Append(')').ToString();
                                using (SearchResultCollection results = searcher.FindAll())
                                    foreach (SearchResult result in results) AddMember(result);
                            }
                        }
                    }
                }
            }
            var comparer = StringComparer.CurrentCultureIgnoreCase;
            Comparison<UserStruct> byName = (first, second) => comparer.Compare(first.DisplayName, second.DisplayName);
            parent.oManagers.Sort(byName);
            parent.oReports.Sort(byName);
            return parent;
        }

        private static void LoadUserProperties(DirectorySearcher searcher, DirectoryAttributes attributes,
            DisplayNameRules nameRules)
        {
            searcher.PropertiesToLoad.AddRange(new[]
            {
                attributes.ObjectCategory, attributes.DirectoryId, attributes.Name, attributes.Title,
                attributes.DisplayName, attributes.UserPrincipalName, attributes.Email, attributes.Telephone,
                attributes.Company, attributes.Site, attributes.Office, attributes.SipAddress,
                attributes.DistinguishedName, attributes.Manager, attributes.EmployeeNumber
            }.Concat(nameRules.Attributes).Concat(attributes.Ribbons.Attributes)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        }

        private static UserStruct ReadUser(SearchResult result, DirectoryAttributes attributes,
            DisplayNameRules nameRules, string distinguishedName = null)
        {
            var id = result.Properties[attributes.DirectoryId];
            var user = new UserStruct
            {
                DirectoryId = ReadDirectoryId(id.Count == 0 ? null : id[0], attributes),
                SourcePath = distinguishedName ?? ReadDistinguishedName(result, attributes),
                ManagerSourcePath = RetrieveValue(result.Properties, attributes.Manager),
                Title = RetrieveValue(result.Properties, attributes.Title),
                DisplayName = RetrieveValue(result.Properties, attributes.DisplayName),
                UserPrincipalName = RetrieveValue(result.Properties, attributes.UserPrincipalName),
                Email = RetrieveValue(result.Properties, attributes.Email),
                SipAddress = RetrieveValue(result.Properties, attributes.SipAddress),
                Telephone = RetrieveValue(result.Properties, attributes.Telephone),
                EmployeeNumber = RetrieveValue(result.Properties, attributes.EmployeeNumber),
                Company = RetrieveValue(result.Properties, attributes.Company),
                Site = RetrieveValue(result.Properties, attributes.Site),
                Location = RetrieveValue(result.Properties, attributes.Office)
            };
            if (string.IsNullOrWhiteSpace(user.DisplayName))
                user.DisplayName = string.IsNullOrWhiteSpace(user.UserPrincipalName) ?
                    RetrieveValue(result.Properties, attributes.Name) : user.UserPrincipalName;
            user.Name = user.DisplayName;
            user.DisplayName = nameRules.Apply(user.DisplayName, attribute => AttributeValues(result, attribute),
                user.SourcePath);
            if (attributes.Ribbons.Attributes.Length > 0)
                user.AdditionalAttributes = attributes.Ribbons.Attributes.ToDictionary(attribute => attribute,
                    attribute => AttributeValues(result, attribute).Distinct(StringComparer.Ordinal)
                        .OrderBy(value => value, StringComparer.Ordinal).ToArray(), StringComparer.OrdinalIgnoreCase);
            return user;
        }

        internal static IEnumerable<OrgLevel> Levels(OrgLevel root)
        {
            // Shared departments must be processed once, including when their branches are collapsed.
            var visited = new HashSet<OrgLevel>();
            var pending = new Stack<OrgLevel>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                var level = pending.Pop();
                if (!visited.Add(level)) continue;
                yield return level;
                for (int index = level.oSubs.Count - 1; index >= 0; index--) pending.Push(level.oSubs[index]);
            }
        }

        internal static IEnumerable<UserStruct> UniqueMembers(OrgLevel root, bool includeSubdepartments = true,
            bool vacancies = false)
        {
            // Directory identities keep shared memberships distinct from different people with the same name or email.
            var identities = new HashSet<Guid>();
            var addresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var anonymous = new HashSet<UserStruct>();
            foreach (var level in includeSubdepartments && root.oSubs.Count > 0 ? Levels(root) : new[] { root })
            {
                foreach (var user in level.Positions)
                {
                    if (user.IsVacant != vacancies) continue;
                    string address = user.DirectoryId == Guid.Empty ? user.DirectoryAddress : null;
                    if (user.DirectoryId != Guid.Empty ? identities.Add(user.DirectoryId) :
                        !string.IsNullOrWhiteSpace(address) ? addresses.Add(address) : anonymous.Add(user))
                        yield return user;
                }
            }
        }

        private static IEnumerable<string> AttributeValues(SearchResult result, string attribute)
        {
            // Request the next range only when the caller needs more values.
            string prefix = attribute + ";range=";
            int next = 0;
            while (true)
            {
                var properties = result.Properties;
                string ranged = properties.PropertyNames.Cast<string>().FirstOrDefault(name =>
                    name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                foreach (object value in properties[ranged ?? attribute])
                    if (value is string || value is IFormattable)
                        yield return Convert.ToString(value, CultureInfo.InvariantCulture);
                if (ranged == null || ranged.EndsWith("*", StringComparison.Ordinal)) yield break;
                int end;
                if (!int.TryParse(ranged.Substring(ranged.LastIndexOf('-') + 1), NumberStyles.None,
                    CultureInfo.InvariantCulture, out end) || end < next || end == int.MaxValue)
                    throw new InvalidOperationException("The directory returned an invalid attribute range.");
                next = end + 1;
                using (var entry = result.GetDirectoryEntry())
                using (var searcher = new DirectorySearcher(entry))
                {
                    searcher.SearchScope = SearchScope.Base;
                    searcher.ClientTimeout = DirectoryTimeout;
                    searcher.PropertiesToLoad.Add(prefix + next.ToString(CultureInfo.InvariantCulture) + "-*");
                    result = searcher.FindOne();
                    if (result == null) yield break;
                }
            }
        }

        internal static TreeNodeModel<OrgLevelControl> CreateTree(OrgLevel parent,
            List<TreeNodeModel<OrgLevelControl>> nodes, TreeNodeModel<OrgLevelControl> parentNode = null,
            int visibleLevels = int.MaxValue, Func<UserStruct, bool> filter = null, bool summary = false,
            Dictionary<Guid, Queue<OrgLevelControl>> existing = null, bool vacancies = false,
            DepartmentColor color = default)
        {
            var control = existing != null && existing.TryGetValue(parent.DocumentId, out var cards) &&
                cards.Count > 0 ? cards.Dequeue() : new OrgLevelControl { Margin = new Thickness(0) };
            control.ParentDepartment = parentNode?.Item;
            control.SetOrganization(parent, visibleLevels <= 1, treeView: true, filter: filter, summary: summary,
                vacancies: vacancies);
            control.SetResourceReference(Control.BackgroundProperty, color.Fill);
            control.oOrgGrid.SetResourceReference(TextElement.ForegroundProperty, color.Text);
            var node = new TreeNodeModel<OrgLevelControl>(control) { Y = parentNode == null ? 0 : parentNode.Y + 1 };
            nodes.Add(node);
            if (!parent.IsCollapsed && visibleLevels > 1)
                foreach (OrgLevel child in parent.oSubs)
                    node.Children.Add(CreateTree(child, nodes, node, visibleLevels - 1, filter, summary, existing,
                        vacancies, color.Child(node.Children.Count)));
            return node;
        }

        internal static void SetCardOrder(UIElementCollection children, IReadOnlyList<FrameworkElement> cards)
        {
            if (cards.Count == 0)
            {
                if (children.Count > 0) children.Clear();
                return;
            }

            // Remove obsolete cards and connectors before inserting newly visible branches between surviving cards.
            if (children.Count > 0)
            {
                var keep = new HashSet<UIElement>(cards);
                for (int index = children.Count - 1; index >= 0; index--)
                    if (!keep.Contains(children[index])) children.RemoveAt(index);
            }
            for (int index = 0; index < cards.Count; index++)
            {
                var card = cards[index];
                if (index < children.Count && children[index] == card) continue;
                if (card.Parent != null) children.Remove(card);
                children.Insert(index, card);
            }
        }

        internal static void PlaceNodes(Canvas canvas, List<TreeNodeModel<OrgLevelControl>> nodes,
            OrgLayoutStyle style, double horizontalSpacing, bool reuseCards = false, double spacingScale = 1)
        {
            if (nodes.Count == 0) return;
            bool horizontal = style == OrgLayoutStyle.HorizontalTree;
            bool radial = style == OrgLayoutStyle.RadialTree;
            bool paired = style == OrgLayoutStyle.PairedLeafTree;
            horizontalSpacing *= spacingScale;
            double siblingSpacing = NodeMarginX * spacingScale;
            double levelSpacing = horizontal ? horizontalSpacing : NodeMarginY * spacingScale;
            if (paired) levelSpacing *= 2.0 / 3;
            var available = new Size(double.PositiveInfinity, double.PositiveInfinity);

            // Clear assigned widths so a level can shrink when its widest content moves.
            if (reuseCards)
            {
                SetCardOrder(canvas.Children, nodes.Select(node => node.Item).ToArray());
                foreach (var node in nodes) node.Item.Width = double.NaN;
            }
            else foreach (var node in nodes) canvas.Children.Add(node.Item);
            canvas.UpdateLayout();
            foreach (var node in nodes)
            {
                node.Item.Measure(available);
                node.PairedLeafGap = paired && node.Children.Count >= 2 &&
                    node.Children.TrueForAll(child => child.Children.Count == 0) ?
                    (double?)(2 * siblingSpacing + horizontalSpacing) : null;
            }

            // Size by hierarchy level before packing. Paired leaves share a width even across different levels.
            var leafLevels = paired ? new HashSet<int>(nodes.Where(node => node.Children.Count == 0)
                .Select(node => node.Y)) : null;
            foreach (var level in nodes.GroupBy(node => leafLevels?.Contains(node.Y) == true ? -1 : node.Y))
            {
                double width = level.Max(node => node.Item.DesiredSize.Width);
                foreach (var node in level)
                {
                    node.Item.FitHeading(width);
                    if (node.Item.DesiredSize.Width < width) node.Item.Width = width;
                    node.Width = horizontal || radial ? 0 : width;
                }
            }

            // Use the final line counts for row heights and connector positions.
            canvas.UpdateLayout();
            TreeHelpers<OrgLevelControl>.CalculateNodePositions(nodes[0], horizontal || radial ? 1 : horizontalSpacing);
            int depth = nodes.Max(node => node.Y);

            if (radial)
            {
                double width = nodes.Max(node => node.Item.DesiredSize.Width);
                double height = nodes.Max(node => node.Item.DesiredSize.Height);
                double span = nodes.Max(node => node.X) + 1;
                double diagonal = Math.Sqrt(width * width + height * height) + levelSpacing;
                double step = Math.Max(diagonal, span * diagonal / 5);
                double center = depth * step + diagonal;
                foreach (var node in nodes)
                {
                    double angle = node.X / span * Math.PI * 2 - Math.PI / 2;
                    Canvas.SetLeft(node.Item, center + node.Y * step * Math.Cos(angle) -
                        node.Item.DesiredSize.Width / 2);
                    Canvas.SetTop(node.Item, center + node.Y * step * Math.Sin(angle) -
                        node.Item.DesiredSize.Height / 2);
                }
            }
            else
            {
                // Each row or column starts just beyond the largest card in the preceding level.
                var offsets = new double[depth + 1];
                foreach (var node in nodes)
                {
                    Size size = node.Item.DesiredSize;
                    offsets[node.Y] = Math.Max(offsets[node.Y], horizontal ? size.Width : size.Height);
                }
                double start = NodeMarginX;
                for (int level = 0; level < offsets.Length; level++)
                {
                    double extent = offsets[level];
                    offsets[level] = start;
                    start += extent + levelSpacing;
                }
                double height = horizontal ? nodes.Max(node => node.Item.DesiredSize.Height) : 0;
                foreach (var node in nodes)
                {
                    Size size = node.Item.DesiredSize;
                    Canvas.SetLeft(node.Item, horizontal ? offsets[node.Y] : NodeMarginX + node.X - size.Width / 2);
                    Canvas.SetTop(node.Item, horizontal ? NodeMarginX + node.X * (height + siblingSpacing) +
                        (height - size.Height) / 2 : offsets[node.Y]);
                }

                // Align the facing edges of unequal-height cards on the same horizontal connector.
                if (paired)
                {
                    foreach (var group in nodes.Where(node => node.PairedLeafGap.HasValue))
                        for (int index = 1; index < group.Children.Count; index += 2)
                        {
                            var left = group.Children[index - 1].Item;
                            var right = group.Children[index].Item;
                            double difference = left.DesiredSize.Height - right.DesiredSize.Height;
                            var shorter = difference > 0 ? right : left;
                            Canvas.SetTop(shorter, Canvas.GetTop(shorter) + Math.Abs(difference) / 2);
                        }
                }
            }
            canvas.Measure(available);
            canvas.Arrange(new Rect(canvas.DesiredSize));
            DrawConnections(canvas, nodes, horizontal, radial, levelSpacing);
        }

        // Intersect the center line with a rectangular card so the arrow ends at its edge.
        private static Vector EdgeOffset(Size size, Vector direction) => direction /
            Math.Max(Math.Abs(direction.X) / (size.Width / 2), Math.Abs(direction.Y) / (size.Height / 2));

        private static void DrawArrowhead(StreamGeometryContext context, Point tip, Vector towardReport, double length)
        {
            towardReport.Normalize();
            Point tail = tip + towardReport * length;
            var wing = new Vector(-towardReport.Y, towardReport.X) * (length * .6);
            context.BeginFigure(tail + wing, false, false);
            context.LineTo(tip, true, false);
            context.LineTo(tail - wing, true, false);
        }

        // Keep the arrowhead solid even when the reporting line is dashed.
        internal static void AddArrowhead(Canvas canvas, Point tip, Vector towardReport, double length, string brush)
        {
            var geometry = new StreamGeometry();
            using (var context = geometry.Open()) DrawArrowhead(context, tip, towardReport, length);
            geometry.Freeze();
            var arrow = new Path { Data = geometry, StrokeThickness = 1.5, IsHitTestVisible = false };
            arrow.SetResourceReference(Shape.StrokeProperty, brush);
            canvas.Children.Add(arrow);
        }

        private static void DrawConnections(Canvas canvas, List<TreeNodeModel<OrgLevelControl>> nodes,
            bool horizontal, bool radial, double levelSpacing)
        {
            var geometry = new StreamGeometry();
            using (StreamGeometryContext context = geometry.Open())
            {
                foreach (var node in nodes)
                {
                    if (node.Children.Count == 0) continue;
                    Control parent = node.Item;
                    if (horizontal || radial)
                    {
                        var start = new Point(Canvas.GetLeft(parent) + parent.ActualWidth * (radial ? .5 : 1),
                            Canvas.GetTop(parent) + parent.ActualHeight / 2);
                        if (horizontal)
                            DrawArrowhead(context, start, new Vector(1, 0), Math.Min(7, levelSpacing * .5));
                        foreach (var child in node.Children)
                        {
                            var end = new Point(Canvas.GetLeft(child.Item) + (radial ? child.Item.ActualWidth / 2 : 0),
                                Canvas.GetTop(child.Item) + child.Item.ActualHeight / 2);
                            if (radial)
                            {
                                Vector back = end - start;
                                DrawArrowhead(context, start + EdgeOffset(parent.RenderSize, back), back, 7);
                            }
                            context.BeginFigure(start, false, false);
                            if (!radial)
                            {
                                double middle = end.X - levelSpacing / 2;
                                context.LineTo(new Point(middle, start.Y), true, false);
                                context.LineTo(new Point(middle, end.Y), true, false);
                            }
                            context.LineTo(end, true, false);
                        }
                        continue;
                    }
                    var origin = new Point(Canvas.GetLeft(parent) + parent.ActualWidth / 2,
                        Canvas.GetTop(parent) + parent.ActualHeight);
                    DrawArrowhead(context, origin, new Vector(0, 1), Math.Min(7, levelSpacing * .45));
                    if (node.PairedLeafGap.HasValue)
                    {
                        // Join each pair at mid-height and end the shared trunk at the final row.
                        double rowY = origin.Y;
                        for (int index = 0; index < node.Children.Count; index += 2)
                        {
                            var first = node.Children[index].Item;
                            rowY = Canvas.GetTop(first) + first.ActualHeight / 2;
                            double end = index + 1 < node.Children.Count ?
                                Canvas.GetLeft(node.Children[index + 1].Item) : origin.X;
                            var start = new Point(Canvas.GetLeft(first) + first.ActualWidth, rowY);
                            context.BeginFigure(start, false, false);
                            context.LineTo(new Point(end, rowY), true, false);
                        }
                        context.BeginFigure(origin, false, false);
                        context.LineTo(new Point(origin.X, rowY), true, false);
                        continue;
                    }
                    double left = origin.X;
                    double right = origin.X;
                    double divider = double.PositiveInfinity;
                    foreach (var child in node.Children)
                    {
                        double x = Canvas.GetLeft(child.Item) + child.Item.ActualWidth / 2;
                        left = Math.Min(left, x);
                        right = Math.Max(right, x);
                        divider = Math.Min(divider, Canvas.GetTop(child.Item) - levelSpacing / 2);
                    }
                    context.BeginFigure(origin, false, false);
                    context.LineTo(new Point(origin.X, divider), true, false);
                    context.BeginFigure(new Point(left, divider), false, false);
                    context.LineTo(new Point(right, divider), true, false);
                    foreach (var child in node.Children)
                    {
                        double x = Canvas.GetLeft(child.Item) + child.Item.ActualWidth / 2;
                        context.BeginFigure(new Point(x, divider), false, false);
                        context.LineTo(new Point(x, Canvas.GetTop(child.Item)), true, false);
                    }
                }
            }
            geometry.Freeze();
            var path = new Path
            {
                Data = geometry,
                StrokeThickness = 1.5,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false
            };
            path.SetResourceReference(Shape.StrokeProperty, "ChartSecondaryTextBrush");
            Panel.SetZIndex(path, -1);
            canvas.Children.Add(path);
        }

        internal static OrgLevelNested CreateTree(OrgLevel parent, Orientation orientation, int level = 0,
            int visibleLevels = int.MaxValue, OrgLevelControl parentControl = null,
            Func<UserStruct, bool> filter = null, OrgLevelNested existing = null, double spacingScale = 1,
            bool vacancies = false, DepartmentColor color = default)
        {
            var childOrientation = parent.DepthBelow <= 1 ? orientation :
                (orientation == Orientation.Vertical ? Orientation.Horizontal : Orientation.Vertical);
            var control = existing ?? new OrgLevelNested(childOrientation);

            // Share the full nested width, including subgroups and notes, across branches at each depth.
            if (level == 0) Grid.SetIsSharedSizeScope(control, true);
            else control.oGroupWidth.SharedSizeGroup = "Level" + level;
            control.Margin = new Thickness(6 * spacingScale);
            control.oStack.Orientation = childOrientation;
            control.OrgLevel.ParentDepartment = parentControl;
            control.OrgLevel.SetOrganization(parent, visibleLevels <= 1, filter: filter, vacancies: vacancies);
            control.oMainBorder.SetResourceReference(Border.BackgroundProperty, color.Fill);
            control.OrgLevel.oOrgGrid.SetResourceReference(TextElement.ForegroundProperty, color.Text);

            // Match siblings by department so expanding or pruning one branch leaves the others attached.
            var children = control.oStack.Children;
            int count = parent.IsCollapsed || visibleLevels <= 1 ? 0 : parent.oSubs.Count;
            var previous = count == 0 || children.Count == 0 ? null : children.Cast<OrgLevelNested>()
                .ToDictionary(child => child.OrgLevel.Organization.DocumentId);
            var branch = count == 0 ? Array.Empty<OrgLevelNested>() : new OrgLevelNested[count];
            for (int index = 0; index < count; index++)
            {
                var child = parent.oSubs[index];
                OrgLevelNested placed = null;
                previous?.TryGetValue(child.DocumentId, out placed);
                branch[index] = CreateTree(child, orientation, level + 1, visibleLevels - 1,
                    control.OrgLevel, filter, placed, spacingScale, vacancies, color.Child(index));
            }
            SetCardOrder(children, branch);
            return control;
        }
    }
}
