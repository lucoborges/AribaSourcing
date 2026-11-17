// ExcelDatabaseManager.cs
using OfficeOpenXml;

namespace CotacoesAriba
{
    /// <summary>Planilha de controle das cotações: o "banco de dados" onde cada cotação nova é registrada.</summary>
    public class ExcelDatabaseManager
    {
        private readonly string _caminhoPlanilha;
        private readonly string _abaCotacoes;

        public ExcelDatabaseManager(string caminhoPlanilha, string abaCotacoes = null)
        {
            if (!File.Exists(caminhoPlanilha))
                throw new FileNotFoundException($"Planilha de controle não encontrada: {caminhoPlanilha}");

            _caminhoPlanilha = caminhoPlanilha;
            _abaCotacoes = abaCotacoes;
        }

        /// <summary>
        /// Procura o número da cotação em todas as células de todas as abas.
        /// Null quando a planilha não pôde ser lida (rede fora, arquivo corrompido): quem chama não deve
        /// tratar a cotação como nova.
        /// </summary>
        public bool? CotacaoJaExiste(string numeroCotacao)
        {
            try
            {
                using var package = AbrirParaLeitura();
                return package.Workbook.Worksheets.Any(aba => ContemCotacao(aba, numeroCotacao));
            }
            catch (Exception ex)
            {
                Log.Aviso($"Cotação {numeroCotacao}: planilha de controle ilegível; fica para o próximo ciclo ({ex.Message.Split('\n')[0].Trim()})");
                return null;
            }
        }

        /// <summary>Leitura compartilhada: a planilha pode estar aberta no Excel de alguém.</summary>
        private ExcelPackage AbrirParaLeitura()
        {
            using var stream = new FileStream(_caminhoPlanilha, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var package = new ExcelPackage();
            package.Load(stream);
            return package;
        }

        public bool AdicionarCotacaoNaPlanilha(
            string numeroCotacao,
            string portal,
            string cliente,
            string dataVencimento,
            string horarioVencimento,
            string produtos,
            string empresaResposta,
            string vendedor = "")
        {
            try
            {
                using var package = new ExcelPackage(new FileInfo(_caminhoPlanilha));

                var worksheet = (string.IsNullOrWhiteSpace(_abaCotacoes) ? null : package.Workbook.Worksheets[_abaCotacoes])
                                ?? package.Workbook.Worksheets[0];

                // Primeira linha vazia depois da última linha com dados na coluna A
                int ultimaLinha = worksheet.Dimension?.End.Row ?? 1;
                ultimaLinha = ultimaLinha > 0 ? ultimaLinha : 1;

                if (ultimaLinha == 1)
                {
                    ultimaLinha = 2;
                }
                else
                {
                    for (int row = ultimaLinha; row >= 1; row--)
                    {
                        var cellValue = worksheet.Cells[row, 1].Text?.Trim();
                        if (!string.IsNullOrEmpty(cellValue))
                        {
                            ultimaLinha = row + 1;
                            break;
                        }
                    }
                }

                // Preencher cada coluna de acordo com o cabeçalho
                foreach (var (cabecalho, coluna) in MapearColunasPlanilha(worksheet))
                {
                    string valor = "";

                    if (cabecalho.Contains("CLCL") || cabecalho.Contains("COTA") || cabecalho.Contains("NÚMERO") || cabecalho.Contains("6000"))
                        valor = numeroCotacao;
                    else if (cabecalho.Contains("PORTAL"))
                        valor = portal;
                    else if (cabecalho.Contains("CLIENTE"))
                        valor = cliente;
                    else if (cabecalho.Contains("DATA") && cabecalho.Contains("VENCIMENTO"))
                        valor = dataVencimento;
                    else if (cabecalho.Contains("HORÁRIO") && cabecalho.Contains("VENCIMENTO"))
                        valor = horarioVencimento;
                    else if (cabecalho.Contains("PRODUTO"))
                        valor = produtos;
                    else if (cabecalho.Contains("DATA") && cabecalho.Contains("ENTREGA"))
                        valor = DateTime.Now.ToString("dd/MM/yyyy");
                    else if (cabecalho.Contains("HORÁRIO") && cabecalho.Contains("ENTREGA"))
                        valor = DateTime.Now.ToString("HH:mm");
                    else if (cabecalho.Contains("POR QUAL") || cabecalho.Contains("EMPRESA"))
                        valor = empresaResposta;
                    else if (cabecalho.Contains("VENDEDOR"))
                        valor = vendedor;

                    if (!string.IsNullOrEmpty(valor))
                        worksheet.Cells[ultimaLinha, coluna].Value = valor;
                }

                package.Save();

                return VerificarSeCotacaoFoiAdicionada(numeroCotacao);
            }
            catch (Exception ex)
            {
                Log.Erro($"Cotação {numeroCotacao}: erro ao gravar na planilha de controle", ex);
                return false;
            }
        }

        private static Dictionary<string, int> MapearColunasPlanilha(ExcelWorksheet worksheet)
        {
            var colunas = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            if (worksheet.Dimension == null)
                return colunas;

            // Cabeçalhos na primeira linha
            for (int col = 1; col <= worksheet.Dimension.Columns; col++)
            {
                string cabecalho = worksheet.Cells[1, col].Text?.Trim() ?? "";
                if (!string.IsNullOrEmpty(cabecalho))
                    colunas[cabecalho.ToUpper()] = col;
            }

            return colunas;
        }

        /// <summary>Reabre a planilha salva e confere se a cotação está lá.</summary>
        private bool VerificarSeCotacaoFoiAdicionada(string numeroCotacao)
        {
            try
            {
                using var package = AbrirParaLeitura();
                return package.Workbook.Worksheets.Any(aba => ContemCotacao(aba, numeroCotacao));
            }
            catch
            {
                return false;
            }
        }

        private static bool ContemCotacao(ExcelWorksheet worksheet, string numeroCotacao)
        {
            var dimension = worksheet.Dimension;
            if (dimension == null) return false;

            for (int row = 1; row <= dimension.Rows; row++)
            {
                for (int col = 1; col <= dimension.Columns; col++)
                {
                    var cellValue = worksheet.Cells[row, col].Text?.Trim() ?? "";
                    if (cellValue.Contains(numeroCotacao))
                        return true;
                }
            }

            return false;
        }
    }
}
