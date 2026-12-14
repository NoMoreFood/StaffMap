#requires -Version 5.1
param([Parameter(Mandatory)][string]$Stage)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '..\Source'
$version = ([xml][IO.File]::ReadAllText((Join-Path $source 'Version.props'))).Project.PropertyGroup.Version
$package = Join-Path $Stage "StaffMap-$version"
$installer = "$package.msi"
$project = Join-Path $source 'Installer\StaffMap.Installer.wixproj'
$tools = & dotnet.exe msbuild $project -nologo -getProperty:WixBinDir -getItem:WixExtension | ConvertFrom-Json
if ($LASTEXITCODE) { throw 'Could not locate the installer build tools.' }
$wix = Join-Path $tools.Properties.WixBinDir 'wix.dll'
$util = $tools.Items.WixExtension | Where-Object Filename -eq 'WixToolset.Util.wixext'
$manifest = Join-Path $Stage 'Installer.wxs'
$extracted = Join-Path $Stage 'Extracted'
$portable = Join-Path $Stage 'Portable'

# Check both forms of the release without installing anything on the build host.
& dotnet.exe $wix msi validate $installer -wx -sice ICE61 -intermediatefolder (Join-Path $Stage 'Validation')
if ($LASTEXITCODE) { throw 'MSI validation failed.' }
& dotnet.exe $wix msi decompile $installer -wx -ext $util.FullPath -x $extracted -o $manifest `
    -intermediatefolder (Join-Path $Stage 'Decompile')
if ($LASTEXITCODE) { throw 'MSI extraction failed.' }
[xml]$xml = [IO.File]::ReadAllText($manifest)
$appVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $package 'StaffMap.exe')).ProductVersion
if ($appVersion -cne $version -or $xml.Wix.Package.Name -cne 'Staff Map' -or $xml.Wix.Package.Version -cne $version)
{ throw 'The installer identity or version does not match Staff Map.' }

if ($xml.Wix.Package.MajorUpgrade.AllowSameVersionUpgrades -ne 'yes')
{ throw 'The installer must replace an existing copy of the same release.' }

Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory("$package.zip", $portable)
$files = $xml.SelectNodes('//*[local-name()="File"]')
$expected = @('StaffMap.exe', 'StaffMap.exe.config', 'Microsoft.Office.Uc.dll')
if ($files.Count -ne $expected.Count) { throw 'Unexpected installer payload.' }
foreach ($name in $expected)
{
    $file = @($files | Where-Object { $_.Name -ceq $name })
    if ($file.Count -ne 1) { throw "Missing installer file $name." }
    $source = Join-Path $extracted ($file[0].Source -replace '^SourceDir\\', '')
    $hash = (Get-FileHash -LiteralPath (Join-Path $package $name)).Hash
    if ((Get-FileHash -LiteralPath $source).Hash -ne $hash -or
        (Get-FileHash -LiteralPath (Join-Path $portable $name)).Hash -ne $hash)
    { throw "Packaged contents differ for $name." }
}
Write-Output 'MSI validation passed. The folder, ZIP and installer contain identical files.'
