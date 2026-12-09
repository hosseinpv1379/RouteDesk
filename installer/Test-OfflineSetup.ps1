#requires -Version 7.4
[CmdletBinding()]
param([string] $Product = (Join-Path $PSScriptRoot '../product'))

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$offline = Join-Path $Product 'RouteDesk-Offline-Setup.exe'
$portable = Join-Path $Product 'RouteDesk-win-x64.exe'
$directory = Join-Path $env:RUNNER_TEMP 'RouteDesk Offline'
$destination = Join-Path $directory 'Custom Install'
$settingsFolder = Join-Path $env:LOCALAPPDATA 'RouteDesk'
$settings = Join-Path $settingsFolder 'settings.json'

function Invoke-Setup {
    param([string] $File, [string[]] $Extra, [int] $Expected, [string] $Log)
    $arguments = @('/CURRENTUSER', '/SP-', '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$Log`"") + $Extra
    $process = Start-Process -FilePath $File -ArgumentList $arguments -PassThru
    if (-not $process.WaitForExit(150000)) { throw "Setup timed out. Log: $Log" }
    if ($process.ExitCode -ne $Expected) {
        Get-Content -LiteralPath $Log -Tail 40
        throw "Setup exited with $($process.ExitCode). Expected $Expected."
    }
}

$probe = Start-Process $portable -ArgumentList '--offline-setup probe x64' -Wait -PassThru
if ($probe.ExitCode -notin 10, 11) { throw "Expected a runner without WireSock. Probe exit: $($probe.ExitCode)." }
Write-Host "Initial prerequisite probe: $($probe.ExitCode) (10 = runtime present, 11 = runtime absent)."

$null = New-Item -ItemType Directory -Path $directory, $settingsFolder -Force
if (Test-Path -LiteralPath $settings) { throw 'Expected a fresh RouteDesk settings directory for this smoke test.' }
Set-Content -LiteralPath $settings -Value '{"LightTheme":true}'
$settingsHash = (Get-FileHash -LiteralPath $settings).Hash
$expectedApp = (Get-FileHash -LiteralPath $portable).Hash
$adapters = @(Get-NetAdapter | Where-Object Status -eq Up)
if (!$adapters.Count) { throw 'Expected an active adapter to disconnect for the smoke test.' }
$declineLog = Join-Path $directory 'Declined.log'
$cleanLog = Join-Path $directory 'Clean.log'
$reuseLog = Join-Path $directory 'Reuse.log'

try {
    $adapters | Disable-NetAdapter -Confirm:$false
    if (Get-NetAdapter | Where-Object Status -eq Up) { throw 'A network adapter remained up.' }

    Invoke-Setup $offline @("/DIR=`"$destination`"") 7 $declineLog
    if (Test-Path -LiteralPath (Join-Path $destination 'RouteDesk.exe')) {
        throw 'Setup installed RouteDesk after prerequisite consent was withheld.'
    }

    Invoke-Setup $offline @("/DIR=`"$destination`"", '/AcceptPrerequisiteLicenses=1') 0 $cleanLog
    $app = Join-Path $destination 'RouteDesk.exe'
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
Write-Host 'The disconnected Windows runner passed consent, installation, CLI, reuse and settings checks.'
