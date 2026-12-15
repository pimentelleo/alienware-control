#Requires -RunAsAdministrator
param([switch]$NoPause)
$ErrorActionPreference = 'Continue'

$logPath = 'C:\ProgramData\DellDebloat\enforcer.log'
function Write-Log($msg) {
    $ts = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
    $dir = Split-Path -Parent $logPath
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
    Add-Content -Path $logPath -Value "[$ts] $msg" -Encoding UTF8 -ErrorAction SilentlyContinue
}

Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host "  Dell Debloat Completo (AlienControl ativo)         " -ForegroundColor Cyan
Write-Host "=====================================================" -ForegroundColor Cyan

$servicesToDisable = @(
    'DellClientManagementService',
    'Alienware SupportAssist Remediation',
    'DellConnectedServiceDelivery',
    'DellTechHub',
    'XTU3SERVICE',
    'AWCCService'
)

$baseReg = 'HKLM:\SOFTWARE\Dell\Dell TechHub\AgentRegistration'
$subAgentsToDisable = [ordered]@{
    '{e651db2f-1d81-49fd-bdd1-de9a3e198cd1}' = 'Dell.TechHub.Instrumentation.SubAgent'
    '{3dc055d1-fb0e-4f35-8543-2afd8db9d160}' = 'Dell.TechHub.Analytics.SubAgent'
    '{d89d86a7-4c38-4256-aa40-42c7d8aaffeb}' = 'Dell.TechHub.DataManager.SubAgent'
    '{60389B31-53DB-420D-B5DD-976DA5A31D12}' = 'Dell.Update.SubAgent'
    '{14E74B3E-C7BF-4D48-ADE2-DA41D6C338EB}' = 'Dell.Connected.Service.Delivery.SubAgent'
    '{45bd6892-af9d-43d1-bddb-abdc62de5521}' = 'Dell.UCA.Manager'
    '{025C24E1-4AB4-412B-B5A5-F45844A62A09}' = 'AWPerformance.SCSubAgent'
    '{04A59DB5-6F2A-4591-81D4-CBA74EBE7141}' = 'AWPerformance.UCSubAgent'
    '1C537805-E4CD-4A58-A326-889A203D3F01'   = 'AlienFXSubAgent'
    'e39625f4-ae9e-4b94-9fc2-1dfe21ad248c'   = 'AWCC.SCSubAgent'
    'E39625F4-AE9E-4B94-9FC2-1DFE21AD237C'   = 'AWCC.UCSubAgent'
    '{050829F9-7197-43FF-9CEA-177DD682143B}' = 'Dell.CoreServices.Client'
}

$bloatProcNames = @(
    'Dell.TechHub',
    'Dell.TechHub.Instrumentation.SubAgent',
    'Dell.TechHub.Instrumentation.UserProcess',
    'Dell.TechHub.Analytics.SubAgent',
    'Dell.TechHub.DataManager.SubAgent',
    'Dell.Update.SubAgent',
    'Dell.Connected.Service.Delivery.SubAgent',
    'Dell.UCA.Manager',
    'Dell.CoreServices.Client',
    'ServiceShell',
    'DellSupportAssistRemedationService',
    'Dell.Connected.Service.Delivery',
    'AWCC',
    'AWCC.SCSubAgent',
    'AWCC.UCSubAgent',
    'AWPerformance.SCSubAgent',
    'AWPerformance.UCSubAgent',
    'AlienFXSubAgent',
    'GameEyeApp',
    'XtuService',
    'OCControl.Service'
)

$changed = 0
foreach ($svcName in $servicesToDisable) {
    $svc = Get-CimInstance Win32_Service -Filter "Name='$svcName'" -ErrorAction SilentlyContinue
    if ($svc -and ($svc.State -ne 'Stopped' -or $svc.StartMode -ne 'Disabled')) {
        Write-Host "Desativando servico: $svcName ($($svc.StartMode)/$($svc.State))" -ForegroundColor Yellow
        Stop-Service -Name $svcName -Force -ErrorAction SilentlyContinue
        Set-Service -Name $svcName -StartupType Disabled -ErrorAction SilentlyContinue
        $changed++
    }
}

foreach ($guid in $subAgentsToDisable.Keys) {
    $keyPath = Join-Path $baseReg $guid
    if (Test-Path $keyPath) {
        $props = Get-ItemProperty -Path $keyPath -ErrorAction SilentlyContinue
        if ($props.StartupType -ne 2 -or $props.RecoveryAction -ne 1) {
            Set-ItemProperty -Path $keyPath -Name 'StartupType' -Value 2 -Type DWord -ErrorAction SilentlyContinue
            Set-ItemProperty -Path $keyPath -Name 'RecoveryAction' -Value 1 -Type DWord -ErrorAction SilentlyContinue
            Write-Host "  Subagente desativado: $($subAgentsToDisable[$guid])" -ForegroundColor Green
            $changed++
        }
    }
}

Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -in $bloatProcNames } | ForEach-Object {
    Write-Host "  Encerrando processo: $($_.ProcessName) (PID $($_.Id))" -ForegroundColor Yellow
    Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue
    $changed++
}

if ($changed -eq 0) {
    Write-Host "`nTudo ja esta limpo! Nenhum processo/servico Dell ou AWCC ativo." -ForegroundColor Green
} else {
    Write-Log "Debloat completo executado ($changed ajustes)."
    Write-Host "`nConcluido! Todos os servicos/subagentes Dell/AWCC/XTU desativados." -ForegroundColor Green
}

$os = Get-CimInstance Win32_OperatingSystem
$used = [math]::Round(($os.TotalVisibleMemorySize - $os.FreePhysicalMemory)/1MB, 2)
$tot  = [math]::Round($os.TotalVisibleMemorySize/1MB, 2)
$free = [math]::Round($os.FreePhysicalMemory/1MB, 2)
Write-Host ("RAM atual: {0:N2} / {1:N2} GB ({2:N2} GB livres)" -f $used, $tot, $free) -ForegroundColor Cyan

if (-not $NoPause) {
    Write-Host ""
    Read-Host "Pressione Enter para fechar"
}
