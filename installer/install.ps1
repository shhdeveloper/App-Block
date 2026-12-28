# Kairo Protected Windows Installer
# Run as Administrator: powershell -ExecutionPolicy Bypass -File .\installer\install.ps1
param(
    [string]$InstallDir = "$env:ProgramFiles\Kairo",
    [string]$PublishDir = ""
)

$ErrorActionPreference = "Stop"

# Self-elevate if not running as Administrator
$isAdmin = ([Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Host "Requesting Administrator privileges..." -ForegroundColor Cyan
    $args = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -InstallDir `"$InstallDir`""
    if ($PublishDir) { $args += " -PublishDir `"$PublishDir`"" }
    Start-Process powershell.exe -Verb RunAs -ArgumentList $args
    exit
}

$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $PublishDir) {
    $PublishDir = Join-Path $repoRoot "publish\win-x64"
}

if (-not (Test-Path (Join-Path $PublishDir "Kairo.exe"))) {
    Write-Host "Publishing Kairo (Release, win-x64)..." -ForegroundColor Cyan
    dotnet publish "$repoRoot\src\Kairo.App\Kairo.App.csproj" -c Release -r win-x64 --self-contained false -o $PublishDir | Out-Host
    dotnet publish "$repoRoot\src\Kairo.Watchdog\Kairo.Watchdog.csproj" -c Release -r win-x64 --self-contained false -o $PublishDir | Out-Host
}

Write-Host "Stopping existing Kairo processes..." -ForegroundColor Yellow
Stop-Process -Name "KairoWatchdog" -Force -ErrorAction SilentlyContinue
Stop-Process -Name "Kairo" -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 600

Write-Host "Installing files to $InstallDir..." -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
Copy-Item -Path (Join-Path $PublishDir "*") -Destination $InstallDir -Recurse -Force
Copy-Item -Path (Join-Path $PSScriptRoot "uninstall.ps1") -Destination (Join-Path $InstallDir "uninstall.ps1") -Force

# Prepare shared ProgramData folder with Modify ACL for Users
$dataDir = Join-Path $env:ProgramData "Kairo"
New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $dataDir "usage") | Out-Null
icacls $dataDir /grant "*S-1-5-32-545:(OI)(CI)M" /T /Q | Out-Null

# Clear any old unlock token
Remove-Item (Join-Path $dataDir "uninstall.token") -Force -ErrorAction SilentlyContinue

# Register Scheduled Tasks (auto-start on logon + always-on watchdog)
$appExe = Join-Path $InstallDir "Kairo.exe"
$watchdogExe = Join-Path $InstallDir "KairoWatchdog.exe"
$userId = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name

Write-Host "Registering startup & watchdog scheduled tasks..." -ForegroundColor Cyan
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) -ExecutionTimeLimit (New-TimeSpan -Days 3650)

$appAction = New-ScheduledTaskAction -Execute $appExe -Argument "--background" -WorkingDirectory $InstallDir
$appTrigger = New-ScheduledTaskTrigger -AtLogOn -User $userId
Register-ScheduledTask -TaskName "KairoApp" -Action $appAction -Trigger $appTrigger -Settings $settings -Force | Out-Null

$wdAction = New-ScheduledTaskAction -Execute $watchdogExe -WorkingDirectory $InstallDir
$wdTrigger = New-ScheduledTaskTrigger -AtLogOn -User $userId
Register-ScheduledTask -TaskName "KairoWatchdog" -Action $wdAction -Trigger $wdTrigger -Settings $settings -Force | Out-Null

# Register Add/Remove Programs entry pointing to the PROTECTED uninstaller
Write-Host "Registering Windows Apps & Features entry (protected uninstall)..." -ForegroundColor Cyan
$uninstKey = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Kairo"
New-Item -Path $uninstKey -Force | Out-Null
Set-ItemProperty -Path $uninstKey -Name "DisplayName" -Value "Kairo — App Blocker & Screen Time"
Set-ItemProperty -Path $uninstKey -Name "DisplayVersion" -Value "1.0.0"
Set-ItemProperty -Path $uninstKey -Name "Publisher" -Value "Kairo"
Set-ItemProperty -Path $uninstKey -Name "InstallLocation" -Value $InstallDir
Set-ItemProperty -Path $uninstKey -Name "UninstallString" -Value "`"$appExe`" --uninstall"
Set-ItemProperty -Path $uninstKey -Name "NoModify" -Value 1 -Type DWord
Set-ItemProperty -Path $uninstKey -Name "NoRepair" -Value 1 -Type DWord

# Create Start Menu & Desktop shortcuts
$startMenu = Join-Path $env:ProgramData "Microsoft\Windows\Start Menu\Programs\Kairo.lnk"
$desktop = Join-Path ([Environment]::GetFolderPath("Desktop")) "Kairo.lnk"
$wsh = New-Object -ComObject WScript.Shell
foreach ($lnkPath in @($startMenu, $desktop)) {
    $shortcut = $wsh.CreateShortcut($lnkPath)
    $shortcut.TargetPath = $appExe
    $shortcut.WorkingDirectory = $InstallDir
    $shortcut.Description = "Kairo — Minimalist App Blocker & Screen Time Tracker"
    $shortcut.Save()
}

Write-Host "Launching Kairo and Watchdog..." -ForegroundColor Green
Start-ScheduledTask -TaskName "KairoWatchdog" -ErrorAction SilentlyContinue
Start-Process -FilePath $appExe -WorkingDirectory $InstallDir

Write-Host "`nKairo installed successfully!" -ForegroundColor Green
Write-Host "Location : $InstallDir"
Write-Host "Data Dir : $dataDir"
Write-Host "Uninstall: Requires completing the cooling-off wait timer in Kairo (Settings -> Protected Uninstall or Windows Apps)."
