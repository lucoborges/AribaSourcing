using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CotacoesAriba
{
    /// <summary>
    /// Evita bloquear contas do Ariba por excesso de tentativas: uma senha recusada pelo portal não é tentada
    /// de novo por um tempo. Uma senha nova na planilha não foi recusada, então é tentada no ciclo seguinte.
    /// Só conta recusa do portal (tela de login de volta); falha técnica (timeout, navegador) não conta.
    /// O estado é gravado em arquivo e sobrevive a reinícios (deploy, boot); sem isso cada reinício gastava
    /// novas tentativas nas contas com senha recusada. Das senhas só fica um hash, nunca o texto.
    /// </summary>
    public class ControleTentativasLogin
    {
        public static ControleTentativasLogin Atual { get; } = new(Path.Combine(AppContext.BaseDirectory, "tentativas-login.json"));

        /// <summary>A senha da linha da conta, recusada: tenta de novo depois deste tempo (pode ter sido instabilidade do portal).</summary>
        public static TimeSpan EsperaSenhaPrincipal => TimeSpan.FromMinutes(Configuracao.Atual.Login.PausaMinutos);

        /// <summary>Senha de outra linha do mesmo login, recusada: tenta de novo depois deste tempo.</summary>
        public static TimeSpan EsperaSenhaAlternativa => TimeSpan.FromHours(Configuracao.Atual.Login.EsquecerSenhaRecusadaHoras);

        private readonly object _trava = new();
        private readonly string _arquivo;
        private readonly Dictionary<string, DateTime> _senhasRecusadas = new();

        /// <param name="arquivo">Onde gravar o estado; null = só em memória.</param>
        public ControleTentativasLogin(string arquivo = null)
        {
            _arquivo = arquivo;
            Carregar();
        }

        public void RegistrarSenhaRecusada(string conta, string senha, DateTime agora, TimeSpan espera)
        {
            lock (_trava)
            {
                _senhasRecusadas[Chave(conta, senha)] = agora + espera;
                Salvar();
            }
        }

        /// <summary>Até quando a senha está segurada por uma recusa; null se pode ser tentada.</summary>
        public DateTime? RecusadaAte(string conta, string senha, DateTime agora)
        {
            lock (_trava)
            {
                string chave = Chave(conta, senha);
                if (!_senhasRecusadas.TryGetValue(chave, out var ate)) return null;
                if (ate > agora) return ate;
                _senhasRecusadas.Remove(chave);
                Salvar();
                return null;
            }
        }

        public bool SenhaJaRecusada(string conta, string senha, DateTime agora) => RecusadaAte(conta, senha, agora) != null;

        private static string Chave(string conta, string senha) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(conta.ToLowerInvariant() + "\n" + senha)));

        // ------------------------------------------------------------------ arquivo

        private sealed class Estado
        {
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
                var estado = new Estado { SenhasRecusadas = new(_senhasRecusadas) };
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
