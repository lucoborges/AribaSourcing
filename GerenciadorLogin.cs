// GerenciadorLogin.cs
using Microsoft.Playwright;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CotacoesAriba
{
    public class GerenciadorLogin
    {
        public static string UrlAriba => Configuracao.Atual.Ariba.Url;

        private static string PlanilhaControle => Configuracao.Atual.Caminhos.PlanilhaControle;
        private static string PastaDocumentos => Configuracao.Atual.Caminhos.PastaDocumentos;

        private static readonly string[] SeletoresEmail =
        {
            "input[name='UserName']",
            "input[name='userName']",
            "input[name='username']",
            "input[id='UserName']",
            "input[id='userName']",
            "input[id='username']",
            "input[type='email']",
            "input[autocomplete='username']",
            "input[placeholder*='email' i], input[placeholder*='user' i]",
            "input.w-txt-dsize"
        };

        private static readonly string[] SeletoresSenha =
        {
            "input[name='Password']",
            "input[name='password']",
            "input[id='Password']",
            "input[id='password']",
            "input[type='password']",
            "input.w-psw",
            "input[autocomplete='current-password']",
            "input[placeholder*='password' i], input[placeholder*='senha' i]"
        };

        private static readonly string[] SeletoresBotaoLogin =
        {
            "button[type='submit']",
            "input[type='submit']",
            "button:has-text('Log In')",
            "button:has-text('Sign In')",
            "button:has-text('Entrar')",
            "button:has-text('Login')",
            "[class*='btn-login']",
            "[class*='btn-submit']",
            "[onclick*='login']",
            "[onclick*='submit']"
        };

        private static readonly string[] IndicadoresLoginOk =
        {
            "text='My Inbox'",
            "text='Sourcing'",
            "text='RFx'",
            "[class*='supplier-dashboard']",
            "[class*='welcome']",
            "text='Dashboard'",
            "text='Supplier'"
        };

        private static readonly string[] SeletoresBotaoImprimir =
        {
            "button[title=\"Imprimir informações do evento em um documento\"]",
            "button:has-text('Imprimir informações do evento')",
            "button.w-btn.aw7_w-btn",
            "button[id='_1jn$t']",
            "button.w-btn:has-text('Imprimir')",
            "[class*='print']",
            "button[onclick*='print']"
        };

        // Recusas e senhas recusadas valem entre ciclos, para não bloquear a conta por excesso de tentativas
        private static ControleTentativasLogin Tentativas => ControleTentativasLogin.Atual;

        private IPlaywright _playwright;
        private IBrowser _browser;
        private readonly ExcelDatabaseManager _excelDb;

        // Contas do Ariba: lidas da planilha de senhas a cada ciclo (cada ciclo cria um GerenciadorLogin).
        // Incluir uma conta ou trocar a senha é só mexer na planilha; nada de credencial no código ou em arquivo local.
        public readonly IReadOnlyList<ContaAriba> Contas;

        public class ItemCotacao
        {
            public string DescricaoOriginal { get; set; } = ""; // Com quantidade
            public string DescricaoLimpa { get; set; } = "";    // Sem quantidade (para a planilha)
            public string Quantidade { get; set; } = "";
            public string Unidade { get; set; } = "unidade";
        }

        public GerenciadorLogin()
        {
            var (contas, avisos) = PlanilhaSenhas.CarregarContas();
            foreach (var aviso in avisos) Log.Aviso($"Planilha de senhas: {aviso}");
            if (contas.Count == 0)
                throw new InvalidOperationException("A planilha de senhas não tem nenhuma conta do Ariba da AEGEA ou da ESTÁCIO");
            Contas = contas;
            foreach (var empresa in ControleExecucao.Empresas.Where(e => contas.All(c => c.Empresa != e)))
                Log.Aviso($"Planilha de senhas: nenhuma conta do Ariba para {empresa}");

            string planilha = new[] { ".xlsx", ".xls", ".xlsm", "" }
                .Select(ext => PlanilhaControle + ext)
                .FirstOrDefault(File.Exists);

            _excelDb = new ExcelDatabaseManager(planilha ?? PlanilhaControle + ".xlsx", Configuracao.Atual.Caminhos.AbaPlanilhaControle);
        }

        /// <summary>Contas da empresa, na ordem da planilha.</summary>
        public List<ContaAriba> ContasDaEmpresa(string empresa) => Contas.Where(c => c.Empresa == empresa).ToList();

        // ------------------------------------------------------------------ login

        /// <summary>
        /// Faz login com a senha da planilha. Se o portal recusar, tenta as outras senhas do mesmo login nas
        /// linhas do Ariba. Senha recusada fica segurada por um tempo (ver <see cref="ControleTentativasLogin"/>);
        /// senha nova na planilha é tentada no ciclo seguinte.
        /// </summary>
        public async Task<IPage> RealizarLoginAsync(ContaAriba conta)
        {
            string rotulo = $"Conta {conta.Rotulo}";
            var agora = DateTime.Now;

            var senhas = new[] { conta.Senha }
                .Concat(PlanilhaSenhas.BuscarSenhas(conta.Login, conta.Senha))
                .Distinct()
                .Where(s => !Tentativas.SenhaJaRecusada(conta.Login, s, agora))
                .ToList();

            if (senhas.Count == 0)
            {
                var ate = Tentativas.RecusadaAte(conta.Login, conta.Senha, agora);
                Log.Aviso($"{rotulo}: a senha da planilha (linha {conta.Linha}) foi recusada pelo portal; " +
                          $"nova tentativa às {ate:HH:mm} ou assim que a senha mudar na planilha");
                return null;
            }

            string motivo = null;
            foreach (var senha in senhas)
            {
                bool principal = senha == conta.Senha;
                var (pagina, motivoFalha, recusado) = await TentarLoginAsync(conta.Login, senha);
                motivo = motivoFalha;
                if (pagina != null)
                {
                    if (principal)
                        Log.Info($"{rotulo}: login realizado");
                    else
                        Log.Aviso($"{rotulo}: login realizado com a senha de outra linha do mesmo login; " +
                                  $"corrija a senha da linha {conta.Linha} da planilha");
                    return pagina;
                }

                // Timeout, portal fora do ar, navegador que não abriu: não é senha errada; tenta no próximo ciclo
                if (!recusado)
                {
                    Log.Erro($"{rotulo}: login não realizado por falha técnica ({motivo}); a senha não foi questionada");
                    return null;
                }
                Tentativas.RegistrarSenhaRecusada(conta.Login, senha, DateTime.Now,
                    principal ? ControleTentativasLogin.EsperaSenhaPrincipal : ControleTentativasLogin.EsperaSenhaAlternativa);
            }

            Log.Erro($"{rotulo}: login recusado pelo portal ({motivo}) com " +
                     (senhas.Count == 1 ? "a senha" : $"as {senhas.Count} senhas") +
                     $" da planilha; corrija a senha da linha {conta.Linha}");
            return null;
        }

        /// <summary>
        /// recusado = o portal respondeu e recusou o login (continua na tela de login ou mostrou erro).
        /// Exceções (timeout, navegador, rede) voltam com recusado = false.
        /// </summary>
        private async Task<(IPage pagina, string motivoFalha, bool recusado)> TentarLoginAsync(string login, string senha)
        {
            IPage page = null;
            try
            {
                if (_browser == null)
                {
                    // Reaproveita o Playwright se uma abertura anterior do navegador falhou (não deixa node.exe órfão)
                    _playwright ??= await Playwright.CreateAsync();
                    // No servidor só funciona com o Chrome instalado; onde ele não existe neste caminho
                    // (máquina local), usa o Chromium do próprio Playwright
                    string caminhoChrome = Configuracao.Atual.Caminhos.Chrome;
                    _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
                    {
                        ExecutablePath = File.Exists(caminhoChrome) ? caminhoChrome : null,
                        // O Ariba não funciona em headless; a janela existe, mas fica fora da tela (ver JanelaHelper)
                        Headless = false,
                        Args = JanelaHelper.ArgumentosNavegador
                    });
                }

                page = await _browser.NewPageAsync();
                await JanelaHelper.PrepararAsync(page);

                await page.GotoAsync(UrlAriba, new PageGotoOptions
                {
                    WaitUntil = WaitUntilState.DOMContentLoaded,
                    Timeout = 60000
                });

                try
                {
                    await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
                    await Task.Delay(3000);

                    if (!await PreencherPrimeiroAsync(page, SeletoresEmail, login))
                        throw new Exception("Campo de email não encontrado");

                    if (!await PreencherPrimeiroAsync(page, SeletoresSenha, senha))
                        throw new Exception("Campo de senha não encontrado");

                    if (!await ClicarPrimeiroAsync(page, SeletoresBotaoLogin))
                        await page.Keyboard.PressAsync("Enter");
                }
                catch
                {
                    // Método alternativo: campos exatos da tela de login do Ariba + Enter
                    try
                    {
                        var campoEmail = page.Locator("input[name='UserName']");
                        if (await campoEmail.CountAsync() > 0)
                        {
                            await campoEmail.First.FillAsync(login);
                            await Task.Delay(1000);
                        }

                        var campoSenha = page.Locator("input[name='Password']");
                        if (await campoSenha.CountAsync() > 0)
                        {
                            await campoSenha.First.FillAsync(senha);
                            await Task.Delay(1000);
                            await page.Keyboard.PressAsync("Enter");
                        }
                    }
                    catch { }
                }

                // Aguardar o login completar
                await Task.Delay(20000);

                string motivo = await VerificarFalhaDeLoginAsync(page);
                if (motivo != null)
                {
                    await page.CloseAsync();
                    // "Área logada não reconhecida" não prova senha errada: é tratada como falha técnica
                    return (null, motivo, motivo != MotivoAreaNaoReconhecida);
                }

                await Task.Delay(5000);
                return (page, null, false);
            }
            catch (Exception ex)
            {
                if (page != null)
                {
                    try { await page.CloseAsync(); } catch { }
                }
                return (null, ex.Message.Split('\n')[0].Trim(), false);
            }
        }

        /// <summary>Devolve o motivo da falha, ou null quando o login foi confirmado.</summary>
        private static async Task<string> VerificarFalhaDeLoginAsync(IPage page)
        {
            // A tela de login continua aberta: o portal recusou usuário/senha
            var campoSenha = page.Locator("input[name='Password']");
            if (await campoSenha.CountAsync() > 0 && await campoSenha.First.IsVisibleAsync())
                return "o portal continuou na tela de login";

            string conteudo = await page.ContentAsync();
            if (conteudo.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                conteudo.Contains("invalid", StringComparison.OrdinalIgnoreCase) ||
                conteudo.Contains("incorrect", StringComparison.OrdinalIgnoreCase))
                return "o portal exibiu uma mensagem de erro";

            if (page.Url.Contains("Supplier.aw") && !page.Url.Contains("login")) return null;

            foreach (var seletor in IndicadoresLoginOk)
            {
                try
                {
                    var elemento = page.Locator(seletor);
                    if (await elemento.CountAsync() > 0 && await elemento.First.IsVisibleAsync()) return null;
                }
                catch { }
            }

            // Frames e conteúdo extenso são comuns na área logada do Ariba
            if (page.Frames.Count > 1 || conteudo.Length > 5000) return null;

            return MotivoAreaNaoReconhecida;
        }

        private const string MotivoAreaNaoReconhecida = "a área logada não foi reconhecida";

        private static async Task<bool> PreencherPrimeiroAsync(IPage page, string[] seletores, string valor)
        {
            foreach (var seletor in seletores)
            {
                try
                {
                    var campo = page.Locator(seletor);
                    if (await campo.CountAsync() == 0) continue;

                    if (!await campo.First.IsVisibleAsync())
                    {
                        await campo.First.ScrollIntoViewIfNeededAsync();
                        await Task.Delay(1000);
                    }

                    await campo.First.FillAsync(valor);
                    await Task.Delay(1000);
                    return true;
                }
                catch { }
            }
            return false;
        }

        private static async Task<bool> ClicarPrimeiroAsync(IPage page, string[] seletores)
        {
            foreach (var seletor in seletores)
            {
                try
                {
                    var botao = page.Locator(seletor);
                    if (await botao.CountAsync() == 0) continue;

                    if (!await botao.First.IsVisibleAsync())
                    {
                        await botao.First.ScrollIntoViewIfNeededAsync();
                        await Task.Delay(1000);
                    }

                    await botao.First.ClickAsync(new LocatorClickOptions { Force = true, Timeout = 10000 });
                    return true;
                }
                catch { }
            }
            return false;
        }

        // ------------------------------------------------------------------ navegação

        /// <param name="avisarSeFalhar">false quando a falha é esperada (conta só da AEGEA, sem o menu de clientes).</param>
        public async Task<bool> NavegarParaAegeaAsync(IPage page, bool avisarSeFalhar = true)
        {
            try
            {
                await Task.Delay(3000);

                // O cliente é escolhido pelo NOME. O id do item (antes "a#_c0b6dd") é gerado pelo Ariba e
                // muda quando entram clientes novos no menu: em 17/11/2026 ele já levava para a VLI.
                var abaAegea = page.Locator("a.w-tabitem-a:has-text('AEGEA')");
                if (await abaAegea.CountAsync() > 0 && await abaAegea.First.IsVisibleAsync())
                {
                    await abaAegea.First.ClickAsync();
                }
                else
                {
                    // Menu "Mais..."
                    await page.WaitForSelectorAsync("a.w-tabitem-a[href='#']", new PageWaitForSelectorOptions
                    {
                        Timeout = 15000,
                        State = WaitForSelectorState.Visible
                    });
                    await page.ClickAsync("a.w-tabitem-a[href='#']");
                    await Task.Delay(2500);

                    // "AEGEA SANEAMENTO E PARTICIPACOES S.A."
                    var itemAegea = page.Locator("a:has-text('AEGEA SANEAMENTO'), a:has-text('AEGEA')")
                        .Filter(new LocatorFilterOptions { Visible = true });
                    try
                    {
                        await itemAegea.First.WaitForAsync(new LocatorWaitForOptions { Timeout = 10000 });
                    }
                    catch (PlaywrightException)
                    {
                        if (avisarSeFalhar) Log.Aviso("Navegação para AEGEA falhou: item 'AEGEA' não encontrado no menu 'Mais...'");
                        return false;
                    }
                    await itemAegea.First.ClickAsync();
                }

                await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
                await Task.Delay(6000);

                try
                {
                    await page.WaitForSelectorAsync("iframe[src*='SupplierFrame'], #SupplierFrame, iframe[name='SupplierFrame']",
                        new PageWaitForSelectorOptions { Timeout = 8000 });
                }
                catch { /* segue mesmo sem o frame */ }

                return true;
            }
            catch (Exception ex)
            {
                if (avisarSeFalhar) Log.Aviso($"Navegação para AEGEA falhou: {ex.Message.Split('\n')[0].Trim()}");
                return false;
            }
        }

        public Task<IFrame> ObterFrameSupplierSeguroAsync(IPage page)
        {
            try
            {
                IFrame frame = page.Frame("SupplierFrame")
                    ?? page.Frames.FirstOrDefault(f => f.Url?.Contains("SupplierFrame", StringComparison.OrdinalIgnoreCase) == true)
                    ?? (page.Frames.Count > 1 ? page.Frames[1] : null);

                return Task.FromResult(frame);
            }
            catch
            {
                return Task.FromResult<IFrame>(null);
            }
        }

        // ------------------------------------------------------------------ planilha de controle

        /// <summary>Null quando a planilha não pôde ser lida: a cotação não deve ser tratada como nova.</summary>
        public bool? VerificarSeCotacaoJaFoiProcessada(string numeroCotacao)
        {
            if (string.IsNullOrEmpty(numeroCotacao))
                return false;

            return _excelDb.CotacaoJaExiste(numeroCotacao);
        }

        public bool RegistrarCotacaoNoBancoDados(
            string numeroCotacao,
            string dataVencimento,
            string horarioVencimento,
            List<ItemCotacao> itens,
            ContaAriba conta,
            string empresaAtual)
        {
            try
            {
                string nomeEmpresa = conta.Empresa;
                string cliente = empresaAtual == "ESTÁCIO" ? "ESTÁCIO" : "AEGEA";

                // Produtos na planilha: "Primeiro Item (X Itens)"
                string produtos = "Nenhum item identificado";
                if (itens.Count > 0)
                {
                    string primeiroItem = !string.IsNullOrWhiteSpace(itens[0].DescricaoLimpa)
                        ? itens[0].DescricaoLimpa.Trim()
                        : itens[0].DescricaoOriginal.Trim();

                    if (primeiroItem.Length > 50)
                        primeiroItem = primeiroItem.Substring(0, 50) + "...";

                    produtos = $"{primeiroItem} ({itens.Count} Itens)";
                }

                bool sucesso = _excelDb.AdicionarCotacaoNaPlanilha(
                    numeroCotacao: numeroCotacao,
                    portal: "ARIBA",
                    cliente: cliente,
                    dataVencimento: dataVencimento,
                    horarioVencimento: horarioVencimento,
                    produtos: produtos,
                    empresaResposta: nomeEmpresa,
                    vendedor: ""); // Vazio até ser distribuído

                if (sucesso)
                    Log.Info($"Cotação {numeroCotacao} ({nomeEmpresa}/{cliente}) registrada | {itens.Count} itens | vence {dataVencimento} {horarioVencimento}");
                else
                    Log.Erro($"Cotação {numeroCotacao} ({nomeEmpresa}/{cliente}) não foi registrada na planilha de controle");

                return sucesso;
            }
            catch (Exception ex)
            {
                Log.Erro($"Cotação {numeroCotacao}: erro ao registrar na planilha de controle", ex);
                return false;
            }
        }

        // ------------------------------------------------------------------ documento da cotação

        public async Task<bool> BaixarDocumentoImpressaoAsync(IPage page, string numeroCotacao, ContaAriba conta, string empresa)
        {
            try
            {
                // Configurar o download ANTES de clicar
                var downloadTask = page.WaitForDownloadAsync();

                ILocator botaoImprimir = null;
                foreach (var seletor in SeletoresBotaoImprimir)
                {
                    try
                    {
                        var candidato = page.Locator(seletor);
                        if (await candidato.CountAsync() > 0)
                        {
                            botaoImprimir = candidato;
                            break;
                        }
                    }
                    catch { }
                }

                if (botaoImprimir == null)
                {
                    Log.Aviso($"Cotação {numeroCotacao}: documento não baixado (botão de impressão não encontrado)");
                    return false;
                }

                await botaoImprimir.First.ClickAsync(new LocatorClickOptions { Force = true, Timeout = 10000 });

                var download = await downloadTask.WaitAsync(TimeSpan.FromSeconds(30));

                string pastaDownloads = Path.Combine(PastaDocumentos, empresa);
                Directory.CreateDirectory(pastaDownloads);

                string caminhoCompleto = Path.Combine(pastaDownloads, download.SuggestedFilename);
                await download.SaveAsAsync(caminhoCompleto);

                if (!File.Exists(caminhoCompleto))
                {
                    Log.Aviso($"Cotação {numeroCotacao}: documento não baixado (arquivo não foi salvo)");
                    return false;
                }

                await AdicionarCabecalhoAoDocumentoAsync(caminhoCompleto, numeroCotacao, empresa, conta);
                return true;
            }
            catch (Exception ex)
            {
                Log.Aviso($"Cotação {numeroCotacao}: documento não baixado ({ex.Message.Split('\n')[0].Trim()})");
                return false;
            }
        }

        /// <summary>Insere no documento baixado (HTML do Word) um quadro com os dados da cotação.</summary>
        private async Task AdicionarCabecalhoAoDocumentoAsync(string caminhoArquivo, string numeroCotacao, string empresaAtual, ContaAriba conta)
        {
            try
            {
                string conteudo = await File.ReadAllTextAsync(caminhoArquivo, Encoding.UTF8);
                string nomeEmpresa = conta.Empresa;

                // Já tem o cabeçalho personalizado
                if (conteudo.Contains("INFORMAÇÕES DA COTAÇÃO") && conteudo.Contains("Documento processado automaticamente"))
                    return;

                string cabecalhoHtml = $@"
<!-- ============================================================ -->
<!-- CABEÇALHO DE INFORMAÇÕES DA COTAÇÃO - ADICIONADO AUTOMATICAMENTE -->
<!-- ============================================================ -->

<div class=""MsoNormal"" style=""margin-bottom:12.0pt"">
  <table class=""MsoNormalTable"" border=""0"" cellspacing=""0"" cellpadding=""0"" width=""100%"" style=""width:100.0%;border-collapse:collapse"">
    <tr style=""height:15.75pt"">
      <td width=""100%"" colspan=""2"" style=""width:100.0%;border:solid windowtext 1.0pt;background:#4472C4;padding:0cm 5.4pt 0cm 5.4pt;height:15.75pt"">
        <p class=""MsoNormal"" style=""margin-bottom:0cm""><b><span style=""font-size:12.0pt;font-family:&quot;Calibri&quot;,sans-serif;color:white"">INFORMAÇÕES DA COTAÇÃO</span></b></p>
      </td>
    </tr>{LinhaCabecalho("Cotação:", numeroCotacao)}{LinhaCabecalho("Cliente:", empresaAtual)}{LinhaCabecalho("Fornecedor:", nomeEmpresa)}{LinhaCabecalho("Número:", numeroCotacao)}{LinhaCabecalho("Processado em:", $"{DateTime.Now:dd/MM/yyyy HH:mm:ss}")}
    <tr style=""height:15.0pt"">
      <td width=""100%"" colspan=""2"" style=""width:100.0%;border:solid windowtext 1.0pt;border-top:none;background:#F2F2F2;padding:0cm 5.4pt 0cm 5.4pt;height:15.0pt"">
        <p class=""MsoNormal"" align=""center"" style=""margin-bottom:0cm;text-align:center""><i><span style=""font-size:9.0pt;font-family:&quot;Calibri&quot;,sans-serif;color:#7F7F7F"">Documento processado automaticamente pelo Sistema de Cotações Ariba</span></i></p>
      </td>
    </tr>
  </table>
</div>

<p class=""MsoNormal"" style=""margin-bottom:12.0pt"">&nbsp;</p>

<!-- ============================================================ -->
<!-- FIM DO CABEÇALHO - CONTEÚDO ORIGINAL DO DOCUMENTO ABAIXO -->
<!-- ============================================================ -->
";

                // Posição de inserção
                int posicaoInsercao;
                if (conteudo.Contains("<div class=\"WordSection1\">"))
                    posicaoInsercao = conteudo.IndexOf("<div class=\"WordSection1\">") + "<div class=\"WordSection1\">".Length;
                else if (conteudo.Contains("<body>"))
                    posicaoInsercao = conteudo.IndexOf("<body>") + "<body>".Length;
                else
                    posicaoInsercao = conteudo.IndexOf("</head>") + "</head>".Length;

                string novoConteudo = conteudo.Insert(posicaoInsercao, cabecalhoHtml);

                // Título do documento
                if (conteudo.Contains("<title>"))
                {
                    int inicioTitle = novoConteudo.IndexOf("<title>");
                    int fimTitle = novoConteudo.IndexOf("</title>") + "</title>".Length;
                    if (inicioTitle >= 0 && fimTitle > inicioTitle)
                    {
                        string tituloAtual = novoConteudo.Substring(inicioTitle, fimTitle - inicioTitle);
                        string novoTitle = $"<title>Cotação {numeroCotacao} - {nomeEmpresa} - Processado em {DateTime.Now:dd/MM/yyyy HH:mm}</title>";
                        novoConteudo = novoConteudo.Replace(tituloAtual, novoTitle);
                    }
                }

                await File.WriteAllTextAsync(caminhoArquivo, novoConteudo, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Log.Aviso($"Cotação {numeroCotacao}: documento baixado, mas sem o cabeçalho ({ex.Message.Split('\n')[0].Trim()})");
            }
        }

        private static string LinhaCabecalho(string rotulo, string valor) => $@"
    <tr style=""height:15.75pt"">
      <td width=""25%"" style=""width:25.0%;border:solid windowtext 1.0pt;border-top:none;background:#D9E2F3;padding:0cm 5.4pt 0cm 5.4pt;height:15.75pt"">
        <p class=""MsoNormal"" style=""margin-bottom:0cm""><b><span style=""font-size:10.0pt;font-family:&quot;Calibri&quot;,sans-serif;color:#1F3864"">{rotulo}</span></b></p>
      </td>
      <td width=""75%"" style=""width:75.0%;border-top:none;border-left:none;border-bottom:solid windowtext 1.0pt;border-right:solid windowtext 1.0pt;background:#E7E6E6;padding:0cm 5.4pt 0cm 5.4pt;height:15.75pt"">
        <p class=""MsoNormal"" style=""margin-bottom:0cm""><span style=""font-size:10.0pt;font-family:&quot;Calibri&quot;,sans-serif"">{valor}</span></p>
      </td>
    </tr>";

        public async Task FecharAsync()
        {
            try
            {
                if (_browser != null)
                    await _browser.CloseAsync();
            }
            finally
            {
                _browser = null;
                _playwright?.Dispose();
                _playwright = null;
            }
        }
    }
}
