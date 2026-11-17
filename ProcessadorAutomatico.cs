// ProcessadorAutomatico.cs
using Microsoft.Playwright;
using System.Text.RegularExpressions;

namespace CotacoesAriba
{
    /// <summary>
    /// Um ciclo de processamento: percorre as empresas prioritárias na ordem recebida, registra as cotações
    /// novas e, nas empresas não prioritárias, apenas confere se há cotações que só existem nelas.
    /// </summary>
    public class ProcessadorAutomatico
    {
        private const string SeletorLinhasAbertas = "tr:has-text('Status: Aberto')";
        private const string SeletorLinhasCotacao = "tr:has(a[href*='webjumper']), tr:has-text('6000'), tr[class*='tableRow']";
        private const string SeletorRevisarDetalhes = "#_c8_tuc";
        private const string SeletorConfirmarLotes = "#_9ckd4d.w-btn w-btn-primary aw7_w-btn-primary, button:has-text('Confirmar lotes/itens de linha selecionados')";

        private static readonly Regex RegexNumeroCotacao = new(@"6000\d{6}");

        private readonly GerenciadorLogin _gerenciador;
        private readonly List<string> _empresasPrioritarias;
        private readonly Dictionary<string, List<string>> _cotacoesEncontradasPorEmpresa = new();

        // Cotações já tentadas neste ciclo (conta|cliente|número): se o registro falhar, a cotação não é
        // reaberta sem parar dentro do mesmo ciclo; fica para o próximo
        private readonly HashSet<string> _tentadasNesteCiclo = new();

        private int _totalCotacoesProcessadas = 0;
        private string _empresaAtual = "AEGEA";

        public class Estatisticas
        {
            public int CotacoesRegistradas { get; set; }
            public DateTime InicioProcessamento { get; set; }
            public DateTime FimProcessamento { get; set; }
            public TimeSpan DuracaoTotal => FimProcessamento - InicioProcessamento;
        }

        public ProcessadorAutomatico(List<string> empresasPrioritarias)
        {
            _gerenciador = new GerenciadorLogin();
            _empresasPrioritarias = empresasPrioritarias ?? ControleExecucao.Empresas.ToList();

            foreach (var empresa in _empresasPrioritarias)
            {
                _cotacoesEncontradasPorEmpresa[empresa] = new List<string>();
            }
        }

        public async Task<Estatisticas> ExecutarProcessamentoCompletoAsync()
        {
            var estatisticas = new Estatisticas { InicioProcessamento = DateTime.Now };
            var empresasNaoPrioritarias = ControleExecucao.Empresas.Except(_empresasPrioritarias).ToList();

            // 1. Empresas prioritárias, na ordem definida
            foreach (var empresa in _empresasPrioritarias)
            {
                var contasDaEmpresa = ObterContasDaEmpresa(empresa);

                foreach (var conta in contasDaEmpresa)
                {
                    await ProcessarContaComPrioridadeAsync(conta, empresa);

                    if (conta != contasDaEmpresa.Last())
                        await Task.Delay(10000);
                }
            }

            // 2. Só depois: conferência das empresas não prioritárias
            if (empresasNaoPrioritarias.Count > 0)
                await VerificarEmpresasNaoPrioritariasAsync(empresasNaoPrioritarias);

            estatisticas.CotacoesRegistradas = _totalCotacoesProcessadas;
            estatisticas.FimProcessamento = DateTime.Now;
            return estatisticas;
        }

        private static List<string> ObterContasDaEmpresa(string empresa) => empresa switch
        {
            "ALIANÇA" => new List<string> { "1", "2" },  // ALIANÇA ESTÁCIO e ALIANÇA AEGEA
            "VENTURA" => new List<string> { "3" },       // VENTURA AEGEA/ESTÁCIO
            "UNIÃO" => new List<string> { "4" },         // UNIÃO AEGEA/ESTÁCIO
            _ => new List<string>()
        };

        // ------------------------------------------------------------------ empresas prioritárias

        private async Task ProcessarContaComPrioridadeAsync(string chaveConta, string empresa)
        {
            IPage pagina = null;
            try
            {
                pagina = await _gerenciador.RealizarLoginAsync(chaveConta);
                if (pagina == null) return;

                switch (chaveConta)
                {
                    case "1": // ALIANÇA ESTÁCIO - apenas Estácio
                        if (await NavegarParaEstacioAsync(pagina))
                            await ProcessarClienteAsync(pagina, chaveConta, "ESTÁCIO", empresa);
                        break;

                    case "2": // ALIANÇA AEGEA - apenas AEGEA
                        await Task.Delay(5000);
                        await ProcessarClienteAsync(pagina, chaveConta, "AEGEA", empresa);
                        break;

                    case "3": // VENTURA - AEGEA e depois Estácio
                        await Task.Delay(5000);
                        await ProcessarClienteAsync(pagina, chaveConta, "AEGEA", empresa);

                        if (await NavegarParaEstacioAsync(pagina))
                        {
                            await Task.Delay(10000);
                            await ProcessarClienteAsync(pagina, chaveConta, "ESTÁCIO", empresa);
                        }
                        break;

                    case "4": // UNIÃO - AEGEA e depois Estácio
                        // Sem a AEGEA aberta, não processa: a página seria de outro cliente
                        if (await _gerenciador.NavegarParaAegeaAsync(pagina))
                        {
                            await Task.Delay(15000);
                            await ProcessarClienteAsync(pagina, chaveConta, "AEGEA", empresa);
                        }

                        if (await NavegarParaEstacioAsync(pagina))
                        {
                            await Task.Delay(5000);
                            await ProcessarClienteAsync(pagina, chaveConta, "ESTÁCIO", empresa);
                        }
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Erro($"Conta {chaveConta} ({empresa}): processamento interrompido", ex);
            }
            finally
            {
                if (pagina != null)
                {
                    try { await pagina.CloseAsync(); } catch { }
                }
            }
        }

        /// <summary>Processa as cotações de um cliente (AEGEA ou ESTÁCIO) na conta aberta e resume o resultado no log.</summary>
        private async Task ProcessarClienteAsync(IPage pagina, string chaveConta, string cliente, string empresa)
        {
            _empresaAtual = cliente;

            int encontradasAntes = _cotacoesEncontradasPorEmpresa[empresa].Distinct().Count();
            int registradasAntes = _totalCotacoesProcessadas;

            await ProcessarCotacoesDaContaPrioritariaAsync(pagina, chaveConta, cliente, empresa);

            int abertas = _cotacoesEncontradasPorEmpresa[empresa].Distinct().Count() - encontradasAntes;
            int novas = _totalCotacoesProcessadas - registradasAntes;
            Log.Info($"{empresa}/{cliente} (conta {chaveConta}): {abertas} cotações abertas | {novas} novas registradas");
        }

        /// <summary>
        /// Diagnóstico de quando a lista não carrega: endereço (sem a query, que pode ter sessão), título e
        /// quadros da página, mais uma captura de tela na pasta local "diagnostico" (só as 20 mais recentes;
        /// fica no servidor, não na pasta pública do log).
        /// </summary>
        private static async Task<string> DescreverPaginaAsync(IPage pagina, string rotulo)
        {
            var partes = new List<string>();
            try
            {
                var uri = new Uri(pagina.Url);
                partes.Add($"página {uri.Host}{uri.AbsolutePath}");
                partes.Add($"título \"{await pagina.TitleAsync()}\"");
                var quadros = pagina.Frames.Skip(1)
                    .Select(f => string.IsNullOrEmpty(f.Name) ? "(sem nome)" : f.Name).ToList();
                partes.Add(quadros.Count == 0 ? "nenhum iframe" : $"iframes: {string.Join(", ", quadros)}");
            }
            catch (Exception ex)
            {
                partes.Add($"página não pôde ser lida: {ex.Message.Split('\n')[0].Trim()}");
            }

            try
            {
                string pasta = Path.Combine(AppContext.BaseDirectory, "diagnostico");
                Directory.CreateDirectory(pasta);
                string arquivo = Path.Combine(pasta, $"{DateTime.Now:yyyyMMdd-HHmmss}-{rotulo}.png");
                await pagina.ScreenshotAsync(new PageScreenshotOptions { Path = arquivo, FullPage = true, Timeout = 15000 });
                foreach (var antigo in new DirectoryInfo(pasta).GetFiles("*.png")
                             .OrderByDescending(f => f.CreationTimeUtc).Skip(20))
                {
                    try { antigo.Delete(); } catch { }
                }
                partes.Add($"captura {Path.GetFileName(arquivo)}");
            }
            catch (Exception ex)
            {
                partes.Add($"sem captura: {ex.Message.Split('\n')[0].Trim()}");
            }
            return string.Join(" | ", partes);
        }

        private async Task<int> ProcessarCotacoesDaContaPrioritariaAsync(IPage pagina, string contaChave, string cliente, string empresa)
        {
            int cotacoesProcessadas = 0;
            var cotacoesEncontradas = new List<string>();

            try
            {
                var frameSupplier = await _gerenciador.ObterFrameSupplierSeguroAsync(pagina);
                if (frameSupplier == null)
                {
                    Log.Aviso($"{empresa}/{cliente} (conta {contaChave}): lista de cotações não carregou | " +
                              await DescreverPaginaAsync(pagina, $"{cliente}-conta{contaChave}"));
                    return 0;
                }

                await frameSupplier.WaitForLoadStateAsync(LoadState.NetworkIdle);
                await Task.Delay(4000);

                // Cada linha "Status: Aberto" é um grupo que precisa ser expandido para mostrar as cotações
                var linhasStatusAberto = frameSupplier.Locator(SeletorLinhasAbertas);
                var totalLinhasAbertas = await linhasStatusAberto.CountAsync();

                if (totalLinhasAbertas == 0)
                    return 0;

                var cotacoesProcessadasNestaExecucao = new List<string>();

                for (int indiceLinha = 0; indiceLinha < totalLinhasAbertas; indiceLinha++)
                {
                    try
                    {
                        var linhaAtual = linhasStatusAberto.Nth(indiceLinha);

                        if (!await ExpandirToggleEspecificoAsync(linhaAtual)) continue;

                        await Task.Delay(3000);

                        cotacoesProcessadas += await AnalisarCotacoesExpandidasAsync(
                            frameSupplier, cotacoesProcessadasNestaExecucao, cotacoesEncontradas, contaChave, empresa);

                        // Atualizar referências (a página pode ter sido recarregada)
                        frameSupplier = await _gerenciador.ObterFrameSupplierSeguroAsync(pagina) ?? frameSupplier;
                        await Task.Delay(2000);
                        linhasStatusAberto = frameSupplier.Locator(SeletorLinhasAbertas);
                        totalLinhasAbertas = await linhasStatusAberto.CountAsync();
                        await Task.Delay(2000);
                    }
                    catch
                    {
                        continue;
                    }
                }

                _cotacoesEncontradasPorEmpresa[empresa].AddRange(cotacoesEncontradas.Distinct());
            }
            catch (Exception ex)
            {
                Log.Erro($"{empresa}/{cliente} (conta {contaChave}): erro ao percorrer as cotações", ex);
            }

            return cotacoesProcessadas;
        }

        private async Task<int> AnalisarCotacoesExpandidasAsync(
            IFrame frame, List<string> cotacoesProcessadas, List<string> cotacoesEncontradas,
            string contaChave, string empresa)
        {
            int cotacoesProcessadasNestaExpansao = 0;
            string cliente = _empresaAtual;

            try
            {
                IPage pagina = frame.Page;
                var locatorCandidatos = frame.Locator(SeletorLinhasCotacao);
                var totalCandidatos = await locatorCandidatos.CountAsync();

                for (int i = 0; i < totalCandidatos; i++)
                {
                    try
                    {
                        var linha = locatorCandidatos.Nth(i);
                        var textoLinha = (await linha.TextContentAsync() ?? "").Trim();
                        var match = RegexNumeroCotacao.Match(textoLinha);

                        if (!match.Success) continue;

                        string numeroCotacao = match.Value;
                        cotacoesEncontradas.Add(numeroCotacao);

                        if (cotacoesProcessadas.Contains(numeroCotacao)) continue;

                        // Já está na planilha de controle, ou a planilha não pôde ser lida: fica para o próximo
                        // ciclo, para não reabrir a cotação nem gravá-la em duplicidade
                        if (_gerenciador.VerificarSeCotacaoJaFoiProcessada(numeroCotacao) != false)
                        {
                            cotacoesProcessadas.Add(numeroCotacao);
                            continue;
                        }

                        if (_tentadasNesteCiclo.Contains($"{contaChave}|{cliente}|{numeroCotacao}")) continue;

                        // Cotação nova: abrir
                        if (!await ClicarLinkCotacaoAsync(linha)) continue;
                        _tentadasNesteCiclo.Add($"{contaChave}|{cliente}|{numeroCotacao}");

                        await Task.Delay(5000);

                        if (cliente == "ESTÁCIO")
                        {
                            // Na Estácio os itens só aparecem depois de aceitos os pré-requisitos do evento
                            var itensVisiveis = await ExtrairItensSimplesAsync(frame.Page);
                            if (itensVisiveis.Count >= 1)
                            {
                                var revisarDetalhes = await pagina.QuerySelectorAsync(SeletorRevisarDetalhes);
                                if (revisarDetalhes != null)
                                    await revisarDetalhes.ClickAsync();
                            }
                            else
                            {
                                await RevisarPreRequisitosEstacioAsync(pagina);
                            }
                        }

                        if (await ExtrairERegistrarCotacaoAsync(frame.Page, numeroCotacao, contaChave, cliente))
                        {
                            cotacoesProcessadas.Add(numeroCotacao);
                            cotacoesProcessadasNestaExpansao++;
                            _totalCotacoesProcessadas++;
                        }

                        // Voltar para a lista de cotações
                        await pagina.GotoAsync(GerenciadorLogin.UrlAriba, new PageGotoOptions
                        {
                            WaitUntil = WaitUntilState.DOMContentLoaded,
                            Timeout = 60000
                        });
                        await Task.Delay(10000);
                        frame = await _gerenciador.ObterFrameSupplierSeguroAsync(frame.Page) ?? frame;
                        locatorCandidatos = frame.Locator(SeletorLinhasCotacao);
                        totalCandidatos = await locatorCandidatos.CountAsync();

                        // A lista volta recolhida: percorrer de novo para pegar as demais cotações
                        await Task.Delay(4000);
                        await ProcessarCotacoesDaContaPrioritariaAsync(pagina, contaChave, cliente, empresa);
                    }
                    catch
                    {
                        continue;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Erro($"{empresa}/{cliente} (conta {contaChave}): erro ao analisar as cotações", ex);
            }

            return cotacoesProcessadasNestaExpansao;
        }

        /// <summary>
        /// Estácio: aceita os pré-requisitos do evento (termo de contratação), confirma os lotes e abre
        /// os detalhes, deixando a página pronta para a extração dos dados.
        /// </summary>
        private async Task RevisarPreRequisitosEstacioAsync(IPage pagina)
        {
            var seletores = new[]
            {
                "button[title=\"Revisar os termos dos pré-requisitos e aceitá-los ou recusá-los\"]",
                "button:has-text('Revisar pré-requisitos')",
                "button.w-btn w-btn-primary aw7_w-btn-primary",
                "button[id='_gz7tac']",
                "button.w-btn:has-text('Revisar')"
            };

            ILocator botaoRevisar = null;
            foreach (var seletor in seletores)
            {
                try
                {
                    var candidato = pagina.Locator(seletor);
                    if (await candidato.CountAsync() > 0)
                    {
                        botaoRevisar = candidato;
                        break;
                    }
                }
                catch { }
            }

            if (botaoRevisar == null) return;

            try
            {
                await botaoRevisar.First.ClickAsync(new LocatorClickOptions { Force = true, Timeout = 10000 });
            }
            catch
            {
                return;
            }

            try
            {
                await Task.Delay(15000);

                // Termo de contratação: abrir a lista e escolher "Sim"
                var seletorAceitar = await pagina.QuerySelectorAsync(".w-dropdown-pic-ct");
                if (seletorAceitar != null)
                {
                    try { await seletorAceitar.ClickAsync(); } catch { }
                }

                var seletorSim = await pagina.QuerySelectorAsync("#_4o05gd0");
                if (seletorSim != null)
                    await seletorSim.ClickAsync();

                // Botão OK (ou "concluído")
                bool okApertado = false;
                var botaoOK = await pagina.QuerySelectorAsync("#_ali5ud");
                if (botaoOK != null)
                {
                    await botaoOK.ClickAsync();
                    okApertado = true;
                }
                else
                {
                    var botaoConcluido = await pagina.QuerySelectorAsync("_bywhoc");
                    if (botaoConcluido != null)
                    {
                        await botaoConcluido.ClickAsync();
                        okApertado = true;
                    }
                }

                if (!okApertado) return;

                // Modal de confirmação
                try
                {
                    var modal = await pagina.WaitForSelectorAsync("#_dbej6c.panel.w-dlg-panel-active",
                        new PageWaitForSelectorOptions { Timeout = 20000 });

                    if (modal != null)
                    {
                        await Task.Delay(3000);

                        var botaoOkModal = pagina.Locator("#_kfai0c.w-btn.aw7_w-btn");
                        if (await botaoOkModal.CountAsync() > 0)
                        {
                            await botaoOkModal.First.ClickAsync(new LocatorClickOptions { Force = true, Timeout = 10000 });
                            await Task.Delay(5000);
                        }
                        else
                        {
                            var botaoAlternativo = await modal.QuerySelectorAsync("button:has-text('OK')");
                            if (botaoAlternativo != null)
                                await botaoAlternativo.ClickAsync();
                        }
                    }
                }
                catch
                {
                    var botaoDireto = await pagina.QuerySelectorAsync("#_kfai0c");
                    if (botaoDireto != null)
                        await botaoDireto.ClickAsync();
                }

                // Selecionar todos os lotes e confirmar
                await Task.Delay(15000);
                var selecionarTodos = pagina.Locator("#_v3xacd.w-chk-native");
                if (await selecionarTodos.CountAsync() > 0)
                    await selecionarTodos.First.ClickAsync(new LocatorClickOptions { Force = true, Timeout = 30000 });

                await Task.Delay(8000);

                var botaoConfirmarLotes = pagina.Locator(SeletorConfirmarLotes);
                if (await botaoConfirmarLotes.CountAsync() > 0)
                {
                    await botaoConfirmarLotes.First.ClickAsync(new LocatorClickOptions { Force = true, Timeout = 30000 });

                    // Se o botão continua na tela, o clique não pegou: tentar de novo
                    var botaoAindaVisivel = await pagina.QuerySelectorAsync(SeletorConfirmarLotes);
                    if (botaoAindaVisivel != null)
                    {
                        await Task.Delay(10000);
                        await botaoAindaVisivel.ClickAsync();
                    }
                }

                // Abrir os detalhes do evento
                await Task.Delay(15000);
                var revisarDetalhes = await pagina.QuerySelectorAsync(SeletorRevisarDetalhes);
                await Task.Delay(15000);
                if (revisarDetalhes != null)
                {
                    await Task.Delay(10000);
                    await revisarDetalhes.ClickAsync();
                }
            }
            catch
            {
                // Mesmo com erro no meio do caminho, tentar abrir os detalhes do evento
                var revisarDetalhes = await pagina.QuerySelectorAsync(SeletorRevisarDetalhes);
                if (revisarDetalhes != null)
                {
                    try { await revisarDetalhes.ClickAsync(); } catch { }
                }
            }
        }

        // ------------------------------------------------------------------ empresas não prioritárias

        /// <summary>
        /// Só coleta os números das cotações das empresas não prioritárias e avisa no log quando alguma
        /// cotação existe apenas nelas. Para processá-las, envie uma nova prioridade pela API incluindo a empresa.
        /// </summary>
        private async Task VerificarEmpresasNaoPrioritariasAsync(List<string> empresasNaoPrioritarias)
        {
            foreach (var empresa in empresasNaoPrioritarias)
            {
                var contasDaEmpresa = ObterContasDaEmpresa(empresa);
                var cotacoesDaEmpresa = new List<string>();

                foreach (var conta in contasDaEmpresa)
                {
                    cotacoesDaEmpresa.AddRange(await VerificarCotacoesCompletoAsync(conta, empresa));

                    if (conta != contasDaEmpresa.Last())
                        await Task.Delay(5000);
                }

                cotacoesDaEmpresa = cotacoesDaEmpresa.Distinct().ToList();

                var cotacoesUnicas = cotacoesDaEmpresa
                    .Where(cotacao => !_empresasPrioritarias.Any(prioritaria =>
                        _cotacoesEncontradasPorEmpresa.TryGetValue(prioritaria, out var lista) && lista.Contains(cotacao)))
                    .ToList();

                Log.Info($"{empresa} (não prioritária): {cotacoesDaEmpresa.Count} cotações abertas");

                if (cotacoesUnicas.Count > 0)
                {
                    Log.Aviso($"{empresa} (não prioritária): {cotacoesUnicas.Count} cotações existem só nesta empresa " +
                              $"e não foram processadas: {string.Join(", ", cotacoesUnicas)}");
                }

                if (empresa != empresasNaoPrioritarias.Last())
                    await Task.Delay(5000);
            }
        }

        private async Task<List<string>> VerificarCotacoesCompletoAsync(string chaveConta, string empresa)
        {
            var cotacoesEncontradas = new List<string>();
            IPage pagina = null;

            try
            {
                pagina = await _gerenciador.RealizarLoginAsync(chaveConta);
                if (pagina == null) return cotacoesEncontradas;

                switch (chaveConta)
                {
                    case "1": // ALIANÇA ESTÁCIO - apenas Estácio
                        await NavegarParaEstacioAsync(pagina);
                        await Task.Delay(5000);
                        cotacoesEncontradas.AddRange(await BuscarCotacoesNaPaginaAsync(pagina));
                        break;

                    case "2": // ALIANÇA AEGEA - apenas AEGEA
                        if (await _gerenciador.NavegarParaAegeaAsync(pagina))
                        {
                            await Task.Delay(5000);
                            cotacoesEncontradas.AddRange(await BuscarCotacoesNaPaginaAsync(pagina));
                        }
                        break;

                    case "3": // VENTURA - AEGEA e depois Estácio
                        await Task.Delay(5000);
                        cotacoesEncontradas.AddRange(await BuscarCotacoesNaPaginaAsync(pagina));

                        if (await NavegarParaEstacioAsync(pagina))
                        {
                            await Task.Delay(5000);
                            cotacoesEncontradas.AddRange(await BuscarCotacoesNaPaginaAsync(pagina));
                        }
                        break;

                    case "4": // UNIÃO - AEGEA e depois Estácio
                        if (await _gerenciador.NavegarParaAegeaAsync(pagina))
                        {
                            await Task.Delay(5000);
                            cotacoesEncontradas.AddRange(await BuscarCotacoesNaPaginaAsync(pagina));
                        }

                        if (await NavegarParaEstacioAsync(pagina))
                        {
                            await Task.Delay(5000);
                            cotacoesEncontradas.AddRange(await BuscarCotacoesNaPaginaAsync(pagina));
                        }
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Erro($"Conta {chaveConta} ({empresa}): erro na conferência das cotações", ex);
            }
            finally
            {
                if (pagina != null)
                {
                    try { await pagina.CloseAsync(); } catch { }
                }
            }

            return cotacoesEncontradas.Distinct().ToList();
        }

        private async Task<List<string>> BuscarCotacoesNaPaginaAsync(IPage pagina)
        {
            var cotacoes = new List<string>();

            try
            {
                var frameSupplier = await _gerenciador.ObterFrameSupplierSeguroAsync(pagina);
                if (frameSupplier == null) return cotacoes;

                await frameSupplier.WaitForLoadStateAsync(LoadState.NetworkIdle);
                await Task.Delay(3000);

                var linhasStatusAberto = frameSupplier.Locator(SeletorLinhasAbertas);
                var totalLinhasAbertas = await linhasStatusAberto.CountAsync();

                for (int indiceLinha = 0; indiceLinha < totalLinhasAbertas; indiceLinha++)
                {
                    try
                    {
                        var linhaAtual = linhasStatusAberto.Nth(indiceLinha);

                        if (await ExpandirToggleEspecificoAsync(linhaAtual))
                        {
                            await Task.Delay(2000);
                            cotacoes.AddRange(await BuscarCotacoesNaAreaExpandidaAsync(frameSupplier));
                            await Task.Delay(1000);
                        }
                        else
                        {
                            // Mesmo sem expandir, aproveitar os números que estiverem na própria linha
                            var textoLinha = await linhaAtual.TextContentAsync() ?? "";
                            foreach (Match match in RegexNumeroCotacao.Matches(textoLinha))
                                cotacoes.Add(match.Value);
                        }
                    }
                    catch
                    {
                        continue;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Erro("Erro ao buscar as cotações na página", ex);
            }

            return cotacoes.Distinct().ToList();
        }

        private static async Task<List<string>> BuscarCotacoesNaAreaExpandidaAsync(IFrame frame)
        {
            var cotacoes = new List<string>();

            try
            {
                var locatorCandidatos = frame.Locator(SeletorLinhasCotacao);
                var totalCandidatos = await locatorCandidatos.CountAsync();

                for (int i = 0; i < totalCandidatos; i++)
                {
                    try
                    {
                        var textoLinha = (await locatorCandidatos.Nth(i).TextContentAsync() ?? "").Trim();
                        var match = RegexNumeroCotacao.Match(textoLinha);

                        if (match.Success && !cotacoes.Contains(match.Value))
                            cotacoes.Add(match.Value);
                    }
                    catch
                    {
                        continue;
                    }
                }
            }
            catch { }

            return cotacoes;
        }

        // ------------------------------------------------------------------ navegação

        private async Task<bool> NavegarParaEstacioAsync(IPage pagina)
        {
            try
            {
                // Abrir o menu "MAIS"
                var seletoresMais = new[]
                {
                    "button:has-text('MAIS')",
                    "a:has-text('MAIS')",
                    "[class*='mais']",
                    "[class*='more']",
                    "[id*='menu']",
                    "[class*='menu']",
                    "[role='menu']",
                    "[aria-label*='menu']"
                };

                bool botaoMaisClicado = false;

                foreach (var seletor in seletoresMais)
                {
                    try
                    {
                        var botaoMais = pagina.Locator(seletor);
                        if (await botaoMais.CountAsync() > 0)
                        {
                            await botaoMais.First.ClickAsync();
                            await Task.Delay(5000);
                            botaoMaisClicado = true;
                            break;
                        }
                    }
                    catch
                    {
                        continue;
                    }
                }

                if (!botaoMaisClicado)
                {
                    // Alternativa: qualquer botão com cara de menu
                    var todosBotoes = pagina.Locator("button, a, [role='button']");
                    var totalBotoes = await todosBotoes.CountAsync();

                    for (int i = 0; i < Math.Min(totalBotoes, 20); i++)
                    {
                        try
                        {
                            var botao = todosBotoes.Nth(i);
                            var texto = (await botao.TextContentAsync() ?? "").Trim();
                            var title = await botao.GetAttributeAsync("title") ?? "";

                            if (texto.Contains("...") || texto == "⋮" || texto == "☰" ||
                                title.Contains("menu") || title.Contains("more"))
                            {
                                await botao.ClickAsync();
                                await Task.Delay(5000);
                                botaoMaisClicado = true;
                                break;
                            }
                        }
                        catch
                        {
                            continue;
                        }
                    }
                }

                if (!botaoMaisClicado)
                {
                    Log.Aviso("Navegação para ESTÁCIO falhou: menu 'MAIS' não encontrado");
                    return false;
                }

                // Escolher "Sociedade De Ensino Superior Estácio De Sá Ltda"
                await Task.Delay(3000);

                var seletoresEstacio = new[]
                {
                    "a:has-text('Sociedade De Ensino Superior Estácio De Sá Ltda')",
                    "a:has-text('Estácio')",
                    "a:has-text('Estacio')",
                    "a:has-text('Sociedade De Ensino')",
                    "a.w-pmi-item:has-text('Estácio')",
                    "a[class*='pmi']:has-text('Estácio')",
                    "[role='menuitem']:has-text('Estácio')"
                };

                bool estacioClicado = false;

                foreach (var seletor in seletoresEstacio)
                {
                    try
                    {
                        var linkEstacio = pagina.Locator(seletor);
                        if (await linkEstacio.CountAsync() > 0)
                        {
                            await linkEstacio.First.ClickAsync();
                            await Task.Delay(5000);
                            estacioClicado = true;
                            break;
                        }
                    }
                    catch
                    {
                        continue;
                    }
                }

                if (!estacioClicado)
                {
                    // Alternativa: procurar "Estácio" no texto dos primeiros links do menu
                    var todosLinks = pagina.Locator("a, [role='menuitem'], [class*='menu-item']");
                    var count = await todosLinks.CountAsync();

                    for (int i = 0; i < Math.Min(count, 10); i++)
                    {
                        try
                        {
                            var link = todosLinks.Nth(i);
                            var texto = (await link.TextContentAsync() ?? "").Trim();

                            if (texto.Contains("Estácio", StringComparison.OrdinalIgnoreCase) ||
                                texto.Contains("Estacio", StringComparison.OrdinalIgnoreCase))
                            {
                                await link.ClickAsync();
                                await Task.Delay(5000);
                                estacioClicado = true;
                                break;
                            }
                        }
                        catch
                        {
                            continue;
                        }
                    }
                }

                if (!estacioClicado)
                {
                    Log.Aviso("Navegação para ESTÁCIO falhou: link da Estácio não encontrado no menu");
                    return false;
                }

                await Task.Delay(5000);

                if (await _gerenciador.ObterFrameSupplierSeguroAsync(pagina) == null)
                {
                    Log.Aviso("Navegação para ESTÁCIO falhou: lista de cotações não carregou");
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                Log.Aviso($"Navegação para ESTÁCIO falhou: {ex.Message.Split('\n')[0].Trim()}");
                return false;
            }
        }

        private static async Task<bool> ExpandirToggleEspecificoAsync(ILocator linha)
        {
            try
            {
                var toggle = linha.Locator("span.w-togglebox-icon-off");

                if (await toggle.CountAsync() == 0)
                    toggle = linha.Locator("[class*='togglebox'], [class*='toggle']");

                if (await toggle.CountAsync() > 0)
                {
                    await toggle.ScrollIntoViewIfNeededAsync();
                    await Task.Delay(1500);

                    await toggle.ClickAsync(new LocatorClickOptions { Force = true });
                    await Task.Delay(3000);

                    return true;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        private static async Task<bool> ClicarLinkCotacaoAsync(ILocator linha)
        {
            try
            {
                var linkCotacao = linha.Locator("a[href*='webjumper'], a[href*='6000'], a:has-text('6000')");

                if (await linkCotacao.CountAsync() == 0)
                {
                    // Qualquer link da linha cujo texto contenha o número da cotação
                    var links = linha.Locator("a");
                    var totalLinks = await links.CountAsync();

                    for (int i = 0; i < totalLinks; i++)
                    {
                        var link = links.Nth(i);
                        var textoLink = (await link.TextContentAsync() ?? "").Trim();
                        if (textoLink.Contains("6000"))
                        {
                            linkCotacao = link;
                            break;
                        }
                    }
                }

                if (await linkCotacao.CountAsync() > 0)
                {
                    await linkCotacao.ScrollIntoViewIfNeededAsync();
                    await Task.Delay(1000);

                    await linkCotacao.ClickAsync(new LocatorClickOptions { Force = true, Timeout = 10000 });

                    await Task.Delay(5000);
                    return true;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        // ------------------------------------------------------------------ extração

        /// <summary>Com a cotação aberta: lê vencimento e itens, baixa o documento e registra na planilha de controle.</summary>
        private async Task<bool> ExtrairERegistrarCotacaoAsync(IPage page, string numeroCotacao, string contaChave, string empresaAtual)
        {
            try
            {
                await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
                await Task.Delay(4000);

                var (dataVencimento, horarioVencimento) = await ExtrairDataVencimentoAsync(page);
                var itens = await ExtrairItensSimplesAsync(page);

                // O registro acontece mesmo se o documento não puder ser baixado (o motivo vai para o log)
                await _gerenciador.BaixarDocumentoImpressaoAsync(page, numeroCotacao, contaChave, empresaAtual);

                return _gerenciador.RegistrarCotacaoNoBancoDados(
                    numeroCotacao, dataVencimento, horarioVencimento, itens, contaChave, _empresaAtual);
            }
            catch (Exception ex)
            {
                Log.Erro($"Cotação {numeroCotacao}: erro na extração dos dados", ex);
                return false;
            }
        }

        private static async Task<(string data, string horario)> ExtrairDataVencimentoAsync(IPage page)
        {
            try
            {
                var html = await page.ContentAsync();

                // Ex.: <td valign="bottom">1/1/2026 09:52</td>
                var patterns = new[]
                {
                    @"<td[^>]*valign\s*=\s*[""']bottom[""'][^>]*>\s*(\d{1,2}/\d{1,2}/\d{4})\s+(\d{1,2}:\d{2}\s*)",
                    @"<td[^>]*>\s*(\d{1,2}/\d{1,2}/\d{4})\s+(\d{1,2}:\d{2})\s*</td>",
                    @"<td[^>]*valign\s*=\s*[""']bottom[""'][^>]*>\s*(\d{1,2}/\d{1,2}/\d{4})\s+(\d{2}:\d{2})",
                };

                foreach (var pattern in patterns)
                {
                    try
                    {
                        var match = Regex.Match(html, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline);
                        if (!match.Success) continue;

                        string data = match.Groups[1].Value.Trim();
                        string horario = match.Groups[2].Value.Trim();

                        if (DateTime.TryParse(data, out DateTime dataObj))
                        {
                            // "9:52" -> "09:52"
                            if (horario.Length == 4 && horario.Contains(':'))
                                horario = "0" + horario;

                            if (!(horario.Length == 5 && horario.Contains(':')) &&
                                DateTime.TryParseExact(horario, "H:mm", null, System.Globalization.DateTimeStyles.None, out DateTime horaObj))
                            {
                                horario = horaObj.ToString("HH:mm");
                            }

                            return (dataObj.ToString("dd/MM/yyyy"), horario);
                        }
                    }
                    catch
                    {
                        continue;
                    }
                }

                // Alternativa: primeiro <td valign="bottom"> e procurar data e hora dentro dele
                var tdMatch = Regex.Match(html, @"<td\s+valign\s*=\s*""bottom""[^>]*>([^<]+)</td>",
                    RegexOptions.IgnoreCase | RegexOptions.Singleline);

                if (tdMatch.Success)
                {
                    var dataHoraMatch = Regex.Match(tdMatch.Groups[1].Value.Trim(), @"(\d{1,2}/\d{1,2}/\d{4})\s+(\d{1,2}:\d{2})");

                    if (dataHoraMatch.Success && DateTime.TryParse(dataHoraMatch.Groups[1].Value, out DateTime dataObj))
                    {
                        string horario = dataHoraMatch.Groups[2].Value;
                        if (horario.Length == 4) horario = "0" + horario;

                        return (dataObj.ToString("dd/MM/yyyy"), horario);
                    }
                }

                return ("Não encontrada", "Não encontrado");
            }
            catch
            {
                return ("Erro", "Erro");
            }
        }

        private static async Task<List<GerenciadorLogin.ItemCotacao>> ExtrairItensSimplesAsync(IPage page)
        {
            var itens = new List<GerenciadorLogin.ItemCotacao>();

            try
            {
                var html = await page.ContentAsync();

                // Itens: <b>DESCRIÇÃO</b> (tudo entre <b> e </b> que não seja "Menos...")
                var regex = new Regex(@"<b>\s*((?!Menos\.\.\.)[^<]+?)\s*</b>",
                    RegexOptions.Singleline | RegexOptions.IgnoreCase);

                foreach (Match match in regex.Matches(html))
                {
                    string descricao = match.Groups[1].Value.Trim()
                        .Replace("\n", " ")
                        .Replace("\r", " ")
                        .Replace("  ", " ")
                        .Trim();

                    if (string.IsNullOrEmpty(descricao) || descricao.Length < 3)
                        continue;

                    // Títulos de seção da página, que não são itens
                    if (descricao.Contains("Upload de propostas", StringComparison.OrdinalIgnoreCase) ||
                        descricao.Contains("Menos...", StringComparison.OrdinalIgnoreCase) ||
                        descricao.Contains("Termo de Contratação", StringComparison.OrdinalIgnoreCase) ||
                        descricao.Contains("Dúvidas Técnicas", StringComparison.OrdinalIgnoreCase) ||
                        descricao.Contains("Propostas", StringComparison.OrdinalIgnoreCase) ||
                        descricao.Contains("Detalhamento", StringComparison.OrdinalIgnoreCase) ||
                        descricao.Contains("Escopo", StringComparison.OrdinalIgnoreCase))
                        continue;

                    itens.Add(new GerenciadorLogin.ItemCotacao
                    {
                        DescricaoOriginal = descricao,
                        DescricaoLimpa = descricao,
                        Quantidade = await ExtrairQuantidadeParaItemAsync(page, descricao),
                        Unidade = "unidade"
                    });
                }

                return itens;
            }
            catch
            {
                return itens;
            }
        }

        private static async Task<string> ExtrairQuantidadeParaItemAsync(IPage page, string descricao)
        {
            try
            {
                // Quantidade logo após a descrição
                var regex = new Regex($@"{Regex.Escape(descricao)}.*?(\d+)\s*unidade",
                    RegexOptions.Singleline | RegexOptions.IgnoreCase);

                var html = await page.ContentAsync();
                var match = regex.Match(html);

                if (match.Success)
                    return match.Groups[1].Value;

                // Se não encontrou, procurar na linha da tabela que contém a descrição
                var linhas = page.Locator("tr");
                var count = await linhas.CountAsync();

                for (int i = 0; i < count; i++)
                {
                    var texto = await linhas.Nth(i).TextContentAsync();

                    if (texto != null && texto.Contains(descricao, StringComparison.OrdinalIgnoreCase))
                    {
                        var qtdMatch = Regex.Match(texto, @"(\d+)\s*unidade", RegexOptions.IgnoreCase);
                        if (qtdMatch.Success)
                            return qtdMatch.Groups[1].Value;
                    }
                }

                return "1"; // Valor padrão
            }
            catch
            {
                return "1"; // Valor padrão em caso de erro
            }
        }

        public async Task Fechar()
        {
            await _gerenciador.FecharAsync();
        }
    }
}
