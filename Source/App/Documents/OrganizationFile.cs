using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace StaffMap
{
    internal sealed class OrganizationFile : IDisposable
    {
        internal const int MaximumFileSize = 64 * 1024 * 1024;
        internal static readonly Encoding Utf8 = new UTF8Encoding(true, true);
        private static readonly ProjectWriter[] Writers = { new ProjectWriter() };
        private readonly FileStream ownership;
        private byte[] savedHash;
        private byte[] recoveryBackupHash;
        internal string Path { get; }

        private OrganizationFile(string path)
        {
            Path = System.IO.Path.GetFullPath(path);

            // A separate handle keeps ownership intact when an atomic save replaces the document itself.
            const int fileExists = 80, alreadyExists = 183;
            const int sharingViolation = 32, lockViolation = 33;
            const int errorCodeMask = 0xffff;
            try
            {
                string sidecar = Path + ".lock";
                try
                {
                    ownership = new FileStream(sidecar, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                        1, FileOptions.DeleteOnClose);
                }
                catch (IOException exception) when (
                    (exception.HResult & errorCodeMask) == fileExists ||
                    (exception.HResult & errorCodeMask) == alreadyExists)
                {
                    // Only delete a lock file we created. Still require exclusive access to an existing one.
                    ownership = new FileStream(sidecar, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                }
            }
            catch (IOException exception) when (
                (exception.HResult & errorCodeMask) == sharingViolation ||
                (exception.HResult & errorCodeMask) == lockViolation)
            {
                throw new IOException(
                    "This project is already open in another window. Close that window first.", exception);
            }
        }

        internal static OrganizationFile Open(string path, out OrganizationDocument document, bool recovery = false)
        {
            var file = new OrganizationFile(path);
            try
            {
                byte[] bytes = ReadBytes(file.Path);
                document = Deserialize(bytes);
                file.savedHash = Hash(bytes);
                if (recovery)
                {
                    // An unavailable backup should not prevent recovery of the main copy.
                    try { file.recoveryBackupHash = FileHash(file.Path + ".bak"); }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                        error is InvalidDataException) { System.Diagnostics.Trace.WriteLine(error); }
                }
                return file;
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }

        internal static OrganizationFile Create(string path)
        {
            var file = new OrganizationFile(path);
            try
            {
                file.savedHash = FileHash(file.Path);
                return file;
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }

        internal void Save(OrganizationDocument document) => SaveSnapshot(Serialize(document));

        // Staging beside the destination keeps the replacement on the same volume.
        private static string TemporaryPath(string destination) =>
            System.IO.Path.Combine(System.IO.Path.GetDirectoryName(destination),
                "." + Guid.NewGuid().ToString("N") + ".tmp");

        internal void SaveSnapshot(byte[] bytes)
        {
            if (!ownership.CanWrite) throw new ObjectDisposedException(nameof(OrganizationFile));
            string temporary = TemporaryPath(Path);
            try
            {
                // Flush the complete replacement before checking for outside changes and replacing the saved copy.
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (!MatchesFile(Path, savedHash))
                    throw new IOException("The project changed outside this window. Use Save As to keep your copy.");
                if (savedHash == null) File.Move(temporary, Path);
                else
                {
                    using (var backup = new OrganizationFile(Path + ".bak"))
                        File.Replace(temporary, Path, backup.Path);
                    recoveryBackupHash = savedHash;
                }
                savedHash = Hash(bytes);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        internal void DeleteRecovery()
        {
            if (!ownership.CanWrite) throw new ObjectDisposedException(nameof(OrganizationFile));
            // Keep ownership until deletion finishes, including backups that can be opened as projects.
            if (savedHash == null || !MatchesFile(Path, savedHash)) return;
            File.Delete(Path);
            if (recoveryBackupHash == null) return;
            using (var backup = new OrganizationFile(Path + ".bak"))
                if (MatchesFile(backup.Path, recoveryBackupHash)) File.Delete(backup.Path);
        }

        internal static void WriteExport(string path, Action<string> write, string backup = null)
        {
            path = System.IO.Path.GetFullPath(path);
            string temporary = TemporaryPath(path);
            try
            {
                write(temporary);
                if (File.Exists(path)) File.Replace(temporary, path, backup);
                else File.Move(temporary, path);
            }
            catch
            {
                if (File.Exists(temporary)) File.Delete(temporary);
                throw;
            }
        }

        private static void CheckProjectSize(byte[] bytes)
        {
            if (bytes.Length > MaximumFileSize)
                throw new InvalidDataException("The project exceeds the 64 MB file limit.");
        }

        internal static byte[] Serialize(OrganizationDocument document)
        {
            document.Validate();
            var serializer = CreateSerializer();
            serializer.RegisterConverters(Writers);
            byte[] bytes = Utf8.GetBytes(serializer.Serialize(document));
            CheckProjectSize(bytes);
            return bytes;
        }

        internal static bool MatchesSnapshot(OrganizationDocument document, byte[] snapshot) =>
            MatchesSnapshot(Serialize(document), snapshot);

        // Compare the stable serialized bytes directly, stopping at the first change.
        internal static bool MatchesSnapshot(byte[] current, byte[] snapshot) =>
            current.Length == snapshot.Length && StartsWith(current, snapshot);

        private static bool StartsWith(byte[] bytes, byte[] prefix)
        {
            if (bytes.Length < prefix.Length) return false;
            for (int index = 0; index < prefix.Length; index++)
                if (bytes[index] != prefix[index]) return false;
            return true;
        }

        private sealed class ProjectWriter : JavaScriptConverter
        {
            // Edit and directory-review snapshots compare bytes, so field order must be stable across reads.
            private static readonly Dictionary<Type, FieldInfo[]> Fields = new[]
            {
                typeof(OrganizationDocument),
                typeof(OrganizationDepartment), typeof(OrganizationPosition), typeof(OrganizationPerson),
                typeof(OrganizationLegendEntry), typeof(OrganizationView)
            }.ToDictionary(type => type, type => type.GetFields()
                .OrderBy(field => field.Name, StringComparer.Ordinal).ToArray());

            public override IEnumerable<Type> SupportedTypes => Fields.Keys;

            public override IDictionary<string, object> Serialize(object record, JavaScriptSerializer serializer)
            {
                var fields = Fields[record.GetType()];
                var values = new SortedList<string, object>(fields.Length, StringComparer.Ordinal);
                foreach (var field in fields) values.Add(field.Name, field.GetValue(record));
                return values;
            }

            public override object Deserialize(IDictionary<string, object> fields, Type type,
                JavaScriptSerializer serializer) => throw new NotSupportedException();
        }

        internal static OrganizationDocument Deserialize(byte[] bytes)
        {
            CheckProjectSize(bytes);
            try
            {
                string json = DecodeText(bytes);
                var serializer = CreateSerializer();
                if (!(serializer.DeserializeObject(json) is Dictionary<string, object> data) ||
                    !data.TryGetValue("FormatVersion", out var format) || !data.ContainsKey("Name") ||
                    !data.ContainsKey("RootDepartmentId") || !data.ContainsKey("Departments") ||
                    !data.ContainsKey("People") || !data.ContainsKey("Positions") || !data.ContainsKey("Legend"))
                    throw new InvalidDataException("The project does not contain one complete organization.");
                if (!(format is int version) || version != OrganizationDocument.CurrentFormatVersion)
                    throw new InvalidDataException("This project format is not supported.");

                // Check mandatory fields before constructor defaults can mask missing identities or links.
                void ValidateRecords(string collection, params string[] required)
                {
                    if (!(data[collection] is System.Collections.IList records))
                        throw new InvalidDataException("A project record collection is missing.");
                    const string incomplete = "A project record is missing its identity or relationships.";
                    foreach (object record in records)
                    {
                        if (!(record is Dictionary<string, object> fields)) throw new InvalidDataException(incomplete);
                        foreach (string name in required)
                            if (!fields.ContainsKey(name)) throw new InvalidDataException(incomplete);
                    }
                }
                ValidateRecords("Departments", "Id", "Name", "Children", "Managers", "Members");
                ValidateRecords("People", "Id");
                ValidateRecords("Positions", "Id", "PersonId", "ManagerPositionId");
                var document = serializer.ConvertToType<OrganizationDocument>(data);
                document.Validate();
                return document;
            }
            catch (Exception exception) when (
                exception is ArgumentException || exception is InvalidOperationException ||
                exception is FormatException || exception is OverflowException)
            {
                throw new InvalidDataException("The project contains invalid organization data.", exception);
            }
        }

        internal static JavaScriptSerializer CreateSerializer() =>
            new JavaScriptSerializer { MaxJsonLength = MaximumFileSize, RecursionLimit = 32 };

        private static readonly Encoding[] UnicodeEncodings =
        {
            new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true),
            Utf8, new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true)
        };

        internal static string DecodeText(byte[] bytes, bool allowAnsi = false)
        {
            // Check UTF-32 before UTF-16 because their little-endian marks share a prefix.
            foreach (var encoding in UnicodeEncodings)
            {
                var mark = encoding.GetPreamble();
                if (StartsWith(bytes, mark)) return encoding.GetString(bytes, mark.Length, bytes.Length - mark.Length);
            }
            try { return Utf8.GetString(bytes); }
            catch (DecoderFallbackException) when (allowAnsi) { return Encoding.Default.GetString(bytes); }
        }

        private static int CheckedLength(Stream stream)
        {
            long length = stream.Length;
            if (length > MaximumFileSize) throw new InvalidDataException("The file exceeds 64 MB.");
            return (int)length;
        }

        internal static byte[] ReadBytes(string path)
        {
            using (var reader = new BinaryReader(File.OpenRead(path)))
                return reader.ReadBytes(CheckedLength(reader.BaseStream));
        }

        private static bool MatchesFile(string path, byte[] expected)
        {
            // A new project expects the destination to remain absent until its first save.
            var current = FileHash(path);
            return expected == null ? current == null : current != null && current.SequenceEqual(expected);
        }

        private static byte[] FileHash(string path)
        {
            if (!File.Exists(path)) return null;
            using (var stream = File.OpenRead(path))
            using (var algorithm = SHA256.Create())
            {
                CheckedLength(stream);
                return algorithm.ComputeHash(stream);
            }
        }

        private static byte[] Hash(byte[] bytes)
        {
            using (var algorithm = SHA256.Create()) return algorithm.ComputeHash(bytes);
        }

        public void Dispose()
        {
            ownership.Dispose();
        }
    }
}
