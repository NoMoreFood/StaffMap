$sdk = Get-ItemPropertyValue 'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots' `
    -Name KitsRoot10 -ErrorAction SilentlyContinue
if (!$sdk) { $sdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10' }
$hostCpu = $env:PROCESSOR_ARCHITECTURE
if ($env:PROCESSOR_ARCHITEW6432) { $hostCpu = $env:PROCESSOR_ARCHITEW6432 }
$arch = switch ($hostCpu) { 'ARM64' { 'arm64' } 'AMD64' { 'x64' } default { 'x86' } }
$signTool = Get-ChildItem -LiteralPath (Join-Path $sdk 'bin') -Directory |
    Where-Object { $_.Name -match '^\d+\.\d+\.\d+\.\d+$' } |
    Sort-Object { [version]$_.Name } -Descending |
    ForEach-Object { Join-Path $_.FullName "$arch\signtool.exe" } |
    Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if (!$signTool) { throw 'Install Windows SDK signing tools or use -SkipSigning.' }

# Prefer a trusted RSA code-signing certificate from the current user's Personal store.
foreach ($location in 'CurrentUser', 'LocalMachine')
{
    $certificate = Get-ChildItem -LiteralPath "Cert:\$location\My" -CodeSigningCert |
        Where-Object {
            $_.HasPrivateKey -and $_.PublicKey.Oid.Value -eq '1.2.840.113549.1.1.1' -and $_.Verify()
        } |
        Sort-Object NotAfter -Descending | Select-Object -First 1
    if ($certificate) { break }
}
if (!$certificate) { throw 'No trusted RSA code-signing certificate found. Use -SkipSigning if needed.' }
if (!('StaffMapSigning' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'SigningKey.cs') }
$publicKey = Join-Path $stage 'Signer.cer'
[IO.File]::WriteAllBytes($publicKey, $certificate.RawData)

function Set-PackageSignature([string]$Path)
{
    # Let SignTool build and embed Authenticode while the key provider runs in silent mode.
    Invoke-Tool $signTool @('sign', '/fd', 'SHA256', '/d', 'Staff Map', '/f', $publicKey, '/dg', $stage, $Path)
    $digest = Join-Path $stage ([IO.Path]::GetFileName($Path) + '.dig')
    $hash = [Convert]::FromBase64String([IO.File]::ReadAllText($digest))
    $signature = [StaffMapSigning]::SignDigest($certificate.Handle, $hash)
    [IO.File]::WriteAllText("$digest.signed", [Convert]::ToBase64String($signature))
    Invoke-Tool $signTool @('sign', '/di', $stage, $Path)
    Invoke-Tool $signTool @('timestamp', '/tr', $TimestampUrl, '/td', 'SHA256', $Path)
    Invoke-Tool $signTool @('verify', '/pa', '/tw', $Path)
}
