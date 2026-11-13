using System.Text;

namespace CotacoesAriba
{
    /// <summary>
    /// Log único do sistema: uma linha por evento central do fluxo, no console e no arquivo.
    /// É a única saída que o programa gera além da planilha de controle e dos documentos baixados.
    /// O arquivo é rotacionado por tamanho (Log:TamanhoMaximoMb / Log:ArquivosMantidos).
    /// Nunca registre senhas nem o conteúdo do contas.json aqui.
    /// </summary>
    public static class Log
    {
        private static readonly object _trava = new();
        private static string _arquivo;
        private static long _tamanho;
        private static long _tamanhoMaximo = 10L * 1024 * 1024;
        private static int _arquivosMantidos = 5;

        public static string Arquivo { get { lock (_trava) return _arquivo; } }

        public static void Iniciar()
        {
            var config = Configuracao.Atual.Log;
            Iniciar(new[] { config.Pasta, Path.Combine(AppContext.BaseDirectory, "Logs") },
                    config.Arquivo, config.TamanhoMaximoMb * 1024L * 1024L, config.ArquivosMantidos);
        }

        /// <summary>Usa a primeira pasta em que conseguir gravar (a da rede pode estar fora do ar).</summary>
        public static void Iniciar(IEnumerable<string> pastas, string nomeArquivo, long tamanhoMaximoBytes, int arquivosMantidos)
        {
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }

            lock (_trava)
            {
                _tamanhoMaximo = Math.Max(1024, tamanhoMaximoBytes);
                _arquivosMantidos = Math.Max(1, arquivosMantidos);
                _arquivo = null;

                foreach (var pasta in pastas.Where(p => !string.IsNullOrWhiteSpace(p)))
                {
                    try
                    {
                        Directory.CreateDirectory(pasta);
                        string arquivo = Path.Combine(pasta, nomeArquivo);
                        File.AppendAllText(arquivo, "", Encoding.UTF8);
                        _arquivo = arquivo;
                        _tamanho = new FileInfo(arquivo).Length;
                        break;
                    }
                    catch
                    {
                        // tenta a próxima pasta
                    }
                }
            }

            Info("==== Sistema iniciado ====");
            if (Arquivo == null) Aviso("Não foi possível gravar o arquivo de log; registrando só no console");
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
            string linha = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {nivel} {mensagem}" + Environment.NewLine;
            lock (_trava)
            {
                Console.Write(linha);
                if (_arquivo == null) return;
                try
                {
                    if (_tamanho >= _tamanhoMaximo) Rotacionar();
                    File.AppendAllText(_arquivo, linha, Encoding.UTF8);
                    _tamanho += Encoding.UTF8.GetByteCount(linha);
                }
                catch { /* a rede pode oscilar; o log nunca derruba o processamento */ }
            }
        }

        /// <summary>arquivo.txt vira arquivo.1.txt, o .1 vira .2 e assim por diante; o mais antigo é apagado.</summary>
        private static void Rotacionar()
        {
            string Numerado(int n) => Path.Combine(
                Path.GetDirectoryName(_arquivo) ?? "",
                $"{Path.GetFileNameWithoutExtension(_arquivo)}.{n}{Path.GetExtension(_arquivo)}");

            try
            {
                File.Delete(Numerado(_arquivosMantidos));
                for (int n = _arquivosMantidos - 1; n >= 1; n--)
                    if (File.Exists(Numerado(n))) File.Move(Numerado(n), Numerado(n + 1), overwrite: true);
                File.Move(_arquivo, Numerado(1), overwrite: true);
                _tamanho = 0;
            }
            catch
            {
                // Arquivo aberto por outro programa: segue gravando nele e tenta de novo depois de mais 1 MB
                _tamanho = Math.Max(0, _tamanhoMaximo - 1024 * 1024);
            }
        }
    }
}
