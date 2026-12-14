#requires -Version 5.1
<#
.SYNOPSIS
    Checks that closing the app during a conversion leaves no temporary files behind.

.DESCRIPTION
    Generates a batch of large AVIF images (from tools/SampleImages), starts the published exe
    on it with JPEG XL as the output format, starts the conversion, closes the window while
    files are being written, answers Yes to the "conversion in progress" prompt and waits for
    the app to exit. It then looks for the app's own temporary files (.<name>.<8hex>.tmp).

    The prompt is a Win32 MessageBox (#32770) whose buttons UI Automation does not expose
    from PowerShell, so the script answers it with PostMessage WM_COMMAND IDYES.

    The app saves %AppData%\ImageToImageConverter\settings.json: the script backs it up
    first and restores it (or removes it, if there was none) when it ends, even on error.

    Exit code: 0 when the app exited and no temporary file is left, 1 otherwise.

.PARAMETER Exe
    Path of the published exe. Default: dist\ImageToImageConverter.exe (run .\build.ps1 first).

.PARAMETER Count
    Number of images in the batch. Default: 120.

.PARAMETER CloseAfterMs
    How long the conversion runs before the window is closed. Default: 1500.

.EXAMPLE
    .\tools\close-check.ps1
    .\tools\close-check.ps1 -Count 60 -CloseAfterMs 800
#>
param(
    [string]$Exe,
    [ValidateRange(4, 2000)]
    [int]$Count = 120,
    [ValidateRange(100, 60000)]
    [int]$CloseAfterMs = 1500
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
if (-not $Exe) { $Exe = Join-Path $root "dist\ImageToImageConverter.exe" }
if (-not (Test-Path $Exe)) { throw "Exe not found: $Exe. Run .\build.ps1 first." }
if (Get-Process ImageToImageConverter -ErrorAction SilentlyContinue) {
    throw "ImageToImageConverter is already running: close it first (it would overwrite the settings)."
}

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class I2icDialog
{
    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    // Visible MessageBox (#32770) of the given process, or IntPtr.Zero.
    public static IntPtr Find(int processId)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, l) =>
        {
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            if (pid != (uint)processId || !IsWindowVisible(h)) return true;
            var name = new StringBuilder(64);
            GetClassName(h, name, name.Capacity);
            if (name.ToString() != "#32770") return true;
            found = h;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    // WM_COMMAND (0x0111) with IDYES (6).
    public static bool ClickYes(IntPtr hWnd) { return PostMessage(hWnd, 0x0111, (IntPtr)6, IntPtr.Zero); }
}
"@

$uia = [System.Windows.Automation.AutomationElement]
$tree = [System.Windows.Automation.TreeScope]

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

function Get-OwnTemps([string]$Folder) {
    @(Get-ChildItem $Folder -Recurse -Force -File -Filter "*.tmp" -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '^\..+\.[0-9a-f]{8}\.tmp$' })
}

$work = Join-Path ([IO.Path]::GetTempPath()) ("i2ic-close-" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
$samples = Join-Path $work "samples"
$batch = Join-Path $work "batch"
$settingsPath = Join-Path $env:APPDATA "ImageToImageConverter\settings.json"
$settingsDir = Split-Path -Parent $settingsPath
$backup = Join-Path $work "settings.backup.json"
$hadSettingsDir = Test-Path $settingsDir
$hadSettings = Test-Path $settingsPath
$hashBefore = if ($hadSettings) { (Get-FileHash $settingsPath).Hash } else { $null }
$app = $null
$passed = $false

New-Item -ItemType Directory -Force $work, $batch | Out-Null
try {
    if ($hadSettings) { Copy-Item $settingsPath $backup }

    Write-Host "==> Sample images" -ForegroundColor Cyan
    dotnet run --project (Join-Path $root "tools\SampleImages") -c Release -- $samples
    if ($LASTEXITCODE -ne 0) { throw "Sample generation failed (exit code $LASTEXITCODE)." }
    $source = Join-Path $samples "panorama.avif"
    for ($i = 0; $i -lt $Count; $i++) {
        Copy-Item $source (Join-Path $batch ("photo_{0:000}.avif" -f $i))
    }
    Write-Host "Batch: $Count AVIF files in $batch"

    # English UI (the script waits for English texts), JPEG XL output next to the originals.
    New-Item -ItemType Directory -Force $settingsDir | Out-Null
    @{
        Language          = "en"
        IncludeSubfolders = $true
        DeepCheck         = $false
        WindowWidth       = 1280
        WindowHeight      = 820
        WindowMaximized   = $false
        Conversion        = @{ TargetFormatId = "jxl"; MaxParallelism = 4 }
    } | ConvertTo-Json | Set-Content -Encoding UTF8 $settingsPath

    Write-Host "==> Starting $Exe" -ForegroundColor Cyan
    $app = Start-Process -FilePath $Exe -ArgumentList "`"$batch`"" -PassThru
    $deadline = (Get-Date).AddSeconds(30)
    while ($app.MainWindowHandle -eq 0 -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 200
        $app.Refresh()
    }
    if ($app.MainWindowHandle -eq 0) { throw "The app window did not appear." }
    $window = $uia::FromHandle($app.MainWindowHandle)

    Wait-Element $window "^Analysis complete" 120 | Out-Null
    $button = Wait-Element $window "^Convert \d+ files?$" 10
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    while ($button -and $button.Current.ControlType -ne [System.Windows.Automation.ControlType]::Button) {
        $button = $walker.GetParent($button)
    }
    if (-not $button) { throw "Convert button not found." }

    Write-Host "==> Converting, closing after $CloseAfterMs ms" -ForegroundColor Cyan
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $closeAt = (Get-Date).AddMilliseconds($CloseAfterMs)
    $maxTemps = 0
    while ((Get-Date) -lt $closeAt) {
        $maxTemps = [Math]::Max($maxTemps, (Get-OwnTemps $batch).Count)
        Start-Sleep -Milliseconds 50
    }
    $done = @(Get-ChildItem $batch -Filter "*.jxl").Count
    if ($done -ge $Count) { throw "The conversion finished before the close: raise -Count or lower -CloseAfterMs." }

    $app.CloseMainWindow() | Out-Null
    $dialog = [IntPtr]::Zero
    $deadline = (Get-Date).AddSeconds(10)
    while ($dialog -eq [IntPtr]::Zero -and (Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 100
        $dialog = [I2icDialog]::Find($app.Id)
    }
    if ($dialog -eq [IntPtr]::Zero) { throw "The close confirmation did not appear." }
    $closedAt = Get-Date
    [I2icDialog]::ClickYes($dialog) | Out-Null

    # The app waits up to 30 s for the running files before closing.
    if (-not $app.WaitForExit(45000)) { throw "The app did not exit within 45 s of the confirmation." }
    $exitSeconds = ((Get-Date) - $closedAt).TotalSeconds
    $left = Get-OwnTemps $batch
    $converted = @(Get-ChildItem $batch -Filter "*.jxl").Count

    Write-Host ("Temps seen while converting: {0}" -f $maxTemps)
    Write-Host ("Converted before exit: {0} of {1}" -f $converted, $Count)
    Write-Host ("Exit after confirmation: {0:0.0} s" -f $exitSeconds)
    if ($maxTemps -eq 0) { Write-Warning "No temp file was seen during the conversion: the check may not have closed mid-write." }
    if ($left.Count -eq 0) {
        Write-Host "PASS: no temporary file left." -ForegroundColor Green
        $passed = $true
    }
    else {
        Write-Host ("FAIL: {0} temporary file(s) left:" -f $left.Count) -ForegroundColor Red
        $left | ForEach-Object { Write-Host "  $($_.FullName)" }
    }
}
catch {
    Write-Host "FAIL: $($_.Exception.Message)" -ForegroundColor Red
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
        if ($passed) { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }
        else { Write-Host "Files kept for inspection in $work" }
    }
}

exit $(if ($passed) { 0 } else { 1 })
