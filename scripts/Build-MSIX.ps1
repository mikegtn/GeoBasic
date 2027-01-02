#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [string]$TemplateDirectory,
    [string]$SigningThumbprint,
    [string]$SdkBin,
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if (!$IsWindows) { throw 'MSIX packaging requires Windows and the Windows SDK.' }
$root = Split-Path $PSScriptRoot -Parent
[xml]$project = Get-Content -LiteralPath (Join-Path $root 'src/GeoBasic.Cli/GeoBasic.Cli.csproj') -Raw
$version = [version]$project.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$packageVersion = '{0}.{1}.{2}.0' -f $version.Major, $version.Minor, $version.Build
$release = Join-Path $root "artifacts/geobasic-$version"
$architecture = $Runtime.Substring(4)
$hostArchitecture = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
$canRunNative = $hostArchitecture -eq $architecture
if (!$OutputDirectory) {
    $OutputDirectory = Join-Path $release 'installer'
    if ($Runtime -ne 'win-x64') { $OutputDirectory = Join-Path $OutputDirectory $Runtime }
}
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null

if (!$SdkBin) {
    $sdkRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/bin'
    $sdkVersions = Get-ChildItem -LiteralPath $sdkRoot -Directory |
        Where-Object { $_.Name -match '^\d+\.\d+\.\d+\.\d+$' } |
        Sort-Object { [version]$_.Name } -Descending
    $toolArchitectures = @($hostArchitecture, 'x64', 'x86') | Select-Object -Unique
    foreach ($sdk in $sdkVersions) {
        foreach ($toolArchitecture in $toolArchitectures) {
            $candidate = Join-Path $sdk.FullName $toolArchitecture
            if ((Test-Path -LiteralPath (Join-Path $candidate 'makeappx.exe')) -and
                (Test-Path -LiteralPath (Join-Path $candidate 'signtool.exe'))) {
                $SdkBin = $candidate
                break
            }
        }
        if ($SdkBin) { break }
    }
    if (!$SdkBin) { throw 'Install the Windows SDK or supply -SdkBin.' }
}
$makeAppx = Join-Path $SdkBin 'makeappx.exe'
$signTool = Join-Path $SdkBin 'signtool.exe'
foreach ($tool in @($makeAppx, $signTool)) {
    if (!(Test-Path -LiteralPath $tool -PathType Leaf)) { throw "Windows SDK tool missing: $tool." }
}

if (!$TemplateDirectory) {
    $TemplateDirectory = Join-Path $release "linker-templates/$Runtime"
    & (Join-Path $PSScriptRoot 'Publish-Standalone.ps1') -Runtime $Runtime -OutputDirectory $TemplateDirectory
}
$template = Join-Path $TemplateDirectory 'geobasic.exe'
$referenceTemplate = Join-Path $TemplateDirectory 'geobasic-cs.exe'
$httpApi = Join-Path $TemplateDirectory 'modules/HttpApi.blc'
$dataModule = Join-Path $TemplateDirectory 'modules/Data.blc'
$xmlModule = Join-Path $TemplateDirectory 'modules/Xml.blc'
$packagedModules = @($httpApi, $xmlModule, $dataModule)
$notices = Join-Path $TemplateDirectory 'Notices'
if (!(Test-Path -LiteralPath $template -PathType Leaf) -or
    !(Test-Path -LiteralPath $referenceTemplate -PathType Leaf) -or
    !(Test-Path -LiteralPath $httpApi -PathType Leaf) -or
    !(Test-Path -LiteralPath $dataModule -PathType Leaf) -or
    !(Test-Path -LiteralPath $xmlModule -PathType Leaf) -or
    !(Test-Path -LiteralPath $notices -PathType Container)) {
    throw 'The template directory must contain both compilers, modules/HttpApi.blc, modules/Xml.blc, modules/Data.blc and Notices from Publish-Standalone.ps1.'
}
foreach ($executable in @($template, $referenceTemplate)) {
    & (Join-Path $PSScriptRoot 'Assert-NativeExecutable.ps1') -Path $executable -Runtime $Runtime
    # Windows PE version resources can be read even when cross-packaging ARM64.
    $fileVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo([IO.Path]::GetFullPath($executable))
    $productName = [IO.Path]::GetFileNameWithoutExtension($executable)
    if ($fileVersion.FileVersion -ne $packageVersion -or $fileVersion.ProductName -ne $productName) {
        throw "$productName does not identify itself as GeoBasic $version in its PE version resource."
    }
}

# Only reuse a project-specific development signing identity. The private key
# stays in CurrentUser/My and is not exportable. This does not add the
# certificate to any trust store.
$friendlyName = 'GeoBasic MSIX signing (local testing)'
if ($SigningThumbprint) {
    if ($SigningThumbprint -notmatch '^[0-9a-fA-F]{40}$') { throw 'Invalid signing certificate thumbprint.' }
    $certificate = Get-Item -LiteralPath "Cert:/CurrentUser/My/$SigningThumbprint"
} else {
    $certificate = Get-ChildItem Cert:/CurrentUser/My |
        Where-Object {
            $_.Subject -eq 'CN=GeoBasic' -and $_.FriendlyName -eq $friendlyName -and
            $_.HasPrivateKey -and $_.NotBefore -le (Get-Date) -and $_.NotAfter -gt (Get-Date)
        } | Sort-Object NotAfter -Descending | Select-Object -First 1
    if (!$certificate) {
        $certificateParams = @{
            Type = 'Custom'
            Subject = 'CN=GeoBasic'
            FriendlyName = $friendlyName
            CertStoreLocation = 'Cert:/CurrentUser/My'
            KeyAlgorithm = 'RSA'
            KeyLength = 3072
            KeyUsage = 'DigitalSignature'
            KeyExportPolicy = 'NonExportable'
            HashAlgorithm = 'SHA256'
            TextExtension = @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
            NotAfter = (Get-Date).AddYears(3)
        }
        $certificate = New-SelfSignedCertificate @certificateParams
    }
}
if (!$certificate.HasPrivateKey -or $certificate.NotBefore -gt (Get-Date) -or $certificate.NotAfter -le (Get-Date)) {
    throw 'The signing certificate must have a usable private key and be valid at the time of signing.'
}

$stage = Join-Path $OutputDirectory ('staging-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
Copy-Item -LiteralPath $template -Destination (Join-Path $stage 'geobasic.exe')
Copy-Item -LiteralPath $referenceTemplate -Destination (Join-Path $stage 'geobasic-cs.exe')
New-Item -ItemType Directory -Path (Join-Path $stage 'modules') -Force | Out-Null
Copy-Item -LiteralPath $packagedModules -Destination (Join-Path $stage 'modules')
Copy-Item -LiteralPath $notices -Destination (Join-Path $stage 'Notices') -Recurse
Copy-Item -LiteralPath (Join-Path $root 'installer/msix/Assets') -Destination $stage -Recurse
Copy-Item -LiteralPath (Join-Path $root 'installer/README.md') -Destination (Join-Path $stage 'README.md')

$stagedExe = Join-Path $stage 'geobasic.exe'
$stagedReferenceExe = Join-Path $stage 'geobasic-cs.exe'
if ($canRunNative) {
    $help = & $stagedExe --help | Out-String
    if ($LASTEXITCODE -ne 0 -or $help -notmatch "(?m)^GeoBasic $([regex]::Escape([string]$version))\s*$" -or
        $help -notmatch '(?m)^Compiler: GeoBasic \(self-hosted\)\s*$' -or
        $help -notmatch '\binstall-module\b' -or $help -notmatch '\blink\b') {
        throw "The self-contained launcher does not identify itself as the GeoBasic $version self-hosted compiler with module and link commands."
    }
    $help = & $stagedReferenceExe --help | Out-String
    if ($LASTEXITCODE -ne 0 -or $help -notmatch "(?m)^GeoBasic $([regex]::Escape([string]$version))\s*$" -or
        $help -notmatch '(?m)^Compiler: C# \(reference\)\s*$' -or
        $help -notmatch '\binstall-module\b' -or $help -notmatch '\blink\b') {
        throw "The self-contained launcher does not identify itself as the GeoBasic $version reference compiler with module and link commands."
    }
} else {
    Write-Host "Cross-packaging $Runtime on Windows $hostArchitecture. Native execution tests require a matching host."
}

$manifest = Get-Content -LiteralPath (Join-Path $root 'installer/msix/AppxManifest.xml') -Raw
$manifest = $manifest.Replace('@PUBLISHER@', [Security.SecurityElement]::Escape($certificate.Subject))
$manifest = $manifest.Replace('@VERSION@', $packageVersion)
$manifest = $manifest.Replace('@ARCHITECTURE@', $architecture)
[IO.File]::WriteAllText((Join-Path $stage 'AppxManifest.xml'), $manifest, [Text.UTF8Encoding]::new($false))

$package = Join-Path $OutputDirectory "GeoBasic-$version-$Runtime.msix"
$publicCertificate = Join-Path $OutputDirectory "GeoBasic-$version-signing.cer"
$packLog = Join-Path $OutputDirectory 'makeappx-pack.log'
& $makeAppx pack /d $stage /p $package /o /h SHA256 2>&1 | Out-File -LiteralPath $packLog
if ($LASTEXITCODE -ne 0) { throw "MSIX packing failed. See $packLog." }
$signLog = Join-Path $OutputDirectory 'signtool-sign.log'
& $signTool sign /fd SHA256 /sha1 $certificate.Thumbprint /s My $package 2>&1 | Out-File -LiteralPath $signLog
if ($LASTEXITCODE -ne 0) { throw "MSIX signing failed. See $signLog." }
Export-Certificate -Cert $certificate -FilePath $publicCertificate -Force | Out-Null

# Check the CMS signature directly as well as the package trust policy. A local
# test certificate can be cryptographically correct before its public key has
# been explicitly trusted on the machine. No trust setting is altered here.
Add-Type -AssemblyName System.Security.Cryptography.Pkcs
$zip = [IO.Compression.ZipFile]::OpenRead($package)
try {
    $signatureEntry = $zip.GetEntry('AppxSignature.p7x')
    if (!$signatureEntry) { throw 'The MSIX has no signature entry.' }
    $signatureStream = $signatureEntry.Open()
    try {
        $buffer = [IO.MemoryStream]::new()
        try {
            $signatureStream.CopyTo($buffer)
            $signature = $buffer.ToArray()
        } finally { $buffer.Dispose() }
    } finally { $signatureStream.Dispose() }
    if ($signature.Length -le 4 -or [Text.Encoding]::ASCII.GetString($signature, 0, 4) -ne 'PKCX') {
        throw 'Invalid app package signature header.'
    }
    $cms = [Security.Cryptography.Pkcs.SignedCms]::new()
    $cms.Decode([byte[]]$signature[4..($signature.Length - 1)])
    $cms.CheckSignature($true)
    if ($cms.SignerInfos.Count -ne 1 -or $cms.SignerInfos[0].Certificate.Thumbprint -ne $certificate.Thumbprint) {
        throw 'The MSIX signer does not match the designated certificate.'
    }
} finally { $zip.Dispose() }

$verifyLog = Join-Path $OutputDirectory 'signtool-verify.log'
$verification = & $signTool verify /pa /v /sha1 $certificate.Thumbprint $package 2>&1 | Out-String
$verifyExitCode = $LASTEXITCODE
$verification | Set-Content -LiteralPath $verifyLog -Encoding utf8
$signatureTrusted = $verifyExitCode -eq 0
if (!$signatureTrusted -and $verification -notmatch 'not trusted by the trust provider|0x800B0109') {
    throw "MSIX signature verification failed. See $verifyLog."
}

# Unpack and compare the executable to the original self-contained launcher.
# MakeAppx's pack and unpack operations validate the package and block map.
$unpacked = Join-Path $OutputDirectory ('verified-' + [Guid]::NewGuid().ToString('N'))
$unpackLog = Join-Path $OutputDirectory 'makeappx-unpack.log'
& $makeAppx unpack /p $package /d $unpacked /o 2>&1 | Out-File -LiteralPath $unpackLog
if ($LASTEXITCODE -ne 0) { throw "MSIX unpack validation failed. See $unpackLog." }
$stagedHash = (Get-FileHash -LiteralPath $stagedExe -Algorithm SHA256).Hash
$unpackedExe = Join-Path $unpacked 'geobasic.exe'
$unpackedHash = (Get-FileHash -LiteralPath $unpackedExe -Algorithm SHA256).Hash
if ($stagedHash -ne $unpackedHash) { throw 'The packaged launcher differs from the published executable.' }
& (Join-Path $PSScriptRoot 'Assert-NativeExecutable.ps1') -Path $unpackedExe -Runtime $Runtime
$stagedReferenceHash = (Get-FileHash -LiteralPath $stagedReferenceExe -Algorithm SHA256).Hash
$unpackedReferenceExe = Join-Path $unpacked 'geobasic-cs.exe'
$unpackedReferenceHash = (Get-FileHash -LiteralPath $unpackedReferenceExe -Algorithm SHA256).Hash
if ($stagedReferenceHash -ne $unpackedReferenceHash) { throw 'The packaged reference launcher differs from the published executable.' }
foreach ($module in $packagedModules) {
    $moduleName = Split-Path -Leaf $module
    if ((Get-FileHash -LiteralPath (Join-Path $unpacked "modules/$moduleName")).Hash -ne (Get-FileHash -LiteralPath $module).Hash) {
        throw "The packaged $moduleName differs from the published module."
    }
}
& (Join-Path $PSScriptRoot 'Assert-NativeExecutable.ps1') -Path $unpackedReferenceExe -Runtime $Runtime
[xml]$unpackedManifest = Get-Content -LiteralPath (Join-Path $unpacked 'AppxManifest.xml') -Raw
if ($unpackedManifest.Package.Identity.ProcessorArchitecture -ne $architecture -or
    $unpackedManifest.Package.Identity.Version -ne $packageVersion) {
    throw 'The packaged manifest architecture or version does not match the requested target.'
}
$aliasExtensions = @($unpackedManifest.SelectNodes("//*[local-name()='Extension' and @Category='windows.appExecutionAlias']"))
foreach ($name in @('geobasic.exe', 'geobasic-cs.exe')) {
    $aliasMatches = @($aliasExtensions | Where-Object {
        $_.Executable -eq $name -and
        $_.SelectSingleNode(".//*[local-name()='ExecutionAlias' and @Alias='$name']")
    })
    if ($aliasMatches.Count -ne 1) { throw "The MSIX is missing an unambiguous execution alias for $name." }
}
if ($canRunNative) {
    & $unpackedExe --help
    if ($LASTEXITCODE -ne 0) { throw 'The unpacked launcher did not run.' }
    & $unpackedReferenceExe --help
    if ($LASTEXITCODE -ne 0) { throw 'The unpacked reference launcher did not run.' }
}

# Exercise M40 entry points without writing to the developer's live module
# store or registering the MSIX on their machine.
if ($canRunNative) {
    $smoke = Join-Path $OutputDirectory ('smoke-' + [Guid]::NewGuid().ToString('N'))
    $moduleSource = Join-Path $smoke 'source'
    $program = Join-Path $smoke 'program'
    New-Item -ItemType Directory -Path $moduleSource, $program -Force | Out-Null
    $originalStore = [Environment]::GetEnvironmentVariable('GEOBASIC_MODULE_STORE')
    try {
        $env:GEOBASIC_MODULE_STORE = Join-Path $smoke 'modules'
        $fixtureSource = Join-Path $moduleSource 'PackageProof.bas'
        $fixtureBytecode = Join-Path $moduleSource 'PackageProof.blc'
        $referenceFixtureBytecode = Join-Path $moduleSource 'PackageProof-reference.blc'
        @'
Module PackageProof
    Function Value() As Integer
        Return 40
    End Function
End Module
'@ | Set-Content -LiteralPath $fixtureSource -Encoding utf8
        & $unpackedExe compile $fixtureSource $fixtureBytecode
        if ($LASTEXITCODE -ne 0) { throw 'Packaged module compilation failed.' }
        & $unpackedReferenceExe compile $fixtureSource $referenceFixtureBytecode
        if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $referenceFixtureBytecode -Algorithm SHA256).Hash -ne
            (Get-FileHash -LiteralPath $fixtureBytecode -Algorithm SHA256).Hash) {
            throw 'The two packaged compilers did not produce identical module bytecode.'
        }
        & $unpackedExe install-module $fixtureBytecode
        if ($LASTEXITCODE -ne 0) { throw 'Packaged module installation failed.' }
        $modules = & $unpackedExe query-modules | Out-String
        if ($LASTEXITCODE -ne 0 -or $modules -notmatch 'PackageProof' -or $modules -notmatch 'Math' -or
            $modules -notmatch 'HttpApi\s+packaged' -or $modules -notmatch 'Xml\s+packaged' -or $modules -notmatch 'Data\s+packaged') {
            throw 'Packaged module query failed.'
        }
        $programSource = Join-Path $program 'main.bas'
        $programBytecode = Join-Path $program 'main.blc'
        $referenceProgramBytecode = Join-Path $program 'main-reference.blc'
        $programExe = Join-Path $program 'main.exe'
        @'
Import PackageProof
Import Math
Print PackageProof.Value() + Math.Max(2, 3)
'@ | Set-Content -LiteralPath $programSource -Encoding utf8
        $result = & $unpackedExe run $programSource | Out-String
        if ($LASTEXITCODE -ne 0 -or $result.Trim() -ne '43') { throw 'Packaged module import failed.' }
        (Get-Content -LiteralPath $fixtureSource -Raw).Replace('Return 40', 'Return 42') |
            Set-Content -LiteralPath $fixtureSource -Encoding utf8
        & $unpackedExe compile $fixtureSource $fixtureBytecode
        if ($LASTEXITCODE -ne 0) { throw 'Packaged module recompilation failed.' }
        & $unpackedExe update-module $fixtureBytecode
        if ($LASTEXITCODE -ne 0) { throw 'Packaged module update failed.' }
        & $unpackedExe compile $programSource $programBytecode
        if ($LASTEXITCODE -ne 0) { throw 'Packaged program compilation failed.' }
        & $unpackedReferenceExe compile $programSource $referenceProgramBytecode
        if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $referenceProgramBytecode -Algorithm SHA256).Hash -ne
            (Get-FileHash -LiteralPath $programBytecode -Algorithm SHA256).Hash) {
            throw 'The two packaged compilers did not produce identical program bytecode.'
        }
        & $unpackedExe link $programBytecode $programExe
        if ($LASTEXITCODE -ne 0) { throw 'Packaged standalone linker failed.' }
        & $unpackedExe remove-module PackageProof
        if ($LASTEXITCODE -ne 0) { throw 'Packaged module removal failed.' }
        $result = & $programExe | Out-String
        if ($LASTEXITCODE -ne 0 -or $result.Trim() -ne '45') {
            throw 'Linked executable failed after the installed module was removed.'
        }
    } finally {
        [Environment]::SetEnvironmentVariable('GEOBASIC_MODULE_STORE', $originalStore)
    }
}

Copy-Item -LiteralPath (Join-Path $root 'installer/README.md') -Destination (Join-Path $OutputDirectory 'INSTALL.md') -Force
$receipt = [ordered]@{
    package = $package
    version = $packageVersion
    runtime = $Runtime
    hostArchitecture = $hostArchitecture
    packageSha256 = (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash
    bytes = (Get-Item -LiteralPath $package).Length
    executableSha256 = $unpackedHash
    referenceExecutableSha256 = $unpackedReferenceHash
    dataSha256 = (Get-FileHash -LiteralPath (Join-Path $unpacked 'modules/Data.blc')).Hash
    xmlSha256 = (Get-FileHash -LiteralPath (Join-Path $unpacked 'modules/Xml.blc')).Hash
    httpApiSha256 = (Get-FileHash -LiteralPath (Join-Path $unpacked 'modules/HttpApi.blc')).Hash
    publisher = $certificate.Subject
    signerThumbprint = $certificate.Thumbprint
    certificate = $publicCertificate
    certificateExpires = $certificate.NotAfter.ToString('o')
    makeAppxPackValidated = $true
    makeAppxUnpackValidated = $true
    executableArchitectureVerified = $true
    executableVersionVerified = $true
    referenceExecutableArchitectureVerified = $true
    referenceExecutableVersionVerified = $true
    executionAliasesVerified = $true
    manifestTargetVerified = $true
    cmsSignatureVerified = $true
    windowsSignatureTrusted = $signatureTrusted
    extractedExecutableRan = $canRunNative
    moduleLifecycleVerified = $canRunNative
    standaloneLinkerVerified = $canRunNative
    dualCompilerParityVerified = $canRunNative
    msixInstalled = $false
}
$receipt | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $OutputDirectory 'build-receipt.json') -Encoding utf8

Write-Host "Built $package"
Write-Host "Public certificate: $publicCertificate"
if (!$signatureTrusted) {
    Write-Host 'Local development signature verified. The public certificate requires an explicit trust step before sideloading.'
}
