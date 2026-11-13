using Microsoft.Playwright;

namespace CotacoesAriba
{
    /// <summary>
    /// Segundo plano sem headless (mesma solução do projeto SAP_ArcellorMittal): a janela do navegador é
    /// levada para FORA da área visível da tela (não minimizada). Minimizar faz o Chromium tratar a página
    /// como oculta e parar de desenhá-la. Fora da tela a página continua "visível" para o site e não
    /// atrapalha quem usa o PC.
    /// Para ver a janela (depuração), execute com o argumento --janela-visivel.
    /// </summary>
    public static class JanelaHelper
    {
        private const int ForaDaTela = -32000;

        /// <summary>Falso quando o programa é iniciado com --janela-visivel.</summary>
        public static bool SegundoPlano { get; } =
            !Environment.GetCommandLineArgs().Contains("--janela-visivel", StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// O Chromium desacelera páginas minimizadas/atrás de outras janelas; estes argumentos mantêm o
        /// ritmo normal em segundo plano.
        /// </summary>
        public static readonly string[] ArgumentosNavegador =
        {
            "--disable-background-timer-throttling",
            "--disable-backgrounding-occluded-windows",
            "--disable-renderer-backgrounding",
        };

        /// <summary>
        /// Script injetado em todas as páginas: o site sempre enxerga a página como visível
        /// (document.hidden = false), mesmo atrás de outras janelas.
        /// </summary>
        public const string ScriptPaginaSempreVisivel = @"
            try {
                Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => 'visible' });
                Object.defineProperty(document, 'hidden', { configurable: true, get: () => false });
                document.addEventListener('visibilitychange', e => e.stopImmediatePropagation(), true);
            } catch (e) { }";

        /// <summary>
        /// Prepara uma página recém-criada: injeta o script de visibilidade e, em segundo plano, tira a
        /// janela da tela (inclusive as janelas/pop-ups que a página abrir depois).
        /// </summary>
        public static async Task PrepararAsync(IPage page)
        {
            await page.Context.AddInitScriptAsync(ScriptPaginaSempreVisivel);
            if (!SegundoPlano) return;

            page.Context.Page += async (_, p) => await EnviarParaSegundoPlanoAsync(p);
            await EnviarParaSegundoPlanoAsync(page);
        }

        public static Task EnviarParaSegundoPlanoAsync(IPage page) =>
            DefinirAsync(page, new Dictionary<string, object> { ["windowState"] = "normal" },
                               new Dictionary<string, object> { ["left"] = ForaDaTela, ["top"] = ForaDaTela });

        /// <summary>Traz a janela de volta para a tela.</summary>
        public static async Task TrazerParaFrenteAsync(IPage page)
        {
            await DefinirAsync(page, new Dictionary<string, object> { ["windowState"] = "normal" },
                                     new Dictionary<string, object> { ["left"] = 50, ["top"] = 50, ["width"] = 1280, ["height"] = 800 });
            try { await page.BringToFrontAsync(); } catch { }
        }

        private static async Task DefinirAsync(IPage page, params Dictionary<string, object>[] etapas)
        {
            try
            {
                var cdp = await page.Context.NewCDPSessionAsync(page);
                var janela = await cdp.SendAsync("Browser.getWindowForTarget");
                var id = janela.Value.GetProperty("windowId").GetInt32();
                // estado e posição vão em chamadas separadas (o Chromium não aceita os dois juntos)
                foreach (var bounds in etapas)
                    await cdp.SendAsync("Browser.setWindowBounds", new Dictionary<string, object> { ["windowId"] = id, ["bounds"] = bounds });
                await cdp.DetachAsync();
            }
            catch (Exception ex)
            {
                Log.Aviso($"Não foi possível mover a janela do navegador: {ex.Message.Split('\n')[0].Trim()}");
            }
        }
    }
}
