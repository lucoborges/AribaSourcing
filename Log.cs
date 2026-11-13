using System.Text;

namespace CotacoesAriba
{
    /// <summary>
    /// Log único do sistema: uma linha por evento central do fluxo, no console e no arquivo.
    /// É a única saída que o programa gera além da planilha de controle e dos documentos baixados.
    /// </summary>
    public static class Log
    {
        private const string PastaRede = @"<caminho interno>";
        private const string NomeArquivo = "aribasourcing.txt";

        private static readonly object _trava = new();
        private static string _arquivo;

        public static void Iniciar()
        {
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }

            // Se a pasta da rede estiver fora do ar, o log continua em uma pasta local
            foreach (var pasta in new[] { PastaRede, Path.Combine(AppContext.BaseDirectory, "Logs") })
            {
                try
                {
                    Directory.CreateDirectory(pasta);
                    _arquivo = Path.Combine(pasta, NomeArquivo);
                    File.AppendAllText(_arquivo, "", Encoding.UTF8);
                    break;
                }
                catch
                {
                    _arquivo = null;
                }
            }

            Info("==== Sistema iniciado ====");
            if (_arquivo == null) Aviso("Não foi possível gravar o arquivo de log; registrando só no console");
        }

        public static void Info(string mensagem) => Escrever("INFO ", mensagem);

        public static void Aviso(string mensagem) => Escrever("AVISO", mensagem);

        public static void Erro(string mensagem, Exception ex = null) =>
            Escrever("ERRO ", ex == null ? mensagem : $"{mensagem}: {Resumir(ex)}");

        /// <summary>Só a primeira linha da exceção (as do Playwright trazem o histórico inteiro da chamada).</summary>
        private static string Resumir(Exception ex) =>
            $"{ex.GetType().Name} - {ex.Message.Split('\n')[0].Trim()}";

        private static void Escrever(string nivel, string mensagem)
        {
            string linha = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {nivel} {mensagem}";
            lock (_trava)
            {
                Console.WriteLine(linha);
                if (_arquivo == null) return;
                try { File.AppendAllText(_arquivo, linha + Environment.NewLine, Encoding.UTF8); }
                catch { /* a rede pode oscilar; o log nunca derruba o processamento */ }
            }
        }
    }
}
