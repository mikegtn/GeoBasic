#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$AssetsPath,
    [Parameter(Mandatory)] [string]$Runtime,
    [Parameter(Mandatory)] [string]$Destination
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$assets = Get-Content -LiteralPath $AssetsPath -Raw | ConvertFrom-Json
$packageFolders = @($assets.packageFolders.PSObject.Properties.Name)
New-Item -ItemType Directory -Path $Destination -Force | Out-Null

function Find-Package([string]$relativePath) {
    foreach ($folder in $packageFolders) {
        $candidate = Join-Path $folder $relativePath
        if (Test-Path -LiteralPath $candidate -PathType Container) { return $candidate }
    }
    throw "Unable to locate restored package $relativePath."
}

$index = [Collections.Generic.List[string]]::new()
$index.Add('GeoBasic third-party software notices')
$index.Add("Native runtime target: $Runtime")
$index.Add('')
$index.Add('The following NuGet packages were resolved for this build. Vendor notices')
$index.Add('and applicable license texts accompany this index. Native dependencies')
$index.Add('selected for the target runtime are included in the executable.')
$index.Add('')

# Prefer the exact notices supplied with a package. Some packages use SPDX
# license expressions in their NuGet metadata, so provide their upstream
# license files or the matching standard license independently.
$licenseRoot = Join-Path $root 'installer/licenses'
function Find-RuntimePack([string]$runtimePackId) {
    $framework = $assets.project.frameworks.PSObject.Properties | Select-Object -First 1
    foreach ($dependency in @($framework.Value.downloadDependencies)) {
        if ($dependency.name -ieq $runtimePackId) {
            $bounds = ([string]$dependency.version).Trim('[', ']').Split(',')
            $runtimeVersion = $bounds[0].Trim()
            if ($bounds.Count -gt 1 -and $runtimeVersion -ne $bounds[1].Trim()) {
                throw "Expected an exact restored runtime pack version for $runtimePackId."
            }
            return Find-Package "$runtimePackId/$runtimeVersion"
        }
    }
    # Runtime packs can also be listed as libraries by the SDK.
    $runtimeLibrary = $assets.libraries.PSObject.Properties |
        Where-Object { $_.Name -like "$runtimePackId/*" } |
        Select-Object -First 1
    if ($runtimeLibrary) { return Find-Package $runtimeLibrary.Value.path }
    throw "Unable to determine the restored runtime pack for $runtimePackId."
}

$runtimePack = Find-RuntimePack "microsoft.netcore.app.runtime.$Runtime"
foreach ($name in @('LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT')) {
    $source = Join-Path $runtimePack $name
    if (!(Test-Path -LiteralPath $source -PathType Leaf)) { throw "Runtime notice missing: $source." }
    Copy-Item -LiteralPath $source -Destination (Join-Path $Destination "DOTNET-$name") -Force
}
$index.Add(".NET runtime package: $(Split-Path $runtimePack -Leaf) ($Runtime)")
$aspNetPack = Find-RuntimePack "microsoft.aspnetcore.app.runtime.$Runtime"
foreach ($name in @('LICENSE.txt', 'THIRD-PARTY-NOTICES.TXT')) {
    Copy-Item -LiteralPath (Join-Path $aspNetPack $name) -Destination (Join-Path $Destination "ASPNETCORE-$name") -Force
}
$index.Add("ASP.NET Core runtime package: $(Split-Path $aspNetPack -Leaf) ($Runtime)")
$index.Add('')

foreach ($library in ($assets.libraries.PSObject.Properties | Sort-Object Name)) {
    if ($library.Value.type -ne 'package') { continue }
    $package = Find-Package $library.Value.path
    $nuspec = Get-ChildItem -LiteralPath $package -File -Filter '*.nuspec' | Select-Object -First 1
    [xml]$spec = Get-Content -LiteralPath $nuspec.FullName -Raw
    $metadata = $spec.package.metadata
    $license = [string]$metadata.license.'#text'
    $index.Add("$($library.Name) | $license | $([string]$metadata.copyright)")
    $packageNotices = Join-Path $Destination ($library.Name.Replace('/', '-'))
    New-Item -ItemType Directory -Path $packageNotices -Force | Out-Null
    $noticeFiles = @(Get-ChildItem -LiteralPath $package -File | Where-Object {
        $_.Name -match '^(license|notice|third.?party.?notices|copying|copyright)([._-]|$)'
    })
    foreach ($file in $noticeFiles) {
        Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $packageNotices $file.Name) -Force
    }
    if ($metadata.license.type -eq 'file') {
        $declaredFile = Join-Path $package $license
        if (!(Test-Path -LiteralPath $declaredFile -PathType Leaf)) {
            throw "Declared package license missing: $declaredFile"
        }
        Copy-Item -LiteralPath $declaredFile -Destination (Join-Path $packageNotices 'Declared-License.txt') -Force
        continue
    }
    if (@($noticeFiles | Where-Object { $_.Name -match '^license([._-]|$)' }).Count -gt 0) { continue }

    $packageName = [string]$metadata.id
    $knownLicense = switch -Regex ($packageName) {
        '^Microsoft\.Data\.SqlClient(\.|$)|^Microsoft\.SqlServer\.Server$' { 'Microsoft.Data.SqlClient.txt'; break }
        '^MathNet\.Numerics$' { 'MathNet.Numerics.txt'; break }
        '^Microsoft\.Extensions\.AI\.Abstractions$' { 'Microsoft.Extensions.AI.Abstractions.txt'; break }
        '^ModelContextProtocol(\.Core|\.AspNetCore)?$' { 'ModelContextProtocol.Core.txt'; break }
        '^MySqlConnector$' { 'MySqlConnector.txt'; break }
        '^Npgsql$' { 'Npgsql.txt'; break }
        default { $null }
    }
    if ($knownLicense) {
        Copy-Item -LiteralPath (Join-Path $licenseRoot $knownLicense) -Destination (Join-Path $packageNotices 'LICENSE.txt') -Force
    } elseif ($license -eq 'MIT' -and $packageName -match '^(Microsoft\.|System\.)') {
        Copy-Item -LiteralPath (Join-Path $runtimePack 'LICENSE.TXT') -Destination (Join-Path $packageNotices 'LICENSE.txt') -Force
    } elseif ($license -eq 'Apache-2.0') {
        Copy-Item -LiteralPath (Join-Path $licenseRoot 'Apache-2.0.txt') -Destination (Join-Path $packageNotices 'LICENSE.txt') -Force
    } else {
        throw "No license text available for $($library.Name) ($license)."
    }
}

$index.Add('')
$index.Add('Leaflet 1.9.4 (BSD-2-Clause) is embedded for browser map export.')
Copy-Item -LiteralPath (Join-Path $root 'src/GeoBasic.Core/Leaflet/LICENSE') -Destination (Join-Path $Destination 'Leaflet-LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $licenseRoot 'SOURCES.txt') -Destination (Join-Path $Destination 'License-Sources.txt') -Force
$index | Set-Content -LiteralPath (Join-Path $Destination 'THIRD-PARTY-NOTICES.txt') -Encoding utf8
