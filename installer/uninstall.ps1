# Kairo Protected Uninstaller
# Direct uninstallation is blocked unless authorized via Kairo's cooling-off flow (Kairo.exe --uninstall).
param(
    [switch]$Authorized,
    [string]$InstallDir = "$env:ProgramFiles\Kairo"
)

$ErrorActionPreference = "Stop"

$dataDir = Join-Path $env:ProgramData "Kairo"
$tokenFile = Join-Path $dataDir "uninstall.token"

if (-not $Authorized -or -not (Test-Path $tokenFile)) {
    Write-Host "Protected uninstall required. Opening Kairo's cooling-off uninstall dialog..." -ForegroundColor Yellow
    $exe = Join-Path $InstallDir "Kairo.exe"
    if (Test-Path $exe) {
        Start-Process -FilePath $exe -ArgumentList "--uninstall"
    }
    exit 1
}

# Verify token expiration
$token = Get-Content $tokenFile -Raw | ConvertFrom-Json
$expires = [DateTimeOffset]::Parse($token.ExpiresUtc)
if ([DateTimeOffset]::UtcNow -gt $expires) {
    Write-Host "Uninstall token expired. Please restart the protected uninstall flow in Kairo." -ForegroundColor Red
    exit 1
}

Write-Host "Removing Kairo scheduled tasks..." -ForegroundColor Cyan
Unregister-ScheduledTask -TaskName "KairoWatchdog" -Confirm:$false -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName "KairoApp" -Confirm:$false -ErrorAction SilentlyContinue

Write-Host "Stopping processes..." -ForegroundColor Cyan
Stop-Process -Name "KairoWatchdog" -Force -ErrorAction SilentlyContinue
Stop-Process -Name "Kairo" -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 800

Write-Host "Removing registry & shortcut entries..." -ForegroundColor Cyan
Remove-Item "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Kairo" -Recurse -Force -ErrorAction SilentlyContinue
Remove-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "Kairo" -ErrorAction SilentlyContinue
Remove-Item "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\Kairo.lnk" -Force -ErrorAction SilentlyContinue
Remove-Item $tokenFile -Force -ErrorAction SilentlyContinue

Write-Host "Scheduling cleanup of $InstallDir..." -ForegroundColor Cyan
$cmd = "timeout /t 2 /nobreak >nul & rmdir /s /q `"$InstallDir`""
Start-Process -FilePath "cmd.exe" -ArgumentList "/c $cmd" -WindowStyle Hidden

Write-Host "Kairo has been uninstalled." -ForegroundColor Green
