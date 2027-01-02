#requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64', 'osx-x64', 'osx-arm64')]
    [string]$Runtime = [System.Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier,
    [string]$OutputDirectory,
    [string]$ArtifactsDirectory,
    [ValidateSet('Both', 'SelfHosted', 'Reference')]
    [string]$Compiler = 'Both',
    [string]$SelfHostedArtifact
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src/GeoBasic.Cli/GeoBasic.Cli.csproj'
[xml]$projectXml = Get-Content -LiteralPath $project -Raw
$version = $projectXml.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$release = Join-Path $root "artifacts/geobasic-$version"
if (!$OutputDirectory) { $OutputDirectory = Join-Path $release "linker-templates/$Runtime" }
if (!$ArtifactsDirectory) { $ArtifactsDirectory = Join-Path $release "native-build/$Runtime" }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$ArtifactsDirectory = [IO.Path]::GetFullPath($ArtifactsDirectory)

if ($Compiler -ne 'Reference') {
    if (!$SelfHostedArtifact) {
        $bootstrap = Join-Path $ArtifactsDirectory 'bootstrap'
        $SelfHostedArtifact = Join-Path $bootstrap 'command.blc'
        & (Join-Path $PSScriptRoot 'Build-SelfHostedCompiler.ps1') `
            -OutputPath $SelfHostedArtifact -ArtifactsDirectory $bootstrap
    }
    $SelfHostedArtifact = [IO.Path]::GetFullPath($SelfHostedArtifact)
    if (!(Test-Path -LiteralPath $SelfHostedArtifact -PathType Leaf)) {
        throw 'A verified self-hosted compiler artifact is required.'
    }
}

New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$variants = switch ($Compiler) {
    'Both' { 'SelfHosted'; 'Reference' }
    default { $Compiler }
}
$moduleNames = @('HttpApi.blc', 'Xml.blc', 'Data.blc')
$firstModuleHashes = @{}
foreach ($variant in $variants) {
    $commandName = if ($variant -eq 'SelfHosted') { 'geobasic' } else { 'geobasic-cs' }
    $build = Join-Path $ArtifactsDirectory $variant
    # Separate the two builds and use a fresh staging directory for each so a
    # previous build cannot accidentally supply a required single-file sidecar.
    $publish = Join-Path $build ('publish-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $publish -Force | Out-Null
    $publishArguments = @(
        'publish', $project, '--artifacts-path', $build,
        '-c', 'Release', '-r', $Runtime, '--self-contained', 'true',
        '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true', '-p:PublishTrimmed=false',
        '-p:PublishReadyToRun=false', '-p:DebugType=None', '-p:DebugSymbols=false',
        "-p:GeoBasicCommandName=$commandName",
        '--output', $publish, '--nologo'
    )
    if ($variant -eq 'SelfHosted') {
        $publishArguments += "-p:GeoBasicSelfHostedArtifact=$SelfHostedArtifact"
    }
    & dotnet @publishArguments
    if ($LASTEXITCODE -ne 0) { throw "GeoBasic $variant native publish failed for $Runtime." }

    $executableName = if ($Runtime.StartsWith('win-')) { "$commandName.exe" } else { $commandName }
    $executable = Join-Path $publish $executableName
    if (!(Test-Path -LiteralPath $executable -PathType Leaf)) { throw "Publish did not create $executableName." }
    & (Join-Path $PSScriptRoot 'Assert-NativeExecutable.ps1') -Path $executable -Runtime $Runtime
    if ($IsMacOS -and $Runtime.StartsWith('osx-')) {
        # Keep the SDK's ad hoc signature intact when distributing the template.
        & /usr/bin/codesign --verify --strict $executable
        if ($LASTEXITCODE -ne 0) { throw "Invalid macOS code signature on $executableName." }
    }
    # Only the expected packaged modules may accompany the native command.
    $modules = foreach ($moduleName in $moduleNames) {
        $module = Join-Path $publish "modules/$moduleName"
        if (!(Test-Path -LiteralPath $module -PathType Leaf)) { throw "Publish did not produce modules/$moduleName." }
        $module
    }
    $sidecars = @(Get-ChildItem -LiteralPath $publish -Recurse -File | Where-Object {
        $_.FullName -ne $executable -and $_.FullName -notin $modules -and $_.Extension -ne '.pdb'
    })
    if ($sidecars.Count -ne 0) {
        throw "Single-file publish left unexpected files: $($sidecars.Name -join ', ')"
    }

    $destination = Join-Path $OutputDirectory $executableName
    $moduleDirectory = Join-Path $OutputDirectory 'modules'
    New-Item -ItemType Directory -Path $moduleDirectory -Force | Out-Null
    foreach ($module in $modules) {
        $moduleName = Split-Path -Leaf $module
        $moduleHash = (Get-FileHash -LiteralPath $module -Algorithm SHA256).Hash
        if ($firstModuleHashes.ContainsKey($moduleName) -and $moduleHash -ne $firstModuleHashes[$moduleName]) {
            throw "The two launchers have different copies of $moduleName."
        }
        $firstModuleHashes[$moduleName] = $moduleHash
        Copy-Item -LiteralPath $module -Destination $moduleDirectory -Force
    }
    Copy-Item -LiteralPath $executable -Destination $destination -Force
    if (!$IsWindows) {
        # This is an absolute path. BSD chmod treats "--" after the mode as a filename.
        & chmod 755 $destination
        if ($LASTEXITCODE -ne 0) { throw "Unable to mark $destination executable." }
    }
    Write-Host "Published $destination"
    Write-Host "SHA256: $((Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash)"

    # The project assets identify the exact packages used in this variant.
    # Both variants use the same runtime and dependencies for this target.
    $noticeArgs = @{
        AssetsPath = Join-Path $build 'obj/GeoBasic.Cli/project.assets.json'
        Runtime = $Runtime
        Destination = Join-Path $OutputDirectory 'Notices'
    }
    & (Join-Path $PSScriptRoot 'Collect-DistributionNotices.ps1') @noticeArgs
}
