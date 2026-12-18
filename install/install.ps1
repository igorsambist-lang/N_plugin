# N Plugin distribution installer (per-user, no administrator rights required).
# Step 1 always installs NPlugin Manager first and creates shortcuts.
# Step 2 offers to install the plugin into the Revit versions found on this PC
# (either directly to all detected versions, or interactively via NPlugin Manager --setup).
#
# Switches:
#   -ManagerOnly    Install only NPlugin Manager and open its first-time setup window.
#   -All            Install the plugin into all detected Revit versions without prompting.
#   -SkipAutostart  Do not register background update checks.
#   -SkipLaunch     Do not open NPlugin Manager at the end (for unattended installs).
param(
    [switch]$SkipAutostart,
    [switch]$ManagerOnly,
    [switch]$SkipLaunch,
    [switch]$All,
    [string]$ExporterSource
)
$ErrorActionPreference = 'Stop'
$installDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$serverDir = Join-Path $installDir '..\dist\server'
$updaterSrc = Join-Path $installDir '..\dist\updater'
$managerSrc = Join-Path $installDir '..\dist\manager'

$baseDir = "$env:LOCALAPPDATA\NPlugin"
$pluginRoot = "$baseDir\plugin"
$addinsRoot = "$env:APPDATA\Autodesk\Revit\Addins"
$managerDest = "$baseDir\manager"
$managerExe = Join-Path $managerDest 'NPlugin.Manager.exe'

function New-Shortcut($lnkPath, $targetPath, $description) {
    $dir = Split-Path -Parent $lnkPath
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Force $dir | Out-Null }
    $shell = New-Object -ComObject WScript.Shell
    $sc = $shell.CreateShortcut($lnkPath)
    $sc.TargetPath = $targetPath
    $sc.WorkingDirectory = Split-Path -Parent $targetPath
    $sc.Description = $description
    $sc.IconLocation = "$targetPath,0"
    $sc.Save()
}

# --- Step 1: Install NPlugin Manager FIRST ---
if (-not (Test-Path (Join-Path $managerSrc 'NPlugin.Manager.exe'))) {
    throw "Manager build not found in $managerSrc. Run build\pack.ps1 first."
}

$runningManager = Get-Process -Name 'NPlugin.Manager' -ErrorAction SilentlyContinue
if ($runningManager) {
    if (Test-Path $managerExe) {
        & $managerExe --exit
    } else {
        $runningManager | ForEach-Object { [void]$_.CloseMainWindow() }
    }
    $runningManager | Wait-Process -Timeout 8 -ErrorAction SilentlyContinue
    if (Get-Process -Name 'NPlugin.Manager' -ErrorAction SilentlyContinue) {
        throw "NPlugin Manager is running in the system tray. Exit it from the tray icon menu and run the installer again."
    }
}

if (Test-Path $managerDest) {
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    try { Move-Item -LiteralPath $managerDest -Destination "$managerDest.bak-$stamp" -ErrorAction Stop } catch { }
}
New-Item -ItemType Directory -Force $managerDest | Out-Null
$payloadDest = Join-Path $managerDest 'payload'
if (Test-Path $payloadDest) {
    Remove-Item (Join-Path $payloadDest '*.zip') -Force -ErrorAction SilentlyContinue
}
Copy-Item (Join-Path $managerSrc '*') $managerDest -Recurse -Force
Write-Host "[1/3] NPlugin Manager installed: $managerDest" -ForegroundColor Green

$desktopDir = [Environment]::GetFolderPath('Desktop')
$startMenuDir = Join-Path ([Environment]::GetFolderPath('Programs')) 'N Plugin'
New-Shortcut (Join-Path $desktopDir 'NPlugin Manager.lnk') $managerExe 'N Plugin Manager'
New-Shortcut (Join-Path $startMenuDir 'NPlugin Manager.lnk') $managerExe 'N Plugin Manager'
Write-Host "      Shortcuts created on Desktop and in Start Menu."

if ($ManagerOnly) {
    Write-Host ""
    Write-Host "Manager-only setup complete. Select the Revit versions in NPlugin Manager." -ForegroundColor Green
    if (-not $SkipLaunch) { Start-Process $managerExe -ArgumentList '--setup' }
    exit 0
}

# --- Step 2: Detect Revit versions and offer plugin installation ---
if (-not $ExporterSource) {
    $defaultExporterSource = Join-Path $installDir 'nwc-exporters'
    if (Test-Path -LiteralPath $defaultExporterSource) { $ExporterSource = $defaultExporterSource }
}
if ($ExporterSource) {
    & (Join-Path $installDir 'install-nwc-exporters.ps1') -Source $ExporterSource
}
$manifest = Get-Content (Join-Path $serverDir 'manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$detected = @()
$notDetected = @()
foreach ($pkg in $manifest.packages) {
    $year = [string]$pkg.revitVersion
    $hasExe = Test-Path (Join-Path $env:ProgramFiles "Autodesk\Revit $year\Revit.exe")
    $hasAddins = Test-Path (Join-Path $addinsRoot $year)
    if ($hasExe -or $hasAddins) { $detected += $pkg } else { $notDetected += $year }
}

$manualSetup = $false
$packagesToInstall = @()
if ($detected.Count -eq 0) {
    Write-Host "[2/3] No installed Revit detected; staging packages for all supported versions."
    $packagesToInstall = @($manifest.packages)
} else {
    $yearsText = ($detected | ForEach-Object { $_.revitVersion }) -join ', '
    Write-Host "[2/3] Detected Revit versions: $yearsText"
    $installDetected = $All -or $SkipAutostart -or [Console]::IsInputRedirected
    if (-not $installDetected) {
        $answer = Read-Host "Install N Plugin into these Revit versions now? [Y/n] (n = choose in Manager)"
        $installDetected = ($answer -eq '' -or $answer -match '^[Yy]')
    }
    if ($installDetected) {
        $packagesToInstall = $detected
    } else {
        $manualSetup = $true
        Write-Host "      Skipping direct copy. Choose versions in NPlugin Manager."
    }
}

foreach ($pkg in $packagesToInstall) {
    $zip = Join-Path $serverDir $pkg.fileName
    $dest = Join-Path $pluginRoot $pkg.revitVersion
    if (Test-Path $dest) {
        Move-Item -LiteralPath $dest -Destination "$dest.bak-$(Get-Date -Format 'yyyyMMdd-HHmmss')"
    }
    New-Item -ItemType Directory -Force $dest | Out-Null
    Expand-Archive -Path $zip -DestinationPath $dest -Force

    Get-ChildItem $pluginRoot -Directory -Filter "$($pkg.revitVersion).bak-*" -ErrorAction SilentlyContinue | ForEach-Object {
        try { Remove-Item $_.FullName -Recurse -Force -ErrorAction Stop } catch { }
    }

    $assemblyPath = Join-Path $dest 'NPlugin.dll'
    $addinDir = Join-Path $addinsRoot $pkg.revitVersion
    New-Item -ItemType Directory -Force $addinDir | Out-Null
    $addinPath = Join-Path $addinDir 'NPlugin.addin'
    if (-not (Test-Path $addinPath) -and (Test-Path "$addinPath.off")) {
        Write-Host "Revit $($pkg.revitVersion): plugin files updated, remains disabled (.addin.off)."
        continue
    }
    @"
<?xml version="1.0" encoding="utf-8"?>
<RevitAddIns>
  <AddIn Type="Application">
    <Name>N Plugin</Name>
    <Assembly>$assemblyPath</Assembly>
    <AddInId>3f9c1e52-b7a4-4d2e-9a6c-1e8f3d5b7a20</AddInId>
    <FullClassName>NPlugin.Application.NPluginApp</FullClassName>
    <VendorId>NPLG</VendorId>
    <VendorDescription>N Plugin</VendorDescription>
  </AddIn>
</RevitAddIns>
"@ | Set-Content $addinPath -Encoding UTF8
    Write-Host "      Revit $($pkg.revitVersion): plugin -> $dest, manifest -> $addinPath"
}

# --- Step 3: Updater, local version and autostart ---
$updaterDest = "$baseDir\updater"
if (Test-Path $updaterDest) {
    Move-Item -LiteralPath $updaterDest -Destination "$updaterDest.bak-$(Get-Date -Format 'yyyyMMdd-HHmmss')"
}
New-Item -ItemType Directory -Force $updaterDest | Out-Null
Copy-Item (Join-Path $updaterSrc '*') $updaterDest -Force

New-Item -ItemType Directory -Force $baseDir | Out-Null
if (-not $manualSetup) {
    (@{ version = $manifest.version } | ConvertTo-Json) | Set-Content "$baseDir\version.json" -Encoding UTF8
}
Write-Host "[3/3] Updater installed: $updaterDest"

if ($SkipAutostart) {
    Write-Host "      Autostart skipped (-SkipAutostart)."
} else {
    # Manager always starts at Windows sign-in (minimized to tray) and checks for updates first.
    $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    Set-ItemProperty -Path $runKey -Name 'NPluginManager' -Value "`"$managerExe`" --minimized"
    (@{ AutostartPreferenceSaved = $true } | ConvertTo-Json) | Set-Content "$baseDir\manager-settings.json" -Encoding UTF8
    Write-Host "      HKCU Run autostart registered: NPluginManager (--minimized)."

    $updaterExe = Join-Path $updaterDest 'NPlugin.Updater.exe'
    $autostartDone = $false
    try {
        $action = New-ScheduledTaskAction -Execute $updaterExe -Argument '/silent'
        $trigger = New-ScheduledTaskTrigger -AtLogOn
        Register-ScheduledTask -TaskName 'NPluginUpdater' -Action $action -Trigger $trigger -Force -ErrorAction Stop -Description 'N Plugin update check' | Out-Null
        Write-Host "      Scheduled task NPluginUpdater registered (at logon, /silent)."
        $autostartDone = $true
    } catch {
        Set-ItemProperty -Path $runKey -Name 'NPluginUpdater' -Value "`"$updaterExe`" /silent"
        Write-Host "      HKCU Run autostart registered: NPluginUpdater"
    }
}

Write-Host ""
Write-Host "Installation finished. Restart Revit to load or unload N Plugin." -ForegroundColor Green
if (-not $SkipLaunch) {
    if ($manualSetup) { Start-Process $managerExe -ArgumentList '--setup' }
    else { Start-Process $managerExe }
}
