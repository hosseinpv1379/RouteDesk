function Invoke-ProbeProcess {
    param(
        [string] $Path,
        [string[]] $Arguments,
        [int] $TimeoutSeconds = 15
    )

    $start = [System.Diagnostics.ProcessStartInfo]::new($Path)
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $process = [System.Diagnostics.Process]::Start($start)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
            try { $process.Kill($true) }
            catch [InvalidOperationException] { if (-not $process.HasExited) { throw } }
            $null = $process.WaitForExit(5000)
            return [pscustomobject]@{ TimedOut = $true; ExitCode = $null; Output = '' }
        }
        $null = $stderr.GetAwaiter().GetResult()
        [pscustomobject]@{
            TimedOut = $false
            ExitCode = $process.ExitCode
            Output = $stdout.GetAwaiter().GetResult()
        }
    }
    finally { $process.Dispose() }
}

function Get-ProbeTunnelState {
    param([string] $Output)

    $states = @('NotConnected', 'Connecting', 'Connected', 'Disconnecting', 'Disconnected')
    # Ignore arbitrary log messages or profile names that happen to contain a state.
    $match = [regex]::Matches($Output, '(?im)^[ \t]*(?:(?:connection )?status[ \t]*:[ \t]*)?(NotConnected|Connecting|Connected|Disconnecting|Disconnected)[ \t]*\r?$')
    if ($match.Count -ne 1) { return 'Unknown' }
    $states -eq $match[0].Groups[1].Value
}

function New-ProbeConfig {
    param([string] $Content, [string[]] $AllowedApps)

    if ($AllowedApps.Count -eq 0) { throw 'The allowlist must contain at least one entry.' }
    foreach ($entry in $AllowedApps) {
        if ([string]::IsNullOrWhiteSpace($entry) -or $entry -match '[,\r\n]') {
            throw 'An allowlist entry is blank or contains a comma or newline.'
        }
    }
    $lines = $Content -split '\r\n|[\r\n]'
    if ($lines -match '^[ \t]*(?:#@ws:[ \t]*)?(?:PreUp|PostUp|PreDown|PostDown)[ \t]*=') {
        throw 'Config contains a lifecycle command. Use a disposable config without command hooks.'
    }

    $section = ''
    $interfaceFields = @('PrivateKey', 'Address', 'DNS', 'MTU', 'ListenPort')
    $peerFields = @('PublicKey', 'PresharedKey', 'Endpoint', 'AllowedIPs', 'PersistentKeepalive')
    $seen = @{}
    foreach ($line in $lines) {
        if ($line -match '^\s*(?:$|#(?!@ws:))') { continue }
        if ($line -match '^\s*\[(Interface|Peer)\]\s*$') {
            $next = $Matches[1]
            if (($next -eq 'Interface' -and $section -ne '') -or
                ($next -eq 'Peer' -and $section -ne 'Interface')) {
                throw 'Expected one Interface followed by one Peer.'
            }
            $section = $next
            continue
        }

        if ($line -notmatch '^\s*([A-Za-z]+)\s*=\s*(\S.*)$') {
            throw 'Use an unmodified, single-peer WireGuard lab config with standard fields.'
        }
        $key = $Matches[1]
        $fields = if ($section -eq 'Interface') { $interfaceFields } elseif ($section -eq 'Peer') { $peerFields }
        if ($key -notin $fields -or $seen.ContainsKey($key)) {
            throw 'Config contains an unexpected or duplicate field.'
        }
        $seen[$key] = $true
    }
    foreach ($field in @('PrivateKey', 'Address', 'PublicKey', 'Endpoint', 'AllowedIPs')) {
        if (-not $seen.ContainsKey($field)) { throw "Required lab config field is missing: $field." }
    }

    # Keep the original text intact and append inside the single Peer.
    $Content.TrimEnd() + "`r`n#@ws:AllowedApps = " + ($AllowedApps -join ', ') + "`r`n"
}

function Test-ProbeExportedRule {
    param([string] $Content, [string[]] $AllowedApps)

    $section = ''
    $rules = @()
    foreach ($line in ($Content -split '\r\n|[\r\n]')) {
        if ($line -match '^\s*\[([^\]]+)\]\s*$') { $section = $Matches[1] }
        if ($section -ne 'Peer' -or $line -notmatch '^\s*(?:#@ws:\s*)?AllowedApps\s*=\s*(.*?)\s*$') {
            continue
        }
        $rules += $Matches[1]
    }
    if ($rules.Count -ne 1) { return $false }
    $exportedApps = @($rules[0] -split ',' | ForEach-Object { $_.Trim() })
    if ($exportedApps.Count -ne $AllowedApps.Count) { return $false }
    foreach ($entry in $AllowedApps) {
        if ($entry -notin $exportedApps) { return $false }
    }
    return $true
}
