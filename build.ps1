#requires -Version 5.1
<#
.SYNOPSIS
    Compila, testa e pubblica ImageToImageConverter come singolo eseguibile Windows x64.

.PARAMETER SkipTests
    Salta l'esecuzione dei test.

.PARAMETER Configuration
    Configurazione di build (predefinita: Release).

.EXAMPLE
    .\build.ps1
    .\build.ps1 -SkipTests
#>
param(
    [switch]$SkipTests,
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$dist = Join-Path $root "dist"

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "SDK .NET non trovato. Installa .NET 10 SDK: https://dotnet.microsoft.com/download"
}

Push-Location $root
try {
    if (-not $SkipTests) {
        Write-Host "==> Test" -ForegroundColor Cyan
        dotnet test "tests/ImageToImageConverter.Core.Tests" -c $Configuration --nologo
        if ($LASTEXITCODE -ne 0) { throw "Test falliti (codice $LASTEXITCODE)." }
    }

    Write-Host "==> Pubblicazione in $dist" -ForegroundColor Cyan
    if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }

    dotnet publish "src/ImageToImageConverter/ImageToImageConverter.csproj" `
        -c $Configuration -r win-x64 --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=none `
        -o $dist --nologo
    if ($LASTEXITCODE -ne 0) { throw "Pubblicazione fallita (codice $LASTEXITCODE)." }

    $exe = Join-Path $dist "ImageToImageConverter.exe"
    $sizeMb = [math]::Round((Get-Item $exe).Length / 1MB, 1)
    Write-Host "Completato: $exe ($sizeMb MB)" -ForegroundColor Green
}
finally {
    Pop-Location
}
