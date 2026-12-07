# ============================================================
# Deploy do AribaSourcing no servidor (chamado pelo workflow .github/workflows/deploy.yml).
#   1. compila e testa ANTES de parar o que está rodando
#   2. faz backup da versão atual
#   3. para a tarefa, troca os arquivos e inicia
#   4. confere /health; se não voltar com a versão nova, restaura o backup
# Compatível com Windows PowerShell 4 (Server 2012 R2). Não mexe em contas.json,
# appsettings.local.json, estado.json, tentativas-login.json nem na pasta Logs.
# ============================================================
param(
    [string]$Raiz = 'C:\Services\AribaSourcing',
    [string]$Tarefa = 'AribaSourcing',
    [string]$UrlSaude = 'http://localhost:6005/health',
    [string]$Commit = $env:GITHUB_SHA,
    [int]$BackupsMantidos = 5,
    [int]$EsperaSegundos = 90,
    # Teste da volta automatica: sobe a versao nova normalmente e a trata como reprovada
    [switch]$SimularFalha
)

$ErrorActionPreference = 'Stop'
$fonte = Split-Path $PSScriptRoot -Parent
$app = Join-Path $Raiz 'app'
$backups = Join-Path $Raiz 'backups'
$novo = Join-Path $Raiz 'novo'
# contas.json: só versões antigas o usam; fica para a volta automática a uma delas funcionar
$preservar = 'contas.json', 'appsettings.local.json', 'estado.json', 'tentativas-login.json'

function Executar([string]$descricao, [scriptblock]$comando) {
    & $comando
    if ($LASTEXITCODE -ne 0) { throw "$descricao falhou (código $LASTEXITCODE)" }
}

function Copiar([string]$de, [string]$para, [switch]$Preservando) {
    $argumentos = @($de, $para, '/MIR', '/R:2', '/W:2', '/NFL', '/NDL', '/NJH', '/NJS', '/NP')
    if ($Preservando) { $argumentos += @('/XF') + $preservar + @('/XD', 'Logs', 'diagnostico') }
    robocopy @argumentos | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "Cópia de $de para $para falhou (robocopy $LASTEXITCODE)" }
    $global:LASTEXITCODE = 0
}

function Parar {
    Stop-ScheduledTask -TaskName $Tarefa -ErrorAction SilentlyContinue
    # Só os processos desta pasta, com os filhos (Chrome/driver do Playwright); os outros robôs não são tocados
    Get-CimInstance Win32_Process -Filter "Name='AribaSourcing.exe'" |
        Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($app, [StringComparison]::OrdinalIgnoreCase) } |
        ForEach-Object { taskkill /PID $_.ProcessId /T /F | Out-Null }
    $global:LASTEXITCODE = 0
    Start-Sleep -Seconds 3
}

function Aguardar-Saude([string]$versaoEsperada) {
    $limite = (Get-Date).AddSeconds($EsperaSegundos)
    while ((Get-Date) -lt $limite) {
        try {
            $r = Invoke-RestMethod -Uri $UrlSaude -TimeoutSec 5
            if ($r.status -eq 'ok' -and (-not $versaoEsperada -or "$($r.versao)".Contains($versaoEsperada))) {
                Write-Host "   /health ok | versão $($r.versao) | estado $($r.estado)"
                return $true
            }
        } catch { }
        Start-Sleep -Seconds 3
    }
    return $false
}

Write-Host "1. Compilando e testando $Commit (o programa continua no ar)..."
if (Test-Path $novo) { Remove-Item $novo -Recurse -Force }
Executar 'Testes' { dotnet test (Join-Path $fonte 'tests\AribaSourcing.Tests') -c Release --nologo -v q }
Executar 'Publicação' { dotnet publish (Join-Path $fonte 'AribaSourcing.csproj') -c Release -o $novo --nologo -v q "-p:SourceRevisionId=$Commit" }
if (-not (Test-Path (Join-Path $novo 'AribaSourcing.exe'))) { throw 'A publicação não gerou o AribaSourcing.exe' }

# Modo preparação: enquanto a tarefa agendada não existe, ou a versão antiga ainda roda de outra pasta
# (Desktop), a produção é a antiga. O build validado vai para app\ (que não está rodando) e nada é parado.
$antigo = @(Get-CimInstance Win32_Process -Filter "Name='AribaSourcing.exe'" |
    Where-Object { $_.ExecutablePath -and -not $_.ExecutablePath.StartsWith($app, [StringComparison]::OrdinalIgnoreCase) })
if ($antigo.Count -gt 0 -or -not (Get-ScheduledTask -TaskName $Tarefa -ErrorAction SilentlyContinue)) {
    $rodando = @(Get-CimInstance Win32_Process -Filter "Name='AribaSourcing.exe'" |
        Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($app, [StringComparison]::OrdinalIgnoreCase) })
    if ($rodando.Count -gt 0) { throw "Tarefa '$Tarefa' não existe, mas há AribaSourcing rodando de $app. Nada foi trocado." }
    Copiar $novo $app -Preservando
    Remove-Item $novo -Recurse -Force -ErrorAction SilentlyContinue
    if ($antigo.Count -gt 0) { Write-Host "PREPARAÇÃO: a versão antiga ainda está rodando ($($antigo[0].ExecutablePath))." }
    else { Write-Host "PREPARAÇÃO: tarefa '$Tarefa' ainda não instalada (deploy\instalar-tarefa.ps1)." }
    Write-Host "   Build de $Commit testado e copiado para $app; nada foi parado nem iniciado."
    exit 0
}

Write-Host '2. Backup da versão atual...'
$backup = $null
if (Test-Path (Join-Path $app 'AribaSourcing.exe')) {
    $backup = Join-Path $backups ((Get-Date -Format 'yyyyMMdd-HHmmss') + '-antes-de-' + "$Commit".Substring(0, [Math]::Min(7, "$Commit".Length)))
    Copiar $app $backup
    Write-Host "   $backup"
    Get-ChildItem $backups -Directory | Sort-Object Name -Descending | Select-Object -Skip $BackupsMantidos |
        ForEach-Object { Remove-Item $_.FullName -Recurse -Force }
} else {
    Write-Host '   primeira instalação: não há versão anterior'
}

Write-Host '3. Parando, trocando os arquivos e iniciando...'
Parar
try {
    Copiar $novo $app -Preservando
    Start-ScheduledTask -TaskName $Tarefa
    $ok = Aguardar-Saude $Commit
    if ($ok -and $SimularFalha) {
        Write-Host '   TESTE (-SimularFalha): a versao nova respondeu, mas sera tratada como reprovada.'
        $ok = $false
    }
} catch {
    Write-Host "   erro na troca: $($_.Exception.Message)"
    $ok = $false
}

if ($ok) {
    Remove-Item $novo -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "SUCESSO: AribaSourcing no ar com o commit $Commit"
    exit 0
}

Write-Host "FALHA: o programa não respondeu em $UrlSaude com a versão nova em $EsperaSegundos s."
if ($backup) {
    Write-Host "4. Restaurando $backup ..."
    Parar
    Copiar $backup $app -Preservando
    Start-ScheduledTask -TaskName $Tarefa
    if (Aguardar-Saude $null) { Write-Host '   versão anterior restaurada e respondendo.' }
    else { Write-Host '   ATENÇÃO: a versão anterior também não respondeu. Verifique o servidor.' }
} else {
    Parar
    Write-Host '   não havia versão anterior para restaurar; o programa ficou parado.'
}
exit 1
