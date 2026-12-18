#requires -Version 7.0
<#
.SYNOPSIS
Read the evidence of an Invoke-PanelForgeSoak run. Does not start a new test.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$folder = (Get-Item -LiteralPath $OutputDirectory).FullName
$statusPath = Join-Path $folder 'status.json'
$state = Get-Content -LiteralPath $statusPath -Raw | ConvertFrom-Json
$begin = ([DateTimeOffset]$state.StartUtc).ToUniversalTime()
$csv = Join-Path $folder 'data/monitor.csv'
$reportFile = Join-Path $folder 'report.json'
$last = $null
$supervisorLive = $false
$probeLive = $false
$observed = $state.State
if ($state.State -in @('Starting', 'Running', 'Analyzing')) {
    $supervisor = Get-CimInstance Win32_Process -Filter "ProcessId=$([int]$state.SupervisorPid)"
    $probe = Get-CimInstance Win32_Process -Filter "ProcessId=$([int]$state.ProbePid)"
    $supervisorLive = $null -ne $supervisor -and $supervisor.Name -eq 'pwsh.exe' -and
        $supervisor.CreationDate.ToUniversalTime() -le $begin.UtcDateTime.AddSeconds(2)
    $probeLive = $null -ne $probe -and $probe.Name -eq 'dotnet.exe' -and
        $probe.CommandLine -match ('--load\s+' + [int]$state.TargetSeconds + '\s') -and
        $probe.CommandLine.Contains((Join-Path $folder 'data'), [StringComparison]::OrdinalIgnoreCase)
    $state = Get-Content -LiteralPath $statusPath -Raw | ConvertFrom-Json
    $observed = $state.State
    if ($state.State -eq 'Running' -and -not $probeLive) { $observed = 'ProbeNotObserved' }
    if ($state.State -in @('Starting', 'Running', 'Analyzing') -and -not $supervisorLive) {
        $observed = if ($probeLive) { 'ProbeOnly' } else { 'NoProcessObserved' }
    }
}
if (Test-Path -LiteralPath $csv) {
    $last = Import-Csv -LiteralPath $csv | Where-Object { $_.rendered -match '^\d+$' } | Select-Object -Last 1
}
if ($state.State -eq 'Passed') {
    if ($state.ProbeExit -ne 0 -or $state.ReportExit -ne 0 -or !(Test-Path -LiteralPath $reportFile)) {
        $observed = 'IncompleteEvidence'
    }
    else {
        $report = Get-Content -LiteralPath $reportFile -Raw | ConvertFrom-Json
        if ($report.TargetSeconds -ne $state.TargetSeconds -or $report.Seconds -lt $state.TargetSeconds -or
            $report.Findings.Count -ne 0 -or [double]$last.seconds -lt $state.TargetSeconds) {
            $observed = 'InconsistentEvidence'
        }
    }
}
[pscustomobject]@{
    Observed = $observed
    ProbeLive = $probeLive
    SupervisorLive = $supervisorLive
    TargetSeconds = $state.TargetSeconds
    StartLocal = $begin.ToLocalTime().ToString('o')
    ExpectedEndLocal = $begin.AddSeconds($state.TargetSeconds).ToLocalTime().ToString('o')
    LastSampleSeconds = $last.seconds
    Frames = $last.frames
    DisplayUpdates = $last.screenUpdates
    P95ms = $last.p95_ms
    WorkingSetMB = $last.workingSetMB
    Missing = $last.queueLost
    Error = $last.errors
    ProbeExit = $state.ProbeExit
    ReportExit = $state.ReportExit
}
