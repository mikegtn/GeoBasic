#requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64')]
    [string]$Runtime = [System.Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier,
    [string]$OutputDirectory,
    [string]$ArtifactsDirectory
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src/GeoBasic.Cli/GeoBasic.Cli.csproj'
[xml]$projectXml = Get-Content -LiteralPath $project -Raw
$version = $projectXml.Project.PropertyGroup.Version
$release = Join-Path $root "artifacts/geobasic-$version"
if (!$OutputDirectory) { $OutputDirectory = Join-Path $release "linker-templates/$Runtime" }
if (!$ArtifactsDirectory) { $ArtifactsDirectory = Join-Path $release "native-build/$Runtime" }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$ArtifactsDirectory = [IO.Path]::GetFullPath($ArtifactsDirectory)

# Always publish into a new staging directory so a previous build cannot
# accidentally supply a required sidecar to what should be a single-file app.
$publish = Join-Path $ArtifactsDirectory ('publish-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $publish -Force | Out-Null
$publishArguments = @(
    'publish', $project, '--artifacts-path', $ArtifactsDirectory,
    '-c', 'Release', '-r', $Runtime, '--self-contained', 'true',
    '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true', '-p:PublishTrimmed=false',
    '-p:PublishReadyToRun=false', '-p:DebugType=None', '-p:DebugSymbols=false',
    '--output', $publish, '--nologo'
)
& dotnet @publishArguments
if ($LASTEXITCODE -ne 0) { throw "GeoBasic native publish failed for $Runtime." }

$executableName = if ($Runtime.StartsWith('win-')) { 'geobasic.exe' } else { 'geobasic' }
$executable = Join-Path $publish $executableName
if (!(Test-Path -LiteralPath $executable -PathType Leaf)) { throw "Publish did not create $executableName." }
& (Join-Path $PSScriptRoot 'Assert-NativeExecutable.ps1') -Path $executable -Runtime $Runtime
$sidecars = @(Get-ChildItem -LiteralPath $publish -Recurse -File | Where-Object {
    $_.FullName -ne $executable -and $_.Extension -ne '.pdb'
})
if ($sidecars.Count -ne 0) {
    throw "Single-file publish left unexpected files: $($sidecars.Name -join ', ')"
}

New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$destination = Join-Path $OutputDirectory $executableName
Copy-Item -LiteralPath $executable -Destination $destination -Force
if (!$IsWindows) {
    & chmod 755 -- $destination
    if ($LASTEXITCODE -ne 0) { throw "Unable to mark $destination executable." }
}

# The project assets record the exact NuGet package locations used by this
# build, including any non-default global package folder. Keep the applicable
# notices with the distributable launcher.
$assets = Join-Path $ArtifactsDirectory 'obj/GeoBasic.Cli/project.assets.json'
$noticeArgs = @{
    AssetsPath = $assets
    Runtime = $Runtime
    Destination = Join-Path $OutputDirectory 'Notices'
}
& (Join-Path $PSScriptRoot 'Collect-DistributionNotices.ps1') @noticeArgs

Write-Host "Published $destination"
Write-Host "SHA256: $((Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash)"
