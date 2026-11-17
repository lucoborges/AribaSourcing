namespace CotacoesAriba
{
    /// <summary>
    /// Evita bloquear contas do Ariba por excesso de tentativas, entre ciclos (o estado vive enquanto o
    /// programa estiver no ar):
    ///  - depois de N logins recusados seguidos, a conta fica em pausa por um tempo;
    ///  - uma senha da planilha recusada não é tentada de novo por algumas horas.
    /// Só conta recusa do portal (tela de login de volta); falha técnica (timeout, navegador) não conta.
    /// </summary>
    public class ControleTentativasLogin
    {
        public static ControleTentativasLogin Atual { get; } = new(
            Configuracao.Atual.Login.RecusasAntesDePausar,
            TimeSpan.FromMinutes(Configuracao.Atual.Login.PausaMinutos),
            TimeSpan.FromHours(Configuracao.Atual.Login.EsquecerSenhaRecusadaHoras));

        private readonly object _trava = new();
        private readonly int _recusasAntesDePausar;
        private readonly TimeSpan _pausa;
        private readonly TimeSpan _esquecerSenha;
        private readonly Dictionary<string, int> _recusasSeguidas = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _pausadaAte = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _senhasRecusadas = new();

        public ControleTentativasLogin(int recusasAntesDePausar, TimeSpan pausa, TimeSpan esquecerSenha)
        {
            _recusasAntesDePausar = Math.Max(1, recusasAntesDePausar);
            _pausa = pausa;
            _esquecerSenha = esquecerSenha;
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
                    return null;
                }
                _recusasSeguidas[conta] = 0;
                _pausadaAte[conta] = agora + _pausa;
                return _pausadaAte[conta];
            }
        }

        public void RegistrarSucesso(string conta)
        {
            lock (_trava)
            {
                _recusasSeguidas.Remove(conta);
                _pausadaAte.Remove(conta);
            }
        }

        public void RegistrarSenhaRecusada(string conta, string senha, DateTime agora)
        {
            lock (_trava) _senhasRecusadas[Chave(conta, senha)] = agora + _esquecerSenha;
        }

        public bool SenhaJaRecusada(string conta, string senha, DateTime agora)
        {
            lock (_trava)
            {
                string chave = Chave(conta, senha);
                if (!_senhasRecusadas.TryGetValue(chave, out var ate)) return false;
                if (ate > agora) return true;
                _senhasRecusadas.Remove(chave);
                return false;
            }
        }

        private static string Chave(string conta, string senha) => conta.ToLowerInvariant() + "\n" + senha;
    }
}
