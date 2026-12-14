#requires -Version 5.1
param(
    [switch]$Verify,
    [switch]$SkipSigning,
    [ValidatePattern('^https?://[^\s"<>]+$')][string]$TimestampUrl = 'http://timestamp.digicert.com'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'Source'
$version = ([xml][IO.File]::ReadAllText((Join-Path $source 'Version.props'))).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a three-part release version.' }
$name = "StaffMap-$version"
$temp = Join-Path $PSScriptRoot 'Temp'
$output = Join-Path $PSScriptRoot 'Output'
$stagingRoot = Join-Path $temp 'PackageStage'
$stage = Join-Path $stagingRoot ([guid]::NewGuid().ToString('N'))
$files = @('StaffMap.exe', 'StaffMap.exe.config', 'Microsoft.Office.Uc.dll')

function Invoke-Tool([string]$Path, [string[]]$Arguments)
{
    & $Path @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Path failed with exit code $LASTEXITCODE." }
}

# Keep staging and publication on the same volume, separate from source and compiler output.
foreach ($directory in $temp, $stagingRoot, $output)
{
    if ([IO.Directory]::CreateDirectory($directory).Attributes -band [IO.FileAttributes]::ReparsePoint)
    { throw "Build directories cannot be junctions or symbolic links: $directory" }
}
$previousTemp = $env:TEMP
$previousTmp = $env:TMP
Push-Location -LiteralPath $root
try
{
    $env:TEMP = $env:TMP = [IO.Directory]::CreateDirectory((Join-Path $temp 'System')).FullName
    $package = [IO.Directory]::CreateDirectory((Join-Path $stage $name)).FullName
    if (!$SkipSigning) { . (Join-Path $PSScriptRoot 'Sign.ps1') }

    # The checks build the application through their project reference.
    if ($Verify) { & (Join-Path $root 'Test\Test-StaffMap.ps1') -OfflineStartup }
    else
    {
        Invoke-Tool 'dotnet.exe' @('build', 'Source\App\StaffMap.csproj', '-c', 'Release',
            '--nologo', '--no-incremental', '-warnaserror')
    }
    foreach ($file in $files)
    {
        Copy-Item -LiteralPath (Join-Path $temp "bin\Release\$file") -Destination $package
    }
    $exe = Join-Path $package 'StaffMap.exe'
    $metadata = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
    if ($metadata.FileVersion -ne "$version.0" -or $metadata.ProductVersion -ne $version)
    { throw 'The application version does not match Version.props.' }
    if (!$SkipSigning) { Set-PackageSignature $exe }

    # Package the same executable, editable configuration and unmodified Office library in both formats.
    $installer = "$package.msi"
    Invoke-Tool 'dotnet.exe' @('msbuild', 'Source\Installer\StaffMap.Installer.wixproj', '-restore',
        '-t:Rebuild', '-p:Configuration=Release', "-p:PayloadPath=$package", "-p:OutputPath=$stage/",
        '-warnaserror', '-nologo', '-v:minimal')
    if (!$SkipSigning) { Set-PackageSignature $installer }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = "$package.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($package, $archive)
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try
    {
        if ($zip.Entries.Count -ne $files.Count) { throw 'Unexpected release archive contents.' }
        foreach ($file in $files)
        {
            $entry = $zip.GetEntry($file)
            if (!$entry -or !$entry.Length) { throw "The release archive is missing $file." }
        }
    }
    finally { $zip.Dispose() }

    # Sign a catalog of the final download bytes, including the installer signature.
    if (!$SkipSigning)
    {
        $catalog = "$package.cat"
        $paths = @($archive, $installer)
        $null = New-FileCatalog -CatalogFilePath $catalog -Path $paths -CatalogVersion 2 -Confirm:$false
        Set-PackageSignature $catalog
        if ((Test-FileCatalog -CatalogFilePath $catalog -Path $paths) -ne 'Valid')
        { throw 'Package hashes do not match the signed release catalog.' }
    }
    if ($Verify) { & (Join-Path $root 'Test\Test-Installer.ps1') -Stage $stage }

    # Replace only this version, restoring the previous set if publication fails.
    $release = Join-Path $output $name
    $suffixes = '', '.zip', '.msi', '.cat'
    $previous = Join-Path $stage 'Previous'
    $published = @()
    try
    {
        foreach ($suffix in $suffixes)
        {
            if (Test-Path -LiteralPath "$release$suffix")
            { Move-Item -LiteralPath "$release$suffix" -Destination "$previous$suffix" }
            if ($SkipSigning -and $suffix -eq '.cat') { continue }
            Move-Item -LiteralPath "$package$suffix" -Destination "$release$suffix"
            $published += $suffix
        }
    }
    catch
    {
        foreach ($suffix in $published) { Move-Item -LiteralPath "$release$suffix" -Destination "$package$suffix" }
        foreach ($suffix in $suffixes)
        {
            if (Test-Path -LiteralPath "$previous$suffix")
            { Move-Item -LiteralPath "$previous$suffix" -Destination "$release$suffix" }
        }
        throw
    }
    $state = if ($SkipSigning) { 'unsigned' } else { 'signed' }
    Write-Output "Packaged $state Staff Map $version in $output"
}
finally
{
    $env:TEMP = $previousTemp
    $env:TMP = $previousTmp
    Pop-Location
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($stage)) -ne $stagingRoot)
    { throw 'Invalid package staging path.' }
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}
