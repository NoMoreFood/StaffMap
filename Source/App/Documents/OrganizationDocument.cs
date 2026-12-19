using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace StaffMap
{
    internal enum OrgLayoutStyle
    {
        VerticalTree, VerticalCondensed, HorizontalCondensed, PersonFocus, Outline, HorizontalTree,
        Treemap, Matrix, RelationshipNetwork, RadialTree, Sunburst, PairedLeafTree, DepartmentColumns, TeamOverview
    }

    public sealed class OrganizationDocument
    {
        internal const int CurrentFormatVersion = 1;
        internal const int MaximumRecords = 100000;
        internal const int MaximumDisplayedEntries = 20000;
        internal const int MaximumDepth = 128;

        private const string DefaultName = "Untitled Organization";
        internal const string CombinedName = "Combined Organizations";

        public int FormatVersion = CurrentFormatVersion;
        public string Name = DefaultName;
        public Guid RootDepartmentId;
        public bool IsVirtualRoot;
        public List<OrganizationDepartment> Departments = new List<OrganizationDepartment>();
        public List<OrganizationPerson> People = new List<OrganizationPerson>();
        public List<OrganizationPosition> Positions = new List<OrganizationPosition>();
        public List<OrganizationLegendEntry> Legend = new List<OrganizationLegendEntry>();
        public List<OrganizationView> SavedViews = new List<OrganizationView>();
        private const string InvalidIdentity = "The project contains a missing or duplicate identity.";
        private DisplayNameRules displayRules;

        internal string DisplayText(string field, string value) => displayRules?.Format(field, value) ?? value;

        public static OrganizationDocument Create()
        {
            var document = new OrganizationDocument();
            var root = new OrganizationDepartment { Name = document.Name };
            document.RootDepartmentId = root.Id;
            document.Departments.Add(root);
            return document;
        }

        public void Validate()
        {
            // Validate references before any document can replace the current chart or saved file.
            if (FormatVersion != CurrentFormatVersion)
                throw new InvalidDataException("This project format is not supported.");
            if (string.IsNullOrWhiteSpace(Name) || Departments == null || People == null || Positions == null ||
                Legend == null || SavedViews == null ||
                Departments.Count + People.Count + Positions.Count > MaximumRecords)
                throw new InvalidDataException("The project has missing or excessive organization data.");
            if (Departments.Contains(null) || People.Contains(null) ||
                Positions.Contains(null) || Legend.Contains(null))
                throw new InvalidDataException("The project contains an empty record.");
            var departments = IndexHierarchy(Departments, item => item.Id);
            var positions = IndexHierarchy(Positions, item => item.Id);

            // Removing an occupant from this set enforces one position per person.
            var unassigned = new HashSet<Guid>(People.Count);
            var directoryPeople = new HashSet<Guid>();
            foreach (var person in People)
            {
                if (person.Id == Guid.Empty || !unassigned.Add(person.Id))
                    throw new InvalidDataException(InvalidIdentity);
                if (person.DirectoryId != Guid.Empty && !directoryPeople.Add(person.DirectoryId))
                    throw new InvalidDataException(
                        "This directory user is already in the organization. Edit or move the existing position.");

                if (person.AdditionalAttributes != null) person.ValidateAttributes();
            }
            if (!departments.ContainsKey(RootDepartmentId))
                throw new InvalidDataException("The project's root container is missing.");

            // Both primary and dotted-line managers contribute to reporting depth and cycles.
            const string invalidManagers = "Dotted-line managers must be distinct, existing positions other " +
                "than this position and its primary manager.";
            foreach (var position in Positions)
            {
                if (position.PersonId is Guid occupant && !unassigned.Remove(occupant))
                    throw new InvalidDataException("A person is missing or occupies more than one position.");
                var node = positions[position.Id];
                if (position.ManagerPositionId is Guid primary)
                {
                    if (!positions.TryGetValue(primary, out var manager))
                        throw new InvalidDataException("A reporting position is missing.");
                    manager.AddChild(node);
                }
                var secondary = position.SecondaryManagerPositionIds;
                if (secondary == null) throw new InvalidDataException(invalidManagers);
                var seen = secondary.Count > 1 ? new HashSet<Guid>(secondary.Count) : null;
                foreach (Guid id in secondary)
                {
                    if (id == position.Id || id == position.ManagerPositionId || seen?.Add(id) == false ||
                        !positions.TryGetValue(id, out var manager))
                        throw new InvalidDataException(invalidManagers);
                    manager.AddChild(node);
                }
            }

            // A shared department contributes its full subtree at each displayed placement.
            const string invalidLinks = "A container contains missing or duplicate relationships.";
            foreach (var department in Departments)
            {
                if (department.Notes == null || Array.Exists(department.Notes, note =>
                    string.IsNullOrWhiteSpace(note) || note.IndexOf('\r') >= 0 || note.IndexOf('\n') >= 0))
                    throw new InvalidDataException("Each container note must contain one line of text.");
                if (department.Name == null || department.Children == null || department.Managers == null ||
                    department.Members == null)
                    throw new InvalidDataException(invalidLinks);

                var node = departments[department.Id];
                var children = department.Children;
                var seen = children.Count > 1 ? new HashSet<Guid>(children.Count) : null;
                foreach (Guid child in children)
                {
                    if (!departments.TryGetValue(child, out var childNode) || seen?.Add(child) == false)
                        throw new InvalidDataException(invalidLinks);
                    node.AddChild(childNode);
                }

                // Managers and members share one set of placements within a container.
                int placements = department.Managers.Count + department.Members.Count;
                node.DisplayedEntries = 1 + placements + department.Notes.Length +
                    (department.Id == RootDepartmentId ? Legend.Count : 0);
                if (placements == 0) continue;
                var placed = placements > 1 ? new HashSet<Guid>(placements) : null;
                foreach (Guid id in department.PositionIds)
                    if (!positions.ContainsKey(id) || placed?.Add(id) == false)
                        throw new InvalidDataException(invalidLinks);
            }
            ValidateHierarchy(departments.Values);
            ValidateHierarchy(positions.Values);

            // Saving a view replaces an existing name regardless of case.
            const string invalidView = "A saved view has missing, duplicate, or invalid settings.";
            if (SavedViews.Count > 100) throw new InvalidDataException(invalidView);
            var viewNames = SavedViews.Count > 1 ?
                new HashSet<string>(SavedViews.Count, StringComparer.OrdinalIgnoreCase) : null;
            foreach (var view in SavedViews)
                if (view == null || !view.IsValid() || viewNames?.Add(view.Name) == false)
                    throw new InvalidDataException(invalidView);

            // In an acyclic graph every disconnected branch has a parentless department of its own.
            if (departments.Any(pair => pair.Key != RootDepartmentId && pair.Value.Parents == null))
                throw new InvalidDataException("A container is disconnected from the organization.");
        }

        private static Dictionary<Guid, HierarchyNode> IndexHierarchy<T>(List<T> records, Func<T, Guid> identity)
        {
            var index = new Dictionary<Guid, HierarchyNode>(records.Count);
            foreach (var record in records)
            {
                Guid id = identity(record);
                if (id == Guid.Empty || index.ContainsKey(id))
                    throw new InvalidDataException(InvalidIdentity);
                index.Add(id, new HierarchyNode());
            }
            return index;
        }

        private sealed class HierarchyNode
        {
            internal List<HierarchyNode> Parents { get; private set; }
            internal int RemainingChildren;
            internal int Depth;
            internal int DisplayedEntries;

            internal void AddChild(HierarchyNode child)
            {
                if (child.Parents == null) child.Parents = new List<HierarchyNode>();
                child.Parents.Add(this);
                RemainingChildren++;
            }
        }

        private static void ValidateHierarchy(ICollection<HierarchyNode> nodes)
        {
            // Process leaves first to reject cycles without recursing through untrusted input.
            var ready = new Queue<HierarchyNode>();
            foreach (var node in nodes)
            {
                if (node.DisplayedEntries > MaximumDisplayedEntries)
                    throw new InvalidDataException("The chart exceeds the 20,000 displayed entry limit.");
                if (node.RemainingChildren == 0) ready.Enqueue(node);
            }
            int completed = 0;
            while (ready.Count > 0)
            {
                var node = ready.Dequeue();
                completed++;
                if (node.Parents == null) continue;
                foreach (var parent in node.Parents)
                {
                    parent.Depth = Math.Max(parent.Depth, node.Depth + 1);
                    parent.DisplayedEntries += node.DisplayedEntries;
                    if (parent.Depth > MaximumDepth || parent.DisplayedEntries > MaximumDisplayedEntries)
                        throw new InvalidDataException(
                            "The chart exceeds 128 nested levels or 20,000 displayed entries.");
                    if (--parent.RemainingChildren == 0) ready.Enqueue(parent);
                }
            }
            if (completed != nodes.Count)
                throw new InvalidDataException("The organization contains a circular relationship.");
        }

        internal static OrganizationDocument FromChart(OrgLevelConstruction.OrgLevel root)
        {
            var document = new OrganizationDocument { Name = root.Description, IsVirtualRoot = root.IsVirtualRoot };
            var levels = OrgLevelConstruction.Levels(root).ToList();
            var departments = new Dictionary<OrgLevelConstruction.OrgLevel, OrganizationDepartment>(levels.Count);
            foreach (var level in levels)
            {
                var department = new OrganizationDepartment
                {
                    Name = level.Description, SourcePath = level.Path,
                    DirectoryId = level.DirectoryId, Notes = level.Notes
                };
                departments.Add(level, department);
                document.Departments.Add(department);
            }
            document.RootDepartmentId = departments[root].Id;
            document.Legend.AddRange((root.NameRules?.Legend ?? root.Legend).Select(entry =>
                new OrganizationLegendEntry { Key = entry.Key, Value = entry.Value }));

            // Shared AD memberships refer to the same position. Use object identity only for anonymous people.
            var byId = new Dictionary<Guid, Guid>();
            var byAddress = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
            var anonymous = new Dictionary<UserStruct, Guid>();
            Guid PositionId(UserStruct user)
            {
                string address = user.DirectoryId == Guid.Empty ? user.DirectoryAddress : null;
                Guid id;
                bool found = user.DirectoryId != Guid.Empty ? byId.TryGetValue(user.DirectoryId, out id) :
                    !string.IsNullOrWhiteSpace(address) ? byAddress.TryGetValue(address, out id) :
                    anonymous.TryGetValue(user, out id);
                if (found) return id;

                var person = new OrganizationPerson
                {
                    DirectoryId = user.DirectoryId, Name = user.Name ?? user.DisplayName,
                    DisplayName = user.DisplayName, UserPrincipalName = user.UserPrincipalName,
                    Email = user.Email, Telephone = user.Telephone, EmployeeNumber = user.EmployeeNumber,
                    Company = user.Company, Site = user.Site, Location = user.Location,
                    SipAddress = user.SipAddress, SourcePath = user.SourcePath,
                    AdditionalAttributes = user.AdditionalAttributes
                };
                var position = new OrganizationPosition
                {
                    Title = user.Title, PersonId = person.Id, SourceManagerPath = user.ManagerSourcePath
                };
                document.People.Add(person);
                document.Positions.Add(position);
                if (user.DirectoryId != Guid.Empty) byId.Add(user.DirectoryId, position.Id);
                else if (!string.IsNullOrWhiteSpace(address)) byAddress.Add(address, position.Id);
                else anonymous.Add(user, position.Id);
                return position.Id;
            }

            // Process managers first so a repeated membership retains its manager role.
            foreach (var level in levels)
            {
                var department = departments[level];
                foreach (var child in level.oSubs) department.Children.Add(departments[child].Id);
                var assigned = new HashSet<Guid>();
                void AddPlacements(List<UserStruct> users, List<Guid> placements)
                {
                    foreach (var user in users)
                    {
                        Guid id = PositionId(user);
                        if (assigned.Add(id)) placements.Add(id);
                    }
                }
                AddPlacements(level.oManagers, department.Managers);
                AddPlacements(level.oReports, department.Members);
            }
            document.ResolveManagers(document.Positions);
            document.Validate();
            return document;
        }

        private void ResolveManagers(List<OrganizationPosition> added,
            Dictionary<Guid, OrganizationPosition> occupied = null)
        {
            if (!added.Exists(item => !item.ManagerPositionId.HasValue &&
                !string.IsNullOrWhiteSpace(item.SourceManagerPath))) return;

            // A manager outside the imported groups may already be charted. Prefer the first occupied match.
            if (occupied == null) occupied = Positions.ToDictionary(position => position.PersonId.Value);
            var managers = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
            for (int index = People.Count - 1; index >= 0; index--)
            {
                var person = People[index];
                if (!string.IsNullOrEmpty(person.SourcePath) && occupied.TryGetValue(person.Id, out var position))
                    managers[DirectorySources.PathKey(person.SourcePath)] = position.Id;
            }
            var positions = Positions.ToDictionary(item => item.Id);
            foreach (var position in added)
                if (!position.ManagerPositionId.HasValue && !string.IsNullOrWhiteSpace(position.SourceManagerPath) &&
                    managers.TryGetValue(DirectorySources.PathKey(position.SourceManagerPath), out Guid manager) &&
                    !WouldCreatePrimaryCycle(positions, manager, position.Id))
                    position.ManagerPositionId = manager;
        }

        private static bool WouldCreatePrimaryCycle(Dictionary<Guid, OrganizationPosition> positions,
            Guid? manager, Guid position)
        {
            // Reject self-references and cycles when turning directory paths into primary reporting links.
            while (manager is Guid id)
            {
                if (id == position) return true;
                manager = positions[id].ManagerPositionId;
            }
            return false;
        }

        internal Dictionary<Guid, OrganizationPosition> PositionsByPerson() =>
            Positions.Where(item => item.PersonId.HasValue).ToDictionary(item => item.PersonId.Value);

        internal int AddOrganizations(OrganizationDocument imported)
        {
            imported.Validate();
            var incoming = imported.Departments.ToDictionary(item => item.Id);
            var existing = IsVirtualRoot ? Departments.FindAll(item => item.Id != RootDepartmentId) : Departments;
            var findDepartment = DirectorySources.Index(existing, item => item.DirectoryId, item => item.SourcePath);
            var roots = imported.IsVirtualRoot ? incoming[imported.RootDepartmentId].Children :
                new List<Guid> { imported.RootDepartmentId };
            var selected = roots.Where(id =>
            {
                var rootDepartment = incoming[id];
                return findDepartment(rootDepartment.DirectoryId, rootDepartment.SourcePath) == null;
            }).ToArray();
            if (selected.Length == 0) return 0;

            // Stop at an existing department so another import cannot overwrite a proposed reorganization.
            var added = new List<OrganizationDepartment>();
            var departmentIds = new Dictionary<Guid, Guid>();
            var pending = new Stack<Guid>(selected.Reverse());
            while (pending.Count > 0)
            {
                Guid id = pending.Pop();
                if (departmentIds.ContainsKey(id)) continue;
                var department = incoming[id];
                var match = findDepartment(department.DirectoryId, department.SourcePath);
                departmentIds.Add(id, match?.Id ?? id);
                if (match != null) continue;
                added.Add(department);
                for (int index = department.Children.Count - 1; index >= 0; index--)
                    pending.Push(department.Children[index]);
            }

            var findPerson = DirectorySources.Index(People, item => item.DirectoryId, item => item.SourcePath);
            // Keep the first fallback match when several people share a sign-in or email address.
            var peopleBySource = new Dictionary<string, OrganizationPerson>(StringComparer.OrdinalIgnoreCase);
            for (int index = People.Count - 1; index >= 0; index--)
            {
                var person = People[index];
                if (person.DirectoryId == Guid.Empty) peopleBySource[PersonSource(person)] = person;
            }
            var people = imported.People.ToDictionary(item => item.Id);
            var positions = imported.Positions.ToDictionary(item => item.Id);
            var occupied = PositionsByPerson();
            var positionIds = new Dictionary<Guid, Guid>();
            var addedPositions = new List<OrganizationPosition>();
            foreach (Guid id in added.SelectMany(item => item.PositionIds).Distinct())
            {
                var position = positions[id];
                if (position.PersonId.HasValue)
                {
                    var person = people[position.PersonId.Value];
                    var match = findPerson(person.DirectoryId, person.SourcePath);
                    if (match == null && person.DirectoryId == Guid.Empty)
                    {
                        string key = PersonSource(person);
                        if (!peopleBySource.TryGetValue(key, out match)) peopleBySource.Add(key, person);
                    }
                    if (match == null)
                    {
                        match = person;
                        People.Add(person);
                    }
                    position.PersonId = match.Id;
                    if (occupied.TryGetValue(match.Id, out var occupiedPosition))
                    {
                        positionIds.Add(id, occupiedPosition.Id);
                        continue;
                    }
                    occupied.Add(match.Id, position);
                }
                positionIds.Add(id, position.Id);
                Positions.Add(position);
                addedPositions.Add(position);
            }

            // Remap imported reporting links before resolving managers by directory path.
            foreach (var position in addedPositions)
            {
                position.ManagerPositionId = position.ManagerPositionId.HasValue &&
                    positionIds.TryGetValue(position.ManagerPositionId.Value, out Guid manager) ? (Guid?)manager : null;
                position.SecondaryManagerPositionIds = position.SecondaryManagerPositionIds
                    .Where(positionIds.ContainsKey).Select(id => positionIds[id]).Distinct().ToList();
            }

            ResolveManagers(addedPositions, occupied);
            foreach (var department in added)
            {
                department.Children = department.Children.Select(id => departmentIds[id]).Distinct().ToList();
                department.Managers = department.Managers.Select(id => positionIds[id]).Distinct().ToList();
                department.Members = department.Members.Select(id => positionIds[id])
                    .Except(department.Managers).ToList();
                Departments.Add(department);
            }

            var root = Departments.Single(item => item.Id == RootDepartmentId);
            if (!IsVirtualRoot && Departments.Count == added.Count + 1 && root.Children.Count == 0 &&
                root.Managers.Count == 0 && root.Members.Count == 0 && root.Notes.Length == 0 &&
                Name == DefaultName)
            {
                root.Name = Name = CombinedName;
                IsVirtualRoot = true;
            }
            else if (!IsVirtualRoot) root = WrapRoot();
            root.Children.AddRange(selected.Select(id => departmentIds[id]));
            if (imported.Legend.Count > 0)
            {
                var known = new HashSet<(string, string)>(Legend.Select(entry => (entry.Key, entry.Value)));
                foreach (var entry in imported.Legend)
                    if (known.Add((entry.Key, entry.Value))) Legend.Add(entry);
            }
            Validate();
            return selected.Length;
        }

        internal OrganizationDepartment WrapRoot()
        {
            var combined = new OrganizationDepartment { Name = CombinedName };
            combined.Children.Add(RootDepartmentId);
            foreach (var view in SavedViews)
                if (view.FocusPath.Count > 0 && view.FocusPath[0] == RootDepartmentId)
                    view.FocusPath.Insert(0, combined.Id);
            Departments.Insert(0, combined);
            RootDepartmentId = combined.Id;
            IsVirtualRoot = true;
            return combined;
        }

        private static string PersonSource(OrganizationPerson person)
        {
            string address = string.IsNullOrWhiteSpace(person.UserPrincipalName) ?
                person.Email : person.UserPrincipalName;
            return !string.IsNullOrWhiteSpace(address) ? "address:" + address : "id:" + person.Id;
        }

        internal HashSet<Guid> DepartmentSubtreeIds(Guid id,
            Dictionary<Guid, OrganizationDepartment> departments = null)
        {
            if (departments == null) departments = Departments.ToDictionary(item => item.Id);
            var pending = new Stack<Guid>();
            pending.Push(id);
            var seen = new HashSet<Guid>();
            while (pending.Count > 0)
            {
                Guid current = pending.Pop();
                if (!seen.Add(current)) continue;
                foreach (Guid child in departments[current].Children) pending.Push(child);
            }
            return seen;
        }

        internal Func<Guid, Guid?, string> DepartmentMoveValidator(Guid id, Guid sourceId)
        {
            var departments = Departments.ToDictionary(item => item.Id);
            bool valid = id != RootDepartmentId && departments.ContainsKey(id) &&
                departments.TryGetValue(sourceId, out var source) && source.Children.Contains(id);
            HashSet<Guid> subtree = null;
            HashSet<Guid> movedPositions = null;
            Dictionary<Guid, OrganizationPosition> positions = null;
            return (targetId, managerId) =>
            {
                if (!valid || !departments.TryGetValue(targetId, out var target))
                    return "This container cannot be moved.";
                if (sourceId == targetId || target.Children.Contains(id))
                    return "The container is already under this parent.";
                if (subtree == null) subtree = DepartmentSubtreeIds(id, departments);
                if (subtree.Contains(targetId))
                    return "A container cannot be moved into its own subtree.";
                if (!managerId.HasValue) return null;
                if (!target.HasPosition(managerId.Value))
                    return "The new manager must belong to the destination container.";

                // Only a drop onto a person changes the reporting lines of the moved subtree.
                if (movedPositions == null)
                {
                    movedPositions = new HashSet<Guid>(subtree.SelectMany(child => departments[child].PositionIds));
                    positions = Positions.ToDictionary(item => item.Id);
                }
                return ReportingAncestors(managerId.Value, positions).Any(movedPositions.Contains) ?
                    "A subtree cannot report to someone in that subtree or one of their reports." : null;
            };
        }

        internal string DepartmentMoveError(Guid id, Guid sourceId, Guid targetId, Guid? managerId) =>
            DepartmentMoveValidator(id, sourceId)(targetId, managerId);

        internal bool MoveDepartment(Guid id, Guid sourceId, Guid targetId, Guid? managerId)
        {
            string error = DepartmentMoveError(id, sourceId, targetId, managerId);
            if (error != null) throw new InvalidOperationException(error);

            // Change external reporting lines only when a new manager is explicitly selected.
            if (managerId.HasValue)
            {
                var departments = Departments.ToDictionary(item => item.Id);
                var movedPositions = new HashSet<Guid>(DepartmentSubtreeIds(id, departments)
                    .SelectMany(child => departments[child].PositionIds));
                foreach (var position in Positions.Where(item => movedPositions.Contains(item.Id)))
                    if (!position.ManagerPositionId.HasValue ||
                        !movedPositions.Contains(position.ManagerPositionId.Value))
                        position.SetPrimaryManager(managerId);
            }
            Departments.Single(item => item.Id == sourceId).Children.Remove(id);
            var target = Departments.Single(item => item.Id == targetId);
            target.Children.Add(id);
            target.PromoteManager(managerId);
            Validate();
            return true;
        }

        internal Func<Guid, Guid?, string> PositionMoveValidator(Guid id, Guid sourceId)
        {
            var placements = Departments.ToDictionary(item => item.Id, item => new HashSet<Guid>(item.PositionIds));
            var positions = Positions.ToDictionary(item => item.Id);
            positions.TryGetValue(id, out var position);
            bool valid = position != null && placements.TryGetValue(sourceId, out var source) && source.Contains(id);
            return (targetId, managerId) =>
            {
                if (!valid || !placements.TryGetValue(targetId, out var target))
                    return "This position cannot be moved.";
                if (sourceId != targetId && target.Contains(id))
                    return "This position is already in the destination container.";
                if (sourceId == targetId && (!managerId.HasValue || position.ManagerPositionId == managerId))
                    return "This position already has this container and manager.";
                if (managerId.HasValue && !target.Contains(managerId.Value))
                    return "The new manager must belong to the destination container.";
                if (managerId.HasValue && ReportingAncestors(managerId.Value, positions).Contains(id))
                    return "A person cannot report to themselves or one of their reports.";
                return null;
            };
        }

        internal string PositionMoveError(Guid id, Guid sourceId, Guid targetId, Guid? managerId) =>
            PositionMoveValidator(id, sourceId)(targetId, managerId);

        internal bool MovePosition(Guid id, Guid sourceId, Guid targetId, Guid? managerId)
        {
            string error = PositionMoveError(id, sourceId, targetId, managerId);
            if (error != null) throw new InvalidOperationException(error);
            var target = Departments.Single(item => item.Id == targetId);
            if (sourceId != targetId)
            {
                var source = Departments.Single(item => item.Id == sourceId);
                bool manager = source.Managers.Remove(id);
                if (!manager) source.Members.Remove(id);
                (manager ? target.Managers : target.Members).Add(id);
            }
            if (managerId.HasValue) Positions.Single(item => item.Id == id).SetPrimaryManager(managerId);
            target.PromoteManager(managerId);
            Validate();
            return true;
        }

        // Blank controls can represent missing values. Normalize only text the user changed.
        private static string Edited(string previous, string value) =>
            (previous ?? "") == value ? previous : value?.Trim();

        internal bool SaveDepartment(Guid id, string name, string notes, Guid? parentId, Guid? sourceParentId)
        {
            var department = Departments.FirstOrDefault(item => item.Id == id);
            name = Edited(department?.Name, name);
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("Enter a container name.");
            var parent = parentId.HasValue ? Departments.FirstOrDefault(item => item.Id == parentId) : null;
            if (id == RootDepartmentId)
            {
                if (department.Name != name) Name = name;
            }
            else if (parent == null) throw new InvalidOperationException("Choose a parent container.");
            else if (department == null)
            {
                department = new OrganizationDepartment { Id = id };
                Departments.Add(department);
                parent.Children.Add(id);
            }
            else if (sourceParentId != parent.Id)
                MoveDepartment(id, sourceParentId ?? Guid.Empty, parent.Id, null);
            department.Name = name;
            department.NotesText = notes;
            Validate();
            return true;
        }

        private static IEnumerable<Guid> ReportingAncestors(Guid id, Dictionary<Guid, OrganizationPosition> positions)
        {
            var pending = new Stack<Guid>();
            pending.Push(id);
            var seen = new HashSet<Guid>();
            while (pending.Count > 0)
            {
                Guid current = pending.Pop();
                if (!seen.Add(current)) continue;
                yield return current;
                var position = positions[current];
                if (position.ManagerPositionId.HasValue) pending.Push(position.ManagerPositionId.Value);
                foreach (Guid manager in position.SecondaryManagerPositionIds) pending.Push(manager);
            }
        }

        internal bool SavePosition(Guid departmentId, Guid? sourceDepartmentId, OrganizationPosition edited,
            OrganizationPerson person, bool departmentManager)
        {
            var department = Departments.FirstOrDefault(item => item.Id == departmentId);
            if (department == null) throw new InvalidOperationException("Choose a container.");
            if (person == null && string.IsNullOrWhiteSpace(edited.Title))
                throw new InvalidOperationException("Enter a job title for the vacant position.");
            if (person != null && string.IsNullOrWhiteSpace(person.Name))
                throw new InvalidOperationException("Enter the person's name.");
            if (person != null && !string.IsNullOrWhiteSpace(person.Email) &&
                UserStruct.ValidateAddress(person.Email.Trim()).Length == 0)
                throw new InvalidOperationException("Enter a valid email address, or leave it blank.");

            var position = Positions.FirstOrDefault(item => item.Id == edited.Id);
            if (position == null)
            {
                position = new OrganizationPosition { Id = edited.Id };
                Positions.Add(position);
            }
            else
            {
                // Moving one placement leaves the position's other department memberships intact.
                var source = Departments.FirstOrDefault(item => item.Id == sourceDepartmentId);
                if (source == null || !source.HasPosition(position.Id))
                    throw new InvalidOperationException("The position's current container is missing.");
                if (source.Id != department.Id)
                {
                    if (department.HasPosition(position.Id))
                        throw new InvalidOperationException("This position is already in the destination container.");
                    if (!source.Managers.Remove(position.Id)) source.Members.Remove(position.Id);
                }
            }

            // Preserve directory identities when editing imported people, and remove only a displaced occupant.
            Guid? previousPerson = position.PersonId;
            if (person != null)
            {
                var occupant = People.FirstOrDefault(item => item.Id == person.Id);
                if (occupant == null)
                {
                    occupant = new OrganizationPerson
                    {
                        Id = person.Id, DirectoryId = person.DirectoryId, SourcePath = person.SourcePath,
                        EmployeeNumber = person.EmployeeNumber, AdditionalAttributes = person.AdditionalAttributes
                    };
                    People.Add(occupant);
                }
                occupant.Name = Edited(occupant.Name, person.Name);
                if (!string.IsNullOrWhiteSpace(person.DisplayName))
                    occupant.DisplayName = Edited(occupant.DisplayName, person.DisplayName);
                else if (previousPerson != person.Id || !string.IsNullOrWhiteSpace(occupant.DisplayName))
                    occupant.DisplayName = occupant.Name;
                occupant.Email = Edited(occupant.Email, person.Email);
                occupant.Telephone = Edited(occupant.Telephone, person.Telephone);
                occupant.Company = Edited(occupant.Company, person.Company);
                occupant.Site = Edited(occupant.Site, person.Site);
                occupant.Location = Edited(occupant.Location, person.Location);
                occupant.UserPrincipalName = Edited(occupant.UserPrincipalName, person.UserPrincipalName);
                occupant.SipAddress = Edited(occupant.SipAddress, person.SipAddress);
            }

            // The directory manager belongs to the occupant. The chart's reporting line belongs to the job.
            position.PersonId = person?.Id;
            if (previousPerson != position.PersonId)
            {
                position.SourceManagerPath = person == null ? "" : edited.SourceManagerPath;
                if (previousPerson.HasValue) People.RemoveAll(item => item.Id == previousPerson);
            }
            position.Title = Edited(position.Title, edited.Title);
            position.ManagerPositionId = edited.ManagerPositionId;
            position.SecondaryManagerPositionIds = edited.SecondaryManagerPositionIds.ToList();
            (departmentManager ? department.Members : department.Managers).Remove(position.Id);
            var placement = departmentManager ? department.Managers : department.Members;
            if (!placement.Contains(position.Id)) placement.Add(position.Id);
            Validate();
            return true;
        }

        internal bool RemoveDepartment(Guid id)
        {
            if (id == RootDepartmentId) throw new InvalidOperationException("The root container cannot be removed.");
            var departments = Departments.ToDictionary(item => item.Id);
            var removed = DepartmentSubtreeIds(id, departments);
            foreach (var department in Departments) department.Children.Remove(id);

            // Shared subdepartments and positions remain when another part of the chart still uses them.
            removed.ExceptWith(DepartmentSubtreeIds(RootDepartmentId, departments));
            Departments.RemoveAll(item => removed.Contains(item.Id));
            var unplaced = new HashSet<Guid>(removed.SelectMany(child => departments[child].PositionIds));
            unplaced.ExceptWith(Departments.SelectMany(item => item.PositionIds));
            RemovePositions(unplaced);
            Validate();
            return true;
        }

        internal bool RemovePosition(Guid id)
        {
            if (!Positions.Any(item => item.Id == id)) return false;
            RemovePositions(new HashSet<Guid> { id });
            Validate();
            return true;
        }

        internal void RemovePositions(HashSet<Guid> ids)
        {
            if (ids.Count == 0) return;
            var people = new HashSet<Guid>();
            Positions.RemoveAll(item =>
            {
                if (!ids.Contains(item.Id)) return false;
                if (item.PersonId is Guid person) people.Add(person);
                return true;
            });

            // Remove references from all surviving placements and reporting lines.
            Predicate<Guid> removed = ids.Contains;
            foreach (var department in Departments)
            {
                department.Managers.RemoveAll(removed);
                department.Members.RemoveAll(removed);
            }
            foreach (var position in Positions)
            {
                if (position.ManagerPositionId.HasValue && ids.Contains(position.ManagerPositionId.Value))
                    position.ManagerPositionId = null;
                position.SecondaryManagerPositionIds.RemoveAll(removed);
            }
            if (people.Count > 0) People.RemoveAll(item => people.Contains(item.Id));
        }

        internal OrgLevelConstruction.OrgLevel ToChart(OrgLevelConstruction.OrgLevel beforeMove = null)
        {
            Validate();
            var textRules = DisplayNameRules.LoadText();
            var ribbons = CustomRibbons.Load();
            if (!textRules.HasDisplayReplacements) textRules = null;
            if (ribbons.Fields.Count == 0) ribbons = null;
            var people = People.ToDictionary(person => person.Id);
            var positions = Positions.ToDictionary(position => position.Id);
            var users = new Dictionary<Guid, UserStruct>(Positions.Count);
            Dictionary<Guid, UserStruct> previous = null;
            if (beforeMove != null && beforeMove.TextRules?.Definition == textRules?.Definition &&
                beforeMove.Ribbons?.Definition == ribbons?.Definition)
            {
                ribbons = beforeMove.Ribbons;
                textRules = beforeMove.TextRules;
                previous = new Dictionary<Guid, UserStruct>();
                foreach (var level in OrgLevelConstruction.Levels(beforeMove))
                    foreach (var user in level.Positions) previous[user.PositionId] = user;
            }

            // A move changes placements and reporting links. Keep people whose entire reporting chain still matches.
            UserStruct Project(Guid id)
            {
                if (users.TryGetValue(id, out var user)) return user;
                var position = positions[id];
                var manager = position.ManagerPositionId.HasValue ? Project(position.ManagerPositionId.Value) : null;
                var secondary = position.SecondaryManagerPositionIds.Count == 0 ? Array.Empty<UserStruct>() :
                    position.SecondaryManagerPositionIds.Select(Project).ToArray();
                if (previous != null && previous.TryGetValue(id, out user) && user.Manager == manager &&
                    (user.SecondaryManagers == secondary || user.SecondaryManagers.SequenceEqual(secondary)))
                    return users[id] = user;

                OrganizationPerson person = position.PersonId.HasValue ? people[position.PersonId.Value] : null;
                user = new UserStruct
                {
                    DirectoryId = person?.Id ?? Guid.Empty, Name = person?.Name, PositionId = position.Id,
                    DisplayName = person == null ? OrganizationPosition.VacantLabel(position.Title) :
                        person.Label ?? "",
                    Title = position.Title, UserPrincipalName = person?.UserPrincipalName,
                    Email = person?.Email, Telephone = person?.Telephone, EmployeeNumber = person?.EmployeeNumber,
                    Company = person?.Company, Site = person?.Site, Location = person?.Location,
                    SipAddress = person?.SipAddress, IsVacant = person == null,
                    AdditionalAttributes = person?.AdditionalAttributes,
                    Manager = manager, ReportingManager = manager?.DisplayName, SecondaryManagers = secondary
                };
                if (textRules != null) user.FormatForDisplay(textRules);
                ribbons?.Project(user);
                return users[id] = user;
            }

            // A person can supervise others without a manager title or a designated container role.
            var supervisors = new HashSet<Guid>();
            foreach (var position in Positions)
            {
                Project(position.Id);
                if (position.ManagerPositionId is Guid manager) supervisors.Add(manager);
            }

            // Project departments afresh so pruning and shared placements follow the edited memberships.
            var levels = Departments.ToDictionary(department => department.Id, department =>
                new OrgLevelConstruction.OrgLevel
                {
                    Description = department.Name, DisplayCaption = textRules?.Format("Department", department.Name),
                    Path = department.Id.ToString(), DocumentId = department.Id, Notes = department.Notes,
                    IsVirtualRoot = IsVirtualRoot && department.Id == RootDepartmentId
                });
            var localContainers = new HashSet<OrgLevelConstruction.OrgLevel>();
            var legend = Legend.Select(entry => new KeyValuePair<string, string>(entry.Key, entry.Value)).ToArray();
            var displayLegend = textRules != null ? legend.Select(entry =>
                new KeyValuePair<string, string>(textRules.Format("Legend", entry.Key),
                    textRules.Format("Legend", entry.Value))).ToArray() : null;
            foreach (var department in Departments)
            {
                var level = levels[department.Id];
                bool local = department.DirectoryId == Guid.Empty && string.IsNullOrWhiteSpace(department.SourcePath);
                if (local) localContainers.Add(level);
                foreach (Guid id in department.Children) level.oSubs.Add(levels[id]);
                foreach (Guid id in department.Managers) level.oManagers.Add(users[id]);

                // Ignore permission-only AD placements on the chart while retaining them for directory reviews.
                var members = local || department.Members.Count == 0 ? null : new HashSet<Guid>(department.PositionIds);
                foreach (Guid id in department.Members)
                {
                    var user = users[id];
                    if (members != null && !user.IsVacant && user.Manager?.IsVacant == false &&
                        !supervisors.Contains(id) && !members.Contains(user.Manager.PositionId)) continue;
                    level.oReports.Add(user);
                }
                level.Legend = legend;
                level.DisplayLegend = displayLegend;
                level.TextRules = textRules;
                level.Ribbons = ribbons;
            }

            // Locally authored containers are available for placing their first position.
            var root = levels[RootDepartmentId];
            OrgLevelConstruction.PruneEmptyGroups(root, localContainers.Contains);
            displayRules = root.TextRules;
            return root.IsVirtualRoot && root.oSubs.Count == 1 &&
                root.oManagers.Count == 0 && root.oReports.Count == 0 && root.Notes.Length == 0 ? root.oSubs[0] : root;
        }
    }

    public sealed class OrganizationDepartment
    {
        public Guid Id = Guid.NewGuid();
        public Guid DirectoryId;
        public string Name = "";
        public string SourcePath = "";
        public string[] Notes = Array.Empty<string>();
        public List<Guid> Children = new List<Guid>();
        public List<Guid> Managers = new List<Guid>();
        public List<Guid> Members = new List<Guid>();
        internal IEnumerable<Guid> PositionIds => Managers.Count == 0 ? Members :
            Members.Count == 0 ? Managers : Managers.Concat(Members);
        internal bool HasPosition(Guid id) => Managers.Contains(id) || Members.Contains(id);

        internal void PromoteManager(Guid? manager)
        {
            if (manager is Guid id && Members.Remove(id)) Managers.Add(id);
        }

        private static readonly char[] LineBreaks = { '\r', '\n' };
        internal string NotesText
        {
            get => string.Join(Environment.NewLine, Notes);
            set => Notes = value.Split(LineBreaks, StringSplitOptions.RemoveEmptyEntries)
                .Where(line => !string.IsNullOrWhiteSpace(line)).ToArray();
        }
    }

    public sealed class OrganizationPerson
    {
        internal static readonly (FieldInfo Field, string Label)[] TextFields = typeof(OrganizationPerson).GetFields()
            .Where(field => field.FieldType == typeof(string))
            .Select(field => (field, FieldLabel(field.Name))).ToArray();

        private static string FieldLabel(string field)
        {
            switch (field)
            {
                case nameof(DisplayName): return "Display Name";
                case nameof(Location): return "Office";
                case nameof(EmployeeNumber): return "Employee Number";
                case nameof(SourcePath): return "Directory Path";
                case nameof(UserPrincipalName): return "User Principal Name";
                case nameof(SipAddress): return "SIP Address";
                default: return field;
            }
        }

        public Guid Id = Guid.NewGuid();
        public Guid DirectoryId;
        public string SourcePath = "";
        public string Name = "";
        public string DisplayName = "";
        internal string Label => string.IsNullOrWhiteSpace(DisplayName) ? Name : DisplayName;
        public string UserPrincipalName = "";
        public string Email = "";
        public string Telephone = "";
        public string EmployeeNumber;
        public string Company = "";
        public string Site = "";
        public string Location = "";
        public string SipAddress = "";
        public Dictionary<string, string[]> AdditionalAttributes;

        internal void ValidateAttributes()
        {
            // Restore LDAP key comparison after JSON deserialization, rejecting case-only duplicates.
            var normalized = AdditionalAttributes.Comparer == StringComparer.OrdinalIgnoreCase ? null :
                new Dictionary<string, string[]>(AdditionalAttributes.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var pair in AdditionalAttributes)
            {
                if (!DirectoryAttributes.IsAttributeName(pair.Key) || pair.Value == null ||
                    Array.IndexOf(pair.Value, null) >= 0 || normalized?.ContainsKey(pair.Key) == true)
                    throw new InvalidDataException("A person has an invalid or duplicate directory attribute.");
                normalized?.Add(pair.Key, pair.Value);
            }
            if (normalized != null) AdditionalAttributes = normalized;
            if (EmployeeNumber == null)
                EmployeeNumber = AttributeValues(DirectoryAttributes.EmployeeIdAttribute).FirstOrDefault();
        }

        // Give the imported person a new identity and dictionary. The attribute value arrays remain shared.
        internal OrganizationPerson CopyForImport()
        {
            var copy = (OrganizationPerson)MemberwiseClone();
            copy.Id = Guid.NewGuid();
            if (AdditionalAttributes != null)
                copy.AdditionalAttributes = new Dictionary<string, string[]>(AdditionalAttributes,
                    StringComparer.OrdinalIgnoreCase);
            return copy;
        }

        internal string[] AttributeValues(string name) =>
            AdditionalAttributes != null && AdditionalAttributes.TryGetValue(name, out var values) ?
                values : Array.Empty<string>();
    }

    public sealed class OrganizationPosition
    {
        public Guid Id = Guid.NewGuid();
        public string Title = "";
        public Guid? PersonId;
        public Guid? ManagerPositionId;
        public List<Guid> SecondaryManagerPositionIds = new List<Guid>();
        public string SourceManagerPath = "";

        internal void SetPrimaryManager(Guid? manager)
        {
            ManagerPositionId = manager;
            if (manager.HasValue) SecondaryManagerPositionIds.Remove(manager.Value);
        }

        internal string Label(Dictionary<Guid, OrganizationPerson> people, bool includeTitle = false)
        {
            if (!PersonId.HasValue) return VacantLabel(Title);
            string name = people[PersonId.Value].Label;
            return includeTitle && !string.IsNullOrWhiteSpace(Title) ? name + " — " + Title : name;
        }

        internal static string VacantLabel(string title) =>
            (string.IsNullOrWhiteSpace(title) ? "Position" : title) + " (Vacant)";
    }

    public sealed class OrganizationLegendEntry
    {
        public string Key = "";
        public string Value = "";
    }

    public sealed class OrganizationView
    {
        internal const int MaximumNameLength = 80;
        public string Name = "";
        public string Layout = nameof(OrgLayoutStyle.VerticalTree);
        public Guid? FocusedPositionId;
        public List<Guid> FocusPath = new List<Guid>();
        public List<Guid> CollapsedDepartments = new List<Guid>();
        public int VisibleLevels = int.MaxValue;
        public string Company;
        public string Site;
        public Dictionary<string, string> AttributeFilters;
        public int Occupancy;
        public bool ShowDottedLines = true;
        public double Zoom = 1;
        public double HorizontalOffset;
        public double VerticalOffset;

        internal bool IsValid()
        {
            const int levels = OrganizationDocument.MaximumDepth + 1;
            if (string.IsNullOrWhiteSpace(Name) || Name.Length > MaximumNameLength ||
                !Enum.IsDefined(typeof(OrgLayoutStyle), Layout ?? "")) return false;
            if (FocusPath == null || FocusPath.Count > levels || CollapsedDepartments == null ||
                CollapsedDepartments.Count > OrganizationDocument.MaximumRecords || VisibleLevels < 1 ||
                VisibleLevels > levels && VisibleLevels != int.MaxValue) return false;
            if (Occupancy < 0 || Occupancy > 2 || AttributeFilters != null &&
                (AttributeFilters.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || pair.Value == null) ||
                AttributeFilters.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != AttributeFilters.Count))
                return false;
            return Zoom > 0 && Zoom <= 5 &&
                !double.IsNaN(HorizontalOffset) && !double.IsInfinity(HorizontalOffset) &&
                !double.IsNaN(VerticalOffset) && !double.IsInfinity(VerticalOffset);
        }
    }
}
