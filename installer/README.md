# Installing GeoBasic 0.53.0

## Portable packages

Choose the archive for your operating system and processor. On Windows and Linux, x64 means Intel or AMD 64-bit. On a Mac, choose Arm64 for Apple silicon or x64 for Intel. The archives include .NET and ASP.NET Core. Extract the whole archive into its own directory, keeping both commands, the modules directory and the notices together.

| Platform | x64 | Arm64 |
| --- | --- | --- |
| Windows | GeoBasic-0.53.0-win-x64.zip | GeoBasic-0.53.0-win-arm64.zip |
| Linux | GeoBasic-0.53.0-linux-x64.tar.gz | GeoBasic-0.53.0-linux-arm64.tar.gz |
| macOS | GeoBasic-0.53.0-osx-x64.tar.gz | GeoBasic-0.53.0-osx-arm64.tar.gz |

Compare your download with SHA256SUMS.txt using `Get-FileHash`, `sha256sum` or `shasum -a 256`. On Linux or macOS, use `tar -xzf` with the archive name to preserve executable permissions. Run `./geobasic --version` and `./geobasic-cs --version` from the extracted folder. On Windows, use `.\geobasic.exe --version` and `.\geobasic-cs.exe --version`. Both report `GeoBasic 0.53.0`.

The Mac commands carry ad hoc signatures. Apple has not notarised them. macOS may ask you to approve each downloaded executable. Verify the source and checksum before deciding whether to allow it in System Settings under Privacy & Security. Keep system security settings enabled.

## VS Code

Install `geobasic-0.53.0.vsix` with **Extensions → Install from VSIX**. Its bundled commands require the .NET 10 runtime. Use a portable installation for a self-contained CLI.

## Windows MSIX packages

The Windows package installs two self-contained GeoBasic commands for Windows 11
on x64 or Arm64, including the .NET runtime and the optional Math, Inference and
Map libraries. Windows registers both command-line execution aliases.

- `geobasic.exe` uses the compiler written in GeoBasic to check and compile source files.
- `geobasic-cs.exe` uses the original C# reference compiler.

Both commands share the interpreter, bytecode format, module store and standalone
executable linker.

Both commands support [`serve`](https://github.com/mikegtn/GeoBasic/blob/v0.53.0/docs/http-server.md)
for HTTP, HTML pages and MCP applications. The installer and portable packages
include `modules/HttpApi.blc`, `modules/Xml.blc` and `modules/Data.blc`. Keep the `modules` directory
beside the commands. Compiled applications include their imported code.
Keep any XML templates and data files beside the application when moving it.

## Installing the MSIX

The two 0.53.0 installers share a new development certificate. Compare the SHA-256 hashes of the certificate and package with the published release checksums before making a trust decision. Use the portable ZIP if you prefer to leave Windows trust settings unchanged.
Windows must trust its public certificate before accepting the package.
For distribution outside a trusted development/test environment, sign it with
an appropriate publicly trusted code-signing identity instead. See the
[Microsoft MSIX signing guide](https://learn.microsoft.com/en-us/windows/msix/package/sign-msix-package-guide).

Keep the MSIX and accompanying public certificate together. From an elevated
PowerShell prompt in the installer directory, trust the GeoBasic certificate.
For version 0.53.0:

```powershell
Import-Certificate -FilePath .\GeoBasic-0.53.0-signing.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
```

Install the MSIX for the current Windows user from PowerShell, or open it in
Windows App Installer:

```powershell
Add-AppxPackage -Path .\GeoBasic-0.53.0-win-x64.msix
geobasic --help
geobasic-cs --help
geobasic query-modules
```

For Windows on Arm, use `GeoBasic-0.53.0-win-arm64.msix`. It contains native Arm64 launchers and requires an Arm64 device.

New terminal windows can resolve the installation through the Windows application
execution aliases, which can be managed under Settings > Apps > Advanced app
settings > App execution aliases. Use `Get-Command geobasic,geobasic-cs -All`
to see which executables are on the command path.

### Optional local model inference

Install the Foundry Local WinML Python SDK in a virtual environment on Windows 11
24H2 or later. Use a Python interpreter for your device's native architecture.

```powershell
python -m venv .geo-inference
.\.geo-inference\Scripts\python.exe -m pip install foundry-local-sdk-winml==1.2.4
$env:GEOBASIC_INFERENCE_PYTHON = (Resolve-Path .\.geo-inference\Scripts\python.exe).Path
```

Use `Import Inference` with `Inference.LocalHardware()` to discover the local
execution providers. `Inference.LocalPrepare()` explicitly prepares available
Windows ML providers, and `Inference.LocalModels()` lists compatible model
variants. Use `Inference.LocalDownload(model, device)` to download your chosen
variant before calling `LocalQuery`, `LocalChat` or `LocalStream`. The device can
be Auto, CPU, GPU or NPU, subject to the model and hardware actually available.

## Compiling and distributing a program

```powershell
geobasic compile main.bas main.blc
geobasic link main.blc main.exe
.\main.exe
```

Use `geobasic-cs compile main.bas main.blc` to select the reference compiler.
Both commands produce portable bytecode for the shared runtime.

The linked executable contains GeoBasic and the compiled program, including
its imported language modules. External files and third-party toolkits used by
the program must still be distributed or installed where required. The linked
program runs without a separate GeoBasic or .NET installation.

## Module store

Use the following commands to manage compiled modules:

```powershell
geobasic install-module Survey.blc
geobasic query-modules
geobasic update-module Survey.blc
geobasic remove-module Survey
```

From 0.46, `install-module` and `update-module` also accept the name of a module
in the online repository, without the `.blc` extension. Use `search-module` to
find one and `search-updates` to list newer versions:

```powershell
geobasic search-module "Sur*"
geobasic install-module Survey
geobasic search-updates
```

GeoBasic installs a module only if it is signed by the repository's publisher.

The per-user module store is created on use under
`%LOCALAPPDATA%\GeoBasic\modules`. The installed and unpackaged GeoBasic
runtime share this location. Use `Import Survey` in a program to resolve an
installed module by name. Local source or compiled modules take precedence.
The `GEOBASIC_MODULE_STORE` environment variable can select a different
absolute directory.

The store remains in the user's profile after uninstall so that installed
modules can be used with a later version or unpackaged runtime.

## Rebuilding the installer

Requirements for building are PowerShell 7, the .NET 10 SDK, and
Windows SDK App Package Management and Signing tools.

```powershell
pwsh -File scripts/Build-MSIX.ps1
pwsh -File scripts/Build-MSIX.ps1 -Runtime win-arm64
```

The build publishes both self-contained GeoBasic executables, includes
third-party notices, validates the MSIX with MakeAppx, signs it with SignTool,
and checks its cryptographic signature, unpacked executables and execution aliases. Output and
verification logs appear under `artifacts/geobasic-<version>/installer` (the Arm64 output is in its `win-arm64` subdirectory). Cross-built packages are validated structurally and cryptographically. Execution tests require a matching host architecture.
The local development private key is created or reused in the current user's
personal certificate store. No package is installed and no trust store is
modified during the build.

To build a native linker template without creating an installer:

```powershell
pwsh -File scripts/Publish-Standalone.ps1 -Runtime win-x64
pwsh -File scripts/Publish-Standalone.ps1 -Runtime win-arm64
pwsh -File scripts/Publish-Standalone.ps1 -Runtime linux-x64
pwsh -File scripts/Publish-Standalone.ps1 -Runtime linux-arm64
```

Both native executables and notices are written under
`artifacts/geobasic-<version>/linker-templates/<rid>`. A different template
can be selected when linking with `--rid RID --template PATH`.
Use `-Compiler Reference` or `-Compiler SelfHosted` to publish just one
compiler. `scripts/Build-SelfHostedCompiler.ps1` builds and verifies three
byte-identical compiler generations on the build host. Its output can be shared
across multiple targets using `Publish-Standalone.ps1 -SelfHostedArtifact PATH`.
