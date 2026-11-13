using CotacoesAriba;
using OfficeOpenXml;

class Program
{
    static async Task<int> Main()
    {
        Log.Iniciar();
        ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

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

        while (true)
        {
            // A prioridade vem da API; um novo comando vale a partir do ciclo seguinte
            var prioridade = controle.LerPrioridade();
            if (prioridade == null)
            {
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
                var estatisticas = await processador.ExecutarProcessamentoCompletoAsync();

                controle.UltimoCicloEm = DateTime.Now;
                controle.CotacoesUltimoCiclo = estatisticas.CotacoesRegistradas;
                Log.Info($"Ciclo {controle.Ciclo} concluído em {estatisticas.DuracaoTotal:hh\\:mm\\:ss} | " +
                         $"cotações novas registradas: {estatisticas.CotacoesRegistradas}");
            }
            catch (Exception ex)
            {
                Log.Erro($"Ciclo {controle.Ciclo} interrompido", ex);
                espera = EsperaAposErro;
            }
            finally
            {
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
