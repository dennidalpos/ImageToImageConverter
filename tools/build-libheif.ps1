<#
.SYNOPSIS
    Builds native/win-x64/heif.dll: libheif with the kvazaar HEVC encoder, used for HEIC output.

.DESCRIPTION
    Uses vcpkg (cloned to -VcpkgRoot if missing) and the Visual Studio C++ build tools.
    libheif (LGPL-3.0) is built as a DLL so it can be replaced; kvazaar (BSD-3-Clause) and the
    C runtime are linked statically into it. Only the encoder is built: decoding stays with Magick.NET.

.EXAMPLE
    .\tools\build-libheif.ps1
    .\tools\build-libheif.ps1 -VcpkgRoot C:\vcpkg -VcpkgCommit 0123abc
#>
[CmdletBinding()]
param(
    [string]$VcpkgRoot = 'D:\vcpkg',
    # vcpkg commit of the shipped heif.dll (libheif 1.23.7, kvazaar 2.3.2). Pass '' to keep the current checkout.
    [string]$VcpkgCommit = '40e3fc79b577f7f60955249d249d85b54057d4a4'
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$triplet = 'x64-windows-heif'

if (-not (Test-Path (Join-Path $VcpkgRoot '.git'))) {
    git clone https://github.com/microsoft/vcpkg $VcpkgRoot
}
if ($VcpkgCommit) {
    git -C $VcpkgRoot fetch --quiet origin $VcpkgCommit
    git -C $VcpkgRoot checkout --quiet $VcpkgCommit
}
$vcpkg = Join-Path $VcpkgRoot 'vcpkg.exe'
if (-not (Test-Path $vcpkg)) {
    & (Join-Path $VcpkgRoot 'bootstrap-vcpkg.bat') -disableMetrics
}

& $vcpkg install "libheif[core,kvazaar]:$triplet" --overlay-triplets (Join-Path $PSScriptRoot 'vcpkg-triplets') --clean-after-build
if ($LASTEXITCODE -ne 0) { throw "vcpkg install failed ($LASTEXITCODE)" }

$installed = Join-Path $VcpkgRoot "installed\$triplet"
$out = Join-Path $repo 'native\win-x64'
New-Item -ItemType Directory -Force $out | Out-Null
Copy-Item (Join-Path $installed 'bin\heif.dll') $out -Force

$licenses = Join-Path $out 'licenses'
New-Item -ItemType Directory -Force $licenses | Out-Null
foreach ($port in 'libheif', 'kvazaar') {
    Copy-Item (Join-Path $installed "share\$port\copyright") (Join-Path $licenses "$port.txt") -Force
}

$commit = git -C $VcpkgRoot rev-parse HEAD
"heif.dll built with vcpkg $commit, triplet $triplet, libheif[core,kvazaar]" | Set-Content (Join-Path $out 'BUILD.txt')
Get-FileHash (Join-Path $out 'heif.dll') -Algorithm SHA256 | ForEach-Object { "$($_.Hash.ToLower())  heif.dll" } |
    Add-Content (Join-Path $out 'BUILD.txt')
Get-Content (Join-Path $out 'BUILD.txt')
