# Patch do gerenciador-maestro: Ariba pela API

`ariba-pela-api.patch` é para o repositório `allan-max/gerenciador-maestro` (gerado sobre o commit `56ca14c`). Ele troca a forma de ligar e desligar o robô SAP Ariba:

| | Antes | Depois |
| --- | --- | --- |
| Ligar | mata o `AribaSourcing.exe`, abre `dotnet run --no-build` na pasta do Desktop e digita a prioridade por SendKeys | `POST http://localhost:5001/api/ariba/iniciar` (gateway) com as prioridades; se o robô não estiver no ar, inicia a tarefa agendada `AribaSourcing` |
| Desligar | mata o processo | `POST http://localhost:6005/api/ariba/parar`: o ciclo é interrompido e o programa continua no ar |
| Botão ligado/desligado | existe processo `AribaSourcing.exe` | `GET http://localhost:6005/health` com `estado` diferente de `AGUARDANDO_COMANDO` |

Arquivos: `gerenciador.py` (bloco `portal == 'ariba'`, `ariba_esta_rodando`, um `import`), `ariba_api.py` (novo) e `teste/test_ariba_api.py` (novo).

## Aplicar

Na pasta do gerenciador-maestro:

```bash
git apply --check ariba-pela-api.patch
```

```bash
git apply ariba-pela-api.patch
```

```bash
python -m unittest teste.test_ariba_api
```

## Ordem da troca

O patch só funciona com a versão nova do AribaSourcing (a que tem API). Aplicar antes disso deixa o botão do Ariba sem efeito; aplicar depois, com o gerenciador antigo, faz ele matar a versão nova. Por isso as duas trocas vão juntas:

1. desligar o Ariba pelo portal (encerra a versão antiga);
2. registrar e iniciar a tarefa agendada `AribaSourcing` (versão nova em `C:\Apps\AribaSourcing\app`, com o `contas.json`);
3. aplicar o patch e reiniciar o gerenciador;
4. ligar o Ariba pelo portal e conferir o log.

## Configuração opcional

- `CONFIG.json`: `ariba_gateway_url` (padrão `http://localhost:5001`), `ariba_servico_url` (padrão `http://localhost:6005`), `ariba_tarefa` (padrão `AribaSourcing`).
- `.env`: `ARIBA_API_KEY`, só quando o AribaSourcing estiver com chave de API.

## Limites conhecidos

- A chave `caminho_ariba` do `CONFIG.json` deixa de ser usada.
- Enquanto o gerenciador acompanha o `aribasourcing.txt`, o arquivo fica aberto e a rotação do log do AribaSourcing não acontece; ela ocorre quando o acompanhamento para (Ariba desligado ou gerenciador reiniciado).
- Testado só com um servidor HTTP falso e pela compilação do `gerenciador.py`; não foi executado no portal.
