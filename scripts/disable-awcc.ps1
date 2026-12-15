#Requires -RunAsAdministrator
param([switch]$SkipBackup)
$ErrorActionPreference = 'Continue'

Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host "  Desativando AWCC + DellTechHub + XTU3SERVICE       " -ForegroundColor Cyan
Write-Host "  (100% reversivel via scripts\restore-awcc.ps1)     " -ForegroundColor Cyan
Write-Host "=====================================================" -ForegroundColor Cyan

$backupDir  = 'C:\ProgramData\AlienControl'
$backupFile = Join-Path $backupDir 'awcc-backup.json'
New-Item -ItemType Directory -Force -Path $backupDir | Out-Null

$servicesToDisable = @(
    'DellTechHub',
    'XTU3SERVICE',
    'AWCCService'
)

$baseReg = 'HKLM:\SOFTWARE\Dell\Dell TechHub\AgentRegistration'
$subAgentsToDisable = [ordered]@{
    '{025C24E1-4AB4-412B-B5A5-F45844A62A09}' = 'AWPerformance.SCSubAgent'
    '{04A59DB5-6F2A-4591-81D4-CBA74EBE7141}' = 'AWPerformance.UCSubAgent'
    '1C537805-E4CD-4A58-A326-889A203D3F01'   = 'AlienFXSubAgent'
    'e39625f4-ae9e-4b94-9fc2-1dfe21ad248c'   = 'AWCC.SCSubAgent'
    'E39625F4-AE9E-4B94-9FC2-1DFE21AD237C'   = 'AWCC.UCSubAgent'
    '{050829F9-7197-43FF-9CEA-177DD682143B}' = 'Dell.CoreServices.Client'
}

$awccProcessNames = @(
    'AWCC',
    'AWCC.SCSubAgent',
    'AWCC.UCSubAgent',
    'AWPerformance.SCSubAgent',
    'AWPerformance.UCSubAgent',
    'AlienFXSubAgent',
    'GameEyeApp',
    'Dell.CoreServices.Client',
    'Dell.TechHub',
    'XtuService',
    'OCControl.Service'
)

# 1. Backup original registry & service state once
if (-not $SkipBackup -and -not (Test-Path $backupFile)) {
    $backup = [ordered]@{
        CapturedAt = (Get-Date).ToString('o')
        Services   = @{}
        SubAgents  = @{}
    }
    foreach ($svcName in $servicesToDisable) {
        $svc = Get-CimInstance Win32_Service -Filter "Name='$svcName'" -ErrorAction SilentlyContinue
        if ($svc) { $backup.Services[$svcName] = $svc.StartMode }
    }
    foreach ($guid in $subAgentsToDisable.Keys) {
        $p = Join-Path $baseReg $guid
        if (Test-Path $p) {
            $props = Get-ItemProperty -Path $p -ErrorAction SilentlyContinue
            $backup.SubAgents[$guid] = @{
                Name           = $subAgentsToDisable[$guid]
                StartupType    = $props.StartupType
                RecoveryAction = $props.RecoveryAction
            }
        }
    }
    $backup | ConvertTo-Json -Depth 5 | Set-Content -Path $backupFile -Encoding UTF8
    Write-Host "Backup salvo em: $backupFile" -ForegroundColor Green
}

# 2. Stop & disable services
foreach ($svcName in $servicesToDisable) {
    $svc = Get-Service -Name $svcName -ErrorAction SilentlyContinue
    if ($svc) {
        Write-Host "Parando e desativando serviço: $svcName..." -ForegroundColor Yellow
        Stop-Service -Name $svcName -Force -ErrorAction SilentlyContinue
        try { $svc.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(20)) } catch {}
        Set-Service -Name $svcName -StartupType Disabled -ErrorAction SilentlyContinue
    }
}

# 3. Disable AWCC & Dell Core subagent registration in Dell TechHub
foreach ($guid in $subAgentsToDisable.Keys) {
    $keyPath = Join-Path $baseReg $guid
    if (Test-Path $keyPath) {
        Set-ItemProperty -Path $keyPath -Name 'StartupType' -Value 2 -Type DWord -ErrorAction SilentlyContinue
        Set-ItemProperty -Path $keyPath -Name 'RecoveryAction' -Value 1 -Type DWord -ErrorAction SilentlyContinue
        Write-Host "  Subagente desativado: $($subAgentsToDisable[$guid])" -ForegroundColor Green
    }
}

# 4. Terminate any lingering AWCC / XTU / TechHub processes by exact PID
Start-Sleep -Seconds 1
Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -in $awccProcessNames } | ForEach-Object {
    Write-Host "  Encerrando processo residual: $($_.ProcessName) (PID $($_.Id))" -ForegroundColor Yellow
    Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
}

Write-Host "`nAWCC, DellTechHub e XTU3SERVICE desativados com sucesso!" -ForegroundColor Green
Write-Host "Para restaurar a qualquer momento, execute: scripts\restore-awcc.ps1" -ForegroundColor Cyan
