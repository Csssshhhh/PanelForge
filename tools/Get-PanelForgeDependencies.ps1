#requires -Version 7.0
<#
.SYNOPSIS
List NuGet and runtime packs actually referenced by a published Studio + Host.
Run on the build machine with its original NuGet cache. No remote lookups.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$StudioDirectory,
    [string]$PackageCache = $(if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget/packages' })
)
$ErrorActionPreference = 'Stop'
$catalog = @{}
foreach ($entry in @('Studio.deps.json', 'runtime/Host.deps.json')) {
    $path = Join-Path $StudioDirectory $entry
    $data = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -AsHashtable
    foreach ($name in $data.libraries.Keys) {
        $library = $data.libraries[$name]
        if ($library.type -eq 'project') { continue }
        if ($library.type -notin @('package','runtimepack')) { throw "Unknown component $name ($($library.type))" }
        if (-not $catalog.ContainsKey($name)) { $catalog[$name] = @() }
        $catalog[$name] += if ($entry -eq 'Studio.deps.json') { 'Studio' } else { 'Host' }
    }
}
foreach ($name in ($catalog.Keys | Sort-Object)) {
    $id,$version = ($name -replace '^runtimepack\.', '') -split '/', 2
    $base = Join-Path $PackageCache ($id.ToLowerInvariant() + '/' + $version)
    $spec = Join-Path $base ($id.ToLowerInvariant() + '.nuspec')
    $nupkg = Join-Path $base ($id.ToLowerInvariant() + '.' + $version + '.nupkg')
    $metadata = ([xml](Get-Content -LiteralPath $spec -Raw)).package.metadata
    if ($metadata.id -ne $id -or $metadata.version -ne $version -or !$metadata.license.InnerText) {
        throw "Review package identity or license metadata: $name"
    }
    $hash = (Get-FileHash -LiteralPath $nupkg -Algorithm SHA512).Hash
    $cached = [Convert]::FromBase64String((Get-Content -LiteralPath "$nupkg.sha512" -Raw).Trim())
    if ($hash -ne ([BitConverter]::ToString($cached) -replace '-', '')) { throw "Package hash mismatch: $id" }
    [pscustomobject]@{
        Package = [string]$metadata.id
        Version = $version
        UsedBy = $catalog[$name] -join '+'
        License = [string]$metadata.license.InnerText
        ThirdPartyNotices = (Get-ChildItem -LiteralPath $base -File -Filter '*NOTICES*').Name -join '+'
        NuGetPackageSHA512 = $hash
    }
}
