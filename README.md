# AribaSourcing

Automação em .NET 8 + Playwright que acompanha cotações no SAP Ariba Sourcing: faz login nas contas configuradas, localiza cotações novas, baixa os anexos, extrai os itens e registra tudo em uma planilha de controle.

## Como funciona

- Percorre as contas configuradas em ciclos, com intervalo entre contas e entre ciclos (`ConfiguracoesSistema.cs`).
- Para cada conta, abre o Ariba no Chrome, entra e processa as cotações pendentes (`GerenciadorLogin.cs`, `ProcessadorAutomatico.cs`).
- Grava os resultados na planilha Excel de controle (`ExcelDatabaseManager.cs`) e avisa sobre novidades (`notificador.cs`).
- O Ariba não funciona em modo headless, então o navegador abre com janela; ela pode ficar fora da tela para rodar em segundo plano (`JanelaHelper.cs`).

## Requisitos

- Windows
- [.NET SDK 8](https://dotnet.microsoft.com/download) ou mais recente
- Google Chrome instalado (ou o Chromium do Playwright)

## Configuração

As credenciais **não ficam no código**. Crie um arquivo `contas.json` na raiz do projeto a partir do modelo:

```bash
cp contas.example.json contas.json
```

Preencha o email e a senha de cada conta. O `contas.json` está no `.gitignore` e é copiado para a pasta de saída no build.

O programa procura o arquivo nesta ordem:

1. caminho indicado na variável de ambiente `ARIBA_CONTAS_ARQUIVO`
2. `contas.json` na pasta do executável
3. `contas.json` na pasta atual

## Executar

```bash
dotnet build
```

```bash
dotnet run
```

Na primeira vez, instale o navegador do Playwright se o Chrome não estiver presente:

```bash
pwsh bin/Debug/net8.0/playwright.ps1 install chromium
```

## Tarefa agendada

`criar-tarefa.ps1` registra uma tarefa do Windows que inicia o programa junto com o sistema:

```powershell
.\criar-tarefa.ps1 -NomeTarefa "AribaSourcing" -CaminhoBat "C:\caminho\iniciar.bat"
```

## Segurança

Nunca faça commit de `contas.json` nem de senhas no código. Se uma credencial vazar, troque a senha no Ariba imediatamente.
