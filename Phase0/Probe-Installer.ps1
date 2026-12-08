#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $InstallerPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Run this probe on a clean Windows test VM.' }

$architecture = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
$expectedHashes = @{
    X64   = 'BB46770C2BE2AF619AA08BC0F53F430088317AF0E966192B653F91E1E8483504'
    X86   = '24A985C865F763C330022AFCDEC0D1EC545909E33934F5FF332E9A15770AE17A'
    Arm64 = '0E6E2D4C2342D36F1102650720A223F80C46C154F5FD1B93814F05A18D9BC08F'
}
if (-not $expectedHashes.ContainsKey($architecture)) {
    throw 'No official installer hash is pinned for this architecture.'
}

$directory = New-Item -ItemType Directory -Path (
    Join-Path $env:LOCALAPPDATA ('WireSockPhase0-' + [guid]::NewGuid().ToString('N'))
)
try {
    $package = Join-Path $directory.FullName 'WireSock-3.8.2.1.exe'
    Copy-Item -LiteralPath $InstallerPath -Destination $package
    if ((Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne $expectedHashes[$architecture]) {
        throw 'SHA-256 mismatch. Download WireSock 3.8.2.1 for this architecture from the official site.'
    }
    $signature = Get-AuthenticodeSignature -LiteralPath $package
    if ($signature.Status -ne 'Valid' -or -not $signature.SignerCertificate) {
        throw 'Authenticode verification failed. Check the Windows trust store and the source of the package.'
    }

    Write-Host "Publisher from Authenticode: $($signature.SignerCertificate.Subject)"
    Write-Host "WireSock Secure Connect 3.8.2.1 ($architecture), $((Get-Item -LiteralPath $package).Length) bytes"
    Write-Host 'Official source: https://wiresock.net/wiresock-secure-connect/download'
    Write-Host 'EULA: https://wiresock.net/license/wiresock_eula'
    Write-Host 'Free use covers personal, educational and non-profit use.'
    Write-Host 'The free edition sends crash reports to Sentry by default. This can be disabled in WireSock settings.'
    Write-Host 'The quiet installer might require a reboot. Save your work and use a disposable VM.'
    if ((Read-Host 'After reading the EULA, type INSTALL to accept it and run setup with UAC') -cne 'INSTALL') {
        Write-Host 'Installation declined.'
        return
    }

    $start = [System.Diagnostics.ProcessStartInfo]::new($package)
    $start.UseShellExecute = $true
    $start.Verb = 'runas'
    $start.ArgumentList.Add('/quiet')
    $process = [System.Diagnostics.Process]::Start($start)
    try {
        $process.WaitForExit()
        $exitCode = $process.ExitCode
        $result = switch ($exitCode) {
            0 { 'SuccessCode' }
            3010 { 'RebootRequiredCode' }
            1641 { 'RebootInitiatedCode' }
            default { 'UnexpectedCode' }
        }
        [pscustomobject]@{ Architecture = $architecture; ExitCode = $exitCode; Result = $result }
        if ($exitCode -notin @(0, 3010, 1641)) {
            throw 'Quiet setup returned an unexpected code. Inspect the installer on the clean VM.'
        }
    }
    finally { $process.Dispose() }
}
finally { Remove-Item -LiteralPath $directory.FullName -Recurse -Force }
