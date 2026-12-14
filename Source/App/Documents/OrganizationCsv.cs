using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace StaffMap
{
    internal static class OrganizationCsv
    {
        private const string ExportFormat = "StaffMap/1";

        // A chart may have a full set of records plus its legend, header and organization row.
        private const int MaximumRows = OrganizationDocument.MaximumRecords +
            OrganizationDocument.MaximumDisplayedEntries + 2;

        private static readonly string[] Columns = { "Type", "Id", "Name", "Title", "PersonId", "ManagerId",
            "SecondaryManagerIds", "ChildIds", "ManagerIds", "MemberIds", "DirectoryId", "SourcePath",
            "DisplayName", "UserPrincipalName", "Email", "Telephone", "Company", "Site", "Office", "SipAddress",
            "SourceManagerPath", "Value", "Format", "AdditionalAttributes", "Notes", "EmployeeNumber" };

        private static readonly Dictionary<string, string[]> RecordColumns =
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["Organization"] = "Type Id Name Value Format".Split(' '),
                ["Department"] = "Type Id Name ChildIds ManagerIds MemberIds DirectoryId SourcePath Notes".Split(' '),
                ["Person"] = ("Type Id Name DirectoryId SourcePath DisplayName UserPrincipalName " +
                    "Email Telephone Company Site Office SipAddress EmployeeNumber AdditionalAttributes").Split(' '),
                ["Position"] = "Type Id Title PersonId ManagerId SecondaryManagerIds SourceManagerPath".Split(' '),
                ["Legend"] = "Type Name Value".Split(' ')
            };

        internal static OrganizationDocument Read(string path) =>
            Parse(OrganizationFile.DecodeText(OrganizationFile.ReadBytes(path), allowAnsi: true));

        internal static OrganizationDocument Parse(string text)
        {
            if (text.Length > OrganizationFile.MaximumFileSize)
                throw new InvalidDataException("The CSV exceeds 64 MB.");
            var rows = ReadRows(text);
            if (rows.Count < 2) throw new InvalidDataException("The CSV has no organization records.");
            var header = rows[0];
            for (int index = 0; index < header.Length; index++) header[index] = header[index].Trim();
            var indices = ColumnIndices(header);
            if (indices.Count != header.Length || !indices.TryGetValue("Type", out int typeIndex) ||
                !indices.ContainsKey("Id") || !indices.ContainsKey("Name"))
                throw new InvalidDataException(
                    "The CSV needs unique Type, Id, and Name columns. Export CSV for a template.");
            string unknown = header.FirstOrDefault(name => !Columns.Contains(name, StringComparer.OrdinalIgnoreCase));
            if (unknown != null) throw new InvalidDataException("Unknown CSV column: " + unknown + ".");

            // Map each row to its canonical type and the column indices that must be blank.
            var records = RecordColumns.ToDictionary(pair => pair.Key,
                pair => (Type: pair.Key, Excluded: header.Except(pair.Value, StringComparer.OrdinalIgnoreCase)
                    .Select(name => indices[name]).ToArray()), StringComparer.OrdinalIgnoreCase);

            // The organization row can appear after the data whose spreadsheet escapes it describes.
            bool escaped = indices.TryGetValue("Format", out int formatIndex) && rows.Skip(1).Any(row =>
                row.Length == header.Length && row[formatIndex] == ExportFormat &&
                string.Equals(row[typeIndex].Trim(), "Organization", StringComparison.OrdinalIgnoreCase));
            var document = new OrganizationDocument();
            var serializer = indices.ContainsKey("AdditionalAttributes") ? OrganizationFile.CreateSerializer() : null;
            bool hasOrganization = false;
            for (int rowIndex = 1; rowIndex < rows.Count; rowIndex++)
            {
                var row = rows[rowIndex];
                if (row.Length == 1 && string.IsNullOrWhiteSpace(row[0])) continue;
                try
                {
                    if (row.Length != header.Length)
                        throw new InvalidDataException("The number of columns does not match the header.");
                    string Cell(int index) => escaped ? Unescape(row[index]) : row[index];
                    string Value(string name, string missing = "") =>
                        indices.TryGetValue(name, out int index) ? Cell(index) : missing;
                    string kind = Cell(typeIndex).Trim();
                    if (!records.TryGetValue(kind, out var record))
                        throw new InvalidDataException(
                            "Type must be Organization, Department, Person, Position, or Legend.");
                    foreach (int index in record.Excluded)
                        if (!string.IsNullOrWhiteSpace(Cell(index)))
                            throw new InvalidDataException(header[index] + " does not apply to " + kind + " rows.");
                    switch (record.Type)
                    {
                        case "Organization":
                            if (hasOrganization)
                                throw new InvalidDataException("Only one Organization row is allowed.");
                            hasOrganization = true;
                            string format = Value("Format");
                            if (format.Length > 0 && format != ExportFormat)
                                throw new InvalidDataException("This CSV format is not supported.");
                            document.RootDepartmentId = Id(Value("Id"), "Department");
                            document.Name = Value("Name");
                            string flag = Value("Value");
                            bool virtualRoot = false;
                            if (flag.Length > 0 && !bool.TryParse(flag, out virtualRoot))
                                throw new InvalidDataException("Organization Value must be True or False.");
                            document.IsVirtualRoot = virtualRoot;
                            break;
                        case "Department":
                            document.Departments.Add(new OrganizationDepartment
                            {
                                Id = Id(Value("Id"), "Department"), Name = Value("Name"), NotesText = Value("Notes"),
                                DirectoryId = DirectoryId(Value("DirectoryId")), SourcePath = Value("SourcePath"),
                                Children = Ids(Value("ChildIds"), "Department"),
                                Managers = Ids(Value("ManagerIds"), "Position"),
                                Members = Ids(Value("MemberIds"), "Position")
                            });
                            break;
                        case "Person":
                            document.People.Add(new OrganizationPerson
                            {
                                Id = Id(Value("Id"), "Person"), Name = Value("Name"),
                                DisplayName = Value("DisplayName"),
                                DirectoryId = DirectoryId(Value("DirectoryId")), SourcePath = Value("SourcePath"),
                                UserPrincipalName = Value("UserPrincipalName"), Email = Value("Email"),
                                Telephone = Value("Telephone"), Company = Value("Company"), Site = Value("Site"),
                                Location = Value("Office"), SipAddress = Value("SipAddress"),
                                EmployeeNumber = Value("EmployeeNumber", null),
                                AdditionalAttributes = ReadAttributes(Value("AdditionalAttributes"), serializer)
                            });
                            break;
                        case "Position":
                            document.Positions.Add(new OrganizationPosition
                            {
                                Id = Id(Value("Id"), "Position"), Title = Value("Title"),
                                PersonId = OptionalId(Value("PersonId"), "Person"),
                                ManagerPositionId = OptionalId(Value("ManagerId"), "Position"),
                                SecondaryManagerPositionIds = Ids(Value("SecondaryManagerIds"), "Position"),
                                SourceManagerPath = Value("SourceManagerPath")
                            });
                            break;
                        case "Legend":
                            document.Legend.Add(new OrganizationLegendEntry
                            {
                                Key = Value("Name"), Value = Value("Value")
                            });
                            break;
                    }
                }
                catch (InvalidDataException exception)
                {
                    throw new InvalidDataException("CSV record " + (rowIndex + 1) + ": " + exception.Message,
                        exception);
                }
            }
            if (!hasOrganization)
                throw new InvalidDataException("The CSV needs one Organization row naming its root department.");
            document.Validate();
            return document;
        }

        private static Dictionary<string, int> ColumnIndices(string[] columns)
        {
            var indices = new Dictionary<string, int>(columns.Length, StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < columns.Length; index++) indices[columns[index]] = index;
            return indices;
        }

        internal static string Export(OrganizationDocument document)
        {
            document.Validate();
            var csv = new StringBuilder();
            var serializer = document.People.Exists(person => person.AdditionalAttributes != null) ?
                OrganizationFile.CreateSerializer() : null;
            var columns = serializer != null ? Columns :
                Columns.Where(name => name != "AdditionalAttributes").ToArray();
            csv.AppendLine(string.Join(",", columns));

            // Reuse one row buffer and write fields in header order, omitting optional columns absent from the file.
            var indices = ColumnIndices(columns);
            var row = new string[columns.Length];
            void Append(string kind, params (string Name, string Value)[] fields)
            {
                Array.Clear(row, 0, row.Length);
                row[indices["Type"]] = kind;
                foreach (var field in fields)
                    if (indices.TryGetValue(field.Name, out int index)) row[index] = field.Value;
                for (int index = 0; index < row.Length; index++)
                {
                    if (index > 0) csv.Append(',');
                    AppendQuoted(csv, row[index]);
                }
                csv.AppendLine();
            }

            Append("Organization", ("Id", document.RootDepartmentId.ToString()), ("Name", document.Name),
                ("Value", document.IsVirtualRoot.ToString()), ("Format", ExportFormat));
            foreach (var item in document.Departments)
                Append("Department", ("Id", item.Id.ToString()), ("Name", item.Name), ("ChildIds", Join(item.Children)),
                    ("ManagerIds", Join(item.Managers)), ("MemberIds", Join(item.Members)),
                    ("DirectoryId", DirectorySources.FormatId(item.DirectoryId)),
                    ("SourcePath", item.SourcePath), ("Notes", item.NotesText));
            foreach (var item in document.People)
                Append("Person", ("Id", item.Id.ToString()), ("Name", item.Name), ("DisplayName", item.DisplayName),
                    ("DirectoryId", DirectorySources.FormatId(item.DirectoryId)),
                    ("SourcePath", item.SourcePath), ("UserPrincipalName", item.UserPrincipalName),
                    ("Email", item.Email), ("Telephone", item.Telephone), ("Company", item.Company),
                    ("Site", item.Site), ("Office", item.Location), ("EmployeeNumber", item.EmployeeNumber),
                    ("SipAddress", item.SipAddress), ("AdditionalAttributes",
                        item.AdditionalAttributes == null ? "" : serializer.Serialize(item.AdditionalAttributes)));
            foreach (var item in document.Positions)
                Append("Position", ("Id", item.Id.ToString()), ("Title", item.Title),
                    ("PersonId", item.PersonId.ToString()), ("ManagerId", item.ManagerPositionId.ToString()),
                    ("SecondaryManagerIds", Join(item.SecondaryManagerPositionIds)),
                    ("SourceManagerPath", item.SourceManagerPath));
            foreach (var item in document.Legend)
                Append("Legend", ("Name", item.Key), ("Value", item.Value));
            string text = csv.ToString();
            var encoding = OrganizationFile.Utf8;
            if (encoding.GetByteCount(text) > OrganizationFile.MaximumFileSize - encoding.GetPreamble().Length)
                throw new InvalidDataException("The exported CSV exceeds 64 MB.");
            return text;
        }

        internal static void Write(string path, OrganizationDocument document)
        {
            string csv = Export(document);
            OrganizationFile.WriteExport(path, temporary => File.WriteAllText(temporary, csv, OrganizationFile.Utf8));
        }

        private static Dictionary<string, string[]> ReadAttributes(string text, JavaScriptSerializer serializer)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try
            {
                return serializer.Deserialize<Dictionary<string, string[]>>(text) ??
                    throw new InvalidDataException("AdditionalAttributes must contain a JSON object.");
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException)
            {
                throw new InvalidDataException("AdditionalAttributes must contain attribute names and value arrays.",
                    error);
            }
        }

        private static List<string[]> ReadRows(string text)
        {
            var rows = new List<string[]>();
            var fields = new List<string>(Columns.Length);
            for (int index = 0; index <= text.Length; index++)
            {
                if (index < text.Length && text[index] == '"')
                {
                    // Skip escaped quote pairs and keep embedded line breaks inside the field.
                    int start = ++index;
                    bool doubled = false;
                    while (true)
                    {
                        index = text.IndexOf('"', index);
                        if (index < 0) throw new InvalidDataException("The CSV ends inside a quoted field.");
                        if (index + 1 == text.Length || text[index + 1] != '"') break;
                        doubled = true;
                        index += 2;
                    }
                    string value = text.Substring(start, index - start);
                    fields.Add(doubled ? value.Replace("\"\"", "\"") : value);
                    index++;

                    // A closing quote must be followed by a delimiter or the end of the file.
                    if (index < text.Length && text[index] != ',' && text[index] != '\r' && text[index] != '\n')
                        throw new InvalidDataException("The CSV has invalid quoting.");
                }
                else
                {
                    int start = index;
                    while (index < text.Length && text[index] != ',' && text[index] != '\r' && text[index] != '\n')
                    {
                        if (text[index] == '"') throw new InvalidDataException("The CSV has invalid quoting.");
                        index++;
                    }
                    fields.Add(text.Substring(start, index - start));
                }

                if (index + 1 < text.Length && text[index] == '\r' && text[index + 1] == '\n') index++;
                if (fields.Count > Columns.Length) throw new InvalidDataException("The CSV has too many columns.");
                if (index < text.Length && text[index] == ',') continue;
                if (rows.Count >= MaximumRows) throw new InvalidDataException("The CSV has too many records.");
                rows.Add(fields.ToArray());
                fields.Clear();
            }
            return rows;
        }

        private static string Join(List<Guid> ids) =>
            ids.Count == 0 ? "" : ids.Count == 1 ? ids[0].ToString() : string.Join(";", ids);

        private static Guid? OptionalId(string text, string kind) =>
            string.IsNullOrWhiteSpace(text) ? (Guid?)null : Id(text, kind);

        private static List<Guid> Ids(string text, string kind)
        {
            if (string.IsNullOrWhiteSpace(text)) return new List<Guid>();
            if (text.IndexOf(';') < 0) return new List<Guid>(1) { Id(text, kind) };
            var values = text.Split(';');
            var ids = new List<Guid>(values.Length);
            foreach (string value in values) ids.Add(Id(value, kind));
            return ids;
        }

        private static Guid DirectoryId(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return Guid.Empty;
            if (!Guid.TryParse(text, out Guid id) || id == Guid.Empty)
                throw new InvalidDataException("DirectoryId must be a nonempty GUID.");
            return id;
        }

        private static Guid Id(string text, string kind)
        {
            text = text.Trim();
            if (text.Length == 0) throw new InvalidDataException("An identity or relationship is empty.");
            if (Guid.TryParse(text, out Guid id))
            {
                if (id == Guid.Empty) throw new InvalidDataException("An identity is empty.");
                return id;
            }

            // Scope aliases to their record kind and use the first 16 digest bytes as the stable identity.
            using (var hash = SHA256.Create())
            {
                var digest = hash.ComputeHash(Encoding.UTF8.GetBytes(kind + ":" + text));
                Array.Resize(ref digest, 16);
                return new Guid(digest);
            }
        }

        // Spreadsheet text escapes keep exported contact values from being interpreted as formulas.
        private static bool NeedsEscape(char value) => value == '=' || value == '+' || value == '-' || value == '@' ||
            value == '\t' || value == '\r' || value == '\n' || value == '\'';

        private static void AppendQuoted(StringBuilder csv, string value)
        {
            csv.Append('"');
            if (!string.IsNullOrEmpty(value))
            {
                if (NeedsEscape(value[0])) csv.Append('\'');
                csv.Append(value.Replace("\"", "\"\""));
            }
            csv.Append('"');
        }

        private static string Unescape(string value) =>
            value.Length > 1 && value[0] == '\'' && NeedsEscape(value[1]) ? value.Substring(1) : value;
    }
}
