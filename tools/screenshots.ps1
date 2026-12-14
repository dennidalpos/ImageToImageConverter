#requires -Version 5.1
<#
.SYNOPSIS
    Regenerates the README screenshots (docs/images/analysis.jpg and converted.jpg).

.DESCRIPTION
    Generates a sample folder (tools/SampleImages), starts the published exe on it with
    fixed settings, waits for the analysis, captures the window, runs the conversion and
    captures it again. The capture uses PrintWindow, so the window may be covered by others,
    but it must not be minimized and the session must be unlocked.

    The app saves %AppData%\ImageToImageConverter\settings.json: the script backs it up
    first and restores it (or removes it, if there was none) when it ends, even on error.

.PARAMETER Exe
    Path of the published exe. Default: dist\ImageToImageConverter.exe (run .\build.ps1 first).

.PARAMETER OutDir
    Folder for the JPEG files. Default: docs\images.

.PARAMETER Language
    UI language of the screenshots: en (default, used by the README) or it.

.PARAMETER Width
    Width of the saved images in pixels. Default: 1372.

.EXAMPLE
    .\tools\screenshots.ps1
    .\tools\screenshots.ps1 -Language it -OutDir $env:TEMP\shots-it
#>
param(
    [string]$Exe,
    [string]$OutDir,
    [ValidateSet("en", "it")]
    [string]$Language = "en",
    [int]$Width = 1372
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
if (-not $Exe) { $Exe = Join-Path $root "dist\ImageToImageConverter.exe" }
if (-not $OutDir) { $OutDir = Join-Path $root "docs\images" }
if (-not (Test-Path $Exe)) { throw "Exe not found: $Exe. Run .\build.ps1 first." }
if (Get-Process ImageToImageConverter -ErrorAction SilentlyContinue) {
    throw "ImageToImageConverter is already running: close it first (it would overwrite the settings)."
}
New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
# Reference the assemblies by location: in PowerShell 7 Bitmap lives in System.Drawing.Common.
$drawingRefs = @(
    [System.Drawing.Bitmap], [System.Drawing.Rectangle], [System.ComponentModel.Component],
    [System.Runtime.InteropServices.Marshal], [System.MarshalByRefObject]
) | ForEach-Object { $_.Assembly.Location }
$drawingDir = Split-Path -Parent ([System.Drawing.Bitmap].Assembly.Location)
$drawingRefs = @($drawingRefs) + @(Get-ChildItem $drawingDir -Filter "System.Private.Windows*.dll" | ForEach-Object FullName) |
    Select-Object -Unique
Add-Type -ReferencedAssemblies $drawingRefs -TypeDefinition @"
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

public static class I2icCapture
{
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hWnd, int attr, out RECT rect, int size);

    // Captures the window without the invisible DWM resize border, scales it to the given width
    // and saves it as JPEG.
    public static void Save(IntPtr hWnd, string path, int width, long quality)
    {
        RECT win, frame;
        GetWindowRect(hWnd, out win);
        if (DwmGetWindowAttribute(hWnd, 9, out frame, Marshal.SizeOf(typeof(RECT))) != 0) frame = win;
        int w = win.Right - win.Left, h = win.Bottom - win.Top;
        using (var full = new Bitmap(w, h, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(full))
            {
                IntPtr hdc = g.GetHdc();
                try { PrintWindow(hWnd, hdc, 2); } finally { g.ReleaseHdc(hdc); }
            }
            var crop = new Rectangle(frame.Left - win.Left, frame.Top - win.Top, frame.Right - frame.Left, frame.Bottom - frame.Top);
            int height = (int)Math.Round(crop.Height * (double)width / crop.Width);
            using (var scaled = new Bitmap(width, height, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(scaled))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(full, new Rectangle(0, 0, width, height), crop, GraphicsUnit.Pixel);
                }
                ImageCodecInfo codec = null;
                foreach (var c in ImageCodecInfo.GetImageEncoders()) { if (c.FormatID == ImageFormat.Jpeg.Guid) codec = c; }
                using (var ep = new EncoderParameters(1))
                {
                    ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                    scaled.Save(path, codec, ep);
                }
            }
        }
    }
}
"@
[I2icCapture]::SetProcessDPIAware() | Out-Null

$uia = [System.Windows.Automation.AutomationElement]
$tree = [System.Windows.Automation.TreeScope]

# Localized texts the script waits for (see src/ImageToImageConverter/Resources/Strings*.resx).
$texts = @{
    en = @{ Analysed = "^Analysis complete"; Converted = "^Conversion complete\.$"; Convert = "^Convert \d+ files?$" }
    it = @{ Analysed = "^Analisi completata"; Converted = "^Conversione completata\.$"; Convert = "^Converti \d+ file$" }
}[$Language]

function Wait-Element([System.Windows.Automation.AutomationElement]$Window, [string]$Pattern, [int]$TimeoutSeconds = 60) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $match = $Window.FindAll($tree::Descendants, [System.Windows.Automation.Condition]::TrueCondition) |
            Where-Object { $_.Current.Name -match $Pattern } | Select-Object -First 1
        if ($match) { return $match }
        Start-Sleep -Milliseconds 250
    }
    throw "Timed out waiting for an element matching '$Pattern'."
}

$work = Join-Path ([IO.Path]::GetTempPath()) ("i2ic-shots-" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
$samples = Join-Path $work "samples"
$settingsPath = Join-Path $env:APPDATA "ImageToImageConverter\settings.json"
$settingsDir = Split-Path -Parent $settingsPath
$backup = Join-Path $work "settings.backup.json"
$hadSettingsDir = Test-Path $settingsDir
$hadSettings = Test-Path $settingsPath
$hashBefore = if ($hadSettings) { (Get-FileHash $settingsPath).Hash } else { $null }
$app = $null

New-Item -ItemType Directory -Force $work | Out-Null
try {
    if ($hadSettings) { Copy-Item $settingsPath $backup }

    Write-Host "==> Sample images" -ForegroundColor Cyan
    dotnet run --project (Join-Path $root "tools\SampleImages") -c Release -- $samples
    if ($LASTEXITCODE -ne 0) { throw "Sample generation failed (exit code $LASTEXITCODE)." }

    # Fixed settings: default conversion options (JPEG, quality 90), default window size.
    New-Item -ItemType Directory -Force $settingsDir | Out-Null
    @{
        Language          = $Language
        IncludeSubfolders = $true
        DeepCheck         = $false
        WindowWidth       = 1280
        WindowHeight      = 820
        WindowMaximized   = $false
    } | ConvertTo-Json | Set-Content -Encoding UTF8 $settingsPath

    Write-Host "==> Starting $Exe" -ForegroundColor Cyan
    $app = Start-Process -FilePath $Exe -ArgumentList "`"$samples`"" -PassThru
    $deadline = (Get-Date).AddSeconds(30)
    while ($app.MainWindowHandle -eq 0 -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 200
        $app.Refresh()
    }
    if ($app.MainWindowHandle -eq 0) { throw "The app window did not appear." }
    $hwnd = $app.MainWindowHandle
    $window = $uia::FromHandle($hwnd)

    Wait-Element $window $texts.Analysed | Out-Null
    Start-Sleep -Milliseconds 800
    $analysis = Join-Path $OutDir "analysis.jpg"
    [I2icCapture]::Save($hwnd, $analysis, $Width, 88)
    Write-Host "Saved $analysis"

    # The label is a TextBlock inside the button: walk up to the button itself.
    $button = Wait-Element $window $texts.Convert 10
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    while ($button -and $button.Current.ControlType -ne [System.Windows.Automation.ControlType]::Button) {
        $button = $walker.GetParent($button)
    }
    if (-not $button) { throw "Convert button not found." }
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Element $window $texts.Converted 120 | Out-Null
    Start-Sleep -Milliseconds 800
    $converted = Join-Path $OutDir "converted.jpg"
    [I2icCapture]::Save($hwnd, $converted, $Width, 88)
    Write-Host "Saved $converted"

    $app.CloseMainWindow() | Out-Null
    if (-not $app.WaitForExit(15000)) { $app.Kill() }
}
finally {
    if ($app -and -not $app.HasExited) { $app.Kill(); $app.WaitForExit(5000) | Out-Null }
    if ($hadSettings) {
        Copy-Item $backup $settingsPath -Force
    }
    elseif (Test-Path $settingsPath) {
        Remove-Item $settingsPath -Force
        if (-not $hadSettingsDir -and -not (Get-ChildItem $settingsDir -Force)) { Remove-Item $settingsDir -Force }
    }
    $hashAfter = if (Test-Path $settingsPath) { (Get-FileHash $settingsPath).Hash } else { $null }
    if ($hashAfter -ne $hashBefore) { Write-Warning "settings.json differs from the original: check $settingsPath (backup: $backup)." }
    else {
        Write-Host "User settings restored." -ForegroundColor Green
        Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}
