# Customize Active Directory data in Staff Map

Open **File → Attribute Map** or press **Alt**, **F**, **D** in sequence. You can work with data already in a chart, choose which Active Directory (AD) attributes to read, and test how the results will look. To try the editor without a directory connection, extract the portable ZIP from the [latest release](https://github.com/NoMoreFood/StaffMap/releases/latest) and follow the [Northwind example](#try-a-site-badge-with-northwind).

<details>
<summary>Show Attribute Map on the File menu</summary>

<img src="Images/FileMenu.png" width="268" alt="File menu with Attribute Map highlighted between Compare With Project and Recover.">

</details>

| I want to… | Choose in Attribute Map | When the chart changes |
| --- | --- | --- |
| [Show site badges](#try-a-site-badge-with-northwind) or [filter by email domain](#filter-by-email-domain) | **Custom Fields** with **Read From** set to **Chart Field** | When you apply the settings |
| [Add departments, cost centers or room numbers](#add-fields-from-ad) | **Custom Fields** with **Read From** set to **AD Attribute** | After you collect the values from AD |
| [Use the city as the built-in Site](#change-a-built-in-field) | **Attribute Mappings** | After you import or refresh people |
| [Shorten labels without changing saved data](#shorten-chart-text) | **Chart Text** | When you apply the settings |
| [Mark contractors or group members by name](#annotate-imported-names) | **Display Names** | After you import or refresh people |
| [Choose groups and identify managers](#choose-groups-and-managers) | **Directory Import** | On the next import or review of group changes |
| [Reuse a configuration on another PC](#use-the-same-settings-on-another-copy) | **Validate**, then **Save Copy** | When the other copy of Staff Map opens with the new file |

## Edit the configuration

Check **Configuration File** at the top of the editor. Each copy of Staff Map reads `StaffMap.exe.config` beside its executable. Your changes affect everyone who uses that copy, across projects. For a private trial, extract the portable ZIP to a folder you can write to.

1. Select an item on the left. Expand a tab to see its fields, or a field to see its replacements. **Off** means the item is disabled. Check **Enabled** on both the field and its parent tab or group to use it.
2. Use **Live Preview** to test a rule without querying AD. A custom field suggests a sample for its source. Type your own example to keep it while switching sources or display styles on that field. Selecting another item resets the sample. Select a replacement to test it alone, or select its parent field to see all enabled replacements in order.
3. Choose **Validate** to check the settings without writing a file. Correct any error shown at the bottom. Validation checks rules and the format of LDAP names. Import or refresh a sample account to confirm that AD supplies the values. **XML Preview** shows the complete proposed file and is read-only.
4. Choose **Save and Apply** to update the active configuration and redraw the open chart. This keeps your unsaved chart edits. [Collect new AD values](#add-fields-from-ad) separately. **Cancel** discards unapplied edits.

**If the installation is read-only**, use [Save Copy](#use-the-same-settings-on-another-copy) to give your administrator a validated configuration. This leaves the active settings unchanged.

**To undo an applied change**, close Staff Map and restore `StaffMap.exe.config.bak` as `StaffMap.exe.config`. Staff Map keeps the previous file when it replaces an existing configuration. Restoring settings leaves any AD changes you already saved in a project intact.

**For manual XML edits**, expand the XML examples below. Use either the editor or the XML for each example to avoid duplicate entries. Close Staff Map, back up the configuration, and edit the existing sections below `</configSections>` in a text editor. Save as UTF-8 and reopen Staff Map. For a source build, edit [Source/App/App.config](../Source/App/App.config) before building.

### Use the same settings on another copy

The project stores people, positions and saved views. The configuration supplies the field definitions, formatting rules and import settings. To give a colleague the same badges and filters, share both files.

1. In **Attribute Map**, choose **Validate**, then **Save Copy**. Save `StaffMap.exe.config` in a separate folder. Check **XML Preview** for internal group names and other settings before sharing.
2. On the destination PC, close Staff Map and back up the configuration beside `StaffMap.exe`. If the destination has its own rules, use the editor to add only the fields you need. Otherwise, replace the configuration with the exported file. An installation under Program Files may require an administrator.
3. Open Staff Map and check the path shown under **Configuration File**. Open the project and check a saved view. Keep the same **Field Key** on both PCs so saved filters can find the field.

Use this procedure when moving to a fresh portable folder. An MSI upgrade keeps the installed configuration.

## Try a site badge with Northwind

Download [Northwind.staffmap](Examples/Northwind.staffmap) using **Download raw file**. Open it with **File → Open**, choose **Home → Tree**, then open **File → Attribute Map**.

1. Select **Custom Fields → Add Tab**. Set **Tab Label** to `Locations` and choose **Add Field**.
2. Replace the suggested **Field Key** with `WorkSite` and **Label** with `Work Site`. Choose **Read From → Chart Field**, then **Chart Field → Site**.
3. Set **Display** to **Badge**. Leave **Include Filter** and **Show by Default** checked. Leave **Match Pattern** blank.
4. Choose **Add Replacement**. Enter `\ASeattle\z` in **Pattern** and `SEA` in **Replacement**. The replacement uses `Seattle` as its **Sample Text** because the parent field reads **Site**. Check that the preview shows **SEA**.
5. Select **Work Site** in the tree, choose **Add Replacement** again and enter `\APortland\z` and `PDX`. Return to **Work Site** and try both cities in **Sample Value**. A third city, such as `Boston`, keeps its full name.

To compare styles, type `Portland` once and switch **Display** between **Label**, **Badge** and **Filter Only**. The label reads **Work Site: PDX**. The badge shows **PDX** alone. **Filter Only** makes **PDX** available in the filter while leaving cards unchanged. Return to **Badge** before saving.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="Images/WorkSite-Dark.png">
  <img src="Images/WorkSite.png" width="740" alt="The Work Site field reads Site from the chart. Two replacement rules appear underneath it, and Live Preview shows SEA for Seattle.">
</picture>

Choose **Validate**, then **Save and Apply**. Five people have a **SEA** badge, six have **PDX** and the two vacancies have no badge. On the **Locations** tab, set the **Work Site** filter to **SEA**. The five Seattle employees remain. The built-in **Site** filter still uses the full city names.

![Northwind filtered to five Seattle employees using the Work Site filter on the Locations tab.](Images/Locations.png)

Clear **Show Badge** to hide the badge while keeping the filter. Select **All** to clear this filter or **View → Clear Filters** to clear every filter. To hide the entire tab later, clear **Enabled** on **Locations** in Attribute Map and apply the change.

<details>
<summary>XML for the Locations tab · add inside <code>customRibbons</code></summary>

```xml
<ribbon label="Locations">
    <field key="WorkSite" label="Work Site" source="Site" display="badge">
        <replace pattern="\ASeattle\z" replacement="SEA"/>
        <replace pattern="\APortland\z" replacement="PDX"/>
    </field>
</ribbon>
```

</details>

## Add fields from AD

Check a sample account for the LDAP attribute name, a typical value and whether the attribute holds several values. For example, your organization might call a field **Cost Center** but store it in `extensionAttribute1`. Use **Read From → AD Attribute** to collect that value. Use **Chart Field** to reuse a value already in the project.

After **Save and Apply**, choose how to collect the data.

- **New chart** — Choose **File → Import From AD** and select your groups.
- **Existing chart** — Choose **File → Review AD Updates**. Filter by a person's name or the field you changed. Compare **Current** with **Active Directory**. Nothing is selected automatically. Changing the filter keeps earlier selections, even when hidden. Check the selected count, choose **Apply Selected**, then save the project. Only directory-linked entries receive AD updates.
- **One person** — On **Build**, select the container and a directory-linked position, then choose **Refresh User**. Use this to check one person's values before refreshing the whole chart.
- **People only** — Choose **Home → Refresh From AD → Refresh All Users**. A groups-only refresh skips changes to people's details.

> **Before sharing**, check which attributes the project contains. Staff Map saves original values in the project and the `AdditionalAttributes` column of CSV exports, including hidden fields, filter-only fields and values excluded by **Match Pattern**. Disabling a field leaves previously saved data in place.

### Show departments and cost centers

1. Under **Custom Fields**, choose **Add Tab** and set **Tab Label** to `Organization`.
2. Choose **Add Field**. The suggested Department field already reads `department` from AD. Keep `AdDepartment` as the key and **Label** as the display style. Someone in Design gets a **Department: Design** label. Their position in the chart stays the same.
3. Select **Organization** again and choose **Add Field**. Set **Field Key** to `CostCenter`, **Label** to `Cost Center` and **LDAP Attribute** to `extensionAttribute1` or your own cost center attribute. Set **Display** to **Badge**.
4. Enter `\A(?:CC[- ]?)?[0-9]{4}\z` in **Match Pattern**. Choose **Add Replacement**, enter `\A(?:CC[- ]?)?([0-9]{4})\z` in **Pattern** and `CC-$1` in **Replacement**. The parentheses capture the four digits, including leading zeros.
5. Select **Cost Center** again. Try `0042`, `CC 0042` and `cc-0042` in **Sample Value**. All three produce the same **CC-0042** badge and filter choice. Try `Pending` to see **No matching value**. The person stays on the chart without a cost center badge.

<img src="Images/CostCenter.png" width="740" alt="Cost Center reads extensionAttribute1 from AD. The match pattern accepts four digits, and Live Preview converts CC 0042 to CC-0042.">

<details>
<summary>XML for the Organization tab · add inside <code>customRibbons</code></summary>

```xml
<ribbon label="Organization">
    <field key="AdDepartment" label="Department" attribute="department"/>
    <field key="CostCenter" label="Cost Center" attribute="extensionAttribute1"
           display="badge" match="\A(?:CC[- ]?)?[0-9]{4}\z">
        <replace pattern="\A(?:CC[- ]?)?([0-9]{4})\z" replacement="CC-$1"/>
    </field>
</ribbon>
```

</details>

### Put an optional room number on Home

Choose **Custom Fields → Add Home Group → Add Field**. Set **Field Key** to `Rooms`, **Label** to `Room` and **LDAP Attribute** to `roomNumber`. Leave **Display** set to **Label** and clear **Show by Default**.

After you apply the settings and refresh people, select **Home → Information → Room** to show the label. If AD returns two rooms, one label lists both, for example **Room: 210, 212**. **Badge** gives each room its own badge. For a filter as well, move the field to a custom tab using **Tab or Group**.

<details>
<summary>XML for a Home checkbox · add inside <code>customRibbons</code></summary>

```xml
<ribbon group="Information">
    <field key="Rooms" label="Room" attribute="roomNumber" defaultChecked="false"/>
</ribbon>
```

</details>

### Use the included workplace examples

Expand **Custom Fields → Workplace**. You can preview each field while the tab is off. Select **Workplace** and check **Enabled** to use it on the chart.

- **Building** uses the saved Office value and turns `Headquarters - Building 12` into **Bldg. 12**.
- **Employment Type** reads `employeeType` from AD and groups `FTE` and `Full Time` under **Full Time**. Refresh people to collect it.
- **Email Domain** has its own **Enabled** checkbox. Turn it on for a filter on **Workplace**, or follow the next example to create a separate tab.

## Filter by email domain

You can group people by domain using saved email addresses, including addresses imported from CSV. This example adds a filter without adding another line to each card.

1. Under **Custom Fields**, choose **Add Tab**, name it `Contacts` and choose **Add Field**.
2. Set **Field Key** to `MailDomain`, **Label** to `Email Domain`, **Read From** to **Chart Field** and **Chart Field** to **Email**. Choose **Display → Filter Only**.
3. Set **Match Pattern** to `\A[^@\s]+@[^@\s]+\z`. Choose **Add Replacement** and enter `\A[^@]+@(.+)\z` in **Pattern** and `$1` in **Replacement**.
4. Select **Email Domain** and try `alex@example.org`. After **Save and Apply**, the **Contacts → Email Domain** filter offers **example.org** for that address. Email actions keep the full address.

<details>
<summary>XML for the Contacts tab · add inside <code>customRibbons</code></summary>

```xml
<ribbon label="Contacts">
    <field key="MailDomain" label="Email Domain" source="Email" display="none"
           match="\A[^@\s]+@[^@\s]+\z">
        <replace pattern="\A[^@]+@(.+)\z" replacement="$1"/>
    </field>
</ribbon>
```

</details>

## Change a built-in field

Suppose AD stores each person's city in `l` (lowercase L) and their employee number in `employeeNumber`.

1. Select **Attribute Mappings**. Type `Site` in **Find a Field** and change its **LDAP Attribute** from `postalAddress` to `l`.
2. Search for `Employee Number` and enter `employeeNumber`. Clear the search to review both changes. To undo a mapping, click the original attribute in its **Restore Default** column.
3. Choose **Validate**, then **Save and Apply**. Import or refresh people. Select **Site** and **Employee Number** under **Home → Information**. The **View → Site** filter now lists cities.

<img src="Images/AttributeMappings.png" width="740" alt="Attribute Mappings with Site set to lowercase l and Employee Number set to employeeNumber. The original LDAP names appear under Restore Default.">

To keep Site as it is and add a separate City field, choose **Custom Fields**, select a tab and choose **Add Field**. Use `City` for the key and label, **AD Attribute** for the source and `l` for **LDAP Attribute**.

<details>
<summary>XML for Site and Employee Number · edit <code>adAttributeMappings</code></summary>

Change the two attributes on the existing element. If all other mappings use their defaults, you can replace the entire element with this shorter version.

```xml
<adAttributeMappings Site="l" EmployeeNumber="employeeNumber"/>
```

</details>

| Built-in setting | Default LDAP attribute | Built-in setting | Default LDAP attribute |
| --- | --- | --- | --- |
| `DisplayName` | `displayName` | `Name` | `name` |
| `Title` | `title` | `Company` | `company` |
| `Site` | `postalAddress` | `Office` | `physicalDeliveryOfficeName` |
| `Telephone` | `telephoneNumber` | `Email` | `mail` |
| `EmployeeNumber` | `employeeId` | `UserPrincipalName` | `userPrincipalName` |
| `SipAddress` | `msRTCSIP-PrimaryUserAddress` | `GroupDescription` | `description` |

Each LDAP name must start with an ASCII letter and contain only ASCII letters, digits and hyphens. **Find a Field** searches the Staff Map name, current LDAP attribute and default attribute. If validation reveals a hidden row, correct the highlighted value or choose **Restore Default** for that row.

### Directory searches and relationships

Keep the following defaults when you only want to change card text. These settings affect which objects Staff Map finds and how it reconnects saved entries. Search attributes must be available in the Global Catalog.

| Built-in setting | Default LDAP attribute | Used for |
| --- | --- | --- |
| `AccountName` | `sAMAccountName` | Group account prefixes and account searches |
| `DirectoryId` | `objectGUID` | Linking a saved entry to a stable, unique 16-byte identifier |
| `DistinguishedName` | `distinguishedName` | Identifying an object's location in the directory |
| `Manager` | `manager` | Finding the primary manager by distinguished name |
| `Members` | `member` | Reading the distinguished names of direct group members |
| `ObjectCategory` | `objectCategory` | Finding people and groups by category |
| `ObjectClass` | `objectClass` | Identifying user accounts in individual lookups |

To test a mapping, open a copy of a linked chart. For example, after changing **Site** to `l`, choose **Build → Refresh User** for a person whose city you know. Check the proposed **Site** change, then cancel or apply just that change. **Ctrl+Z** undoes the project edit. To undo the mapping itself, return to **Attribute Mappings**, choose `postalAddress` under **Restore Default** and save the configuration.

## Shorten chart text

Use **Chart Text** to change what people see while preserving the original project data, CSV values, contact addresses and inputs to custom fields. To format a custom field, add replacements directly to that field.

Choose **Chart Text → Add Rule** for each row. Set **Apply To**, **Pattern** and **Replacement** in the order shown. Leave the built-in examples disabled for this exercise.

| Apply To | Pattern | Replacement | Try in Sample Text | Result |
| --- | --- | --- | --- | --- |
| Office | `\AHeadquarters\s*[-:]\s*` | Leave blank | `Headquarters - Building 12` | **Building 12** |
| Office | `\ABuilding\s+` | `Bldg. ` with a space at the end | `Building 12` | **Bldg. 12** |
| Department | `\ADepartment of\s+` | Leave blank | `Department of Design` | **Design** |

Live Preview tests one rule at a time. On the chart, the second rule receives the first rule's result. Use **Move Up** or **Move Down** to change their order. Choose **Save and Apply** to see the combined result.

For **Apply To**, choose `DisplayName`, `Title`, `Company`, `Site`, `Office`, `Telephone`, `Email`, `Department`, `Legend` or `Presence`. Choosing **All Fields** (XML `field="*"` or omitted) applies a rule to all of them. A blank result hides the text except for person and department names, which fall back to their original labels.

<details>
<summary>XML for shortening labels · add inside <code>displayTextRules</code></summary>

```xml
<replace field="Office" pattern="\AHeadquarters\s*[-:]\s*" replacement=""/>
<replace field="Office" pattern="\ABuilding\s+" replacement="Bldg. "/>
<replace field="Department" pattern="\ADepartment of\s+" replacement=""/>
```

</details>

## Annotate imported names

Use **Display Names** when a marker should become part of the **saved display name**. The supplied **Name Cleanup** rule removes bracketed text first. Edit or disable it to change that behavior. Only one cleanup rule is allowed.

### Mark contractors

Select **Display Names → Contractor** and check **Enabled**. Use **Match By → AD Attribute**, set **LDAP Attribute** to `employeeType` and **Match Pattern** to `\AContractor\z`. Replace the diamond in **Suffix** with ` (EXT)`, including the leading space. Keep `Contractor` as the **Legend Description**. Try `Contractor` and `Full Time` in **Sample Value**. Only the first should add **(EXT)**.

### Mark direct group members

1. Choose **Display Names → Add Annotation** and set **Match By** to **Direct Group Membership**.
2. Enter the full distinguished name of a group you can read in **Group DN**, without `LDAP://`. Replace the example DN below with your own. An unreadable group can prevent an AD import or refresh.
3. Enter ` (FA)` in **Suffix** with a leading space and `First Aid` in **Legend Description**. Toggle **Direct Member** in Live Preview to see the suffix appear and disappear.

<img src="Images/FirstAid.png" width="740" alt="Name Annotation for the First Aid group. With Direct Member checked, the sample Alex Morgan becomes Alex Morgan (FA).">

Each matching rule appends its suffix once, in order. With both rules active, a contractor named `Alex Morgan [West]` who belongs directly to First Aid becomes **Alex Morgan (EXT) (FA)**. Attribute rules check each value of the named LDAP attribute.

After **Save and Apply**, review and apply **Display Name** changes on an existing chart. A fresh AD import builds the legend from enabled rules with a **Legend Description**. Choose **Home → Appearance → Legend** to show it. Refreshing names leaves the project's saved legend in place.

<details>
<summary>XML for name markers · replace the disabled contractor entry in <code>displayNameRules</code> and add the group rule if needed</summary>

```xml
<annotation attribute="employeeType" pattern="\AContractor\z" suffix=" (EXT)">
    <description>Contractor</description>
</annotation>
<annotation group="CN=First Aid,OU=Groups,DC=example,DC=com" suffix=" (FA)">
    <description>First Aid</description>
</annotation>
```

</details>

## Choose groups and managers

Open **Directory Import** to choose which groups appear in **Import From AD** and which people are marked as container managers.

| Setting | Enter | Test in Live Preview |
| --- | --- | --- |
| **Account Prefix** | `Team.` | Set **Group Account** to `Team.Design`. Try `Org.Design` to see the group excluded. |
| **Title Keywords** | `team lead;director` | Set **Job Title** to `Senior Director`. Try `Developer` to see **Member**. |

<img src="Images/DirectoryImport.png" width="740" alt="Directory Import preview matching Team.Design and treating a Senior Director as a container manager.">

- **Account Prefix** matches the start of the group's account name (`sAMAccountName` by default) literally, ignoring case. The default is `Org.`. Leave the box empty to list all groups with members in the forest on the next **Import From AD**.
- **Title Keywords** matches any semicolon-separated phrase anywhere in the job title, ignoring case. An empty value matches nobody. Import or review group changes to update **Container Manager** assignments. The **Manager** mapping supplies **Reports To**.

<details>
<summary>XML for group discovery and manager titles · edit the existing entries in <code>appSettings</code></summary>

```xml
<add key="OrganizationGroupPrefix" value="Team."/>
<add key="ManagerTitleKeywords" value="team lead;director"/>
```

</details>

## Build your own fields

Select an existing field and choose **Duplicate** to start with its settings and replacements. Staff Map gives the copy a unique key. Change **Tab or Group** to move it, or use **Move Up** and **Move Down** to reorder fields on the same tab. Clear **Enabled** to try the chart without a field. **Remove** deletes it from the proposed configuration.

| In Attribute Map | XML | How to use it |
| --- | --- | --- |
| **Add Tab** or **Add Home Group** | `ribbon` | Use `label` for a tab or `group="Information"` for Home. Ribbons with the same tab label share a tab. |
| **Field Key** and **Label** | `key` and `label` | Give each field a unique key across all tabs and Home. Start with an ASCII letter, then use letters, digits, `_` or `-`. Keys ignore case. Change the label to rename a control while retaining its settings. |
| **Read From** | `source` or `attribute` | Pick one. **Chart Field** reads a saved value. **AD Attribute** can supply several values. You can reuse the same attribute in multiple fields. |
| **Display** | `display` | **Label** (`label`) is the default. **Badge** (`badge`) shows each distinct value. **Filter Only** (`none`) requires a custom tab. |
| **Include Filter** | `filter` | On by default for custom tabs. Moving to Home removes filters and converts filter-only fields to labels. |
| **Show by Default** | `defaultChecked` | On by default. The user's saved choice for the field key takes precedence. |
| **Enabled** | `enabled` | Clear to skip a tab, group, field or replacement. Disabling a tab or group skips all its fields. |

Valid `source` values are `Name`, `DisplayName`, `Title`, `Company`, `Site`, `Office`, `Telephone`, `Email`, `EmployeeNumber`, `UserPrincipalName` and `SipAddress`. For an imported person, `Name` holds the name before cleanup and annotations. `DisplayName` includes them. For a person's department, use `attribute="department"`. The `Department` text rule formats chart containers.

### Match and transform values

1. **Match Pattern** (`match`) optionally tests each original value. A failed match skips that value only.
2. Each replacement rule (`<replace>`) runs on the preceding result, in order. Patterns use case-insensitive .NET regular expressions. Use `\A` and `\z` to match a whole value, `(...)` to capture part of it and `$1` to reuse the first capture. Use single backslashes. Type literal characters in the editor. When editing XML by hand, escape `&` as `&amp;`, `<` as `&lt;` and embedded double quotes as `&quot;`.
3. Staff Map trims the result, skips blanks and combines duplicates ignoring case. Cards, custom filters and **Ctrl+F** use the resulting values. A filter matches any one value on a person. With several filters active, the person must satisfy all of them.

To reuse a combination, enter a view name on **View**, choose **Save View** and save the project. Saved filters use the field key and formatted value. If you change either, check and resave affected views.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| **Save and Apply** is disabled or access is denied | Use **Save Copy** to export the configuration. Confirm the path at the top of the editor before replacing the active file. |
| The file changed outside Staff Map | Use **Save Copy** to keep your edits. Reopen **Attribute Map** and merge the changes into the current configuration. |
| The preview still shows a value you typed for another source | Select another field and return to get a suggested sample for the current source. Sample text is never saved in the configuration. |
| A preview looks right but the chart is unchanged | Check **Enabled** on the rule, field and parent tab. Choose **Save and Apply**. For new LDAP data, import or refresh people. |
| The app reports a configuration error | Restore the backup. Check for unclosed tags, duplicate sections or keys, missing quotes and unescaped XML characters. Add one rule at a time. |
| A tab or checkbox is missing | Check the config beside the executable you launched. Enable the parent ribbon and the field. Switch to **Home → Tree** to see detail controls. |
| A field is blank or shows **(Not Specified)** in the filter | Verify the account has a readable text or numeric value. Refresh people, apply the attribute change and try without `match` or replacements. Vacancies have no custom values. |
| A filter hides everyone | Choose **View → Clear Filters** and check each filter separately. Look for a saved value whose spelling changed after a replacement. |
| The wrong people have a suffix | Check the raw LDAP value, anchor the pattern for an exact match and verify direct membership for group rules. Review **Display Name** changes again. |
