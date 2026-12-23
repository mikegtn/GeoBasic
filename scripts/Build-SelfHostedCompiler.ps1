#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$OutputPath,
    [string]$ArtifactsDirectory
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src/GeoBasic.Cli/GeoBasic.Cli.csproj'
[xml]$projectXml = Get-Content -LiteralPath $project -Raw
$version = $projectXml.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$release = Join-Path $root "artifacts/geobasic-$version"
if (!$OutputPath) { $OutputPath = Join-Path $release 'self-hosted/command.blc' }
if (!$ArtifactsDirectory) { $ArtifactsDirectory = Join-Path $release 'native-build/bootstrap' }
$OutputPath = [IO.Path]::GetFullPath($OutputPath)
$ArtifactsDirectory = [IO.Path]::GetFullPath($ArtifactsDirectory)
$stage = Join-Path $ArtifactsDirectory ('stage-' + [Guid]::NewGuid().ToString('N'))
$hostDirectory = Join-Path $stage 'host'
New-Item -ItemType Directory -Path $hostDirectory -Force | Out-Null

# Use the reference compiler on the build host, regardless of the eventual
# native package target. Keep the bootstrap build isolated from developer builds.
& dotnet publish $project --artifacts-path (Join-Path $stage 'build') `
    -c Release --self-contained false -p:UseAppHost=false `
    -p:GeoBasicCommandName=geobasic-cs --output $hostDirectory --nologo
if ($LASTEXITCODE -ne 0) { throw 'Unable to build the reference compiler for bootstrapping.' }
$hostCli = Join-Path $hostDirectory 'geobasic-cs.dll'
$help = & dotnet $hostCli --help | Out-String
if ($LASTEXITCODE -ne 0 -or $help -notmatch '(?m)^Compiler: C# \(reference\)\s*$') {
    throw 'The bootstrap host is not the reference compiler.'
}

$source = Join-Path $root 'compiler/command.bas'
$stage0 = Join-Path $stage 'stage0.blc'
$stage1 = Join-Path $stage 'stage1.blc'
$stage2 = Join-Path $stage 'stage2.blc'
& dotnet $hostCli compile $source $stage0
if ($LASTEXITCODE -ne 0) { throw 'Reference compilation of the compiler failed.' }

function Build-NextStage([string]$CompilerPath, [string]$Destination) {
    $request = @{ command = 'compile'; source = $source; output = $Destination } | ConvertTo-Json -Compress
    $request | & dotnet $hostCli run $CompilerPath
    if ($LASTEXITCODE -ne 0) { throw "Self-hosted compilation failed for $CompilerPath." }
    & dotnet $hostCli check $Destination
    if ($LASTEXITCODE -ne 0) { throw "The self-hosted artifact did not pass verification: $Destination." }
}

& dotnet $hostCli check $stage0
if ($LASTEXITCODE -ne 0) { throw 'The reference-built compiler did not pass verification.' }
Build-NextStage $stage0 $stage1
Build-NextStage $stage1 $stage2
$hash0 = (Get-FileHash -LiteralPath $stage0 -Algorithm SHA256).Hash
$hash1 = (Get-FileHash -LiteralPath $stage1 -Algorithm SHA256).Hash
$hash2 = (Get-FileHash -LiteralPath $stage2 -Algorithm SHA256).Hash
if ($hash0 -ne $hash1 -or $hash1 -ne $hash2) {
    throw "Compiler bootstrap stages did not produce identical bytecode ($hash0, $hash1, $hash2)."
}

New-Item -ItemType Directory -Path (Split-Path $OutputPath -Parent) -Force | Out-Null
Copy-Item -LiteralPath $stage2 -Destination $OutputPath -Force
$sourceHashes = @(Get-ChildItem -LiteralPath (Join-Path $root 'compiler') -Filter '*.bas' -File |
    Sort-Object Name | ForEach-Object {
        [ordered]@{ file = $_.Name; sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
    })
$receipt = [ordered]@{
    version = $version
    artifact = $OutputPath
    sha256 = $hash2
    stage0Sha256 = $hash0
    stage1Sha256 = $hash1
    stage2Sha256 = $hash2
    sourceFiles = $sourceHashes
}
$receipt | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$OutputPath.bootstrap.json" -Encoding utf8
Write-Host "Verified self-hosted compiler: $OutputPath"
Write-Host "SHA256: $hash2"
