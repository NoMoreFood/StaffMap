using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace StaffMap
{
    internal sealed class OrganizationChange
    {
        public string Change { get; set; }
        public string Item { get; set; }
        public string Before { get; set; }
        public string After { get; set; }
    }

    internal static class OrganizationComparison
    {
        private static readonly (FieldInfo Field, string Label)[] TextFields = OrganizationPerson.TextFields
            .Select(field => (field, field.Name == nameof(OrganizationPerson.Location) ? "Office" :
                Regex.Replace(field.Name, "(?<=[a-z])([A-Z])", " $1"))).ToArray();

        internal static List<OrganizationChange> Compare(OrganizationDocument before, OrganizationDocument after)
        {
            before.Validate();
            after.Validate();
            var changes = new List<OrganizationChange>();
            var oldPeople = before.People.ToDictionary(item => item.Id);
            var newPeople = after.People.ToDictionary(item => item.Id);
            var oldDepartments = before.Departments.ToDictionary(item => item.Id);
            var newDepartments = after.Departments.ToDictionary(item => item.Id);
            var oldPositions = before.Positions.ToDictionary(item => item.Id);
            var newPositions = after.Positions.ToDictionary(item => item.Id);

            // Match directory identities before comparing relationships so independent imports remain comparable.
            var departmentMap = Match(oldDepartments, newDepartments,
                item => DirectoryKey(item.DirectoryId, "path:", item.SourcePath));
            var personMap = Match(oldPeople, newPeople,
                item => DirectoryKey(item.DirectoryId, "upn:", item.UserPrincipalName));
            var positionMap = Match(oldPositions, newPositions, item => Mapped(item.PersonId, personMap)?.ToString(),
                item => item.PersonId?.ToString());
            Func<Guid, Guid> mapDepartment = id => Mapped(id, departmentMap);
            Func<Guid, Guid> mapPosition = id => Mapped(id, positionMap);
            Func<(Guid Department, bool Manager), (Guid, bool)> mapPlacement =
                item => (mapDepartment(item.Department), item.Manager);
            var oldParents = Parents(before);
            var newParents = Parents(after);
            var oldPlacements = Placements(before);
            var newPlacements = Placements(after);

            void Add(string kind, string item, string previous, string current) =>
                changes.Add(new OrganizationChange { Change = kind, Item = item, Before = previous, After = current });
            void Changed(string kind, string item, string previous, string current)
            {
                if (!string.Equals(previous ?? "", current ?? "", StringComparison.Ordinal))
                    Add(kind, item, previous, current);
            }

            Changed("Organization Name", after.Name, before.Name, after.Name);
            Changed("Virtual Root", after.Name, before.IsVirtualRoot.ToString(), after.IsVirtualRoot.ToString());
            foreach (var previous in before.Departments)
            {
                if (!departmentMap.TryGetValue(previous.Id, out Guid id))
                {
                    Add("Removed Container", previous.Name, previous.Name, "");
                    continue;
                }
                var current = newDepartments[id];
                Changed("Container Name", current.Name, previous.Name, current.Name);
                if (!previous.Notes.SequenceEqual(current.Notes))
                    Add("Container Notes", current.Name, previous.NotesText, current.NotesText);
                if (previous.DirectoryId != current.DirectoryId)
                    Add("Container Directory ID", current.Name, DirectorySources.FormatId(previous.DirectoryId),
                        DirectorySources.FormatId(current.DirectoryId));
                Changed("Container Directory Path", current.Name, previous.SourcePath, current.SourcePath);
                var previousParents = oldParents[previous.Id];
                var currentParents = newParents[id];
                if (!Equivalent(previousParents, currentParents, mapDepartment))
                    Add("Container Parent", current.Name, Names(previousParents, oldDepartments, item => item.Name),
                        Names(currentParents, newDepartments, item => item.Name));
            }
            foreach (var current in Unmatched(newDepartments, departmentMap.Values))
                Add("Added Container", current.Name, "", current.Name);

            foreach (var previous in before.Positions)
            {
                if (!positionMap.TryGetValue(previous.Id, out Guid id))
                {
                    string previousLabel = Label(previous, oldPeople);
                    Add("Removed Position", previousLabel, Describe(previous, previousLabel), "");
                    continue;
                }
                var current = newPositions[id];
                string label = Label(current, newPeople);
                Changed("Title", label, previous.Title, current.Title);
                Changed("Directory Manager Path", label, previous.SourceManagerPath, current.SourceManagerPath);
                if (Mapped(previous.PersonId, personMap) != current.PersonId)
                    Add("Occupant", label, previous.PersonId.HasValue ? oldPeople[previous.PersonId.Value].Label :
                        "Vacant", current.PersonId.HasValue ? label : "Vacant");
                if (Mapped(previous.ManagerPositionId, positionMap) != current.ManagerPositionId)
                    Add("Reporting Manager", label, ManagerLabel(previous.ManagerPositionId, oldPositions, oldPeople),
                        ManagerLabel(current.ManagerPositionId, newPositions, newPeople));
                if (!Equivalent(previous.SecondaryManagerPositionIds, current.SecondaryManagerPositionIds, mapPosition))
                    Add("Dotted-Line Managers", label,
                        Names(previous.SecondaryManagerPositionIds, oldPositions, item => Label(item, oldPeople)),
                        Names(current.SecondaryManagerPositionIds, newPositions, item => Label(item, newPeople)));
                var previousPlacements = oldPlacements[previous.Id];
                var currentPlacements = newPlacements[id];
                if (!Equivalent(previousPlacements, currentPlacements, mapPlacement))
                    Add("Transfer / Role", label, PlacementNames(previousPlacements, oldDepartments),
                        PlacementNames(currentPlacements, newDepartments));
            }
            foreach (var current in Unmatched(newPositions, positionMap.Values))
            {
                string label = Label(current, newPeople);
                Add("Added Position", label, "", Describe(current, label));
            }

            // Position changes already describe their occupants. Report unmatched, unassigned people separately.
            foreach (var person in Unmatched(oldPeople, personMap.Keys, before.Positions))
                Add("Removed Person", person.Label, person.Label, "");
            foreach (var person in Unmatched(newPeople, personMap.Values, after.Positions))
                Add("Added Person", person.Label, "", person.Label);
            foreach (var pair in personMap)
            {
                var previous = oldPeople[pair.Key];
                var current = newPeople[pair.Value];
                string label = current.Label;
                if (previous.DirectoryId != current.DirectoryId)
                    Add("Directory ID", label, DirectorySources.FormatId(previous.DirectoryId),
                        DirectorySources.FormatId(current.DirectoryId));
                foreach (var item in TextFields)
                    Changed(item.Label, label, (string)item.Field.GetValue(previous),
                        (string)item.Field.GetValue(current));
                var oldKeys = previous.AdditionalAttributes?.Keys;
                var newKeys = current.AdditionalAttributes?.Keys;
                if (oldKeys == null && newKeys == null) continue;
                var attributes = oldKeys == null || newKeys == null ? oldKeys ?? newKeys :
                    oldKeys.Union(newKeys, StringComparer.OrdinalIgnoreCase);
                foreach (var attribute in attributes)
                {
                    var beforeValues = previous.AttributeValues(attribute);
                    var afterValues = current.AttributeValues(attribute);
                    if (!beforeValues.SequenceEqual(afterValues))
                        Add(attribute, label, string.Join(", ", beforeValues), string.Join(", ", afterValues));
                }
            }
            Changed("Legend", after.Name, LegendText(before), LegendText(after));
            return changes;
        }

        private static string LegendText(OrganizationDocument document) =>
            string.Join("\n", document.Legend.Select(item => item.Key + " = " + item.Value));

        private static string DirectoryKey(Guid id, string prefix, string fallback)
        {
            if (id != Guid.Empty) return "directory:" + id;
            return string.IsNullOrWhiteSpace(fallback) ? null : prefix + fallback;
        }

        private static Dictionary<Guid, Guid> Match<T>(Dictionary<Guid, T> before, Dictionary<Guid, T> after,
            Func<T, string> oldKey, Func<T, string> newKey = null)
        {
            // Project IDs take precedence. Only unmatched records on both sides need fallback keys.
            var result = new Dictionary<Guid, Guid>(Math.Min(before.Count, after.Count));
            foreach (Guid id in before.Keys)
                if (after.ContainsKey(id)) result.Add(id, id);
            if (result.Count == before.Count || result.Count == after.Count) return result;

            // An empty ID marks a key shared by multiple unmatched records on the same side.
            Dictionary<string, Guid> Candidates(Dictionary<Guid, T> records, Dictionary<Guid, T> other,
                Func<T, string> key)
            {
                var candidates = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
                foreach (var pair in records)
                {
                    if (other.ContainsKey(pair.Key)) continue;
                    string identity = key(pair.Value);
                    if (identity != null)
                        candidates[identity] = candidates.ContainsKey(identity) ? Guid.Empty : pair.Key;
                }
                return candidates;
            }
            var available = Candidates(after, before, newKey ?? oldKey);
            foreach (var pair in Candidates(before, after, oldKey))
                if (pair.Value != Guid.Empty && available.TryGetValue(pair.Key, out Guid id) && id != Guid.Empty)
                    result.Add(pair.Value, id);
            return result;
        }

        private static IEnumerable<T> Unmatched<T>(Dictionary<Guid, T> records, ICollection<Guid> matched,
            List<OrganizationPosition> occupied = null)
        {
            if (matched.Count == records.Count) yield break;
            var excluded = new HashSet<Guid>(matched);
            if (occupied != null)
                foreach (var position in occupied)
                    if (position.PersonId is Guid person) excluded.Add(person);
            foreach (var pair in records)
                if (!excluded.Contains(pair.Key)) yield return pair.Value;
        }

        private static Guid Mapped(Guid id, Dictionary<Guid, Guid> map) =>
            map.TryGetValue(id, out Guid mapped) ? mapped : id;
        private static Guid? Mapped(Guid? id, Dictionary<Guid, Guid> map) =>
            id.HasValue ? Mapped(id.Value, map) : (Guid?)null;

        private static bool Equivalent<T>(List<T> before, List<T> after, Func<T, T> map) where T : IEquatable<T>
        {
            // Validation guarantees distinct links. Most positions have one placement and no dotted-line managers.
            if (before.Count != after.Count) return false;
            if (before.Count == 0) return true;
            if (before.Count == 1) return map(before[0]).Equals(after[0]);
            return new HashSet<T>(before.Select(map)).SetEquals(after);
        }

        private static string SortedNames(IEnumerable<string> names) =>
            string.Join("; ", names.OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase));

        private static string Names<T>(IEnumerable<Guid> ids, Dictionary<Guid, T> records, Func<T, string> name) =>
            SortedNames(ids.Select(id => name(records[id])));

        private static string ManagerLabel(Guid? manager, Dictionary<Guid, OrganizationPosition> positions,
            Dictionary<Guid, OrganizationPerson> people) => manager is Guid id ? Label(positions[id], people) : "";

        private static string Label(OrganizationPosition position, Dictionary<Guid, OrganizationPerson> people) =>
            position.PersonId.HasValue ? people[position.PersonId.Value].Label :
                OrganizationPosition.VacantLabel(position.Title);
        private static string Describe(OrganizationPosition position, string label) =>
            label + (string.IsNullOrWhiteSpace(position.Title) ? "" : " — " + position.Title);

        private static Dictionary<Guid, List<Guid>> Parents(OrganizationDocument document)
        {
            var parents = document.Departments.ToDictionary(item => item.Id, item => new List<Guid>());
            foreach (var department in document.Departments)
                foreach (Guid child in department.Children) parents[child].Add(department.Id);
            return parents;
        }

        private static Dictionary<Guid, List<(Guid Department, bool Manager)>> Placements(OrganizationDocument document)
        {
            var placements = document.Positions.ToDictionary(item => item.Id,
                item => new List<(Guid, bool)>());
            foreach (var department in document.Departments)
            {
                foreach (Guid id in department.Managers) placements[id].Add((department.Id, true));
                foreach (Guid id in department.Members) placements[id].Add((department.Id, false));
            }
            return placements;
        }

        private static string PlacementNames(IEnumerable<(Guid Department, bool Manager)> placements,
            Dictionary<Guid, OrganizationDepartment> departments) => SortedNames(placements.Select(item =>
                departments[item.Department].Name + (item.Manager ? " (Manager)" : " (Member)")));
    }
}
