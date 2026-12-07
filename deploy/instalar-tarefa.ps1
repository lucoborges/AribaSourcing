# ============================================================
# Cria a pasta de produção e a tarefa agendada que sobe o AribaSourcing no boot.
# Rode UMA vez no servidor, em um PowerShell como Administrador:
#
#   .\instalar-tarefa.ps1                 # roda mesmo sem ninguém logado (pede a senha da conta)
#   .\instalar-tarefa.ps1 -Interativo     # só roda com a conta logada (igual à tarefa GatewayAPI)
#
# No modo padrão o próprio Windows pede a senha (Get-Credential) e a guarda no Agendador de
# Tarefas; ela não fica em nenhum arquivo. Compatível com Windows PowerShell 4.
# ============================================================
param(
    [string]$Raiz = 'C:\Services\AribaSourcing',
    [string]$Tarefa = 'AribaSourcing',
    [string]$Usuario = "$env:COMPUTERNAME\Administrator",
    [switch]$Interativo
)

$ErrorActionPreference = 'Stop'
$app = Join-Path $Raiz 'app'
New-Item -ItemType Directory -Force $app, (Join-Path $Raiz 'backups') | Out-Null

$acao = New-ScheduledTaskAction -Execute (Join-Path $app 'AribaSourcing.exe') -WorkingDirectory $app
$gatilho = New-ScheduledTaskTrigger -AtStartup
$config = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable `
    -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew `
    -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1)
# No PowerShell 4 (Server 2012 R2) o TimeSpan zero sai vazio e o Windows aplica o padrão de 72 h,
# que encerraria o robô 3 dias depois de cada boot. PT0S = sem limite.
$config.ExecutionTimeLimit = 'PT0S'

if ($Interativo) {
    $principal = New-ScheduledTaskPrincipal -UserId $Usuario -LogonType Interactive -RunLevel Highest
    Register-ScheduledTask -TaskName $Tarefa -Action $acao -Trigger $gatilho -Settings $config -Principal $principal `
        -Description 'AribaSourcing - extrai cotações do SAP Ariba' -Force | Out-Null
} else {
    $credencial = Get-Credential -UserName $Usuario -Message "Senha da conta que vai rodar o AribaSourcing"
    Register-ScheduledTask -TaskName $Tarefa -Action $acao -Trigger $gatilho -Settings $config -RunLevel Highest `
        -User $credencial.UserName -Password $credencial.GetNetworkCredential().Password `
        -Description 'AribaSourcing - extrai cotações do SAP Ariba' -Force | Out-Null
}

$limite = (Get-ScheduledTask -TaskName $Tarefa).Settings.ExecutionTimeLimit
if ($limite -ne 'PT0S') { Write-Warning "Limite de execução ficou '$limite' (esperado PT0S, sem limite)" }
Write-Host "Tarefa '$Tarefa' criada (limite de execução: $limite). Pasta de produção: $app"
Write-Host "Antes do primeiro deploy, coloque em $app :"
Write-Host "  - appsettings.local.json (modelo: appsettings.local.example.json) com os caminhos internos,"
Write-Host "    inclusive Caminhos:PlanilhaSenhas, de onde vêm as contas do Ariba, e a chave da API"
