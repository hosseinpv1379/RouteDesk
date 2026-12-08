#requires -Version 7.4
[CmdletBinding(DefaultParameterSetName = 'Status')]
param(
    [Parameter(Mandatory)]
    [string] $CliPath,

    [Parameter(Mandatory, ParameterSetName = 'Routing')]
    [string] $ConfigPath,

    [Parameter(Mandatory, ParameterSetName = 'Routing')]
    [uri] $IpEchoUrl,

    [Parameter(Mandatory, ParameterSetName = 'Routing')]
    [Net.IPAddress] $ExpectedVpnIp,

    [Parameter(ParameterSetName = 'Routing')]
    [ValidateSet('4', '6')]
    [string] $IpFamily = '4',

    [Parameter(ParameterSetName = 'Routing')]
    [switch] $PauseForDnsAndSystem,

    [Parameter(ParameterSetName = 'Routing')]
    [switch] $IncludeSystem
)

. "$PSScriptRoot/Probe.Common.ps1"
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Run this probe on a Windows test VM with WireSock installed.' }

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
try {
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Open PowerShell without elevation. Use a standard Windows account to test standard-user access.'
    }
}
finally { $identity.Dispose() }

$cli = Get-Item -LiteralPath $CliPath
if ($cli.PSIsContainer -or $cli.Name -ine 'wiresock-connect-cli.exe') {
    throw 'Select the installed WireSock Secure Connect CLI executable.'
}
$cliExecutable = $cli.FullName
$expectedFamily = if ($IpFamily -eq '4') { 'InterNetwork' } else { 'InterNetworkV6' }

function Invoke-WireSock {
    param([string[]] $CliArguments, [int] $Timeout = 15)
    Invoke-ProbeProcess -Path $cliExecutable -Arguments $CliArguments -TimeoutSeconds $Timeout
}

function Read-WireSockState {
    $result = Invoke-WireSock -CliArguments @('status')
    $state = Get-ProbeTunnelState $result.Output
    if ($result.TimedOut -or $state -eq 'Unknown') {
        throw 'WireSock status was unrecognized. Check the service and inspect the status format locally.'
    }
    return $state
}

function Wait-WireSockState {
    param([string[]] $DesiredStates)
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        $state = Read-WireSockState
        if ($state -in $DesiredStates) { return }
        Start-Sleep -Milliseconds 500
    } while ($timer.Elapsed.TotalSeconds -lt 20)
    throw 'WireSock did not reach the expected state. Check its UI and the lab endpoint.'
}

function Read-ExternalAddress {
    param([string] $Executable)
    $result = Invoke-ProbeProcess -Path $Executable -Arguments @(
        '-q', "--ipv$IpFamily", '--noproxy', '*', '--silent', '--fail', '--max-time', '10',
        '--proto', '=https', '--', $IpEchoUrl.AbsoluteUri
    )
    $address = $null
    if ($result.TimedOut -or $result.ExitCode -ne 0 -or
        -not [Net.IPAddress]::TryParse($result.Output.Trim(), [ref] $address)) {
        return $null
    }
    if ($address.AddressFamily.ToString() -ne $expectedFamily) { return $null }
    return $address.ToString()
}

$startState = Read-WireSockState
[pscustomobject]@{
    Check = 'StandardTokenStatus'
    FileVersion = $cli.VersionInfo.FileVersion
    Elevated = $false
    State = $startState
}
if ($PSCmdlet.ParameterSetName -eq 'Status') { return }
if ($startState -notin @('NotConnected', 'Disconnected')) {
    throw 'Use an isolated VM with WireSock disconnected and auto-connect disabled.'
}
if (-not $IpEchoUrl.IsAbsoluteUri -or $IpEchoUrl.Scheme -ne 'https' -or
    $IpEchoUrl.UserInfo -or $IpEchoUrl.Query -or $IpEchoUrl.Fragment) {
    throw 'Use an HTTPS test endpoint that returns only the source IP, with no credentials, query, or fragment.'
}
if ($ExpectedVpnIp.AddressFamily.ToString() -ne $expectedFamily) {
    throw 'The expected VPN address must match the selected IP family.'
}

$curlPath = Join-Path ([Environment]::SystemDirectory) 'curl.exe'
if (-not (Test-Path -LiteralPath $curlPath -PathType Leaf)) {
    throw 'Use a Windows VM with the system curl.exe available.'
}

$profile = 'WireSockPhase0_' + [guid]::NewGuid().ToString('N')
$directory = New-Item -ItemType Directory -Path (Join-Path $env:LOCALAPPDATA $profile)
$offlineStates = @('NotConnected', 'Disconnected')
$importAttempted = $false
$connectRequested = $false
try {
    $folder = 'Folder ' + [char]0x0622 + [char]0x0632 + [char]0x0645 + [char]0x0648 + [char]0x0646
    $locations = [ordered]@{
        ExactApp = 'Exact App/explicit.exe'
        FolderRoot = "$folder/root.exe"
        Subfolder = "$folder/Nested/child.exe"
        Control = "$folder-neighbor/control.exe"
    }
    $probes = [ordered]@{}
    foreach ($entry in $locations.GetEnumerator()) {
        $path = Join-Path $directory.FullName $entry.Value
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $path) -Force
        Copy-Item -LiteralPath $curlPath -Destination $path
        $probes[$entry.Key] = $path
    }

    $allowedApps = @($probes.ExactApp, (Join-Path $directory.FullName $folder))
    if ($IncludeSystem) { $allowedApps += 'system' }
    $source = [IO.File]::ReadAllText((Get-Item -LiteralPath $ConfigPath).FullName)
    $generated = New-ProbeConfig -Content $source -AllowedApps $allowedApps
    $destination = Join-Path $directory.FullName "$profile.conf"
    $exportPath = Join-Path $directory.FullName 'export.conf'

    $baseline = [ordered]@{}
    foreach ($probe in $probes.GetEnumerator()) {
        $baseline[$probe.Key] = Read-ExternalAddress $probe.Value
        if (-not $baseline[$probe.Key]) { throw "No baseline IP for $($probe.Key). Verify the probe endpoint." }
    }
    if (@($baseline.Values | Select-Object -Unique).Count -ne 1) {
        throw 'Baseline addresses differ across probes. Use a lab connection with a stable egress IP.'
    }
    $vpnAddress = $ExpectedVpnIp.ToString()
    if ($vpnAddress -eq $baseline.ExactApp) {
        throw 'The expected VPN IP matches the direct baseline. Use distinct egress paths.'
    }

    try {
        [IO.File]::WriteAllText($destination, $generated, [Text.UTF8Encoding]::new($false))
        $importAttempted = $true
        $import = Invoke-WireSock -CliArguments @('import', $destination)
    }
    finally { Remove-Item -LiteralPath $destination -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $destination) { throw 'The temporary import config could not be removed.' }
    if ($import.TimedOut) { throw 'Import timed out. Check WireSock service availability.' }

    try {
        $export = Invoke-WireSock -CliArguments @('export', $profile, $exportPath)
        if ($export.TimedOut -or -not (Test-Path -LiteralPath $exportPath -PathType Leaf)) {
            throw 'The profile could not be exported. Check import permissions and config validity.'
        }
        $preserved = Test-ProbeExportedRule -Content ([IO.File]::ReadAllText($exportPath)) -AllowedApps $allowedApps
    }
    finally { Remove-Item -LiteralPath $exportPath -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $exportPath) { throw 'The temporary export config could not be removed.' }
    [pscustomobject]@{
        Check = 'AllowlistRoundTrip'
        Preserved = $preserved
        ImportExit = $import.ExitCode
        ExportExit = $export.ExitCode
    }
    if (-not $preserved) { throw 'The exported allowlist did not match. Review the installed version locally.' }

    if ((Read-WireSockState) -notin $offlineStates) {
        throw 'Another WireSock connection appeared. Stop auto-connect before rerunning this probe.'
    }
    $connectRequested = $true
    $connection = Invoke-WireSock -CliArguments @('connect', $profile, '-network-lock', 'off', '-exit') -Timeout 45
    Wait-WireSockState @('Connected')
    [pscustomobject]@{ Check = 'ConnectConfirmed'; ExitCode = $connection.ExitCode; TimedOut = $connection.TimedOut }

    $active = [ordered]@{}
    foreach ($probe in $probes.GetEnumerator()) { $active[$probe.Key] = Read-ExternalAddress $probe.Value }
    $allPassed = $true
    foreach ($key in $probes.Keys) {
        $expected = if ($key -eq 'Control') { $baseline[$key] } else { $vpnAddress }
        $passed = $null -ne $active[$key] -and $active[$key] -eq $expected
        if (-not $passed) { $allPassed = $false }
        [pscustomobject]@{
            Check = $key
            IPFamily = $IpFamily
            Before = $baseline[$key]
            During = $active[$key]
            Passed = $passed
        }
    }

    if ($PauseForDnsAndSystem) {
        $null = Read-Host 'Run the documented DNS and System observations from another terminal, then press Enter'
    }
    if (-not $allPassed) {
        throw 'Traffic observations did not match expectations. Verify the VPN egress and test endpoint.'
    }
}
finally {
    try {
        if ($connectRequested) {
            $null = Invoke-WireSock -CliArguments @('disconnect') -Timeout 30
            Wait-WireSockState $offlineStates
            [pscustomobject]@{ Check = 'DisconnectConfirmed' }
        }
    }
    finally {
        try {
            if ($importAttempted) {
                $deletion = Invoke-WireSock -CliArguments @('delete', $profile)
                # Re-export to an empty destination to detect an owned profile left behind.
                $cleanupPath = Join-Path $directory.FullName 'cleanup-check.conf'
                $cleanup = Invoke-WireSock -CliArguments @('export', $profile, $cleanupPath)
                if ($deletion.TimedOut -or $deletion.ExitCode -ne 0 -or $cleanup.TimedOut -or
                    (Test-Path -LiteralPath $cleanupPath)) {
                    Write-Warning "Cleanup was inconclusive. In WireSock, check only the generated profile $profile."
                }
            }
        }
        finally { Remove-Item -LiteralPath $directory.FullName -Recurse -Force }
    }
}
