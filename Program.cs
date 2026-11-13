using CotacoesAriba;
using OfficeOpenXml;

class Program
{
    private static readonly TimeSpan IntervaloEntreCiclos = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan EsperaAposErro = TimeSpan.FromSeconds(30);

    static async Task Main()
    {
        Log.Iniciar();
        ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

        var controle = new ControleExecucao();
        var api = new ApiControle(controle);
        try
        {
            api.Iniciar();
        }
        catch (Exception ex)
        {
            Log.Erro($"Não foi possível abrir a API de controle em {api.Url}", ex);
            return;
        }

        Log.Info($"Aguardando comando de início do gateway em {api.Url}api/ariba/iniciar");

        while (true)
        {
            // A prioridade vem da API; um novo comando vale a partir do ciclo seguinte
            var prioridade = controle.LerPrioridade();
            if (prioridade == null)
            {
                await controle.NovoComando;
                continue;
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
