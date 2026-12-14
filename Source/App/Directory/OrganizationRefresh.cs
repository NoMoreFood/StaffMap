using System;
using System.Collections.Generic;
using System.DirectoryServices;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace StaffMap
{
    internal enum DirectoryRefreshScope { All, Groups, Users }

    internal sealed class DirectoryChange
    {
        public string Item { get; internal set; }
        public string Field { get; internal set; }
        public string Current { get; internal set; }
        public string Incoming { get; internal set; }
        internal Action<OrganizationRefresh.ApplyContext> Apply;
    }

    internal sealed class OrganizationRefresh
    {
        private readonly byte[] before;
        private readonly Dictionary<Guid, OrganizationPerson> incomingPeople;
        private readonly Dictionary<Guid, OrganizationPosition> incomingPositions;
        private readonly Dictionary<Guid, OrganizationDepartment> incomingDepartments;
        private readonly Dictionary<Guid, Guid> matchedDepartments = new Dictionary<Guid, Guid>();
        private readonly Dictionary<Guid, Guid> matchedPeople = new Dictionary<Guid, Guid>();
        private readonly Dictionary<Guid, Guid> matchedPositions = new Dictionary<Guid, Guid>();
        private readonly Func<string, OrganizationPosition> findChartManager;
        internal OrganizationDocument Source { get; }
        internal List<DirectoryChange> Changes { get; } = new List<DirectoryChange>();

        internal static bool CanRefresh(OrganizationDocument document,
            DirectoryRefreshScope scope = DirectoryRefreshScope.All, Guid? targetId = null)
        {
            return document != null &&
                (scope != DirectoryRefreshScope.Users && LinkedGroups(document, targetId).Any() ||
                scope != DirectoryRefreshScope.Groups && LinkedUsers(document, targetId).Any());
        }

        private static IEnumerable<OrganizationDepartment> LinkedGroups(OrganizationDocument document, Guid? id) =>
            document.Departments.Where(group => (!id.HasValue || group.Id == id) &&
                Linked(group.DirectoryId, group.SourcePath));

        private static IEnumerable<OrganizationPerson> LinkedUsers(OrganizationDocument document, Guid? id) =>
            document.People.Where(person => (!id.HasValue || person.Id == id) &&
                Linked(person.DirectoryId, person.SourcePath));

        private static bool Linked(Guid id, string path) => id != Guid.Empty || !string.IsNullOrWhiteSpace(path);

        internal static OrganizationDocument ReadDirectory(OrganizationDocument document,
            DirectoryRefreshScope scope = DirectoryRefreshScope.All, Guid? targetId = null)
        {
            // Resolve group DNs before traversal so GUID bindings and nested LDAP paths share one graph node.
            var attributes = DirectoryAttributes.Load();
            var paths = new List<string>();
            var groups = scope == DirectoryRefreshScope.Users ? Enumerable.Empty<OrganizationDepartment>() :
                LinkedGroups(document, targetId);
            foreach (var department in groups)
            {
                using (var entry = new DirectoryEntry(OrgLevelConstruction.BindingPath(
                    department.DirectoryId, department.SourcePath, attributes)))
                using (var searcher = new DirectorySearcher(entry, attributes.CategoryFilter("group"),
                    new[] { attributes.DistinguishedName }, SearchScope.Base))
                {
                    searcher.ClientTimeout = OrgLevelConstruction.DirectoryTimeout;
                    var result = searcher.FindOne();
                    string name = result == null ? null :
                        OrgLevelConstruction.RetrieveValue(result.Properties, attributes.DistinguishedName);
                    if (string.IsNullOrWhiteSpace(name))
                        throw new InvalidDataException(
                            $"The group '{department.Name}' could not be found in Active Directory.");
                    paths.Add(OrgLevelConstruction.LdapPath(name));
                }
            }
            var chart = new OrgLevelConstruction.OrgLevel { Description = document.Name, IsVirtualRoot = true };
            if (paths.Count > 0)
            {
                // Keep charted groups in the review even when the directory removed their last member.
                var findGroup = DirectorySources.Index(document.Departments, group => group.DirectoryId,
                    group => group.SourcePath);
                chart = OrgLevelConstruction.CreateOrgLevelsFromGroups(paths, attributes,
                    knownGroupName: child => child.DirectoryId == Guid.Empty ? null :
                        findGroup(child.DirectoryId, child.Path)?.Name);
            }
            if (scope == DirectoryRefreshScope.Groups) return FromDirectoryChart(chart);

            // Departed users can still have local placements. Only group membership can propose removing one.
            var findMember = DirectorySources.Index(OrgLevelConstruction.UniqueMembers(chart).ToList(),
                user => user.DirectoryId, user => user.SourcePath);
            var rules = chart.NameRules ?? OrgLevelConstruction.LoadDirectoryNameRules(attributes);
            string personFilter = attributes.CategoryFilter("person");
            var remaining = LinkedUsers(document, targetId)
                .Where(person => findMember(person.DirectoryId, person.SourcePath) == null);
            try
            {
                // Bound parallel domain reads while preserving the saved chart's order.
                chart.oReports.AddRange(remaining.AsParallel().AsOrdered().WithDegreeOfParallelism(4)
                    .Select(person => ReadLinkedUser(person, attributes, rules, personFilter, targetId.HasValue))
                    .Where(user => user != null));
            }
            catch (AggregateException error)
            {
                ExceptionDispatchInfo.Capture(error.Flatten().InnerExceptions[0]).Throw();
                throw;
            }
            return FromDirectoryChart(chart);
        }

        private static UserStruct ReadLinkedUser(OrganizationPerson person, DirectoryAttributes attributes,
            DisplayNameRules rules, string filter, bool required)
        {
            try
            {
                string path = OrgLevelConstruction.BindingPath(person.DirectoryId, person.SourcePath, attributes,
                    allowMissing: true);
                var user = path == null ? null :
                    OrgLevelConstruction.FindDirectoryPerson(path, attributes, rules, filter);
                if (user != null) return user;
            }
            catch (COMException error) when (error.ErrorCode == unchecked((int)0x80072030))
            {
                // A GUID binding to a deleted account reports LDAP_NO_SUCH_OBJECT.
            }
            if (required)
                throw new InvalidDataException($"The user '{person.Label}' could not be found in Active Directory.");
            return null;
        }

        internal static OrganizationDocument FromDirectoryChart(OrgLevelConstruction.OrgLevel chart)
        {
            // Querying every linked group must not repeat nested branches at the temporary root.
            if (chart.IsVirtualRoot)
            {
                var nested = new HashSet<OrgLevelConstruction.OrgLevel>(OrgLevelConstruction.Levels(chart)
                    .Where(level => level != chart).SelectMany(level => level.oSubs));
                chart.oSubs.RemoveAll(nested.Contains);
            }
            return OrganizationDocument.FromChart(chart);
        }

        internal OrganizationRefresh(OrganizationDocument source, OrganizationDocument directory,
            DirectoryRefreshScope scope = DirectoryRefreshScope.All, Guid? targetId = null)
        {
            Source = source;
            before = OrganizationFile.Serialize(source);
            var incoming = OrganizationFile.Deserialize(OrganizationFile.Serialize(directory));
            incomingPeople = incoming.People.ToDictionary(item => item.Id);
            incomingPositions = incoming.Positions.ToDictionary(item => item.Id);

            // Match directory identities and occupied positions once for the whole review.
            var selectedUser = scope == DirectoryRefreshScope.Users && targetId.HasValue ?
                source.People.Find(person => person.Id == targetId) : null;
            var findPerson = DirectorySources.Index(source.People, item => item.DirectoryId, item => item.SourcePath,
                selectedUser);
            var sourcePositionsByPerson = source.PositionsByPerson();
            var incomingPositionsByPerson = incoming.PositionsByPerson();

            // A manager in the snapshot already went through cycle detection during import.
            var readPaths = new HashSet<string>(incoming.People.Select(person =>
                DirectorySources.PathKey(person.SourcePath)), StringComparer.OrdinalIgnoreCase);
            findChartManager = path =>
            {
                if (string.IsNullOrWhiteSpace(path) || readPaths.Contains(DirectorySources.PathKey(path))) return null;
                var manager = findPerson(Guid.Empty, path);
                return manager != null && sourcePositionsByPerson.TryGetValue(manager.Id, out var job) ? job : null;
            };
            foreach (var person in incoming.People)
            {
                var match = findPerson(person.DirectoryId, person.SourcePath);
                if (match == null) continue;
                matchedPeople.Add(person.Id, match.Id);
                sourcePositionsByPerson.TryGetValue(match.Id, out var existing);
                incomingPositionsByPerson.TryGetValue(person.Id, out var position);
                bool hasPosition = existing != null && position != null;
                if (hasPosition) matchedPositions.Add(position.Id, existing.Id);
                if (scope == DirectoryRefreshScope.Groups || targetId.HasValue && match.Id != targetId) continue;

                // Unassigned people still have directory details, independent of any job or membership.
                foreach (var field in OrganizationPerson.TextFields)
                {
                    string current = (string)field.GetValue(match), next = (string)field.GetValue(person);
                    if (current == next) continue;
                    Add(person.DisplayName, FieldLabel(field.Name), current, next,
                        context => field.SetValue(context.Person(match.Id), next));
                }

                // Propose only attributes collected by this directory read. Disabled fields keep their saved values.
                if (person.AdditionalAttributes != null)
                    foreach (var attribute in person.AdditionalAttributes)
                    {
                        var old = match.AttributeValues(attribute.Key);
                        if (old.SequenceEqual(attribute.Value)) continue;
                        Changes.Add(new DirectoryChange
                        {
                            Item = person.DisplayName, Field = attribute.Key, Current = string.Join(", ", old),
                            Incoming = string.Join(", ", attribute.Value), Apply = context =>
                            {
                                var target = context.Person(match.Id);
                                if (target.AdditionalAttributes == null)
                                    target.AdditionalAttributes =
                                        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
                                target.AdditionalAttributes[attribute.Key] = attribute.Value;
                            }
                        });
                    }
                if (hasPosition && existing.Title != position.Title)
                    Add(person.DisplayName, "Job Title", existing.Title, position.Title,
                        context => context.Position(existing.Id).Title = position.Title);
            }

            // Primary reporting and placements are independent proposals. Local-only records stay in the chart.
            var people = source.People.ToDictionary(item => item.Id);
            var sourcePositions = source.Positions.ToDictionary(item => item.Id);
            var reporting = scope == DirectoryRefreshScope.Groups ? Enumerable.Empty<OrganizationPosition>() :
                incoming.Positions;
            foreach (var position in reporting)
            {
                if (!matchedPositions.TryGetValue(position.Id, out Guid existingId)) continue;
                var existing = sourcePositions[existingId];
                if (targetId.HasValue && existing.PersonId != targetId) continue;
                Guid? manager = position.ManagerPositionId.HasValue ? MappedPosition(position.ManagerPositionId.Value) :
                    findChartManager(position.SourceManagerPath)?.Id;
                if (manager == existing.Id) manager = null;

                // Retain the local reporting line when the directory manager is outside the chart.
                if (manager == existing.ManagerPositionId ||
                    (!manager.HasValue && !string.IsNullOrWhiteSpace(position.SourceManagerPath)))
                {
                    if (existing.SourceManagerPath != position.SourceManagerPath)
                        Add(PositionName(position, incomingPeople), "Directory Manager Path",
                            existing.SourceManagerPath, position.SourceManagerPath,
                            context => context.Position(existingId).SourceManagerPath = position.SourceManagerPath);
                    continue;
                }
                string current = existing.ManagerPositionId.HasValue ?
                    PositionName(sourcePositions[existing.ManagerPositionId.Value], people) : "None";
                string next = position.ManagerPositionId.HasValue ?
                    PositionName(incomingPositions[position.ManagerPositionId.Value], incomingPeople) :
                    manager.HasValue ? PositionName(sourcePositions[manager.Value], people) : "None";
                if (current == next)
                {
                    current += " (" + existing.ManagerPositionId + ")";
                    next += " (" + manager + ")";
                }
                Add(PositionName(position, incomingPeople), "Primary Manager", current, next, context =>
                {
                    var updated = context.Position(existing.Id);
                    updated.SetPrimaryManager(position.ManagerPositionId.HasValue ?
                        context.EnsurePosition(position.ManagerPositionId.Value) : manager);
                    updated.SourceManagerPath = position.SourceManagerPath;
                });
            }
            if (scope == DirectoryRefreshScope.Users) return;

            // Compare membership in each linked container independently.
            var selectedGroup = targetId.HasValue ? source.Departments.Find(group => group.Id == targetId) : null;
            var findDepartment = DirectorySources.Index(source.Departments, item => item.DirectoryId,
                item => item.SourcePath, selectedGroup);
            foreach (var department in incoming.Departments)
            {
                var match = findDepartment(department.DirectoryId, department.SourcePath);
                if (match != null) matchedDepartments.Add(department.Id, match.Id);
            }
            var sourceDepartments = source.Departments.ToDictionary(item => item.Id);
            incomingDepartments = incoming.Departments.ToDictionary(item => item.Id);
            foreach (var department in incoming.Departments)
            {
                if (!matchedDepartments.TryGetValue(department.Id, out Guid existingId) ||
                    targetId.HasValue && existingId != targetId) continue;
                var existing = sourceDepartments[existingId];
                Add(existing.Name, "Container Name", existing.Name, department.Name, context =>
                {
                    context.Department(existing.Id).Name = department.Name;
                    if (context.Document.RootDepartmentId == existing.Id) context.Document.Name = department.Name;
                });
                Add(existing.Name, "Directory Path", existing.SourcePath, department.SourcePath,
                    context => context.Department(existing.Id).SourcePath = department.SourcePath);

                // Compare each placement with its saved role and track who remains in this container.
                string RoleName(bool manager) => manager ? "Container Manager" : "Member";
                var roles = new Dictionary<Guid, bool>(existing.Managers.Count + existing.Members.Count);
                foreach (Guid id in existing.Managers) roles.Add(id, true);
                foreach (Guid id in existing.Members) roles.Add(id, false);
                var expected = new HashSet<Guid>();
                void CompareMembership(Guid id, bool manager)
                {
                    Guid mapped = MappedPosition(id);
                    expected.Add(mapped);
                    bool placed = roles.TryGetValue(mapped, out bool wasManager);
                    if (placed && wasManager == manager) return;
                    Add(existing.Name + " / " + PositionName(incomingPositions[id], incomingPeople),
                        "Membership", placed ? RoleName(wasManager) : "Not In Container", RoleName(manager),
                        context =>
                        {
                            Guid added = context.EnsurePosition(id);
                            var target = context.Department(existing.Id);
                            target.Managers.Remove(added);
                            target.Members.Remove(added);
                            (manager ? target.Managers : target.Members).Add(added);
                        });
                }
                foreach (Guid id in department.Managers) CompareMembership(id, true);
                foreach (Guid id in department.Members) CompareMembership(id, false);
                foreach (Guid id in existing.PositionIds)
                {
                    if (expected.Contains(id)) continue;
                    var position = sourcePositions[id];
                    if (!(position.PersonId is Guid personId)) continue;
                    var person = people[personId];
                    if (!Linked(person.DirectoryId, person.SourcePath)) continue;
                    Add(existing.Name + " / " + PositionName(position, people), "Membership",
                        RoleName(roles[id]), "Remove From Container",
                        context => context.RemovedPlacements.Add((existing.Id, id)));
                }

                // A shared child can move between parents without losing its local edits.
                var childIds = new HashSet<Guid>();
                var oldChildren = new HashSet<Guid>(existing.Children);
                foreach (Guid child in department.Children)
                {
                    Guid mapped = MappedDepartment(child);
                    childIds.Add(mapped);
                    if (oldChildren.Contains(mapped)) continue;
                    string name = incomingDepartments[child].Name;
                    Add(existing.Name + " / " + name, "Nested Container", "Not Nested Here", "Add Container", context =>
                    {
                        Guid added = context.EnsureDepartment(child);
                        var children = context.Department(existing.Id).Children;
                        if (!children.Contains(added)) children.Add(added);
                    });
                }
                foreach (Guid child in existing.Children)
                {
                    if (childIds.Contains(child)) continue;
                    var removed = sourceDepartments[child];
                    if (!Linked(removed.DirectoryId, removed.SourcePath)) continue;
                    Add(existing.Name + " / " + removed.Name, "Nested Container", "Nested Here",
                        "Detach; Keep Container And Local Edits", context => context.Detach(existing.Id, child));
                }
            }
        }

        private Guid MappedPosition(Guid id) =>
            matchedPositions.TryGetValue(id, out Guid mapped) ? mapped : id;
        private Guid MappedDepartment(Guid id) =>
            matchedDepartments.TryGetValue(id, out Guid mapped) ? mapped : id;

        private static string FieldLabel(string field)
        {
            switch (field)
            {
                case nameof(OrganizationPerson.DisplayName): return "Display Name";
                case nameof(OrganizationPerson.Location): return "Office";
                case nameof(OrganizationPerson.EmployeeNumber): return "Employee Number";
                case nameof(OrganizationPerson.SourcePath): return "Directory Path";
                case nameof(OrganizationPerson.UserPrincipalName): return "User Principal Name";
                case nameof(OrganizationPerson.SipAddress): return "SIP Address";
                default: return field;
            }
        }

        private void Add(string item, string field, string current, string next, Action<ApplyContext> apply)
        {
            current = current ?? "";
            next = next ?? "";
            if (current == next) return;
            Changes.Add(new DirectoryChange
            {
                Item = item ?? "", Field = field, Current = current, Incoming = next, Apply = apply
            });
        }

        private static string PositionName(OrganizationPosition position, Dictionary<Guid, OrganizationPerson> people)
        {
            if (!position.PersonId.HasValue) return position.Title + " (Vacant)";
            var person = people[position.PersonId.Value];
            return person.Label + (string.IsNullOrWhiteSpace(position.Title) ? "" : " — " + position.Title);
        }

        internal bool Apply(OrganizationDocument candidate, IEnumerable<DirectoryChange> selected,
            List<OrganizationChange> deletions = null)
        {
            if (!OrganizationFile.MatchesSnapshot(candidate, before))
                throw new InvalidOperationException("The chart changed. Refresh from AD again to review current changes.");
            var chosen = selected.Distinct().ToArray();
            if (chosen.Length == 0) return false;
            if (!new HashSet<DirectoryChange>(Changes).IsSupersetOf(chosen))
                throw new InvalidOperationException("The selected directory changes do not belong to this review.");
            var context = new ApplyContext(this, candidate);
            foreach (var change in chosen) change.Apply(context);

            // Rehome detached containers only if they have no parent after all selected moves.
            if (context.Detached.Count > 0)
            {
                context.Detached.ExceptWith(candidate.Departments.SelectMany(item => item.Children));
                if (context.Detached.Count > 0)
                {
                    var root = candidate.IsVirtualRoot ? context.Department(candidate.RootDepartmentId) :
                        candidate.WrapRoot();
                    foreach (var department in candidate.Departments)
                        if (context.Detached.Contains(department.Id)) root.Children.Add(department.Id);
                }
            }

            // Keep positions with a placement after all selected transfers and removals have been applied.
            if (context.RemovedPlacements.Count > 0)
            {
                var unplaced = new HashSet<Guid>(context.RemovedPlacements.Count);
                foreach (var group in context.RemovedPlacements.GroupBy(item => item.Department, item => item.Position))
                {
                    var department = context.Department(group.Key);
                    var ids = new HashSet<Guid>(group);
                    department.Managers.RemoveAll(ids.Contains);
                    department.Members.RemoveAll(ids.Contains);
                    unplaced.UnionWith(ids);
                }
                foreach (var department in candidate.Departments)
                {
                    if (unplaced.Count == 0) break;
                    unplaced.ExceptWith(department.Managers);
                    unplaced.ExceptWith(department.Members);
                }
                if (unplaced.Count > 0 && deletions != null)
                {
                    foreach (var position in candidate.Positions.Where(item => unplaced.Contains(item.Id)))
                    {
                        var person = context.Person(position.PersonId.Value);
                        deletions.Add(new OrganizationChange { Item = person.Label, Before = position.Title,
                            After = string.IsNullOrWhiteSpace(person.SourcePath) ?
                                person.DirectoryId.ToString() : person.SourcePath });
                    }
                }
                candidate.RemovePositions(unplaced);
            }
            return !OrganizationFile.MatchesSnapshot(candidate, before);
        }

        internal sealed class ApplyContext
        {
            private readonly OrganizationRefresh review;
            private readonly Dictionary<Guid, OrganizationPerson> people;
            private readonly Dictionary<Guid, OrganizationPosition> positions;
            private readonly Dictionary<Guid, OrganizationDepartment> departments;
            internal OrganizationDocument Document { get; }
            internal readonly HashSet<Guid> Detached = new HashSet<Guid>();
            internal readonly List<(Guid Department, Guid Position)> RemovedPlacements =
                new List<(Guid Department, Guid Position)>();
            internal ApplyContext(OrganizationRefresh review, OrganizationDocument document)
            {
                this.review = review;
                Document = document;
                // A batch can contain several edits per person. Index once and include additions as we go.
                people = document.People.ToDictionary(item => item.Id);
                positions = document.Positions.ToDictionary(item => item.Id);
                departments = document.Departments.ToDictionary(item => item.Id);
            }
            internal OrganizationPerson Person(Guid id) => people[id];
            internal OrganizationPosition Position(Guid id) => positions[id];
            internal OrganizationDepartment Department(Guid id) => departments[id];

            internal Guid EnsurePosition(Guid id)
            {
                Guid mapped = review.MappedPosition(id);
                if (positions.ContainsKey(mapped)) return mapped;
                var source = review.incomingPositions[id];
                Guid? occupant = null;
                if (source.PersonId is Guid personId)
                {
                    if (!review.matchedPeople.TryGetValue(personId, out Guid existingId))
                    {
                        var person = review.incomingPeople[personId].CopyForImport();
                        Document.People.Add(person);
                        people.Add(person.Id, person);
                        existingId = person.Id;
                    }
                    occupant = existingId;
                }
                var position = new OrganizationPosition
                {
                    Id = mapped, Title = source.Title, PersonId = occupant,
                    SourceManagerPath = source.SourceManagerPath
                };
                Document.Positions.Add(position);
                positions.Add(mapped, position);
                if (source.ManagerPositionId.HasValue)
                    position.ManagerPositionId = EnsurePosition(source.ManagerPositionId.Value);
                else position.ManagerPositionId = review.findChartManager(source.SourceManagerPath)?.Id;
                return mapped;
            }

            internal Guid EnsureDepartment(Guid id)
            {
                Guid mapped = review.MappedDepartment(id);
                if (departments.ContainsKey(mapped)) return mapped;
                var source = review.incomingDepartments[id];
                var department = new OrganizationDepartment
                {
                    Id = mapped, Name = source.Name, DirectoryId = source.DirectoryId, SourcePath = source.SourcePath
                };
                Document.Departments.Add(department);
                departments.Add(mapped, department);
                department.Children.AddRange(source.Children.Select(EnsureDepartment));
                department.Managers.AddRange(source.Managers.Select(EnsurePosition));
                department.Members.AddRange(source.Members.Select(EnsurePosition));
                return mapped;
            }

            internal void Detach(Guid parent, Guid child)
            {
                Department(parent).Children.Remove(child);
                Detached.Add(child);
            }
        }
    }
}
