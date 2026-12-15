#requires -Version 5.1
<#
.SYNOPSIS
    Compila, testa e pubblica ImageToImageConverter come singolo eseguibile Windows x64.

.PARAMETER SkipTests
    Salta l'esecuzione dei test.

.PARAMETER Configuration
    Configurazione di build (predefinita: Release).

.PARAMETER Package
    Dopo la pubblicazione crea dist\ImageToImageConverter-<versione>-win-x64.zip (exe, LICENSE,
    CREDITS.md, README.md) con la versione letta da src\ImageToImageConverter\ImageToImageConverter.csproj
    e stampa gli hash SHA-256. La release su GitHub resta un passaggio manuale.

.EXAMPLE
    .\build.ps1
    .\build.ps1 -SkipTests
    .\build.ps1 -Package
#>
param(
    [switch]$SkipTests,
    [string]$Configuration = "Release",
    [switch]$Package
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
        dotnet test --project "tests/ImageToImageConverter.Core.Tests" -c $Configuration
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

    if ($Package) {
        $project = Join-Path $root "src/ImageToImageConverter/ImageToImageConverter.csproj"
        $version = ([xml](Get-Content -Raw $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
        if (-not $version) { throw "Elemento <Version> non trovato in $project." }

        Write-Host "==> Pacchetto $version" -ForegroundColor Cyan
        $zip = Join-Path $dist "ImageToImageConverter-$version-win-x64.zip"
        $files = @($exe) + (@("LICENSE", "CREDITS.md", "README.md") | ForEach-Object { Join-Path $root $_ })
        foreach ($f in $files) {
            if (-not (Test-Path $f)) { throw "File mancante per il pacchetto: $f" }
        }
        # Licenze di libheif (LGPL) e kvazaar, incluse in heif.dll dentro l'eseguibile.
        $staging = Join-Path ([IO.Path]::GetTempPath()) ("i2i-package-" + [guid]::NewGuid())
        New-Item -ItemType Directory $staging | Out-Null
        try {
            foreach ($port in "libheif", "kvazaar") {
                $src = Join-Path $root "native/win-x64/licenses/$port.txt"
                if (-not (Test-Path $src)) { throw "File mancante per il pacchetto: $src" }
                $dst = Join-Path $staging "LICENSE-$port.txt"
                Copy-Item $src $dst
                $files += $dst
            }
            Compress-Archive -Path $files -DestinationPath $zip -CompressionLevel Optimal -Force
        }
        finally {
            Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue
        }

        Write-Host "SHA-256:"
        foreach ($f in @($exe, $zip)) {
            $hash = (Get-FileHash $f -Algorithm SHA256).Hash.ToLowerInvariant()
            Write-Host "  $hash  $(Split-Path -Leaf $f)"
        }
        $zipMb = [math]::Round((Get-Item $zip).Length / 1MB, 1)
        Write-Host "Pacchetto: $zip ($zipMb MB)" -ForegroundColor Green
    }
}
finally {
    Pop-Location
}
