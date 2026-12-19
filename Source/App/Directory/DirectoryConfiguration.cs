using System;
using System.Configuration;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;

namespace StaffMap
{
    // Edit an isolated copy so cancel, preview and validation never change the running application.
    internal sealed class DirectoryConfiguration
    {
        private readonly byte[] original;
        private readonly Encoding encoding;
        private readonly XmlDocument document = new XmlDocument { XmlResolver = null };

        internal string FileName { get; }
        internal XmlElement Root => document.DocumentElement;
        internal XmlElement Prefix { get; }
        internal XmlElement Keywords { get; }
        internal XmlElement ManagerLabel { get; }
        internal XmlElement ManagersLabel { get; }
        internal XmlElement Checking { get; private set; }

        internal DirectoryConfiguration(string fileName)
        {
            FileName = Path.GetFullPath(fileName);
            try { original = File.ReadAllBytes(FileName); }
            catch (FileNotFoundException) { }

            // A standalone executable can recreate its companion file from the packaged defaults.
            var defaults = new XmlDocument { XmlResolver = null };
            var assembly = typeof(DirectoryConfiguration).Assembly;
            using (var resource = assembly.GetManifestResourceStream("StaffMap.App.config"))
                defaults.Load(resource);
            if (original == null)
            {
                document = defaults;
                encoding = new UTF8Encoding(false);
            }
            else
            {
                using (var input = new MemoryStream(original))
                using (var reader = new XmlTextReader(input)
                    { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null })
                {
                    if (!reader.Read()) throw new ConfigurationErrorsException("The configuration is empty.");
                    encoding = reader.Encoding;
                    if (encoding.CodePage == Encoding.UTF8.CodePage)
                        encoding = new UTF8Encoding(original[0] == 0xef);
                    document.Load(reader);
                }
            }
            if (Root?.Name != "configuration")
                throw new ConfigurationErrorsException("Expected a configuration file for Staff Map.");

            // Keep the installed section registrations, comments, startup settings and unrelated keys.
            var declarations = Root["configSections"];
            if (declarations == null)
            {
                declarations = document.CreateElement("configSections");
                Root.PrependChild(declarations);
            }
            foreach (XmlElement declaration in defaults.DocumentElement["configSections"].SelectNodes("section"))
            {
                string name = declaration.GetAttribute("name");
                if (declarations.SelectSingleNode($"section[@name='{name}']") == null)
                    declarations.AppendChild(document.ImportNode(declaration, true));
                if (Root[name] == null) Root.AppendChild(document.CreateElement(name));
            }
            if (Root["appSettings"] == null) Root.AppendChild(document.CreateElement("appSettings"));
            Prefix = Setting("OrganizationGroupPrefix");
            Keywords = Setting("ManagerTitleKeywords");
            ManagerLabel = Setting("ManagerLabel");
            ManagersLabel = Setting("ManagersLabel");

            XmlElement Setting(string key)
            {
                string query = $"appSettings/add[@key='{key}']";
                var entry = (XmlElement)Root.SelectSingleNode(query);
                if (entry != null) return entry;
                entry = (XmlElement)document.ImportNode(defaults.DocumentElement.SelectSingleNode(query), true);
                Root["appSettings"].AppendChild(entry);
                return entry;
            }
        }

        internal bool CanUpdate()
        {
            if (original == null) return true;
            try
            {
                // Opening for write checks the current user's access without changing the file or requesting elevation.
                using (File.Open(FileName, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    return true;
            }
            catch (Exception error) when (error is UnauthorizedAccessException || error is IOException)
            {
                return false;
            }
        }

        internal void Validate()
        {
            // Use the actual section readers, including their checks for duplicate keys and unsupported combinations.
            Checking = Root["adAttributeMappings"];
            DirectoryAttributes.Validate(Checking);
            foreach (string name in new[] { "displayNameRules", "displayTextRules" })
            {
                Checking = Root[name];
                DisplayNameRules.Parse(Checking, node => Checking = node);
            }
            Checking = Root["customRibbons"];
            CustomRibbons.Parse(Checking, node => Checking = node);
            Checking = null;
        }

        internal byte[] Serialize()
        {
            using (var output = new MemoryStream())
            {
                var options = new XmlWriterSettings
                {
                    Encoding = encoding, Indent = true, IndentChars = "    ", NewLineHandling = NewLineHandling.Entitize
                };
                using (var writer = XmlWriter.Create(output, options)) document.Save(writer);
                return output.ToArray();
            }
        }

        internal string Preview()
        {
            using (var input = new MemoryStream(Serialize()))
            using (var reader = new StreamReader(input, encoding)) return reader.ReadToEnd();
        }

        internal void Save(string copy = null)
        {
            Validate();
            string target = copy == null ? FileName : Path.GetFullPath(copy);
            if (copy != null && (string.Equals(target, FileName, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetExtension(target), ".config", StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Choose a different .config file for the copy.");

            // Stage next to the destination. Only a successful save replaces the live configuration.
            byte[] bytes = Serialize();
            OrganizationFile.WriteExport(target, temporary =>
            {
                File.WriteAllBytes(temporary, bytes);
                if (copy != null) return;
                if (original == null ? File.Exists(target) : !File.ReadAllBytes(target).SequenceEqual(original))
                    throw new IOException("The file changed outside Staff Map. Save a copy or reopen Attribute Map.");
                if (!CanUpdate()) throw new UnauthorizedAccessException("The configuration is read-only.");
            }, copy == null ? FileName + ".bak" : null);
        }
    }
}
