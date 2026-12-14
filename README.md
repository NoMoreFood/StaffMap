# <img src="Source/App/Resources/StaffMap.svg" width="32" height="32" alt=""> Staff Map

Create and share organization charts on Windows. Start with a blank chart, import a CSV file, or bring in Active Directory groups. Track open positions, show who reports to whom, and save different views of the same organization.

**[Download Staff Map for Windows](https://github.com/NoMoreFood/StaffMap/releases/latest)** · [Try the example](#explore-the-example) · [Customize fields and badges](Docs/ActiveDirectory.md)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="Docs/Images/Northwind-Dark.png">
  <img src="Docs/Images/Northwind.png" alt="Northwind Studio with three teams, 11 people and two open positions, one in Design and one in Engineering.">
</picture>

## Get started

Staff Map requires Windows with .NET Framework 4.8.1. You can create, edit and share local charts without an Active Directory connection.

Choose a download under **Assets** on the [latest release](https://github.com/NoMoreFood/StaffMap/releases/latest).

| Download | How to use it |
| --- | --- |
| **Windows installer** (`.msi`) | Run the installer and open **Staff Map** from the Start menu. Choose this for a shared installation. |
| **Portable** (`StaffMap-*.zip`) | Extract the entire ZIP to a folder you can write to. Run `StaffMap.exe` and keep the configuration file and DLL beside it. Choose this to try your own Attribute Map settings. |

The installer and the executable in both packages are digitally signed and timestamped. To compile Staff Map from source, see the [build instructions](Build/README.md).

## Explore the example

Save a copy of [Northwind.staffmap](Docs/Examples/Northwind.staffmap) using **Download raw file**, then choose **File → Open** in Staff Map.

1. On **View**, select **Open Roles** under **Saved Views** and choose **Apply View**. Find the vacancies in Design and Engineering.
2. Apply **Seattle Team** to see a roster of the five people at that site.
3. Choose **View → Clear Filters**, then **Home → Tree** to see the whole organization. Try **Home → More Views → Relationship Network** to explore reporting links.

## Create your own chart

1. Choose **New Organization**. On the **Build** tab, choose **Edit Container** to name your organization. A container is a team, department, or other group.
2. Use **Add Container** to create teams beneath the selected group. Select a team and choose **Add Person** or **Add Vacancy**.
3. Set **Reports To** for the primary manager. Use **Dotted-Line Managers** for additional reporting relationships.
4. Press **Ctrl+S** to save the chart as a `.staffmap` project.

### Start from existing data

- **Active Directory** — Choose **File → Import From AD** and select your groups. Staff Map looks for group account names beginning with `Org.` by default. If your groups use another prefix, change [Directory Import](Docs/ActiveDirectory.md#choose-groups-and-managers) in **File → Attribute Map**.
- **CSV** — Open the example and choose **File → Export CSV** for a template. Keep the header and the separate organization, department, person and position rows. A position's `PersonId` links to a person and `ManagerId` links to another position. Leave `PersonId` empty for a vacancy. Separate multiple IDs in a cell with semicolons. Choose **File → Import CSV** to review the chart and open it as a new project.

## Explore and share

| To do this | Choose |
| --- | --- |
| Find a person, team, or job title | **Ctrl+F**, then type a name or title |
| See one branch | **Focus** on its card, then use the path above the chart to return |
| Reuse a filtered view | Set filters on **View**, name the view, choose **Save View**, then save the project |
| Check headcount and vacancies | **Home → Workforce** to see totals for the current filters |
| Fit a wide chart on screen | **Fit Width** at the bottom of the window, or **Fit** for the entire chart |
| Change the font or switch between Windows Default, Light and Dark | **Home → Appearance** |
| Share the chart | **File → Copy Chart**, **Save As PNG**, or **Save Vector (XPS)** |
| Print a large chart at full size | **File → Print Across Pages** |

**Before sharing**, remember that project files and CSV exports include the entire organization, even when the chart is filtered. Only the project retains saved views. Check for contact details and other personal information before sending a file.

## Customize Active Directory data

Open **File → Attribute Map** to choose which groups to import, map directory attributes to built-in fields, or add labels, badges and filters to the chart. To open it from the keyboard, press **Alt**, then **F**, then **D**.

**Try a badge offline** with [Northwind](Docs/Examples/Northwind.staffmap) open.

1. In **Attribute Map**, choose **Custom Fields → Add Tab**. Name the tab **Locations** and choose **Add Field**.
2. Enter `WorkSite` for **Field Key** and `Work Site` for **Label**. Set **Read From** to **Chart Field**, choose **Site** and set **Display** to **Badge**.
3. Choose **Add Replacement**. Enter `\ASeattle\z` as the **Pattern** and `SEA` as the **Replacement**. Select **Work Site** again, then add a second replacement for `\APortland\z` and `PDX`.
4. Select **Work Site** and type `Portland` in **Sample Value**. Switch between **Label** and **Badge** to compare **Work Site: PDX** with **PDX**. Leave **Badge** selected and try `Seattle` to see **SEA**. The saved city names stay intact.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="Docs/Images/WorkSite-Dark.png">
  <img src="Docs/Images/WorkSite.png" width="720" alt="Attribute Map with the Work Site field selected. Live Preview turns Seattle into a SEA badge and Include Filter is checked.">
</picture>

Choose **Validate**, then **Save and Apply** to redraw the open chart. Select **SEA** on the **Locations** tab to see only the five Seattle employees. Settings apply to everyone using this copy of Staff Map. If you can't write to the installation folder, **Save Copy** exports a configuration for your administrator.

The [configuration guide](Docs/ActiveDirectory.md) covers [filtering Northwind by site](Docs/ActiveDirectory.md#try-a-site-badge-with-northwind), [cost center badges](Docs/ActiveDirectory.md#show-departments-and-cost-centers), [email domain filters](Docs/ActiveDirectory.md#filter-by-email-domain) and [name suffixes for group members](Docs/ActiveDirectory.md#annotate-imported-names).

## Review changes and recover a chart

Choose **File → Compare With Project** to review differences from a saved chart. For directory-linked projects, choose **File → Review AD Updates**. Filter by a name or field, compare **Current** with **Active Directory**, then choose the changes to keep and select **Apply Selected**. Press **Ctrl+Z** to undo the update or **Ctrl+S** to save it.

After an interruption, choose **File → Recover** and save the recovered chart. Recovery files live in `%LOCALAPPDATA%\StaffMap\Recovery`. When you replace a saved project, Staff Map keeps the previous copy beside it with a `.bak` extension. If someone else changes the file while you have it open, choose **Save As** to keep your edits separately.

## Update Staff Map

Close Staff Map and back up `StaffMap.exe.config` if you customized it. Run the newer MSI to upgrade an installed copy. The installer keeps your configuration. For a portable copy, extract the new ZIP to a separate folder and [transfer your settings](Docs/ActiveDirectory.md#use-the-same-settings-on-another-copy).

## License

Staff Map is licensed under the [GNU General Public License v3.0](LICENSE).
