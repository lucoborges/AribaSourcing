using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CotacoesAriba
{
    /// <summary>
    /// Evita bloquear contas do Ariba por excesso de tentativas:
    ///  - depois de N logins recusados seguidos, a conta fica em pausa por um tempo;
    ///  - uma senha da planilha recusada não é tentada de novo por algumas horas.
    /// Só conta recusa do portal (tela de login de volta); falha técnica (timeout, navegador) não conta.
    /// O estado é gravado em arquivo e sobrevive a reinícios (deploy, boot); sem isso cada reinício gastava
    /// novas tentativas nas contas com senha recusada. Das senhas só fica um hash, nunca o texto.
    /// </summary>
    public class ControleTentativasLogin
    {
        public static ControleTentativasLogin Atual { get; } = new(
            Configuracao.Atual.Login.RecusasAntesDePausar,
            TimeSpan.FromMinutes(Configuracao.Atual.Login.PausaMinutos),
            TimeSpan.FromHours(Configuracao.Atual.Login.EsquecerSenhaRecusadaHoras),
            Path.Combine(AppContext.BaseDirectory, "tentativas-login.json"));

        private readonly object _trava = new();
        private readonly int _recusasAntesDePausar;
        private readonly TimeSpan _pausa;
        private readonly TimeSpan _esquecerSenha;
        private readonly string _arquivo;
        private readonly Dictionary<string, int> _recusasSeguidas = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _pausadaAte = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _senhasRecusadas = new();

        /// <param name="arquivo">Onde gravar o estado; null = só em memória.</param>
        public ControleTentativasLogin(int recusasAntesDePausar, TimeSpan pausa, TimeSpan esquecerSenha, string arquivo = null)
        {
            _recusasAntesDePausar = Math.Max(1, recusasAntesDePausar);
            _pausa = pausa;
            _esquecerSenha = esquecerSenha;
            _arquivo = arquivo;
            Carregar();
        }

        /// <summary>Null se a conta pode tentar login agora; senão, até quando ela está em pausa.</summary>
        public DateTime? PausadaAte(string conta, DateTime agora)
        {
            lock (_trava)
            {
                if (_pausadaAte.TryGetValue(conta, out var ate) && ate > agora) return ate;
                return null;
            }
        }

        /// <summary>Registra um login recusado; devolve até quando a conta ficou em pausa (ou null).</summary>
        public DateTime? RegistrarRecusa(string conta, DateTime agora)
        {
            lock (_trava)
            {
                int recusas = _recusasSeguidas.GetValueOrDefault(conta) + 1;
                if (recusas < _recusasAntesDePausar)
                {
                    _recusasSeguidas[conta] = recusas;
                    Salvar();
                    return null;
                }
                _recusasSeguidas[conta] = 0;
                _pausadaAte[conta] = agora + _pausa;
                Salvar();
                return _pausadaAte[conta];
            }
        }

        public void RegistrarSucesso(string conta)
        {
            lock (_trava)
            {
                bool mudou = _recusasSeguidas.Remove(conta) | _pausadaAte.Remove(conta);
                if (mudou) Salvar();
            }
        }

        public void RegistrarSenhaRecusada(string conta, string senha, DateTime agora)
        {
            lock (_trava)
            {
                _senhasRecusadas[Chave(conta, senha)] = agora + _esquecerSenha;
                Salvar();
            }
        }

        public bool SenhaJaRecusada(string conta, string senha, DateTime agora)
        {
            lock (_trava)
            {
                string chave = Chave(conta, senha);
                if (!_senhasRecusadas.TryGetValue(chave, out var ate)) return false;
                if (ate > agora) return true;
                _senhasRecusadas.Remove(chave);
                Salvar();
                return false;
            }
        }

        private static string Chave(string conta, string senha) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(conta.ToLowerInvariant() + "\n" + senha)));

        // ------------------------------------------------------------------ arquivo

        private sealed class Estado
        {
            public Dictionary<string, int> RecusasSeguidas { get; set; } = new();
            public Dictionary<string, DateTime> PausadaAte { get; set; } = new();
            public Dictionary<string, DateTime> SenhasRecusadas { get; set; } = new();
        }

        private void Carregar()
        {
            if (_arquivo == null || !File.Exists(_arquivo)) return;
            try
            {
                var estado = JsonSerializer.Deserialize<Estado>(File.ReadAllText(_arquivo));
                if (estado == null) return;
                var agora = DateTime.Now;
                foreach (var (conta, n) in estado.RecusasSeguidas ?? new()) _recusasSeguidas[conta] = n;
                foreach (var (conta, ate) in estado.PausadaAte ?? new())
                    if (ate > agora) _pausadaAte[conta] = ate;
                foreach (var (chave, ate) in estado.SenhasRecusadas ?? new())
                    if (ate > agora) _senhasRecusadas[chave] = ate;
            }
            catch (Exception ex)
            {
                Log.Aviso($"Não foi possível ler {_arquivo}: {ex.Message}");
            }
        }

        /// <summary>Chamado com a trava; grava em .tmp e troca, para não deixar o arquivo pela metade.</summary>
        private void Salvar()
        {
            if (_arquivo == null) return;
            try
            {
                var estado = new Estado
                {
                    RecusasSeguidas = new(_recusasSeguidas),
                    PausadaAte = new(_pausadaAte),
                    SenhasRecusadas = new(_senhasRecusadas),
                };
                string tmp = _arquivo + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(estado, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, _arquivo, overwrite: true);
            }
            catch (Exception ex)
            {
                Log.Aviso($"Não foi possível gravar {_arquivo}: {ex.Message}");
            }
        }
    }
}
