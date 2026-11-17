using CotacoesAriba;
using OfficeOpenXml;

class Program
{
    static async Task<int> Main()
    {
        Log.Iniciar();
        ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

        // O Node.js do Playwright se recusa a abrir no Windows Server 2012 R2 (servidor2) sem esta variável
        // ("Node.js is only supported on Windows 10...") e o navegador nem chega a abrir. Antes o
        // gerenciador-maestro a definia ao iniciar o robô; a tarefa agendada não define, então fica aqui.
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NODE_SKIP_PLATFORM_CHECK")))
            Environment.SetEnvironmentVariable("NODE_SKIP_PLATFORM_CHECK", "1");

        var config = Configuracao.Atual;
        TimeSpan IntervaloEntreCiclos = TimeSpan.FromMinutes(config.Ciclo.IntervaloMinutos);
        TimeSpan EsperaAposErro = TimeSpan.FromSeconds(config.Ciclo.EsperaAposErroSegundos);
        Log.Info($"Versão {Configuracao.Versao} | ambiente {config.Ambiente}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Erro("Erro não tratado; o programa será encerrado", e.ExceptionObject as Exception);

        var controle = new ControleExecucao();
        var api = new ApiControle(controle);
        try
        {
            api.Iniciar();
        }
        catch (Exception ex)
        {
            Log.Erro($"Não foi possível abrir a API de controle em {api.Url}", ex);
            return 1; // código de erro: a tarefa agendada tenta de novo
        }

        Log.Info($"API de controle em {api.Url}api/ariba/iniciar" +
                 (api.ExigeChave ? " (com chave de API)" : " (sem chave de API configurada)"));

        // Depois de um reinício (boot do servidor ou deploy), retoma a última prioridade recebida
        // em vez de ficar parado esperando um novo comando.
        string arquivoEstado = Path.Combine(AppContext.BaseDirectory, "estado.json");
        if (config.Ciclo.RetomarUltimaPrioridade)
        {
            try
            {
                if (File.Exists(arquivoEstado))
                {
                    var salvo = System.Text.Json.JsonSerializer.Deserialize<List<string>>(File.ReadAllText(arquivoEstado));
                    var validas = salvo?.Where(ControleExecucao.Empresas.Contains).Distinct().ToList();
                    if (validas?.Count > 0)
                    {
                        controle.DefinirPrioridade(validas, null);
                        Log.Info($"Retomando a última prioridade recebida: {string.Join(" > ", validas)}");
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Aviso($"Não foi possível ler {arquivoEstado}: {ex.Message}");
            }
        }
        if (controle.Prioridade == null) Log.Info("Aguardando comando de início do gateway");
        List<string> ultimaSalva = controle.Prioridade;

        // O comando de parada fecha o navegador do ciclo em andamento, o que o interrompe na hora
        ProcessadorAutomatico emExecucao = null;
        controle.Parado += () =>
        {
            var atual = emExecucao;
            if (atual != null) _ = Task.Run(async () => { try { await atual.Fechar(); } catch { } });
        };

        while (true)
        {
            // A prioridade vem da API; um novo comando vale a partir do ciclo seguinte
            var prioridade = controle.LerPrioridade();
            if (prioridade == null)
            {
                // Parado (ou ainda sem comando): não retoma sozinho no próximo reinício
                controle.Estado = "AGUARDANDO_COMANDO";
                if (ultimaSalva != null)
                {
                    try { File.Delete(arquivoEstado); } catch { }
                    ultimaSalva = null;
                }
                await controle.NovoComando;
                continue;
            }

            if (ultimaSalva == null || !ultimaSalva.SequenceEqual(prioridade))
            {
                try
                {
                    File.WriteAllText(arquivoEstado, System.Text.Json.JsonSerializer.Serialize(prioridade));
                    ultimaSalva = prioridade;
                }
                catch (Exception ex)
                {
                    Log.Aviso($"Não foi possível gravar {arquivoEstado}: {ex.Message}");
                }
            }

            controle.Ciclo++;
            controle.Estado = "PROCESSANDO";
            Log.Info($"Ciclo {controle.Ciclo} iniciado | prioridade: {string.Join(" > ", prioridade)}");

            TimeSpan espera = IntervaloEntreCiclos;
            ProcessadorAutomatico processador = null;
            try
            {
                processador = new ProcessadorAutomatico(prioridade);
                emExecucao = processador;
                var execucao = processador.ExecutarProcessamentoCompletoAsync();
                var limite = TimeSpan.FromMinutes(config.Ciclo.TempoMaximoMinutos);
                if (await Task.WhenAny(execucao, Task.Delay(limite)) != execucao)
                {
                    // Chrome travado: fechar o navegador faz as chamadas pendentes falharem e o ciclo terminar
                    Log.Erro($"Ciclo {controle.Ciclo} passou de {limite.TotalMinutes:0} min; fechando o navegador");
                    try { await processador.Fechar(); } catch { }
                    try { await execucao.WaitAsync(TimeSpan.FromMinutes(2)); } catch { }
                    throw new TimeoutException($"ciclo encerrado depois de {limite.TotalMinutes:0} min");
                }
                var estatisticas = await execucao;

                controle.UltimoCicloEm = DateTime.Now;
                controle.CotacoesUltimoCiclo = estatisticas.CotacoesRegistradas;
                Log.Info($"Ciclo {controle.Ciclo} concluído em {estatisticas.DuracaoTotal:hh\\:mm\\:ss} | " +
                         $"cotações novas registradas: {estatisticas.CotacoesRegistradas}");
            }
            catch (Exception ex)
            {
                if (controle.Prioridade == null)
                    Log.Info($"Ciclo {controle.Ciclo} interrompido pelo comando de parada");
                else
                    Log.Erro($"Ciclo {controle.Ciclo} interrompido", ex);
                espera = EsperaAposErro;
            }
            finally
            {
                emExecucao = null;
                if (processador != null)
                {
                    try { await processador.Fechar(); } catch { }
                }
            }

            controle.Estado = "AGUARDANDO_PROXIMO_CICLO";
            Log.Info($"Próximo ciclo às {DateTime.Now.Add(espera):HH:mm:ss}");

            // Um novo comando da API adianta o próximo ciclo
            await Task.WhenAny(Task.Delay(espera), controle.NovoComando);
        }
    }
}
