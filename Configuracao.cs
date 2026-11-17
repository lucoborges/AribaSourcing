using System.Reflection;
using Microsoft.Extensions.Configuration;

namespace CotacoesAriba
{
    /// <summary>
    /// Configuração do programa, lida nesta ordem (o último vence):
    ///   appsettings.json &gt; appsettings.{Ambiente}.json &gt; appsettings.local.json &gt; variáveis ARIBA_Seção__Campo.
    /// O ambiente vem de DOTNET_ENVIRONMENT; sem ela, vale Production.
    /// </summary>
    public class Configuracao
    {
        private static readonly Lazy<Configuracao> _atual = new(() => Carregar(AppContext.BaseDirectory));

        public static Configuracao Atual => _atual.Value;

        public string Ambiente { get; private set; } = "Production";

        public ApiConfig Api { get; set; } = new();
        public AribaConfig Ariba { get; set; } = new();
        public CaminhosConfig Caminhos { get; set; } = new();
        public CicloConfig Ciclo { get; set; } = new();
        public LogConfig Log { get; set; } = new();
        public LoginConfig Login { get; set; } = new();

        public class ApiConfig
        {
            public string Url { get; set; } = "http://localhost:6005/";
            public string Chave { get; set; } = "";
        }

        public class AribaConfig
        {
            public string Url { get; set; } = "";
        }

        public class CaminhosConfig
        {
            public string Chrome { get; set; } = "";
            public string PlanilhaControle { get; set; } = "";
            public string PlanilhaSenhas { get; set; } = "";
            public string PastaDocumentos { get; set; } = "";
            public string AbaPlanilhaControle { get; set; } = "COTAÇÕES 2025";
        }

        public class LoginConfig
        {
            public int RecusasAntesDePausar { get; set; } = 2;
            public double PausaMinutos { get; set; } = 60;
            public double EsquecerSenhaRecusadaHoras { get; set; } = 12;
        }

        public class CicloConfig
        {
            public double IntervaloMinutos { get; set; } = 5;
            public double EsperaAposErroSegundos { get; set; } = 30;
            public bool RetomarUltimaPrioridade { get; set; } = true;
            public double TempoMaximoMinutos { get; set; } = 45;
        }

        public class LogConfig
        {
            public string Pasta { get; set; } = "";
            public string Arquivo { get; set; } = "aribasourcing.txt";
            public int TamanhoMaximoMb { get; set; } = 10;
            public int ArquivosMantidos { get; set; } = 5;
        }

        /// <summary>Versão do build; no deploy leva o commit (ex.: 1.0.0+df883f9...).</summary>
        public static string Versao { get; } =
            typeof(Configuracao).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "desconhecida";

        public static Configuracao Carregar(string pasta)
        {
            string ambiente = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT");
            if (string.IsNullOrWhiteSpace(ambiente)) ambiente = "Production";

            var raiz = new ConfigurationBuilder()
                .SetBasePath(pasta)
                .AddJsonFile("appsettings.json", optional: true)
                .AddJsonFile($"appsettings.{ambiente}.json", optional: true)
                .AddJsonFile("appsettings.local.json", optional: true)
                .AddEnvironmentVariables("ARIBA_")
                .Build();

            var config = raiz.Get<Configuracao>() ?? new Configuracao();
            config.Ambiente = ambiente;

            // Nome antigo da variável, mantido para quem já a usa
            string urlAntiga = Environment.GetEnvironmentVariable("ARIBA_API_URL");
            if (!string.IsNullOrWhiteSpace(urlAntiga)) config.Api.Url = urlAntiga;

            config.Api.Url = config.Api.Url.TrimEnd('/') + "/";
            config.Api.Chave = config.Api.Chave?.Trim() ?? "";
            return config;
        }
    }
}
