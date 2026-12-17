# Requires Windows x64, PowerShell 7 and .NET 10 SDK.
param([switch]$NoRestore,[switch]$Zip)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet command failed" }
}
if (-not $NoRestore) { Invoke-Dotnet restore PanelForge.slnx -r win-x64 }
$root=Join-Path $PSScriptRoot 'artifacts/studio'
Invoke-Dotnet publish Host -r win-x64 -c Release --self-contained --no-restore -o "$root/runtime"
Invoke-Dotnet publish Studio -r win-x64 -c Release --self-contained --no-restore -o $root
foreach ($dir in @($root, "$root/runtime")) {
    Copy-Item LICENSE $dir
    New-Item "$dir/licenses" -ItemType Directory -Force | Out-Null
    Copy-Item licenses/* "$dir/licenses" -Force
}
Copy-Item README.md $root
New-Item "$root/docs" -ItemType Directory -Force | Out-Null
Copy-Item docs/* "$root/docs" -Force
New-Item "$root/samples" -ItemType Directory -Force | Out-Null
Copy-Item samples/* "$root/samples" -Force
Invoke-Dotnet build Checks -c Release -r win-x64 --no-restore
Invoke-Dotnet Checks/bin/Release/net10.0-windows/win-x64/Checks.dll $root
Invoke-Dotnet Checks/bin/Release/net10.0-windows/win-x64/Checks.dll --ui
if ($Zip) {
    $target=Join-Path $PSScriptRoot 'artifacts/PanelForge-win-x64.zip'
    if (Test-Path -LiteralPath $target) { throw "Archive already exists. Use a new build folder." }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($root,$target)
    Get-FileHash -Algorithm SHA256 $target
}
