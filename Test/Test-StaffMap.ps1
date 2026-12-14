#requires -Version 5.1
param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [switch]$OfflineStartup,
    [string]$DirectoryRoot
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root "Build\Temp\Checks\$Configuration"

& dotnet.exe build (Join-Path $root 'Build\StaffMap.sln') -c $Configuration --nologo --no-incremental -warnaserror
if ($LASTEXITCODE -ne 0) { throw 'The Staff Map solution build failed.' }
$executable = Join-Path $output 'StaffMap.exe'
$builtVersion = [version][Diagnostics.FileVersionInfo]::GetVersionInfo($executable).ProductVersion
$props = [xml][IO.File]::ReadAllText((Join-Path $root 'Source\Version.props'))
if ($builtVersion -ne [version]$props.Project.PropertyGroup.Version)
{
    throw 'The executable version does not match Version.props.'
}

$checkArguments = @((Join-Path $output 'Previews'))
if ($OfflineStartup) { $checkArguments += 'offline' }
if ($DirectoryRoot) { $checkArguments += "directory:$DirectoryRoot" }
$arguments = $checkArguments | ForEach-Object { '"' + ($_ -replace '(\\*)"', '$1$1\"' -replace '(\\+)$', '$1$1') + '"' }
$process = Start-Process -FilePath (Join-Path $output 'StaffMap.Checks.exe') -ArgumentList $arguments `
    -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $output 'Checks.out') `
    -RedirectStandardError (Join-Path $output 'Checks.err')
$null = $process.Handle
try
{
    if (-not $process.WaitForExit(300000))
    {
        $process.Kill()
        throw 'The checks timed out.'
    }
    Get-Content -LiteralPath (Join-Path $output 'Checks.out'),(Join-Path $output 'Checks.err')
    if ($process.ExitCode -ne 0) { throw 'The checks failed.' }
}
finally
{
    $process.Dispose()
}
