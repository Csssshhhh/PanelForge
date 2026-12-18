#requires -Version 7.0
<#
.SYNOPSIS
Run a local, simulated PanelForge load test and preserve both exit codes.
.DESCRIPTION
Pass the Release Checks.dll and a new output directory. No change to power
settings, startup items, local accounts, or equipment. Keep the PC awake.
A partial run cannot be resumed or joined to another run for acceptance.
#>
[CmdletBinding()]
param(
    [string]$Checks = (Join-Path $PSScriptRoot '../Checks/bin/Release/net10.0-windows/win-x64/Checks.dll'),
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateRange(5,172800)][int]$Seconds = 86400
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$runner = (Get-Item -LiteralPath $Checks).FullName
$dotnet = (Get-Command dotnet.exe -CommandType Application | Select-Object -First 1).Source
$folder = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $folder) { throw 'A new output directory is required.' }
New-Item -ItemType Directory -Path $folder | Out-Null
$data = Join-Path $folder 'data'
$state = [ordered]@{
    StartUtc = [DateTimeOffset]::UtcNow.ToString('o')
    FinishedUtc = $null
    TargetSeconds = $Seconds
    SupervisorPid = $PID
    ProbePid = $null
    ChecksSha256 = (Get-FileHash -LiteralPath $runner).Hash
    ProbeExit = $null
    ReportExit = $null
    State = 'Starting'
}
function Save-ProbeStatus {
    $tmp = Join-Path $folder 'status.new'
    $state | ConvertTo-Json | Set-Content -LiteralPath $tmp -Encoding utf8NoBOM
    [IO.File]::Move($tmp, (Join-Path $folder 'status.json'), $true)
}
Save-ProbeStatus
try {
    $probe = Start-Process -FilePath $dotnet -WindowStyle Hidden -PassThru -ArgumentList @(
        ('"' + $runner + '"'), '--load', $Seconds, ('"' + $data + '"')
    ) -RedirectStandardOutput (Join-Path $folder 'stdout.log') -RedirectStandardError (Join-Path $folder 'stderr.log')
    $state.ProbePid = $probe.Id
    $state.State = 'Running'
    Save-ProbeStatus
    $probe.WaitForExit()
    $state.ProbeExit = $probe.ExitCode
    $probe.Dispose()
    $state.State = 'Analyzing'
    Save-ProbeStatus
    if ((Get-FileHash -LiteralPath $runner).Hash -ne $state.ChecksSha256) { throw 'Checks binary changed during this run.' }
    $report = & $dotnet $runner --report $data $Seconds 2> (Join-Path $folder 'report-errors.log')
    $state.ReportExit = $LASTEXITCODE
    $report | Set-Content -LiteralPath (Join-Path $folder 'report.json') -Encoding utf8NoBOM
    $parsed = $report | ConvertFrom-Json
    if ($state.ProbeExit -ne 0 -or $state.ReportExit -ne 0 -or $parsed.TargetSeconds -ne $Seconds -or
        $parsed.Seconds -lt $Seconds -or $parsed.Findings.Count -ne 0) { throw 'Load test or post-run verification failed.' }
    $state.State = 'Passed'
}
catch {
    $state.State = 'Failed'
    throw
}
finally {
    $state.FinishedUtc = [DateTimeOffset]::UtcNow.ToString('o')
    Save-ProbeStatus
}
$state | ConvertTo-Json
