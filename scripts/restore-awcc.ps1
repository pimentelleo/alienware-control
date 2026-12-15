#Requires -RunAsAdministrator
$ErrorActionPreference = 'Continue'

Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host "  Restaurando AWCC + DellTechHub + XTU3SERVICE       " -ForegroundColor Cyan
Write-Host "=====================================================" -ForegroundColor Cyan

$backupFile = 'C:\ProgramData\AlienControl\awcc-backup.json'
$baseReg    = 'HKLM:\SOFTWARE\Dell\Dell TechHub\AgentRegistration'

$defaultSubAgents = @(
    '{025C24E1-4AB4-412B-B5A5-F45844A62A09}',
    '{04A59DB5-6F2A-4591-81D4-CBA74EBE7141}',
    '1C537805-E4CD-4A58-A326-889A203D3F01',
    'e39625f4-ae9e-4b94-9fc2-1dfe21ad248c',
    'E39625F4-AE9E-4B94-9FC2-1DFE21AD237C',
    '{050829F9-7197-43FF-9CEA-177DD682143B}'
)

if (Test-Path $backupFile) {
    $backup = Get-Content -Path $backupFile -Raw | ConvertFrom-Json
    foreach ($prop in $backup.SubAgents.PSObject.Properties) {
        $keyPath = Join-Path $baseReg $prop.Name
        if (Test-Path $keyPath) {
            $st = if ($null -ne $prop.Value.StartupType) { [int]$prop.Value.StartupType } else { 0 }
            $ra = if ($null -ne $prop.Value.RecoveryAction) { [int]$prop.Value.RecoveryAction } else { 2 }
            Set-ItemProperty -Path $keyPath -Name 'StartupType' -Value $st -Type DWord -ErrorAction SilentlyContinue
            Set-ItemProperty -Path $keyPath -Name 'RecoveryAction' -Value $ra -Type DWord -ErrorAction SilentlyContinue
            Write-Host "  Subagente restaurado: $($prop.Value.Name) (StartupType=$st, RecoveryAction=$ra)" -ForegroundColor Green
        }
    }
    foreach ($prop in $backup.Services.PSObject.Properties) {
        $svcName = $prop.Name
        $mode = switch ($prop.Value) {
            'Auto'   { 'Automatic' }
            'Manual' { 'Manual' }
            default  { 'Automatic' }
        }
        if (Get-Service -Name $svcName -ErrorAction SilentlyContinue) {
            Set-Service -Name $svcName -StartupType $mode -ErrorAction SilentlyContinue
            Start-Service -Name $svcName -ErrorAction SilentlyContinue
            Write-Host "  Serviço restaurado e iniciado: $svcName ($mode)" -ForegroundColor Green
        }
    }
} else {
    foreach ($guid in $defaultSubAgents) {
        $keyPath = Join-Path $baseReg $guid
        if (Test-Path $keyPath) {
            Set-ItemProperty -Path $keyPath -Name 'StartupType' -Value 0 -Type DWord -ErrorAction SilentlyContinue
            Set-ItemProperty -Path $keyPath -Name 'RecoveryAction' -Value 2 -Type DWord -ErrorAction SilentlyContinue
        }
    }
    foreach ($svcName in @('XTU3SERVICE', 'DellTechHub')) {
        if (Get-Service -Name $svcName -ErrorAction SilentlyContinue) {
            Set-Service -Name $svcName -StartupType Automatic -ErrorAction SilentlyContinue
            Start-Service -Name $svcName -ErrorAction SilentlyContinue
            Write-Host "  Serviço restaurado: $svcName" -ForegroundColor Green
        }
    }
}

Write-Host "`nAWCC restaurado com sucesso!" -ForegroundColor Green
