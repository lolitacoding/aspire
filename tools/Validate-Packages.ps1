[CmdletBinding()]
param(
    [string]$ArtifactDirectory = (Join-Path $PSScriptRoot '../artifacts')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$expectedIds = @(
    'Lolitacoding.Aspire.Hosting.Nacos'
    'Lolitacoding.Aspire.Nacos'
    'Lolitacoding.Aspire.Hosting.RocketMQ'
    'Lolitacoding.Aspire.RocketMQ'
)

# Resolve the selected SDK rather than assuming a platform-specific dotnet installation path.
$sdkVersion = (& dotnet --version | Out-String).Trim()
if ($LASTEXITCODE -ne 0) { throw 'Cannot determine the current .NET SDK version.' }
$installedSdks = @(& dotnet --list-sdks)
if ($LASTEXITCODE -ne 0) { throw 'Cannot list the installed .NET SDKs.' }
$versioningAssembly = $null
foreach ($sdk in $installedSdks) {
    if ($sdk -match '^\s*(\S+)\s+\[(.+)\]\s*$' -and $Matches[1] -eq $sdkVersion) {
        $versioningAssembly = Join-Path $Matches[2] "$sdkVersion/NuGet.Versioning.dll"
        if (Test-Path -LiteralPath $versioningAssembly -PathType Leaf) { break }
    }
}
if (!$versioningAssembly -or !(Test-Path -LiteralPath $versioningAssembly -PathType Leaf)) {
    throw "NuGet.Versioning.dll was not found in the current .NET SDK ($sdkVersion)."
}
Add-Type -Path $versioningAssembly

function Read-Package {
    param([System.IO.FileInfo]$File, [switch]$Symbols)

    $archive = [System.IO.Compression.ZipFile]::OpenRead($File.FullName)
    try {
        $nuspecEntries = @($archive.Entries | Where-Object { $_.FullName -match '^[^/\\]+\.nuspec$' })
        if ($nuspecEntries.Count -ne 1) { throw "$($File.Name): expected exactly one root nuspec." }
        $reader = [System.IO.StreamReader]::new($nuspecEntries[0].Open())
        try { [xml]$nuspec = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $metadata = $nuspec.SelectSingleNode("/*[local-name()='package']/*[local-name()='metadata']")
        if (!$metadata) { throw "$($File.Name): nuspec metadata is missing." }
        $idNode = $metadata.SelectSingleNode("*[local-name()='id']")
        $versionNode = $metadata.SelectSingleNode("*[local-name()='version']")
        if (!$idNode -or !$versionNode) { throw "$($File.Name): nuspec ID or version is missing." }
        $packageId = $idNode.InnerText
        if ($expectedIds -cnotcontains $packageId) { throw "$($File.Name): unexpected package ID '$packageId'." }
        try { $version = [NuGet.Versioning.NuGetVersion]::Parse($versionNode.InnerText) } catch {
            throw "$($File.Name): invalid package version '$($versionNode.InnerText)'."
        }
        if ($File.Name -cne "$packageId.$($version.ToNormalizedString())$($File.Extension)") {
            throw "$($File.Name): filename does not match the nuspec ID and version."
        }

        $requiredEntries = @("$packageId.nuspec")
        if ($Symbols) {
            $requiredEntries += "lib/net11.0/$packageId.pdb"
        } else {
            $requiredEntries += @("lib/net11.0/$packageId.dll", 'README.md', 'icon.png')
        }
        foreach ($entry in $requiredEntries) {
            if (!$archive.GetEntry($entry)) { throw "$($File.Name): missing $entry." }
        }

        $hasNacosDependency = $false
        foreach ($dependency in $metadata.SelectNodes("*[local-name()='dependencies']//*[local-name()='dependency']")) {
            $dependencyId = $dependency.GetAttribute('id')
            $versionText = $dependency.GetAttribute('version')
            if ($dependencyId -eq 'Lolitacoding.Nacos.Extensions.DependencyInjection') {
                throw "$($File.Name): retired dependency '$dependencyId' must not be packaged."
            }
            $range = $null
            # A bare version such as 0.3.0 is also an inclusive minimum in NuGet syntax.
            if (![NuGet.Versioning.VersionRange]::TryParse($versionText, [ref]$range) -or
                !$range.HasLowerBound -or !$range.IsMinInclusive -or $range.HasUpperBound -or $range.IsFloating) {
                throw "$($File.Name): dependency '$dependencyId' range '$versionText' must have an inclusive, nonfloating minimum and no upper bound."
            }
            if ($dependencyId -eq 'Lolitacoding.Nacos') {
                $hasNacosDependency = $true
                if ($range.MinVersion -lt [NuGet.Versioning.NuGetVersion]::Parse('0.3.0')) {
                    throw "$($File.Name): Lolitacoding.Nacos must require version 0.3.0 or later."
                }
            }
        }
        if ($packageId -eq 'Lolitacoding.Aspire.Nacos' -and !$hasNacosDependency) {
            throw "$($File.Name): the Nacos client must depend directly on Lolitacoding.Nacos >= 0.3.0."
        }
        return [pscustomobject]@{ Id = $packageId; Version = $version }
    } finally {
        $archive.Dispose()
    }
}

$packages = @(Get-ChildItem -LiteralPath $ArtifactDirectory -File -Filter '*.nupkg')
$symbols = @(Get-ChildItem -LiteralPath $ArtifactDirectory -File -Filter '*.snupkg')
if ($packages.Count -ne $expectedIds.Count -or $symbols.Count -ne $expectedIds.Count) {
    throw "Expected $($expectedIds.Count) nupkg and snupkg files; found $($packages.Count) nupkg and $($symbols.Count) snupkg in '$ArtifactDirectory'."
}
$packageById = @{}
foreach ($file in $packages) {
    $package = Read-Package -File $file
    if ($packageById.ContainsKey($package.Id)) { throw "Duplicate package ID '$($package.Id)'." }
    $packageById[$package.Id] = $package
}
$symbolsById = @{}
foreach ($file in $symbols) {
    $package = Read-Package -File $file -Symbols
    if ($symbolsById.ContainsKey($package.Id)) { throw "Duplicate symbol package ID '$($package.Id)'." }
    $symbolsById[$package.Id] = $package
}
foreach ($packageId in $expectedIds) {
    if (!$packageById.ContainsKey($packageId) -or !$symbolsById.ContainsKey($packageId)) {
        throw "$($packageId): package or symbol package is missing."
    }
    if (!$packageById[$packageId].Version.Equals($symbolsById[$packageId].Version)) {
        throw "$($packageId): package and symbol package versions do not match."
    }
    Write-Output "Validated $packageId $($packageById[$packageId].Version)"
}
Write-Output "Validated $($expectedIds.Count) package/symbol pairs and all dependency ranges."
