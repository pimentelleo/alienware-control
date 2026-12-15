# AlienControl

Substituto nativo, ultraleve (~30–45 MB de RAM, zero vazamento de memória) do **Alienware Command Center (AWCC)** para notebooks Alienware / Dell G-Series, no estilo G-Helper na bandeja do sistema.

Projetado e validado diretamente no **Alienware 16 Aurora (AC16250)** — Intel Core 7 240H + NVIDIA GeForce RTX 3050 6GB Laptop GPU.

## Recursos

- **Perfis Térmicos / Potência USTT via BIOS (`AWCCWmiMethodFunction`)**: Silencioso (`163`), Frio (`162`), Equilibrado (`160`), Desempenho (`161`), Overdrive / FullSpeed (`164`) e Custom (`0`).
- **G-Mode (`Fn+F1`) & Stealth Mode (`Fn+F7`)**: captura nativa via Win32 Raw Input (`WM_INPUT`) sem precisar do AWCC ou Dell TechHub rodando.
- **MUX Switch — Habilitar/Desabilitar iGPU**: controle direto via `MUXSwitch` no BIOS (`0x0102` Híbrido / iGPU ativa ↔ `0x0202` Somente RTX / iGPU desativada) com aviso e botão de reinicialização.
- **TCC Activation Offset (Teto Térmico da CPU)**: controle direto via `TccControl` no BIOS (`0..25°C`, limitando a CPU entre `75°C` e `100°C`).
- **Overclock & Limite Térmico da RTX 3050**: via `nvml.dll` + `nvapi64.dll` nativo (presets Stock `0/0`, OC 01 `+25/+50 MHz`, OC 02 `+50/+100 MHz`, ou sliders customizados de Core, VRAM e Thermal Limit).
- **Ventoinhas Manual / Curva Customizada**: boost manual independente de CPU/GPU e curva automática com histerese (0% de CPU em idle quando fora do modo Custom).
- **Automação**: troca automática de perfil ao plugar/desplugar tomada, sincronização do Power Overlay do Windows 11, reaplicação após suspensão/boot e inicialização elevada sem prompt UAC (via Scheduled Task).
- **Zero vazamento**: todos os objetos `ManagementBaseObject` / WMI são descartados deterministicamente; telemetria só faz polling (1,5s) enquanto o painel está aberto.

## Interface CLI

```powershell
AlienControl.exe --status [--json]
AlienControl.exe --mode quiet|cool|balanced|performance|fullspeed|gmode|custom
AlienControl.exe --mux hybrid|discrete
AlienControl.exe --tcc 15
AlienControl.exe --gpu-oc 25 50 87
AlienControl.exe --fan-boost 60 60
AlienControl.exe --gmode on|off
AlienControl.exe --stealth on|off
```

## Instalação & Transição do AWCC

1. Compilar e instalar (cria tarefa agendada elevada sem UAC e inicia na bandeja):
   ```powershell
   .\scripts\install.ps1
   ```
2. Desativar AWCC + DellTechHub + XTU3SERVICE (100% reversível, com backup automático):
   ```powershell
   .\scripts\disable-awcc.ps1
   ```
3. Debloat completo Dell + AWCC + XTU (telemetria, SupportAssist, TechHub, subagentes e processos residuais — útil após atualizações MSI/Dell):
   ```powershell
   .\scripts\enforce-dell-debloat.ps1
   ```
4. Para restaurar o AWCC a qualquer momento:
   ```powershell
   .\scripts\restore-awcc.ps1
   ```
5. Para desinstalar o AlienControl:
   ```powershell
   .\scripts\uninstall.ps1
   ```
