using CotacoesAriba;
using OfficeOpenXml;

class Program
{
    static async Task<int> Main(string[] args)
    {
        ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

        // Manutenção: mostra as contas que o programa lê da planilha de senhas (nunca as senhas) e sai
        if (args.Any(a => a.Equals("--listar-contas", StringComparison.OrdinalIgnoreCase)))
            return ListarContas();

        Log.Iniciar();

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

    /// <summary>--listar-contas: lista as contas lidas da planilha de senhas e quais têm a senha recusada. Não faz login.</summary>
    private static int ListarContas()
    {
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }
        try
        {
            Console.WriteLine($"Planilha de senhas: {PlanilhaSenhas.Caminho ?? Configuracao.Atual.Caminhos.PlanilhaSenhas + " (não encontrada)"}");
            Console.WriteLine();
            var (contas, avisos) = PlanilhaSenhas.CarregarContas();
            var agora = DateTime.Now;
            foreach (var conta in contas)
            {
                var recusada = ControleTentativasLogin.Atual.RecusadaAte(conta.Login, conta.Senha, agora);
                string situacao = recusada is DateTime ate ? $"senha recusada pelo portal; nova tentativa às {ate:dd/MM HH:mm}" : "ok";
                Console.WriteLine($"  {conta.Rotulo,-28} linha {conta.Linha,-4} {conta.Login,-40} {situacao}");
            }
            foreach (var aviso in avisos) Console.WriteLine($"  AVISO: {aviso}");

            var semConta = ControleExecucao.Empresas.Where(e => contas.All(c => c.Empresa != e)).ToList();
            if (semConta.Count > 0) Console.WriteLine($"  AVISO: nenhuma conta para {string.Join(", ", semConta)}");

            Console.WriteLine();
            Console.WriteLine($"{contas.Count} contas do Ariba.");
            return contas.Count > 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Não foi possível ler a planilha de senhas: {ex.Message}");
            return 1;
        }
    }
}
