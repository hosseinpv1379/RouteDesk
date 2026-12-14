#requires -Version 7.4
[CmdletBinding()]
param(
    [string] $Product = (Join-Path $PSScriptRoot '../product'),
    [switch] $RequireCleanRuntime,
    [string] $PreviousInstaller
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$offline = Join-Path $Product 'RouteDesk-x64.exe'
$setupHelper = Join-Path $Product 'RouteDesk-Prerequisites-x64.exe'
$installedPayload = Join-Path $Product 'RouteDesk-Installed-x64.exe'
$helperPrefix = ''
if (!(Test-Path -LiteralPath $offline)) {
    # Older build artifacts used their self-contained desktop executable for both purposes.
    $offline = Join-Path $Product 'RouteDesk-Offline-Setup.exe'
    $setupHelper = Join-Path $Product 'RouteDesk-win-x64.exe'
    $installedPayload = $setupHelper
    $helperPrefix = '--offline-setup '
}
$directory = Join-Path $env:RUNNER_TEMP 'RouteDesk Offline'
$destination = Join-Path $directory 'Custom Install'
$settingsFolder = Join-Path $env:LOCALAPPDATA 'RouteDesk'
$settings = Join-Path $settingsFolder 'settings.json'
$started = Get-Date

function Invoke-Setup {
    param([string] $File, [string[]] $Extra, [int] $Expected, [string] $Log)
    $arguments = @('/CURRENTUSER', '/SP-', '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$Log`"") + $Extra
    $process = Start-Process -FilePath $File -ArgumentList $arguments -PassThru
    if (-not $process.WaitForExit(150000)) { throw "Setup timed out. Log: $Log" }
    if ($process.ExitCode -ne $Expected) {
        Get-Content -LiteralPath $Log -Tail 40
        Get-ChildItem -LiteralPath $env:TEMP -File -Filter '*.log' |
            Where-Object { $_.LastWriteTime -ge $started -and $_.Name -match 'Desktop|dotnet|WireSock' } |
            Sort-Object LastWriteTime | Select-Object -Last 12 |
            ForEach-Object {
                Write-Host "Prerequisite log: $($_.Name)"
                Select-String -LiteralPath $_.FullName -Pattern '^\[.*\]i(?:101|102|103|201|207|299):' |
                    ForEach-Object { Write-Host $_.Line }
                Get-Content -LiteralPath $_.FullName -Tail 35
            }
        Get-ItemProperty 'HKLM:\SOFTWARE\dotnet\Setup\InstalledVersions\x64',
            'HKLM:\SOFTWARE\WOW6432Node\dotnet\Setup\InstalledVersions\x64' -ErrorAction SilentlyContinue |
            Select-Object PSPath, InstallLocation | Format-List
        Get-ChildItem -LiteralPath (Join-Path $env:ProgramFiles 'dotnet/shared') -Directory -ErrorAction SilentlyContinue |
            ForEach-Object { Get-ChildItem -LiteralPath $_.FullName -Directory | Select-Object -ExpandProperty FullName }
        throw "Setup exited with $($process.ExitCode). Expected $Expected."
    }
}

if ($RequireCleanRuntime) {
    if ($env:GITHUB_ACTIONS -ne 'true') { throw 'Runtime removal is intended for a disposable GitHub runner.' }
    $runtimeName = '^Microsoft Windows Desktop Runtime\s+(?:-\s*)?10\.0\.\d+\s*\(x64\)$'
    $runtimeEntries = Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*',
        'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' |
        Where-Object { $_.PSObject.Properties['DisplayName'] -and
            $_.DisplayName -match $runtimeName }
    foreach ($entry in $runtimeEntries) { Write-Host "Installed Desktop Runtime entry: $($entry.DisplayName)" }
    foreach ($bundle in ($runtimeEntries | Where-Object { $_.PSObject.Properties['QuietUninstallString'] })) {
        if ($bundle.QuietUninstallString -notmatch '^"([^"]+)"\s+(/uninstall /quiet)$') {
            throw "Unexpected uninstall command for $($bundle.DisplayName)."
        }
        $uninstaller = $Matches[1]
        if ((Get-AuthenticodeSignature -LiteralPath $uninstaller).Status -ne 'Valid') {
            throw 'Cannot validate the installed .NET uninstaller.'
        }
        Write-Host "Uninstalling Desktop Runtime bundle: $($bundle.DisplayName)"
        $result = Start-Process $uninstaller -ArgumentList '/uninstall /quiet /norestart' -Wait -PassThru
        if ($result.ExitCode -notin 0, 3010) { throw "Runtime removal failed with exit code $($result.ExitCode)." }
    }

    # Visual Studio can leave a shared Desktop Runtime MSI registered after the bundle is removed.
    $windowsInstaller = New-Object -ComObject WindowsInstaller.Installer
    $desktopProducts = foreach ($msi in $windowsInstaller.ProductsEx('', '', 4)) { # Machine context
        $name = $msi.InstallProperty('ProductName')
        if ($name -match $runtimeName) {
            [pscustomobject]@{ Name = $name; Code = $msi.ProductCode() }
        }
    }
    foreach ($msi in $desktopProducts) {
        Write-Host "Uninstalling Desktop Runtime MSI: $($msi.Name) $($msi.Code)"
        # A registered SDK dependency can otherwise make MSI skip removal on this disposable runner.
        $result = Start-Process (Join-Path $env:SystemRoot 'System32/msiexec.exe') `
            -ArgumentList '/x', $msi.Code, '/quiet', '/norestart', 'IGNOREDEPENDENCIES=ALL' -Wait -PassThru
        if ($result.ExitCode -notin 0, 3010) {
            throw "Removal of $($msi.Name) failed with exit code $($result.ExitCode)."
        }
    }
    foreach ($msi in $windowsInstaller.ProductsEx('', '', 4)) {
        $name = $msi.InstallProperty('ProductName')
        if ($name -match $runtimeName) { throw "Desktop Runtime MSI is still registered after cleanup: $name" }
    }

    # Hide remaining SDK files only after all Desktop Runtime MSIs have been removed.
    $desktopShared = Join-Path $env:ProgramFiles 'dotnet/shared/Microsoft.WindowsDesktop.App'
    if (Test-Path -LiteralPath $desktopShared) {
        Get-ChildItem -LiteralPath $desktopShared -Directory -Filter '10.0.*' |
            Rename-Item -NewName { "disabled-$($_.Name)" }
    }
}

$probe = Start-Process $setupHelper -ArgumentList "${helperPrefix}probe x64" -Wait -PassThru
if ($probe.ExitCode -notin 10, 11 -or ($RequireCleanRuntime -and $probe.ExitCode -ne 11)) {
    throw "Unexpected initial prerequisite state. Probe exit: $($probe.ExitCode)."
}
Write-Host "Initial prerequisite probe: $($probe.ExitCode) (10 = runtime present, 11 = runtime absent)."

$null = New-Item -ItemType Directory -Path $directory, $settingsFolder -Force
if (Test-Path -LiteralPath $settings) { throw 'Expected a fresh RouteDesk settings directory for this smoke test.' }
Set-Content -LiteralPath $settings -Value '{"LightTheme":true}'
$settingsHash = (Get-FileHash -LiteralPath $settings).Hash
$expectedApp = (Get-FileHash -LiteralPath $installedPayload).Hash
$adapters = @(Get-NetAdapter | Where-Object Status -eq Up)
if (!$adapters.Count) { throw 'Expected an active adapter to disconnect for the smoke test.' }
$declineLog = Join-Path $directory 'Declined.log'
$cleanLog = Join-Path $directory 'Clean.log'
$reuseLog = Join-Path $directory 'Reuse.log'

if ($PreviousInstaller) {
    $oldDestination = Join-Path $directory 'Upgrade from Previous Release'
}

try {
    $adapters | Disable-NetAdapter -Confirm:$false
    if (Get-NetAdapter | Where-Object Status -eq Up) { throw 'A network adapter remained up.' }

    Invoke-Setup $offline @("/DIR=`"$destination`"") 7 $declineLog
    if (Test-Path -LiteralPath (Join-Path $destination 'vipnetworkvpn.exe')) {
        throw 'Setup installed RouteDesk after prerequisite consent was withheld.'
    }

    $badPayload = Join-Path $directory 'Invalid Payload'
    $null = New-Item -ItemType Directory -Path $badPayload
    $helper = Join-Path $badPayload 'RouteDesk.exe'
    Copy-Item -LiteralPath $setupHelper -Destination $helper
    Set-Content -LiteralPath (Join-Path $badPayload 'DesktopRuntime-x64.exe') -Value 'invalid runtime'
    $badWireSock = Join-Path $badPayload 'WireSock-x64.exe'
    Set-Content -LiteralPath $badWireSock -Value 'invalid WireSock installer'
    $probe = Start-Process $helper -ArgumentList "${helperPrefix}install x64" -Wait -PassThru
    if ($probe.ExitCode -ne 12) { throw 'The offline helper did not reject the corrupt payload.' }
    Copy-Item -LiteralPath (Join-Path $Product 'RouteDesk-win-arm64.exe') -Destination $badWireSock -Force
    $probe = Start-Process $helper -ArgumentList "${helperPrefix}install x64" -Wait -PassThru
    if ($probe.ExitCode -ne 12) { throw 'The offline helper did not reject the wrong architecture payload.' }

    $cleanArguments = @('/AcceptPrerequisiteLicenses=1', "/DIR=`"$destination`"")
    if ($PreviousInstaller) {
        Invoke-Setup $PreviousInstaller @("/DIR=`"$oldDestination`"") 0 (Join-Path $directory 'Old.log')
        $destination = $oldDestination
        $previousApp = Join-Path $destination 'RouteDesk.exe'
        if ((Get-FileHash -LiteralPath $previousApp).Hash -eq $expectedApp) {
            throw 'The previous installer already contains the current executable.'
        }
        $cleanArguments = @('/AcceptPrerequisiteLicenses=1')
    }
    Invoke-Setup $offline $cleanArguments 0 $cleanLog
    $app = Join-Path $destination 'vipnetworkvpn.exe'
    if ($PreviousInstaller -and !(Test-Path -LiteralPath $app)) { $app = $previousApp }
    if ((Get-FileHash -LiteralPath $app).Hash -ne $expectedApp) { throw 'Incorrect x64 payload in the custom folder.' }
    $probe = Start-Process $app -ArgumentList '--offline-setup probe x64' -Wait -PassThru
    if ($probe.ExitCode -ne 0) { throw 'Setup did not leave a compatible WireSock installation.' }

    Invoke-Setup $offline @() 0 $reuseLog
    $log = Get-Content -LiteralPath $reuseLog -Raw
    if ($log -notmatch 'Using the compatible WireSock Secure Connect installation\.' -or
        $log -match 'Offline prerequisites \(install,') {
        throw 'Setup did not skip prerequisite installation on the second pass.'
    }
    if ((Get-FileHash -LiteralPath $app).Hash -ne $expectedApp -or
        (Get-FileHash -LiteralPath $settings).Hash -ne $settingsHash) {
        throw 'Setup did not preserve the custom installation directory or settings.'
    }
}
finally {
    $adapters | Enable-NetAdapter -Confirm:$false
}
Write-Host 'The disconnected Windows runner passed consent, invalid payload, installation, CLI, reuse and settings checks.'
