using System;
using System.Configuration;
using System.DirectoryServices.ActiveDirectory;
using System.Text.RegularExpressions;

namespace StaffMap
{
    public sealed class DirectoryAttributes : ConfigurationSection
    {
        private readonly Lazy<CustomRibbons> ribbons = new Lazy<CustomRibbons>(CustomRibbons.Load);
        internal CustomRibbons Ribbons => ribbons.Value;

        private readonly Lazy<string> schemaName = new Lazy<string>(() =>
        {
            using (var schema = ActiveDirectorySchema.GetCurrentSchema())
                return OrgLevelConstruction.EscapeDirectoryFilter(schema.Name);
        });

        [ConfigurationProperty(nameof(DisplayName), DefaultValue = "displayName")]
        public string DisplayName => (string)this[nameof(DisplayName)];

        [ConfigurationProperty(nameof(Name), DefaultValue = "name")]
        public string Name => (string)this[nameof(Name)];

        [ConfigurationProperty(nameof(Title), DefaultValue = "title")]
        public string Title => (string)this[nameof(Title)];

        [ConfigurationProperty(nameof(Company), DefaultValue = "company")]
        public string Company => (string)this[nameof(Company)];

        [ConfigurationProperty(nameof(Site), DefaultValue = "postalAddress")]
        public string Site => (string)this[nameof(Site)];

        [ConfigurationProperty(nameof(Office), DefaultValue = "physicalDeliveryOfficeName")]
        public string Office => (string)this[nameof(Office)];

        internal const string EmployeeIdAttribute = "employeeId";

        [ConfigurationProperty(nameof(EmployeeNumber), DefaultValue = EmployeeIdAttribute)]
        public string EmployeeNumber => (string)this[nameof(EmployeeNumber)];

        [ConfigurationProperty(nameof(Telephone), DefaultValue = "telephoneNumber")]
        public string Telephone => (string)this[nameof(Telephone)];

        [ConfigurationProperty(nameof(Email), DefaultValue = "mail")]
        public string Email => (string)this[nameof(Email)];

        [ConfigurationProperty(nameof(UserPrincipalName), DefaultValue = "userPrincipalName")]
        public string UserPrincipalName => (string)this[nameof(UserPrincipalName)];

        [ConfigurationProperty(nameof(SipAddress), DefaultValue = "msRTCSIP-PrimaryUserAddress")]
        public string SipAddress => (string)this[nameof(SipAddress)];

        [ConfigurationProperty(nameof(AccountName), DefaultValue = "sAMAccountName")]
        public string AccountName => (string)this[nameof(AccountName)];

        [ConfigurationProperty(nameof(GroupDescription), DefaultValue = "description")]
        public string GroupDescription => (string)this[nameof(GroupDescription)];

        [ConfigurationProperty(nameof(Members), DefaultValue = "member")]
        public string Members => (string)this[nameof(Members)];

        [ConfigurationProperty(nameof(Manager), DefaultValue = "manager")]
        public string Manager => (string)this[nameof(Manager)];

        internal const string ObjectGuidAttribute = "objectGUID";

        [ConfigurationProperty(nameof(DirectoryId), DefaultValue = ObjectGuidAttribute)]
        public string DirectoryId => (string)this[nameof(DirectoryId)];

        [ConfigurationProperty(nameof(DistinguishedName), DefaultValue = "distinguishedName")]
        public string DistinguishedName => (string)this[nameof(DistinguishedName)];

        private const string ObjectCategoryAttribute = "objectCategory";

        [ConfigurationProperty(nameof(ObjectCategory), DefaultValue = ObjectCategoryAttribute)]
        public string ObjectCategory => (string)this[nameof(ObjectCategory)];

        [ConfigurationProperty(nameof(ObjectClass), DefaultValue = "objectClass")]
        public string ObjectClass => (string)this[nameof(ObjectClass)];

        internal string UserFilter => $"(&{CategoryFilter("person")}({ObjectClass}=user))";

        internal string CategoryFilter(string category)
        {
            // AD expands short names for objectCategory. Alternate sources may store the full schema DN.
            string attribute = ObjectCategory;
            string filter = $"({attribute}={category})";
            return string.Equals(attribute, ObjectCategoryAttribute, StringComparison.OrdinalIgnoreCase) ? filter :
                $"(|{filter}({attribute}=CN={category},{schemaName.Value}))";
        }

        internal static DirectoryAttributes Load()
        {
            const string sectionName = "adAttributeMappings";
            ConfigurationManager.RefreshSection(sectionName);
            return (DirectoryAttributes)ConfigurationManager.GetSection(sectionName) ?? new DirectoryAttributes();
        }

        internal static bool IsAttributeName(string value) => Regex.IsMatch(value, @"\A[A-Za-z][A-Za-z0-9-]*\z");

        internal static void Validate(System.Xml.XmlElement mappings)
        {
            using (var reader = new System.Xml.XmlNodeReader(mappings))
                new DirectoryAttributes().DeserializeSection(reader);
        }

        protected override void PostDeserialize()
        {
            // Attribute names are interpolated into LDAP filters and attribute-scope queries.
            foreach (PropertyInformation field in ElementInformation.Properties)
                if (!IsAttributeName((string)field.Value))
                    throw new ConfigurationErrorsException($"Use an LDAP attribute name for {field.Name}.",
                        field.Source, field.LineNumber);
        }
    }
}
