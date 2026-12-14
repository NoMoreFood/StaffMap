using System;
using System.Collections.Generic;

namespace StaffMap
{
    internal static class DirectorySources
    {
        internal const string LdapPrefix = "LDAP://";

        internal static string FormatId(Guid id) => id == Guid.Empty ? "" : id.ToString();

        internal static string StripLdapPrefix(string path) =>
            path.StartsWith(LdapPrefix, StringComparison.OrdinalIgnoreCase) ? path.Substring(LdapPrefix.Length) : path;

        internal static string PathKey(string path) => StripLdapPrefix(path ?? "").Replace("\\/", "/");

        private static bool SameSource(Guid first, string firstPath, Guid second, string secondPath)
        {
            if (first != Guid.Empty && second != Guid.Empty) return first == second;
            return !string.IsNullOrWhiteSpace(firstPath) && !string.IsNullOrWhiteSpace(secondPath) &&
                string.Equals(PathKey(firstPath), PathKey(secondPath), StringComparison.OrdinalIgnoreCase);
        }

        internal static Func<Guid, string, T> Index<T>(IReadOnlyList<T> records, Func<T, Guid> directoryId,
            Func<T, string> sourcePath, T preferred = null) where T : class
        {
            var byId = new Dictionary<Guid, T>();
            var byPath = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
            var pathsWithoutId = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);

            // Keep the first eligible source record when more than one record matches a directory path.
            for (int index = records.Count - 1; index >= 0; index--)
            {
                var record = records[index];
                Guid id = directoryId(record);
                if (id != Guid.Empty) byId[id] = record;
                string path = sourcePath(record);
                if (string.IsNullOrWhiteSpace(path)) continue;
                string key = PathKey(path);
                byPath[key] = record;
                if (id == Guid.Empty) pathsWithoutId[key] = record;
            }
            return (id, path) =>
            {
                // An immutable directory ID takes precedence over a reused distinguished name.
                if (byId.TryGetValue(id, out var match))
                    return preferred != null && directoryId(preferred) == id ? preferred : match;
                if (preferred != null && SameSource(directoryId(preferred), sourcePath(preferred), id, path))
                    return preferred;

                // With an unmatched ID, paths can only identify records that lack their own ID.
                var paths = id == Guid.Empty ? byPath : pathsWithoutId;
                return !string.IsNullOrWhiteSpace(path) && paths.TryGetValue(PathKey(path), out match) ? match : null;
            };
        }
    }
}
