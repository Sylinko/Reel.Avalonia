#Requires -Version 7.2
[CmdletBinding(DefaultParameterSetName = 'Development')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Release')]
    [string] $Tag,

    [Parameter(ParameterSetName = 'Development')]
    [ValidateRange(1, 2147483647)]
    [int] $DevNumber
)

$ErrorActionPreference = 'Stop'
$projects = [ordered]@{
    'Reel.Avalonia'               = 'src'
    'Reel.Avalonia.Headless'      = 'headless'
    'Reel.Avalonia.FFmpeg'        = 'ffmpeg'
    'Reel.Avalonia.FFmpeg.Native' = 'ffmpeg-native'
}

function Check-Package([string] $Id) {
    $package = [IO.Compression.ZipFile]::OpenRead("$output/$Id.$version.nupkg")
    try {
        $reader = [IO.StreamReader]::new($package.GetEntry("$Id.nuspec").Open())
        try { $metadata = ([xml]$reader.ReadToEnd()).package.metadata }
        finally { $reader.Dispose() }

        if ($metadata.id -cne $Id -or $metadata.version -cne $version -or
            $metadata.readme -cne 'README.md' -or $metadata.icon -cne 'icon.png') {
            throw "Unexpected metadata for $Id $version"
        }
        foreach ($file in 'README.md', 'LICENSE', 'icon.png') {
            if (!$package.GetEntry($file).Length) { throw "$Id is missing $file" }
        }
        $symbols = [IO.Compression.ZipFile]::OpenRead("$output/$Id.$version.snupkg")
        try {
            foreach ($tfm in 'net8.0', 'net10.0', 'net11.0') {
                $path = "lib/$tfm/$Id"
                if (!$package.GetEntry("$path.dll") -or !$package.GetEntry("$path.xml") -or !$symbols.GetEntry("$path.pdb")) {
                    throw "Incomplete $tfm binaries, API docs or symbols for $Id"
                }
                $group = $metadata.dependencies.group | Where-Object targetFramework -eq $tfm
                if (!$group) { throw "$Id has no dependency group for $tfm" }
                foreach ($dep in $group.dependency) {
                    if ($dep.id -like 'Reel.Avalonia*' -and (!$projects.Contains($dep.id) -or $dep.version -cne $version)) {
                        throw "$Id ($tfm) references $($dep.id) $($dep.version) instead of this release"
                    }
                    if ($dep.id -in 'Avalonia', 'Avalonia.Headless' -and $dep.version -ne '12.0.0') {
                        throw "$Id ($tfm) raised the Avalonia baseline to $($dep.version)"
                    }
                }
            }
        }
        finally { $symbols.Dispose() }
    }
    finally { $package.Dispose() }
    Write-Host "Verified $Id $version"
}

Push-Location "$PSScriptRoot/.."
try {
    # Use canonical three-part versions. Reject aliases NuGet would normalize to another file name.
    $properties = @('-p:ContinuousIntegrationBuild=true')
    if ($PSBoundParameters.ContainsKey('Tag')) {
        $n = '(?:0|[1-9][0-9]*)'
        $part = "(?:$n|[0-9A-Za-z-]*[A-Za-z-][0-9A-Za-z-]*)"
        if ($Tag.Length -gt 65 -or $Tag -cnotmatch "\Av?(?<version>$n\.$n\.$n(?:-$part(?:\.$part)*)?)\z") {
            throw 'Expected a three-part release tag such as v0.1.0'
        }
        $version = $Matches.version
        $properties += "-p:PackageReleaseNotes=https://github.com/Sylinko/Reel.Avalonia/releases/tag/$Tag"
    }
    else {
        $version = dotnet msbuild src/Reel.Avalonia.csproj -nologo -getProperty:Version
        if ($LASTEXITCODE -or !$version) { throw 'Could not determine development version' }
        if ($PSBoundParameters.ContainsKey('DevNumber')) { $version = "$version.$DevNumber" }
    }
    $properties += "-p:Version=$version"
    $output = Join-Path $PWD "artifacts/packages/$version"

    dotnet build Reel.Avalonia.slnx -c Release --nologo @properties | Out-Host
    if ($LASTEXITCODE) { throw 'Release build failed' }
    foreach ($id in $projects.Keys) {
        dotnet pack "$($projects[$id])/$id.csproj" -c Release --no-build --nologo -o $output @properties | Out-Host
        if ($LASTEXITCODE) { throw "Could not pack $id" }
        Check-Package $id
    }
    # Only the version goes to the caller. Artifacts are never pushed by this script.
    return $version
}
finally { Pop-Location }
