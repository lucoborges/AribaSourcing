# AribaSourcing

Automação em .NET 8 + Playwright que acompanha cotações no SAP Ariba Sourcing: faz login nas contas configuradas, localiza cotações novas, baixa os anexos, extrai os itens e registra tudo em uma planilha de controle.

## Como funciona

- Ao iniciar, abre uma API local e fica aguardando o comando do gateway com a prioridade das empresas (`ApiControle.cs`, `Program.cs`).
- Com a prioridade definida, roda em ciclos (5 minutos entre um e outro). Para cada conta das empresas prioritárias, abre o Ariba no Chrome, entra e processa as cotações novas (`GerenciadorLogin.cs`, `ProcessadorAutomatico.cs`). Nas empresas não prioritárias apenas confere as cotações e avisa no log quando alguma existe só nelas.
- Grava os resultados na planilha Excel de controle (`ExcelDatabaseManager.cs`) e salva o documento de cada cotação.
- Se o login falhar, busca a senha atual da conta na planilha de senhas e atualiza o `contas.json` (`PlanilhaSenhas.cs`).
- A única saída além disso é o log (`Log.cs`): `<caminho interno>`, uma linha por evento do fluxo.
- O Ariba não funciona em modo headless, então o navegador abre com janela; ela pode ficar fora da tela para rodar em segundo plano (`JanelaHelper.cs`).

## Início e prioridade pela API

O programa escuta em `http://localhost:6005/` (variável de ambiente `ARIBA_API_URL` para trocar) e só começa a processar depois do primeiro comando.

| Rota | Uso |
| --- | --- |
| `POST /api/ariba/iniciar` | Inicia o processamento ou troca a prioridade (vale a partir do próximo ciclo, que é adiantado). |
| `GET /api/ariba/status` | Situação atual: estado, prioridade, ciclo e resultado do último ciclo. |

O programa de origem não chama o AribaSourcing direto: envia para a entrada do gateway em `http://localhost:5001`, que repassa para a porta 6005 e devolve a resposta como veio. As rotas são as mesmas (`POST http://localhost:5001/api/ariba/iniciar`, `GET http://localhost:5001/api/ariba/status`):

```json
{ "codigoTarefa": "ARIBA-001", "dados": { "prioridade": ["UNIÃO", "ALIANÇA"] } }
```

A entrada geral do gateway também serve (`POST http://<gateway>:5000/api/gateway/tarefa`):

```json
{ "codigoTarefa": "ARIBA-001", "tipoTarefa": "ARIBA", "dados": { "prioridade": ["UNIÃO", "ALIANÇA"] } }
```

`prioridade` aceita os nomes (`ALIANÇA`, `VENTURA`, `UNIÃO`, com ou sem acento) ou os números `1`, `2`, `3`, em lista ou em texto (`"3 1"`). As empresas fora da lista ficam como não prioritárias; sem `prioridade`, as três são processadas na ordem padrão.

## Senhas

As senhas do portal mudam com frequência. Quando um login falha, o programa procura o login da conta na planilha `<caminho interno>` (linhas da AEGEA/ESTÁCIO/Ariba, colunas `LOGIN` e `SENHA`). Se a senha de lá for diferente e o login funcionar com ela, o `contas.json` em uso é atualizado. Uma senha da planilha recusada pelo portal não é tentada de novo até o programa reiniciar, para não bloquear a conta.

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
