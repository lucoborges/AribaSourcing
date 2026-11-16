using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace CotacoesAriba
{
    /// <summary>
    /// Estado compartilhado entre a API e o laço de processamento: a prioridade pedida pelo gateway
    /// e a situação atual do sistema.
    /// </summary>
    public class ControleExecucao
    {
        public static readonly string[] Empresas = { "ALIANÇA", "VENTURA", "UNIÃO" };

        private readonly object _trava = new();
        private List<string> _prioridade;
        private TaskCompletionSource _sinal = NovoSinal();

        public string Estado { get; set; } = "AGUARDANDO_COMANDO";
        public string CodigoTarefa { get; private set; }
        public int Ciclo { get; set; }
        public DateTime? UltimoCicloEm { get; set; }
        public int CotacoesUltimoCiclo { get; set; }

        /// <summary>Concluída quando chega um comando depois da última leitura da prioridade.</summary>
        public Task NovoComando { get { lock (_trava) return _sinal.Task; } }

        public List<string> Prioridade { get { lock (_trava) return _prioridade?.ToList(); } }

        public void DefinirPrioridade(List<string> prioridade, string codigoTarefa)
        {
            lock (_trava)
            {
                _prioridade = prioridade;
                CodigoTarefa = codigoTarefa;
                _sinal.TrySetResult();
            }
        }

        /// <summary>Disparado pelo comando de parada, para interromper o ciclo em andamento.</summary>
        public event Action Parado;

        /// <summary>Tira a prioridade: o laço volta a esperar um comando de início.</summary>
        public void Parar()
        {
            lock (_trava)
            {
                _prioridade = null;
                CodigoTarefa = null;
                _sinal.TrySetResult();
            }
            Parado?.Invoke();
        }

        /// <summary>Lê a prioridade para o próximo ciclo e rearma o sinal de novo comando.</summary>
        public List<string> LerPrioridade()
        {
            lock (_trava)
            {
                _sinal = NovoSinal();
                return _prioridade?.ToList();
            }
        }

        private static TaskCompletionSource NovoSinal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// Interpreta a prioridade recebida: lista ou texto com nomes ("UNIÃO", "uniao") ou os números
        /// antigos do menu (1 = ALIANÇA, 2 = VENTURA, 3 = UNIÃO). Sem prioridade informada, vale a ordem padrão
        /// com as três empresas.
        /// </summary>
        public static bool TentarInterpretar(JsonElement? valor, out List<string> prioridade, out string erro)
        {
            prioridade = new List<string>();
            erro = null;

            var itens = new List<string>();
            if (valor is JsonElement v)
            {
                if (v.ValueKind == JsonValueKind.Array)
                    itens.AddRange(v.EnumerateArray().Select(Texto));
                else if (v.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                    itens.AddRange(Texto(v).Split(new[] { ' ', ',', ';', '>' }, StringSplitOptions.RemoveEmptyEntries));
                else if (v.ValueKind != JsonValueKind.Null && v.ValueKind != JsonValueKind.Undefined)
                {
                    erro = "O campo 'prioridade' deve ser uma lista ou um texto";
                    return false;
                }
            }

            foreach (var item in itens)
            {
                string empresa = Normalizar(item) switch
                {
                    "1" or "ALIANCA" => "ALIANÇA",
                    "2" or "VENTURA" => "VENTURA",
                    "3" or "UNIAO" => "UNIÃO",
                    _ => null
                };

                if (empresa == null)
                {
                    erro = $"Empresa desconhecida na prioridade: '{item}'. Use ALIANÇA, VENTURA ou UNIÃO (ou 1, 2, 3)";
                    return false;
                }
                if (!prioridade.Contains(empresa)) prioridade.Add(empresa);
            }

            if (prioridade.Count == 0) prioridade.AddRange(Empresas);
            return true;
        }

        private static string Texto(JsonElement e) =>
            e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : e.GetRawText();

        private static string Normalizar(string texto)
        {
            var semAcento = texto.Trim().ToUpperInvariant().Normalize(NormalizationForm.FormD)
                .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark);
            return new string(semAcento.ToArray());
        }
    }

    /// <summary>
    /// API HTTP que o gateway chama para iniciar o processamento e escolher a prioridade das empresas.
    ///   POST /api/ariba/iniciar  { "codigoTarefa": "...", "dados": { "prioridade": ["UNIÃO", "ALIANÇA"] } }
    ///   POST /api/ariba/parar      (interrompe o ciclo e volta a esperar um comando de início)
    ///   GET  /api/ariba/status
    ///   GET  /health              (sem autenticação; usada pelo deploy e por monitoramento)
    /// Endereço em Api:Url do appsettings.json. Com Api:Chave preenchida, as rotas /api/ariba/*
    /// exigem o cabeçalho X-Api-Key com o mesmo valor.
    /// </summary>
    public class ApiControle
    {
        public const string CabecalhoChave = "X-Api-Key";

        private static readonly JsonSerializerOptions OpcoesJson = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private readonly HttpListener _listener = new();
        private readonly ControleExecucao _controle;
        private readonly byte[] _chave;
        private readonly DateTime _iniciadoEm = DateTime.Now;

        public string Url { get; }

        public bool ExigeChave => _chave.Length > 0;

        public ApiControle(ControleExecucao controle, string url = null, string chave = null)
        {
            _controle = controle;
            Url = (url ?? Configuracao.Atual.Api.Url).TrimEnd('/') + "/";
            _chave = Encoding.UTF8.GetBytes(chave ?? Configuracao.Atual.Api.Chave ?? "");
        }

        public void Iniciar()
        {
            _listener.Prefixes.Add(Url);
            _listener.Start();
            _ = Task.Run(AtenderRequisicoesAsync);
        }

        public void Parar()
        {
            try { _listener.Stop(); } catch { }
        }

        private bool ChaveValida(HttpListenerRequest requisicao)
        {
            if (!ExigeChave) return true;
            byte[] recebida = Encoding.UTF8.GetBytes(requisicao.Headers[CabecalhoChave] ?? "");
            return CryptographicOperations.FixedTimeEquals(recebida, _chave);
        }

        private async Task AtenderRequisicoesAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext contexto;
                try { contexto = await _listener.GetContextAsync(); }
                catch (Exception ex)
                {
                    if (_listener.IsListening) Log.Erro("A API de controle parou de atender", ex);
                    break; // listener encerrado
                }

                _ = Task.Run(() => AtenderAsync(contexto));
            }
        }

        private async Task AtenderAsync(HttpListenerContext contexto)
        {
            try
            {
                string caminho = contexto.Request.Url?.AbsolutePath.TrimEnd('/').ToLowerInvariant() ?? "";
                string metodo = contexto.Request.HttpMethod;

                if (metodo == "GET" && (caminho == "/health" || caminho == "/api/ariba/health"))
                    await ResponderAsync(contexto, 200, Saude());
                else if (caminho.StartsWith("/api/ariba") && !ChaveValida(contexto.Request))
                {
                    Log.Aviso($"Requisição recusada pela API (chave ausente ou inválida): {metodo} {caminho}");
                    await ResponderAsync(contexto, 401, new { sucesso = false, mensagem = $"Cabeçalho {CabecalhoChave} ausente ou inválido" });
                }
                else if (metodo == "POST" && caminho == "/api/ariba/iniciar")
                    await IniciarProcessamentoAsync(contexto);
                else if (metodo == "POST" && caminho == "/api/ariba/parar")
                {
                    bool estavaRodando = _controle.Prioridade != null;
                    _controle.Parar();
                    Log.Info("Comando de parada recebido pela API");
                    await ResponderAsync(contexto, 200, new
                    {
                        sucesso = true,
                        mensagem = estavaRodando ? "Processamento interrompido; aguardando novo comando de início" : "O processamento já estava parado"
                    });
                }
                else if (metodo == "GET" && caminho == "/api/ariba/status")
                    await ResponderAsync(contexto, 200, Status());
                else
                    await ResponderAsync(contexto, 404, new { sucesso = false, mensagem = "Rota não encontrada" });
            }
            catch (Exception ex)
            {
                Log.Erro("Erro ao atender requisição da API", ex);
                try { await ResponderAsync(contexto, 500, new { sucesso = false, mensagem = "Erro interno" }); } catch { }
            }
        }

        private async Task IniciarProcessamentoAsync(HttpListenerContext contexto)
        {
            string corpo;
            using (var leitor = new StreamReader(contexto.Request.InputStream, Encoding.UTF8))
                corpo = await leitor.ReadToEndAsync();

            string codigoTarefa = null;
            JsonElement? prioridadeJson = null;

            if (!string.IsNullOrWhiteSpace(corpo))
            {
                try
                {
                    using var doc = JsonDocument.Parse(corpo);
                    var raiz = doc.RootElement;
                    if (Propriedade(raiz, "codigoTarefa") is JsonElement codigo) codigoTarefa = codigo.ToString();

                    // O gateway envia { codigoTarefa, dados: { prioridade } }; também aceita { prioridade } direto
                    var origem = Propriedade(raiz, "dados") is JsonElement dados && dados.ValueKind == JsonValueKind.Object ? dados : raiz;
                    prioridadeJson = Propriedade(origem, "prioridade")?.Clone();
                }
                catch (JsonException)
                {
                    await ResponderAsync(contexto, 400, new { sucesso = false, mensagem = "JSON inválido" });
                    return;
                }
            }

            if (!ControleExecucao.TentarInterpretar(prioridadeJson, out var prioridade, out var erro))
            {
                Log.Aviso($"Comando recusado pela API: {erro}");
                await ResponderAsync(contexto, 400, new { sucesso = false, codigoTarefa, mensagem = erro });
                return;
            }

            bool jaRodando = _controle.Prioridade != null;
            _controle.DefinirPrioridade(prioridade, codigoTarefa);

            string ordem = string.Join(" > ", prioridade);
            Log.Info($"Comando recebido pela API{(codigoTarefa == null ? "" : $" (tarefa {codigoTarefa})")} | prioridade: {ordem}");

            await ResponderAsync(contexto, 200, new
            {
                sucesso = true,
                codigoTarefa,
                prioridade,
                mensagem = jaRodando
                    ? $"Prioridade atualizada para {ordem}; vale a partir do próximo ciclo"
                    : $"Processamento iniciado com prioridade {ordem}"
            });
        }

        /// <summary>Só dados operacionais: nada de contas, caminhos ou prioridade.</summary>
        private object Saude() => new
        {
            status = "ok",
            servico = "AribaSourcing",
            versao = Configuracao.Versao,
            ambiente = Configuracao.Atual.Ambiente,
            iniciadoEm = _iniciadoEm,
            estado = _controle.Estado,
            ciclo = _controle.Ciclo,
            ultimoCicloEm = _controle.UltimoCicloEm
        };

        private object Status() => new
        {
            sucesso = true,
            estado = _controle.Estado,
            prioridade = _controle.Prioridade,
            codigoTarefa = _controle.CodigoTarefa,
            ciclo = _controle.Ciclo,
            ultimoCicloEm = _controle.UltimoCicloEm,
            cotacoesUltimoCiclo = _controle.CotacoesUltimoCiclo
        };

        private static JsonElement? Propriedade(JsonElement objeto, string nome)
        {
            if (objeto.ValueKind != JsonValueKind.Object) return null;
            foreach (var p in objeto.EnumerateObject())
                if (p.Name.Equals(nome, StringComparison.OrdinalIgnoreCase)) return p.Value;
            return null;
        }

        private static async Task ResponderAsync(HttpListenerContext contexto, int status, object corpo)
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(corpo, OpcoesJson);
            contexto.Response.StatusCode = status;
            contexto.Response.ContentType = "application/json; charset=utf-8";
            contexto.Response.ContentLength64 = bytes.Length;
            await contexto.Response.OutputStream.WriteAsync(bytes);
            contexto.Response.Close();
        }
    }
}
