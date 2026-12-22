# GeoBasic installer

The Windows package installs the self-contained GeoBasic compiler, interpreter
and linker for Windows 11 x64. The package includes the .NET runtime and registers
`geobasic.exe` as a command-line execution alias. It also includes the
optional Math, Inference and Map libraries in the runtime.

## Installing the local build

The locally built MSIX is signed by the project development certificate.
Windows must trust its public certificate before accepting the package.
For distribution outside a trusted development/test environment, sign it with
an appropriate publicly trusted code-signing identity instead. See the
[Microsoft MSIX signing guide](https://learn.microsoft.com/en-us/windows/msix/package/sign-msix-package-guide).

Keep the MSIX and accompanying public certificate together. From an elevated
PowerShell prompt in the installer directory, trust the GeoBasic certificate.
For version 0.40.0:

```powershell
Import-Certificate -FilePath .\GeoBasic-0.40.0-signing.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
```

Install the MSIX for the current Windows user from PowerShell, or open it in
Windows App Installer:

```powershell
Add-AppxPackage -Path .\GeoBasic-0.40.0-win-x64.msix
geobasic --help
geobasic query-modules
```

New terminal windows can resolve the installation through the Windows application
execution alias, which can be managed under Settings > Apps > Advanced app
settings > App execution aliases. If another executable already has that
command name on PATH, use `Get-Command geobasic -All` to see which one is running.

## Compiling and distributing a program

```powershell
geobasic compile main.bas main.blc
geobasic link main.blc main.exe
.\main.exe
```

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
```

The build publishes the self-contained win-x64 GeoBasic executable, includes
third-party notices, validates the MSIX with MakeAppx, signs it with SignTool,
and checks its cryptographic signature and unpacked executable. Output and
verification logs appear under `artifacts/geobasic-<version>/installer`.
The local development private key is created or reused in the current user's
personal certificate store. No package is installed and no trust store is
modified during the build.

To build a native linker template without creating an installer:

```powershell
pwsh -File scripts/Publish-Standalone.ps1 -Runtime win-x64
pwsh -File scripts/Publish-Standalone.ps1 -Runtime linux-x64
```

The native executable and notices are written under
`artifacts/geobasic-<version>/linker-templates/<rid>`. A different template
can be selected when linking with `--rid RID --template PATH`.
