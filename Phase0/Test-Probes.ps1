#requires -Version 7.4
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Probe.Common.ps1"

function Assert-Probe {
    param([bool] $Condition, [string] $Name)
    if (-not $Condition) { throw "Probe test failed: $Name" }
    Write-Output "PASS $Name"
}

function Assert-RejectedConfig {
    param([string] $Content, [string[]] $AllowedApps, [string] $ExpectedMessage)
    $message = ''
    try { $null = New-ProbeConfig -Content $Content -AllowedApps $AllowedApps }
    catch { $message = $_.Exception.Message }
    Assert-Probe ($message -like "$ExpectedMessage*") $ExpectedMessage
}

foreach ($script in Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.ps1') {
    $tokens = $null
    $errors = $null
    $null = [Management.Automation.Language.Parser]::ParseFile($script.FullName, [ref] $tokens, [ref] $errors)
    Assert-Probe ($errors.Count -eq 0) "Parse $($script.Name)"
}

$source = @'
[Interface]
PrivateKey = fixture-only
Address = 192.0.2.2/32

[Peer]
PublicKey = fixture-only
Endpoint = 192.0.2.1:51820
AllowedIPs = 0.0.0.0/0
'@
$apps = @('C:\Program Files\Example\app.exe', ('C:\Folder ' + [char]0x0622))
$generated = New-ProbeConfig -Content $source -AllowedApps $apps
Assert-Probe ($generated.StartsWith($source)) 'Keep source text'
Assert-Probe ($generated.Contains('#@ws:AllowedApps = ' + ($apps -join ', '))) 'Append prefixed rule'
Assert-Probe (Test-ProbeExportedRule $generated $apps) 'Read prefixed rule'
Assert-Probe (Test-ProbeExportedRule ($generated.Replace('#@ws:', '')) $apps) 'Read normalized export'
Assert-Probe (-not (Test-ProbeExportedRule $source $apps)) 'Detect missing rule'
Assert-Probe (-not (Test-ProbeExportedRule "`$generated`nAllowedApps = other" $apps)) 'Detect duplicate rule'
Assert-Probe (-not (Test-ProbeExportedRule ($generated.Replace($apps[1], 'C:\Other')) $apps)) 'Detect changed path'
Assert-RejectedConfig $source @() 'The allowlist must contain'
Assert-RejectedConfig $source @('C:\Bad,Path') 'An allowlist entry'
Assert-RejectedConfig ($source.Replace('[Peer]', "#@ws:PostUp = fixture`n[Peer]")) $apps 'Config contains a lifecycle command'
Assert-RejectedConfig ($source.Replace('[Peer]', "# comment`rPreUp = fixture`r[Peer]")) $apps 'Config contains a lifecycle command'
Assert-RejectedConfig "$source`n[Peer]" $apps 'Expected one Interface'
Assert-RejectedConfig "$source`n#@ws:AllowedApps = other" $apps 'Use an unmodified'
Assert-RejectedConfig ($source.Replace('Endpoint =', 'Other =')) $apps 'Config contains an unexpected'

Assert-Probe ((Get-ProbeTunnelState "Status: Connected`r`nExternal IP: 192.0.2.1") -eq 'Connected') 'Parse documented state token'
Assert-Probe ((Get-ProbeTunnelState 'NotConnected') -eq 'NotConnected') 'Differentiate offline and online'
Assert-Probe ((Get-ProbeTunnelState 'Attempt: Connected profile') -eq 'Unknown') 'Reject log text as status'
Assert-Probe ((Get-ProbeTunnelState "Connected`nDisconnected") -eq 'Unknown') 'Reject ambiguous status'
Assert-Probe ((Get-ProbeTunnelState '') -eq 'Unknown') 'Reject missing status'

$temp = Join-Path ([IO.Path]::GetTempPath()) ('Probe test ' + [guid]::NewGuid().ToString('N') + '.ps1')
try {
    [IO.File]::WriteAllText($temp, @'
if ($args[0] -eq 'wait') { Start-Sleep -Seconds 30; exit }
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
[Console]::WriteLine(('{0}|{1}' -f $args[0], $args[1]))
[Console]::Error.WriteLine('fixture on stderr')
exit 7
'@)
    $pwsh = (Get-Process -Id $PID).Path
    $startArgs = @('-NoProfile', '-NonInteractive', '-File', $temp)
    $result = Invoke-ProbeProcess -Path $pwsh -Arguments ($startArgs + $apps)
    Assert-Probe ($result.ExitCode -eq 7 -and -not $result.TimedOut) 'Preserve nonzero process exit'
    Assert-Probe ($result.Output.Trim() -ceq ($apps -join '|')) 'Preserve spaces and Persian arguments without stderr'
    $result = Invoke-ProbeProcess -Path $pwsh -Arguments ($startArgs + 'wait') -TimeoutSeconds 1
    Assert-Probe ($result.TimedOut -and $null -eq $result.ExitCode) 'Time out the child process'
}
finally { Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue }
