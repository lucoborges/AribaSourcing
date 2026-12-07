# AribaSourcing

Automação em .NET 8 + Playwright que acompanha cotações no SAP Ariba Sourcing: faz login nas contas da planilha de senhas, localiza cotações novas, baixa os anexos, extrai os itens e registra tudo em uma planilha de controle.

## Como funciona

- Ao iniciar, abre uma API local e fica aguardando o comando do gateway com a prioridade das empresas (`ApiControle.cs`, `Program.cs`).
- Com a prioridade definida, roda em ciclos (5 minutos entre um e outro). Para cada conta das empresas prioritárias, abre o Ariba no Chrome, entra e processa as cotações novas (`GerenciadorLogin.cs`, `ProcessadorAutomatico.cs`). Nas empresas não prioritárias apenas confere as cotações e avisa no log quando alguma existe só nelas.
- Grava os resultados na planilha Excel de controle (`ExcelDatabaseManager.cs`) e salva o documento de cada cotação.
- As contas e senhas vêm da planilha de senhas da equipe, lida de novo a cada ciclo (`PlanilhaSenhas.cs`). Incluir uma conta ou trocar uma senha é só mexer na planilha: veja [Contas e senhas](#contas-e-senhas).
- A única saída além disso é o log (`Log.cs`): `aribasourcing.txt` na pasta de `Log:Pasta`, uma linha por evento do fluxo, com rotação por tamanho (`aribasourcing.1.txt` até `.5.txt`; pasta e limites em `Log` no `appsettings.json`). Senhas nunca são gravadas no log.
- O Ariba não funciona em modo headless, então o navegador abre com janela; ela pode ficar fora da tela para rodar em segundo plano (`JanelaHelper.cs`).

## Início e prioridade pela API

O programa escuta em `http://localhost:6005/` (`Api:Url` no `appsettings.json`) e só começa a processar depois do primeiro comando. Ao reiniciar (boot ou deploy) ele retoma sozinho a última prioridade recebida, guardada em `estado.json`.

| Rota | Uso |
| --- | --- |
| `POST /api/ariba/iniciar` | Inicia o processamento ou troca a prioridade (vale a partir do próximo ciclo, que é adiantado). |
| `POST /api/ariba/parar` | Interrompe o ciclo em andamento e volta a esperar um comando de início (o programa continua no ar). O gateway ainda não repassa esta rota: quem roda no mesmo servidor chama direto na porta 6005. |
| `GET /api/ariba/status` | Situação atual: estado, prioridade, ciclo e resultado do último ciclo. |
| `GET /health` | Rota de saúde, sem autenticação: `status`, `versao` (com o commit), `ambiente`, `estado`, `ciclo`. Usada pelo deploy. |

Com `Api:Chave` preenchida, as rotas `/api/ariba/*` exigem o cabeçalho `X-Api-Key` com o mesmo valor (resposta `401` sem ele). O gateway precisa enviar esse cabeçalho ao repassar a chamada.

O programa de origem não chama o AribaSourcing direto: envia para a entrada do gateway em `http://localhost:5001`, que repassa para a porta 6005 e devolve a resposta como veio. As rotas são as mesmas (`POST http://localhost:5001/api/ariba/iniciar`, `GET http://localhost:5001/api/ariba/status`):

```json
{ "codigoTarefa": "ARIBA-001", "dados": { "prioridade": ["UNIÃO", "ALIANÇA"] } }
```

A entrada geral do gateway também serve (`POST http://<gateway>:5000/api/gateway/tarefa`):

```json
{ "codigoTarefa": "ARIBA-001", "tipoTarefa": "ARIBA", "dados": { "prioridade": ["UNIÃO", "ALIANÇA"] } }
```

`prioridade` aceita os nomes (`ALIANÇA`, `VENTURA`, `UNIÃO`, com ou sem acento) ou os números `1`, `2`, `3`, em lista ou em texto (`"3 1"`). As empresas fora da lista ficam como não prioritárias; sem `prioridade`, as três são processadas na ordem padrão.

## Contas e senhas

As contas saem da planilha de senhas (`Caminhos:PlanilhaSenhas`), lida de novo no início de cada ciclo. Nada de credencial no código ou em arquivo local. Entram as linhas de qualquer aba que tenha as colunas `LOGIN` e `SENHA` e que tenham:

- `PORTAL` com "ARIBA";
- `CLIENTE` com "AEGEA" ou "ESTÁCIO" (com ou sem acento): é para esses clientes que o programa sabe navegar; os outros clientes do Ariba (EDP, Renova...) ficam de fora;
- `EMPRESA` igual a ALIANÇA, VENTURA ou UNIÃO (com ou sem acento).

Cada `LOGIN` é uma conta. Se ele aparece em mais de uma linha (uma por cliente), a conta processa todos esses clientes, AEGEA primeiro, e usa a senha da primeira linha. Então:

- **Trocar a senha**: mude na planilha. O ciclo seguinte já usa a senha nova.
- **Incluir uma conta**: uma linha nova com PORTAL `SAP ARIBA`, CLIENTE (por exemplo `ESTACIO VENTURA`), EMPRESA, LOGIN e SENHA.
- **Um cliente a mais numa conta**: outra linha com o mesmo LOGIN e o outro CLIENTE.

Para conferir o que o programa leu, sem fazer login e sem mostrar senhas:

```
AribaSourcing.exe --listar-contas
```

O comando mostra cada conta (empresa, clientes, linha da planilha e login), se a senha foi recusada pelo portal e os avisos da leitura (linha sem senha, EMPRESA desconhecida, mesmo login com senhas diferentes). Os mesmos avisos vão para o log a cada ciclo.

Para não bloquear a conta por excesso de tentativas: se o portal recusar a senha, o programa tenta as outras senhas do mesmo login nas linhas do Ariba. A senha da linha da conta, recusada, só é tentada de novo depois de 1 hora; a de outra linha, depois de 12 horas (`Login` no `appsettings.json`). Senha nova na planilha é tentada já no ciclo seguinte. Isso fica em `tentativas-login.json` e vale também depois de um reinício; das senhas só é gravado um hash.

## Requisitos

- Windows
- [.NET SDK 8](https://dotnet.microsoft.com/download)
- Google Chrome instalado (ou o Chromium do Playwright)

## Configuração

Endereços, portas, caminhos e tempos ficam no `appsettings.json` (seções `Api`, `Ariba`, `Caminhos`, `Ciclo`, `Login`, `Log`). Ordem de leitura, o último vence:

1. `appsettings.json` (versionado, valores padrão)
2. `appsettings.{Ambiente}.json` (o ambiente vem de `DOTNET_ENVIRONMENT`; sem ela vale `Production`)
3. `appsettings.local.json` (não versionado; o deploy não o sobrescreve)
4. variáveis de ambiente `ARIBA_<Seção>__<Campo>`, por exemplo `ARIBA_Api__Chave`

As credenciais **não ficam no código nem no `appsettings.json`**:

- Contas do Ariba: vêm da planilha de senhas (ver [Contas e senhas](#contas-e-senhas)).
- Chave da API, endereço do portal e caminhos internos (planilhas, documentos, log): ficam no
  `appsettings.local.json`, ao lado do executável. Modelo em `appsettings.local.example.json`.

## Rodar na máquina de desenvolvimento

```bash
dotnet run -- --janela-visivel
```

```bash
dotnet test tests/AribaSourcing.Tests
```

Sem `--janela-visivel` o navegador abre fora da tela. Na primeira vez, se não houver Chrome instalado: `pwsh bin/Debug/net8.0/playwright.ps1 install chromium`.

Os testes sobem a API em uma porta livre e chamam as rotas por HTTP (`/health`, `/api/ariba/status`, `/api/ariba/iniciar`, autenticação), além da rotação do log e da leitura da configuração. Não abrem navegador nem acessam o Ariba.

## Produção (servidor2)

Estrutura em `C:\Services\AribaSourcing` (mesmo padrão dos outros programas do servidor2):

| Pasta | Conteúdo |
| --- | --- |
| `app\` | Build de Release em uso, mais `appsettings.local.json`, `estado.json` e `tentativas-login.json` (preservados no deploy) |
| `backups\` | As 5 últimas versões, uma por deploy |
| `fonte\` | Cópia do repositório usada pelo deploy para compilar |

O programa sobe no boot pela tarefa agendada `AribaSourcing`, criada uma única vez com `deploy\instalar-tarefa.ps1` (PowerShell como Administrador no servidor). O Ariba não funciona em headless, então a conta da tarefa precisa conseguir abrir o Chrome com janela.

```powershell
Start-ScheduledTask -TaskName AribaSourcing
```

```powershell
Stop-ScheduledTask -TaskName AribaSourcing
```

```powershell
Invoke-RestMethod http://localhost:6005/health
```

## Deploy

Todo push na `master` (ou execução manual do workflow *Deploy AribaSourcing*) roda `.github/workflows/deploy.yml` no runner próprio do repositório, que chama `deploy\deploy.ps1`:

1. baixa o commit, roda os testes e publica em Release **com o programa ainda no ar**; se algo falhar aqui, a produção nem é tocada;
2. copia a versão atual para `backups\`;
3. para a tarefa, troca os arquivos de `app\` e inicia de novo;
4. espera `/health` responder com o commit novo (até 90 s); se não responder, restaura o backup, inicia a versão anterior e o workflow termina com erro.

Para testar a volta automática, rode o workflow manualmente marcando *simular_falha*: a versão nova sobe, é tratada como reprovada e a anterior é restaurada (o workflow termina com erro, como esperado).

Um deploy interrompe o ciclo em andamento; o programa retoma no início seguinte com a mesma prioridade. Para voltar manualmente a uma versão: pare a tarefa, copie a pasta desejada de `backups\` sobre `app\` e inicie a tarefa.

## Segurança

- Nunca faça commit de `appsettings.local.json` nem de senhas no código. Se uma credencial vazar, troque a senha no Ariba imediatamente.
- O runner de deploy é o servidor de produção: o workflow não roda em pull requests e o repositório deve ser privado (ou exigir aprovação para colaboradores externos).
- A API escuta só em `localhost`; quem chega de fora passa pelo gateway.
