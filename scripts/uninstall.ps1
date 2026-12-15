#Requires -RunAsAdministrator
param(
    [string]$InstallDir = 'C:\Program Files\AlienControl',
    [switch]$RemoveSettings
)
$ErrorActionPreference = 'Continue'

Write-Host "=== Desinstalando AlienControl ===" -ForegroundColor Cyan

Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -eq 'AlienControl' } | ForEach-Object {
    Write-Host "Encerrando AlienControl (PID $($_.Id))..." -ForegroundColor Yellow
    Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
}
Start-Sleep -Milliseconds 500

Unregister-ScheduledTask -TaskName 'AlienControl' -Confirm:$false -ErrorAction SilentlyContinue
Remove-Item 'C:\ProgramData\Microsoft\Windows\Start Menu\Programs\AlienControl.lnk' -Force -ErrorAction SilentlyContinue

if (Test-Path $InstallDir) {
    Remove-Item $InstallDir -Recurse -Force -ErrorAction SilentlyContinue
}

if ($RemoveSettings) {
    Remove-Item 'C:\ProgramData\AlienControl' -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "AlienControl removido." -ForegroundColor Green
