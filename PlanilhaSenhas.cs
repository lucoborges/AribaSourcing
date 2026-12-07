using OfficeOpenXml;

namespace CotacoesAriba
{
    /// <summary>
    /// Planilha de senhas dos portais, mantida pela equipe. As senhas do Ariba mudam com frequência;
    /// quando um login falha, o sistema procura aqui a senha atual da conta.
    /// Aba "Senhas": PORTAL | CLIENTE | EMPRESA | LOGIN | SENHA | LINK | E-MAIL DESTINO | OBSERVAÇÃO.
    /// Abas sem as colunas LOGIN e SENHA ("Como usar", histórico de alterações) são ignoradas.
    /// </summary>
    public static class PlanilhaSenhas
    {
        private static string CaminhoBase => Configuracao.Atual.Caminhos.PlanilhaSenhas;

        /// <summary>
        /// Senhas cadastradas para o login nas linhas do Ariba (AEGEA / ESTÁCIO), diferentes da senha atual.
        /// As linhas que citam o Ariba vêm primeiro.
        /// </summary>
        public static List<string> BuscarSenhas(string login, string senhaAtual)
        {
            string caminho = new[] { ".xlsx", ".xlsm", "" }.Select(ext => CaminhoBase + ext).FirstOrDefault(File.Exists);
            if (caminho == null)
            {
                Log.Erro($"Planilha de senhas não encontrada: {CaminhoBase}");
                return new List<string>();
            }
            return BuscarSenhas(caminho, login, senhaAtual);
        }

        public static List<string> BuscarSenhas(string caminho, string login, string senhaAtual)
        {
            var encontradas = new List<(int peso, string senha)>();

            try
            {
                // Leitura compartilhada: a planilha pode estar aberta no Excel de alguém
                using var stream = new FileStream(caminho, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var pacote = new ExcelPackage(stream);

                foreach (var aba in pacote.Workbook.Worksheets)
                {
                    if (aba.Dimension == null) continue;

                    var colunas = MapearCabecalho(aba);
                    if (!colunas.TryGetValue("LOGIN", out int colLogin) || !colunas.TryGetValue("SENHA", out int colSenha))
                        continue;

                    for (int linha = 2; linha <= aba.Dimension.End.Row; linha++)
                    {
                        if (!Celula(aba, linha, colLogin).Equals(login.Trim(), StringComparison.OrdinalIgnoreCase)) continue;

                        string senha = Celula(aba, linha, colSenha);
                        int colPortal = colunas.TryGetValue("PORTAL", out int c) ? c : 0;
                        int peso = PesoLinhaAriba(aba, linha, colSenha, colPortal);
                        if (senha.Length > 0 && peso > 0) encontradas.Add((peso, senha));
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Erro("Não foi possível ler a planilha de senhas", ex);
            }

            return encontradas
                .OrderByDescending(e => e.peso)
                .Select(e => e.senha)
                .Where(s => s != senhaAtual)
                .Distinct()
                .ToList();
        }

        private static Dictionary<string, int> MapearCabecalho(ExcelWorksheet aba)
        {
            var colunas = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int col = 1; col <= aba.Dimension.End.Column; col++)
            {
                string titulo = Celula(aba, 1, col);
                if (titulo.Length > 0) colunas[titulo] = col;
            }
            return colunas;
        }

        /// <summary>
        /// 2 = linha da AEGEA/ESTÁCIO (os clientes atendidos aqui); 1 = outra linha que cita o Ariba;
        /// 0 = outro portal (o mesmo login é usado em vários portais, cada um com a sua senha).
        /// Com a coluna PORTAL preenchida, ela decide se a linha é do Ariba.
        /// </summary>
        private static int PesoLinhaAriba(ExcelWorksheet aba, int linha, int colSenha, int colPortal)
        {
            string portal = colPortal > 0 ? Celula(aba, linha, colPortal).ToUpperInvariant() : "";
            if (portal.Length > 0 && !portal.Contains("ARIBA")) return 0;

            var textos = Enumerable.Range(1, aba.Dimension.End.Column)
                .Where(col => col != colSenha)
                .Select(col => Celula(aba, linha, col).ToUpperInvariant())
                .ToList();

            bool citaAriba = textos.Any(t => t.Contains("ARIBA"));
            bool aegeaOuEstacio = textos.Any(t => t.Contains("AEGEA") || t.Contains("ESTACIO") || t.Contains("ESTÁCIO"));
            bool linkDeOutroSite = !citaAriba && textos.Any(t => t.Contains("HTTP"));

            if (linkDeOutroSite) return 0;
            return aegeaOuEstacio ? 2 : citaAriba ? 1 : 0;
        }

        private static string Celula(ExcelWorksheet aba, int linha, int coluna) =>
            aba.Cells[linha, coluna].Value?.ToString()?.Trim() ?? "";
    }
}
