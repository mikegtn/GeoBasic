#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$Path,
    [Parameter(Mandatory)]
    [ValidateSet('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64')]
    [string]$Runtime
)

$ErrorActionPreference = 'Stop'
$stream = [IO.File]::OpenRead([IO.Path]::GetFullPath($Path))
$reader = [IO.BinaryReader]::new($stream)
try {
    if ($Runtime.StartsWith('win-')) {
        # PE32+ and the COFF Machine field identify a native 64-bit apphost.
        if ($stream.Length -lt 64 -or $reader.ReadUInt16() -ne 0x5a4d) {
            throw "'$Path' is not a Windows PE executable."
        }
        $stream.Position = 0x3c
        $headerOffset = $reader.ReadUInt32()
        if ($headerOffset -lt 64 -or $headerOffset -gt ($stream.Length - 26)) {
            throw "'$Path' has an invalid PE header offset."
        }
        $stream.Position = $headerOffset
        if ($reader.ReadUInt32() -ne 0x4550) { throw "'$Path' has an invalid PE signature." }
        $machine = $reader.ReadUInt16()
        $stream.Position = $headerOffset + 24
        $expected = if ($Runtime -eq 'win-arm64') { 0xaa64 } else { 0x8664 }
        if ($machine -ne $expected -or $reader.ReadUInt16() -ne 0x20b) {
            throw "'$Path' is not a native $Runtime executable."
        }
    } else {
        # ELFCLASS64, ELFDATA2LSB and e_machine distinguish Linux x64/ARM64.
        $header = $reader.ReadBytes(20)
        if ($header.Length -ne 20 -or $header[0] -ne 0x7f -or $header[1] -ne 0x45 -or
            $header[2] -ne 0x4c -or $header[3] -ne 0x46 -or $header[4] -ne 2 -or $header[5] -ne 1) {
            throw "'$Path' is not a little-endian ELF64 executable."
        }
        $machine = $header[18] -bor ([int]$header[19] -shl 8)
        $expected = if ($Runtime -eq 'linux-arm64') { 183 } else { 62 }
        if ($machine -ne $expected) { throw "'$Path' is not a native $Runtime executable." }
    }
} finally {
    $reader.Dispose()
}

Write-Host "Verified native $Runtime executable: $Path"
