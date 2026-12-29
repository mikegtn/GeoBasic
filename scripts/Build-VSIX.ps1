#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [string]$ArtifactsDirectory,
    [string]$CompilerArtifact
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src/GeoBasic.Cli/GeoBasic.Cli.csproj'
[xml]$projectXml = Get-Content -LiteralPath $project -Raw
$version = $projectXml.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if (!$ArtifactsDirectory) { $ArtifactsDirectory = Join-Path $root "artifacts/geobasic-$version/vsix" }
$stage = Join-Path ([IO.Path]::GetFullPath($ArtifactsDirectory)) ('stage-' + [Guid]::NewGuid().ToString('N'))
if (!$OutputDirectory) { $OutputDirectory = $stage }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$extension = Join-Path $stage 'extension'
$runtime = Join-Path $extension 'runtime'
New-Item -ItemType Directory -Path $runtime, $OutputDirectory -Force | Out-Null

if (!$CompilerArtifact) {
    $bootstrap = Join-Path $stage 'bootstrap'
    $CompilerArtifact = Join-Path $bootstrap 'command.blc'
    & (Join-Path $PSScriptRoot 'Build-SelfHostedCompiler.ps1') `
        -OutputPath $CompilerArtifact -ArtifactsDirectory $bootstrap
}
$CompilerArtifact = [IO.Path]::GetFullPath($CompilerArtifact)
$hash = (Get-FileHash -LiteralPath $CompilerArtifact).Hash
$receipt = Get-Content -LiteralPath "$CompilerArtifact.bootstrap.json" -Raw | ConvertFrom-Json
if ($receipt.version -ne $version -or
    @($receipt.sha256, $receipt.stage0Sha256, $receipt.stage1Sha256, $receipt.stage2Sha256).Where({ $_ -ne $hash }).Count) {
    throw 'The self-hosted compiler must match a verified bootstrap for this GeoBasic version.'
}
foreach ($source in Get-ChildItem -LiteralPath (Join-Path $root 'compiler') -Filter '*.bas' -File) {
    $entry = @($receipt.sourceFiles | Where-Object { $_.file -ceq $source.Name })
    if ($entry.Count -ne 1 -or $entry[0].sha256 -ne (Get-FileHash -LiteralPath $source.FullName).Hash) {
        throw "Compiler source differs from the bootstrap receipt: $($source.Name)"
    }
}

$sourceFiles = @(git -C $root ls-files -- vscode-extension/)
if ($LASTEXITCODE -ne 0 -or !$sourceFiles.Count) { throw 'Unable to list the tracked extension sources.' }
foreach ($relative in $sourceFiles) {
    $destination = Join-Path $extension ($relative.Substring('vscode-extension/'.Length))
    New-Item -ItemType Directory -Path (Split-Path $destination -Parent) -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $root $relative) -Destination $destination
}

# Reuse the generated build paths so the shared runtime assemblies can be compared byte for byte.
$build = Join-Path $stage 'shared-build'
$identities = [ordered]@{'geobasic-cs' = 'Compiler: C# (reference)'; 'geobasic' = 'Compiler: GeoBasic (self-hosted)'}
foreach ($command in $identities.Keys) {
    $variant = Join-Path $stage $command
    $arguments = @($project, '-c', 'Release', '--self-contained', 'false', '-p:UseAppHost=false',
        '-p:DebugType=None', '-p:DebugSymbols=false', '--artifacts-path', $build,
        "-p:GeoBasicCommandName=$command", '--output', $variant, '--nologo')
    if ($command -eq 'geobasic') { $arguments += "-p:GeoBasicSelfHostedArtifact=$CompilerArtifact" }
    & dotnet publish @arguments
    if ($LASTEXITCODE -ne 0) { throw "Unable to publish $command." }

    foreach ($file in Get-ChildItem -LiteralPath $variant -Recurse -File) {
        $destination = Join-Path $runtime ([IO.Path]::GetRelativePath($variant, $file.FullName))
        if (Test-Path -LiteralPath $destination) {
            if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $destination).Hash) {
                throw "The two compiler builds disagree on shared runtime file $($file.Name)."
            }
        } else {
            New-Item -ItemType Directory -Path (Split-Path $destination -Parent) -Force | Out-Null
            Copy-Item -LiteralPath $file.FullName -Destination $destination
        }
    }
}

foreach ($command in $identities.Keys) {
    $help = @(& dotnet (Join-Path $runtime "$command.dll") --help)
    if ($LASTEXITCODE -ne 0 -or $help[0] -ne "GeoBasic $version" -or $help -notcontains $identities[$command]) {
        throw "The bundled $command did not report the expected version and compiler identity."
    }
}

$package = Get-Content -LiteralPath (Join-Path $extension 'package.json') -Raw | ConvertFrom-Json
$vsix = Join-Path $OutputDirectory "$($package.name)-$($package.version).vsix"
Push-Location $extension
try {
    & npx --yes @vscode/vsce@4.1.1 package --no-dependencies --skip-license --allow-missing-repository --out $vsix
    if ($LASTEXITCODE -ne 0) { throw 'VSIX packaging failed.' }
} finally {
    Pop-Location
}
Write-Host "Built $vsix with both GeoBasic $version compiler commands."
