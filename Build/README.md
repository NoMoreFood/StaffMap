# Build Staff Map on Windows

To run the application, download the installer or portable ZIP from the [latest release](https://github.com/NoMoreFood/StaffMap/releases/latest). To build from source, install the .NET SDK, .NET Framework 4.8.1 Developer Pack and Windows PowerShell 5.1. Open [StaffMap.sln](StaffMap.sln) in Visual Studio or run these commands from the repository root.

```powershell
dotnet build .\Build\StaffMap.sln -c Debug
.\Build\Temp\bin\Debug\StaffMap.exe
```

Restore downloads the Lync SDK from NuGet for `Microsoft.Office.Uc.dll`. The application and its checks target AnyCPU for x86, x64 and ARM64. The [app](../Source/App/) and [installer](../Source/Installer/) share the version in [Version.props](../Source/Version.props).

The default [App.config](../Source/App/App.config) is embedded in the application and copied to `StaffMap.exe.config` beside the executable. Use **File → Attribute Map** in a writable build folder to [try a configuration](../Docs/ActiveDirectory.md). To include those settings in future packages, apply the same changes to the source file.

## Run checks

```powershell
.\Test\Test-StaffMap.ps1 -OfflineStartup
```

The script rebuilds in Release and treats warnings as errors. Check `Checks.out`, `Checks.err` and the `Previews` folder under `Build\Temp\Checks\Release` for results, skipped checks and screenshots. Use `-Configuration Debug` to run the Debug checks instead. The optional `-OfflineStartup` check verifies that local project commands remain available during directory discovery.

**Use an isolated Active Directory lab for `-DirectoryRoot`.** Supply an LDAP path such as `LDAP://DC=example,DC=test`. The account running the checks needs permission to create and delete a test organizational unit and its contents. The checks create groups, contacts and users, exercise directory import and refresh, and delete the test subtree during cleanup. Omit this parameter for local checks.

## Package a release

The [installer project](../Source/Installer/StaffMap.Installer.wixproj) restores the WiX SDK and its UI and Util extensions through NuGet. The build uses the same tools to validate and extract the MSI.

For a signed release, install the Windows SDK signing tools and provide a trusted RSA code-signing certificate whose CNG key can sign without prompting. The build checks the current user's Personal store first, then the machine's. Use `-TimestampUrl` to specify a different timestamp service.

```powershell
.\Build\Build.cmd -Verify
```

The command builds once, runs the Release checks with `-OfflineStartup`, signs and timestamps `StaffMap.exe`, the MSI and a SHA-256 catalog of both downloads, and verifies all three signatures. It validates the MSI and compares every file extracted from the ZIP and MSI with the portable folder. For local packaging without a signing certificate, use `.\Build\Build.cmd -SkipSigning -Verify`.

### Version and outputs

Set `Version` in [Version.props](../Source/Version.props) to the three-part release number before building. Rebuilding keeps the version unchanged. Running the rebuilt installer replaces an existing installation of the same version.

| Under `Build\Output` | Contents |
| --- | --- |
| `StaffMap-<version>\` | `StaffMap.exe`, `StaffMap.exe.config` and `Microsoft.Office.Uc.dll` |
| `StaffMap-<version>.zip` | The same three files for portable use |
| `StaffMap-<version>.msi` | Per-machine installer with a Start menu shortcut |
| `StaffMap-<version>.cat` | Signed hashes of the MSI and ZIP for verifying both downloads |

Publish the MSI, ZIP and signed catalog together. Use the version from the tagged commit for the release.
