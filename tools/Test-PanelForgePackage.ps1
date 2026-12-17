#requires -Version 5.1
<#
.SYNOPSIS
Checks a trusted ZIP in a new directory without connecting to field equipment.
.DESCRIPTION
Use a SHA256 obtained from a trusted release channel. On success outputs JSON
without account, hostname, project, endpoint, or path data. The extracted files
are kept. -Launch opens just the tested Studio or simulation app, then closes
its own window. Field packages support offline self-check only.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Archive,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{64}$')][string]$Sha256,
    [Parameter(Mandatory)][string]$Destination,
    [switch]$Launch
)
$ErrorActionPreference = 'Stop'
if (-not [Environment]::Is64BitProcess -or [Environment]::OSVersion.Platform -ne 'Win32NT') {
    throw 'Use a 64-bit Windows PowerShell session.'
}
$zip = (Get-Item -LiteralPath $Archive).FullName
$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if (Test-Path -LiteralPath $target) { throw 'Destination must be a new directory.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$lock = [IO.File]::Open($zip, 'Open', 'Read', 'Read')
try {
    $digest = (Get-FileHash -InputStream $lock -Algorithm SHA256).Hash
    if ($digest -ne $Sha256) { throw 'ZIP SHA256 mismatch. No files extracted.' }
    New-Item -ItemType Directory -Path $target | Out-Null
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $target)
}
finally { $lock.Dispose() }

$studio = Test-Path -LiteralPath (Join-Path $target 'Studio.exe') -PathType Leaf
$runtime = Test-Path -LiteralPath (Join-Path $target 'Host.exe') -PathType Leaf
if ($studio -eq $runtime) { throw 'Expected exactly one application at ZIP root.' }
$kind = if ($studio) { 'Studio' } else { 'Host' }
$exe = Join-Path $target ($kind + '.exe')
$simulation = $null
if ($runtime) {
    $project = Get-Content -LiteralPath (Join-Path $target 'project.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $simulation = ($project.Simulation -is [bool] -and $project.Simulation -eq $true)
    if ($Launch -and -not $simulation) { throw 'Live projects may only use the offline self-check.' }
}
else {
    foreach ($file in @('runtime\Host.exe', 'runtime\coreclr.dll', 'samples\replay.csv')) {
        if (-not (Test-Path -LiteralPath (Join-Path $target $file) -PathType Leaf)) {
            throw "Missing template file: $file"
        }
    }
}
foreach ($file in @('coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', "$kind.deps.json", "$kind.runtimeconfig.json")) {
    if (-not (Test-Path -LiteralPath (Join-Path $target $file) -PathType Leaf)) { throw "Missing runtime file: $file" }
}
$version = (Get-Item -LiteralPath (Join-Path $target "$kind.dll")).VersionInfo.FileVersion
$result = [ordered]@{
    UTC = [datetime]::UtcNow.ToString('o')
    Application = $kind
    FileVersion = $version
    Simulation = $simulation
    Sha256 = $digest
    WindowsVersion = [Environment]::OSVersion.Version.ToString()
    LogicalProcessors = [Environment]::ProcessorCount
    HostSelfCheck = $null
    ResponsiveWindowMs = $null
    CoreClrLoadedFromPackage = $null
    WindowExitedNormally = $null
}
if ($Launch) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $app = Start-Process -FilePath $exe -WorkingDirectory $target -WindowStyle Hidden -PassThru
    try {
        do {
            Start-Sleep -Milliseconds 50
            $app.Refresh()
            if ($app.HasExited) { throw 'Application exited before a responsive window appeared.' }
        } while (($app.MainWindowHandle -eq 0 -or -not $app.Responding) -and $clock.ElapsedMilliseconds -lt 15000)
        if ($app.MainWindowHandle -eq 0 -or -not $app.Responding) { throw 'No responsive window within 15 seconds.' }
        $result.ResponsiveWindowMs = $clock.ElapsedMilliseconds
        $modules = @($app.Modules | Where-Object { $_.ModuleName -eq 'coreclr.dll' })
        $result.CoreClrLoadedFromPackage = $modules.Count -eq 1 -and $modules[0].FileName -eq (Join-Path $target 'coreclr.dll')
        if (-not $result.CoreClrLoadedFromPackage) { throw 'The application did not load its packaged CoreCLR.' }
    }
    finally {
        if (-not $app.HasExited -and $app.MainWindowHandle -ne 0) {
            $null = $app.CloseMainWindow()
            $result.WindowExitedNormally = $app.WaitForExit(10000) -and $app.ExitCode -eq 0
        }
        $app.Dispose()
    }
    if (-not $result.WindowExitedNormally) { throw 'Close the test window and inspect its prompts.' }
}
if ($runtime) {
    $check = Start-Process -FilePath $exe -ArgumentList '--check' -WorkingDirectory $target -WindowStyle Hidden -PassThru
    try {
        if (-not $check.WaitForExit(45000)) { throw 'Timeout during Host self-check.' }
        if ($check.ExitCode -ne 0) { throw 'Host self-check failed.' }
        $result.HostSelfCheck = $true
    }
    finally { $check.Dispose() }
}
$result | ConvertTo-Json
