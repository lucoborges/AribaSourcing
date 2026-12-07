using OfficeOpenXml;
using System.Globalization;
using System.Text;

namespace CotacoesAriba
{
    /// <summary>
    /// Uma conta do Ariba lida da planilha de senhas. Uma conta = um LOGIN; ele pode aparecer em várias
    /// linhas (uma por cliente). Nunca registre <see cref="Senha"/> no log.
    /// </summary>
    public record ContaAriba(string Rotulo, string Login, string Senha, string Empresa, IReadOnlyList<string> Clientes, int Linha)
    {
        public override string ToString() => Rotulo; // nunca expõe a senha
    }

    /// <summary>
    /// Planilha de senhas dos portais, mantida pela equipe. É dela que saem as contas do Ariba: incluir
    /// uma conta ou trocar uma senha é só mexer na planilha, que é lida de novo a cada ciclo.
    /// Aba "Senhas": PORTAL | CLIENTE | EMPRESA | LOGIN | SENHA | LINK | E-MAIL DESTINO | OBSERVAÇÃO.
    /// Abas sem as colunas LOGIN e SENHA ("Como usar", histórico de alterações) são ignoradas.
    /// </summary>
    public static class PlanilhaSenhas
    {
        public const string Aegea = "AEGEA";
        public const string Estacio = "ESTÁCIO";

        private static string CaminhoBase => Configuracao.Atual.Caminhos.PlanilhaSenhas;

        /// <summary>Caminho da planilha configurada (procura .xlsx, .xlsm e sem extensão); null se não existir.</summary>
        public static string Caminho =>
            new[] { ".xlsx", ".xlsm", "" }.Select(ext => CaminhoBase + ext).FirstOrDefault(File.Exists);

        public static (List<ContaAriba> contas, List<string> avisos) CarregarContas()
        {
            string caminho = Caminho
                ?? throw new FileNotFoundException($"Planilha de senhas não encontrada: {CaminhoBase}");
            return CarregarContas(caminho);
        }

        /// <summary>
        /// Contas que o programa processa: linhas com PORTAL do Ariba, CLIENTE com AEGEA ou ESTÁCIO e EMPRESA
        /// ALIANÇA, VENTURA ou UNIÃO. Os clientes de uma conta são os das linhas do seu login (AEGEA vem antes).
        /// Lança exceção se a planilha não puder ser lida: sem contas, o ciclo não tem o que fazer.
        /// </summary>
        public static (List<ContaAriba> contas, List<string> avisos) CarregarContas(string caminho)
        {
            var avisos = new List<string>();
            var porLogin = new Dictionary<string, (string login, string senha, string empresa, SortedSet<string> clientes, int linha)>(StringComparer.OrdinalIgnoreCase);
            var ordem = new List<string>();

            using var pacote = Abrir(caminho);
            foreach (var aba in pacote.Workbook.Worksheets)
            {
                if (aba.Dimension == null) continue;
                var colunas = MapearCabecalho(aba);
                if (!colunas.TryGetValue("LOGIN", out int colLogin) || !colunas.TryGetValue("SENHA", out int colSenha))
                    continue;
                colunas.TryGetValue("CLIENTE", out int colCliente);
                colunas.TryGetValue("EMPRESA", out int colEmpresa);
                colunas.TryGetValue("PORTAL", out int colPortal);

                for (int linha = 2; linha <= aba.Dimension.End.Row; linha++)
                {
                    if (PesoLinhaAriba(aba, linha, colSenha, colPortal) == 0) continue;

                    string cliente = ClienteDaLinha(colCliente > 0 ? Celula(aba, linha, colCliente) : "");
                    if (cliente == null) continue; // outro cliente do Ariba (EDP, Renova...): o programa não navega até ele

                    string login = Celula(aba, linha, colLogin);
                    string senha = Celula(aba, linha, colSenha);
                    string textoEmpresa = colEmpresa > 0 ? Celula(aba, linha, colEmpresa) : "";
                    string empresa = EmpresaConhecida(textoEmpresa);

                    if (login.Length == 0 || senha.Length == 0)
                    {
                        avisos.Add($"Linha {linha} ({cliente}): sem LOGIN ou SENHA; ignorada");
                        continue;
                    }
                    if (empresa == null)
                    {
                        avisos.Add($"Linha {linha} ({cliente}): EMPRESA \"{textoEmpresa}\" não é {string.Join(", ", ControleExecucao.Empresas)}; ignorada");
                        continue;
                    }

                    if (!porLogin.TryGetValue(login, out var conta))
                    {
                        porLogin[login] = (login, senha, empresa, new SortedSet<string>(StringComparer.Ordinal) { cliente }, linha);
                        ordem.Add(login);
                        continue;
                    }

                    conta.clientes.Add(cliente);
                    if (conta.empresa != empresa)
                        avisos.Add($"Linha {linha} ({cliente}): o mesmo login está como {conta.empresa} na linha {conta.linha}; vale {conta.empresa}");
                    if (conta.senha != senha)
                        avisos.Add($"Linha {linha} ({cliente}): o mesmo login tem outra senha na linha {conta.linha}; " +
                                   "usa a da primeira linha e tenta esta se aquela for recusada. Deixe as duas iguais");
                }
            }

            // Rótulo para o log (sem login nem senha): "UNIÃO (AEGEA+ESTÁCIO)"; repetido ganha um número
            var contas = new List<ContaAriba>();
            foreach (var login in ordem)
            {
                var c = porLogin[login];
                var clientes = c.clientes.OrderBy(x => x == Aegea ? 0 : 1).ToList();
                string rotulo = $"{c.empresa} ({string.Join("+", clientes)})";
                int n = 1;
                while (contas.Any(x => x.Rotulo == (n == 1 ? rotulo : $"{rotulo} {n}"))) n++;
                contas.Add(new ContaAriba(n == 1 ? rotulo : $"{rotulo} {n}", c.login, c.senha, c.empresa, clientes, c.linha));
            }
            return (contas, avisos);
        }

        /// <summary>
        /// Senhas cadastradas para o login nas linhas do Ariba, diferentes da senha atual
        /// (as linhas da AEGEA/ESTÁCIO vêm primeiro). Lista vazia se a planilha não puder ser lida.
        /// </summary>
        public static List<string> BuscarSenhas(string login, string senhaAtual)
        {
            string caminho = Caminho;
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
                using var pacote = Abrir(caminho);

                foreach (var aba in pacote.Workbook.Worksheets)
                {
                    if (aba.Dimension == null) continue;

                    var colunas = MapearCabecalho(aba);
                    if (!colunas.TryGetValue("LOGIN", out int colLogin) || !colunas.TryGetValue("SENHA", out int colSenha))
                        continue;
                    colunas.TryGetValue("PORTAL", out int colPortal);

                    for (int linha = 2; linha <= aba.Dimension.End.Row; linha++)
                    {
                        if (!Celula(aba, linha, colLogin).Equals(login.Trim(), StringComparison.OrdinalIgnoreCase)) continue;

                        string senha = Celula(aba, linha, colSenha);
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

        /// <summary>
        /// A planilha costuma estar aberta no Excel de alguém: abre com compartilhamento e lê em memória,
        /// para não segurar o arquivo durante a leitura.
        /// </summary>
        private static ExcelPackage Abrir(string caminho)
        {
            using var arquivo = new FileStream(caminho, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var memoria = new MemoryStream();
            arquivo.CopyTo(memoria);
            memoria.Position = 0;
            return new ExcelPackage(memoria);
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

        /// <summary>AEGEA, ESTÁCIO ou null (outro cliente) pelo texto da coluna CLIENTE.</summary>
        public static string ClienteDaLinha(string cliente)
        {
            string texto = Normalizar(cliente);
            if (texto.Contains("AEGEA")) return Aegea;
            if (texto.Contains("ESTACIO")) return Estacio;
            return null;
        }

        /// <summary>"Uniao ", "ALIANCA", "ventura" → o nome usado na prioridade (UNIÃO, ALIANÇA, VENTURA); null se não for uma delas.</summary>
        public static string EmpresaConhecida(string empresa)
        {
            string texto = Normalizar(empresa);
            return ControleExecucao.Empresas.FirstOrDefault(e => Normalizar(e) == texto);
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
                .Select(col => Normalizar(Celula(aba, linha, col)))
                .ToList();

            bool citaAriba = textos.Any(t => t.Contains("ARIBA"));
            bool aegeaOuEstacio = textos.Any(t => t.Contains("AEGEA") || t.Contains("ESTACIO"));
            bool linkDeOutroSite = !citaAriba && textos.Any(t => t.Contains("HTTP"));

            if (linkDeOutroSite) return 0;
            return aegeaOuEstacio ? 2 : citaAriba ? 1 : 0;
        }

        private static string Celula(ExcelWorksheet aba, int linha, int coluna) =>
            aba.Cells[linha, coluna].Value?.ToString()?.Trim() ?? "";

        /// <summary>Sem acentos, maiúsculas e espaços simples: "  Estácio  União" → "ESTACIO UNIAO".</summary>
        private static string Normalizar(string texto)
        {
            var semAcento = new StringBuilder();
            string limpo = string.Join(" ", (texto ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
            foreach (var ch in limpo.Normalize(NormalizationForm.FormD))
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                    semAcento.Append(ch);
            return semAcento.ToString().Normalize(NormalizationForm.FormC).ToUpperInvariant();
        }
    }
}
