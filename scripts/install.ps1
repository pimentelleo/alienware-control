#Requires -RunAsAdministrator
param(
    [string]$InstallDir = 'C:\Program Files\AlienControl',
    [switch]$SkipBuild,
    [switch]$NoLaunch
)
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$csproj   = Join-Path $repoRoot 'src\AlienControl\AlienControl.csproj'
$exeDest  = Join-Path $InstallDir 'AlienControl.exe'

Write-Host "=== Instalando AlienControl ===" -ForegroundColor Cyan

# Stop any running AlienControl instance cleanly by PID
Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -eq 'AlienControl' } | ForEach-Object {
    Write-Host "Encerrando instância anterior (PID $($_.Id))..." -ForegroundColor Yellow
    Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
}
Start-Sleep -Milliseconds 500

if (-not $SkipBuild) {
    Write-Host "Compilando e publicando Release em '$InstallDir'..." -ForegroundColor Cyan
    New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
    & dotnet publish $csproj -c Release -r win-x64 --self-contained false -o $InstallDir /p:DebugType=None /p:DebugSymbols=false
    if ($LASTEXITCODE -ne 0) { throw "Falha no dotnet publish (exit $LASTEXITCODE)." }
}

if (-not (Test-Path $exeDest)) {
    throw "Executável não encontrado em $exeDest"
}

# Register elevated logon Scheduled Task (zero UAC popup on login + works on battery!)
$taskName = 'AlienControl'
$currentUser = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
Write-Host "Registrando tarefa agendada elevada '$taskName' para $currentUser..." -ForegroundColor Cyan

$action   = New-ScheduledTaskAction -Execute $exeDest -Argument '--minimized' -WorkingDirectory $InstallDir
$trigger  = New-ScheduledTaskTrigger -AtLogOn -User $currentUser
$principal = New-ScheduledTaskPrincipal -UserId $currentUser -LogonType Interactive -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet `
    -AllowStartIfOnBatteries `
    -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit ([TimeSpan]::Zero) `
    -MultipleInstances IgnoreNew `
    -Priority 5

Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null

# Create Start Menu shortcut pointing to schtasks /Run so clicking Start Menu launches elevated with ZERO UAC!
$startMenuDir = 'C:\ProgramData\Microsoft\Windows\Start Menu\Programs'
$lnkPath = Join-Path $startMenuDir 'AlienControl.lnk'
$wsh = New-Object -ComObject WScript.Shell
$sc = $wsh.CreateShortcut($lnkPath)
$sc.TargetPath = $exeDest
$sc.WorkingDirectory = $InstallDir
$sc.Description = 'AlienControl — Controle nativo de energia, ventoinhas, MUX (iGPU) e GPU'
$sc.Save()

Write-Host "Instalado com sucesso em: $InstallDir" -ForegroundColor Green

if (-not $NoLaunch) {
    Write-Host "Iniciando AlienControl via tarefa agendada (elevado, sem UAC)..." -ForegroundColor Cyan
    Start-ScheduledTask -TaskName $taskName
    Start-Sleep -Seconds 2
    $proc = Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -eq 'AlienControl' } | Select-Object -First 1
    if ($proc) {
        $mb = [math]::Round($proc.WorkingSet64 / 1MB, 1)
        Write-Host "AlienControl rodando na bandeja! PID=$($proc.Id), RAM=$mb MB" -ForegroundColor Green
    } else {
        Write-Warning "Tarefa iniciada, verifique o ícone na bandeja do sistema."
    }
}
