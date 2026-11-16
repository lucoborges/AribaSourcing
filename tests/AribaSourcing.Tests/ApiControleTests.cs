using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using CotacoesAriba;
using Xunit;

namespace AribaSourcing.Tests;

/// <summary>Sobe a API de verdade em uma porta livre do localhost e chama as rotas por HTTP.</summary>
public sealed class ApiDeTeste : IDisposable
{
    public ControleExecucao Controle { get; } = new();
    public HttpClient Http { get; }
    private readonly ApiControle _api;

    public ApiDeTeste(string chave = "")
    {
        var escuta = new TcpListener(IPAddress.Loopback, 0);
        escuta.Start();
        int porta = ((IPEndPoint)escuta.LocalEndpoint).Port;
        escuta.Stop();

        string url = $"http://localhost:{porta}/";
        _api = new ApiControle(Controle, url, chave);
        _api.Iniciar();
        Http = new HttpClient { BaseAddress = new Uri(url) };
    }

    public Task<HttpResponseMessage> PostAsync(string caminho, string json, string chave = null)
    {
        var requisicao = new HttpRequestMessage(HttpMethod.Post, caminho)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        if (chave != null) requisicao.Headers.Add(ApiControle.CabecalhoChave, chave);
        return Http.SendAsync(requisicao);
    }

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage resposta) =>
        JsonDocument.Parse(await resposta.Content.ReadAsStringAsync()).RootElement.Clone();

    public void Dispose()
    {
        Http.Dispose();
        _api.Parar();
    }
}

public class RotasTests
{
    [Fact]
    public async Task Health_responde_ok_sem_chave_mesmo_com_autenticacao_ligada()
    {
        using var api = new ApiDeTeste(chave: "segredo-de-teste");

        var resposta = await api.Http.GetAsync("/health");
        var corpo = await ApiDeTeste.JsonAsync(resposta);

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Equal("ok", corpo.GetProperty("status").GetString());
        Assert.Equal("AGUARDANDO_COMANDO", corpo.GetProperty("estado").GetString());
        Assert.False(string.IsNullOrEmpty(corpo.GetProperty("versao").GetString()));
    }

    [Fact]
    public async Task Status_mostra_o_estado_inicial()
    {
        using var api = new ApiDeTeste();

        var corpo = await ApiDeTeste.JsonAsync(await api.Http.GetAsync("/api/ariba/status"));

        Assert.True(corpo.GetProperty("sucesso").GetBoolean());
        Assert.Equal("AGUARDANDO_COMANDO", corpo.GetProperty("estado").GetString());
        Assert.Equal(JsonValueKind.Null, corpo.GetProperty("prioridade").ValueKind);
    }

    [Fact]
    public async Task Iniciar_no_formato_do_gateway_define_a_prioridade_e_libera_o_laco()
    {
        using var api = new ApiDeTeste();
        Task sinal = api.Controle.NovoComando;

        var resposta = await api.PostAsync("/api/ariba/iniciar",
            "{\"codigoTarefa\":\"ARIBA-001\",\"dados\":{\"prioridade\":[\"uniao\",\"1\"]}}");
        var corpo = await ApiDeTeste.JsonAsync(resposta);

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Equal("ARIBA-001", corpo.GetProperty("codigoTarefa").GetString());
        Assert.Equal(new[] { "UNIÃO", "ALIANÇA" }, api.Controle.Prioridade);
        Assert.True(sinal.IsCompleted);
    }

    [Fact]
    public async Task Iniciar_sem_corpo_usa_as_tres_empresas()
    {
        using var api = new ApiDeTeste();

        var resposta = await api.PostAsync("/api/ariba/iniciar", "");

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Equal(ControleExecucao.Empresas, api.Controle.Prioridade);
    }

    [Theory]
    [InlineData("{\"prioridade\":[\"PETROBRAS\"]}")]
    [InlineData("{\"prioridade\":{\"a\":1}}")]
    [InlineData("{ isto não é json")]
    public async Task Iniciar_recusa_pedido_invalido_sem_mudar_o_estado(string json)
    {
        using var api = new ApiDeTeste();

        var resposta = await api.PostAsync("/api/ariba/iniciar", json);

        Assert.Equal(HttpStatusCode.BadRequest, resposta.StatusCode);
        Assert.Null(api.Controle.Prioridade);
    }

    [Fact]
    public async Task Parar_tira_a_prioridade_avisa_o_laco_e_dispara_a_interrupcao()
    {
        using var api = new ApiDeTeste();
        await api.PostAsync("/api/ariba/iniciar", "{\"prioridade\":\"2\"}");
        api.Controle.LerPrioridade(); // o laço leu a prioridade e rearmou o sinal
        Task sinal = api.Controle.NovoComando;
        int interrupcoes = 0;
        api.Controle.Parado += () => interrupcoes++;

        var resposta = await api.PostAsync("/api/ariba/parar", "");

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Null(api.Controle.Prioridade);
        Assert.True(sinal.IsCompleted);
        Assert.Equal(1, interrupcoes);
    }

    [Fact]
    public async Task Parar_exige_a_chave_quando_configurada()
    {
        using var api = new ApiDeTeste(chave: "segredo-de-teste");
        await api.PostAsync("/api/ariba/iniciar", "{}", "segredo-de-teste");

        var resposta = await api.PostAsync("/api/ariba/parar", "");

        Assert.Equal(HttpStatusCode.Unauthorized, resposta.StatusCode);
        Assert.NotNull(api.Controle.Prioridade);
    }

    [Fact]
    public async Task Rota_desconhecida_devolve_404()
    {
        using var api = new ApiDeTeste();

        Assert.Equal(HttpStatusCode.NotFound, (await api.Http.GetAsync("/qualquer")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.Http.GetAsync("/api/ariba/iniciar")).StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("chave-errada")]
    [InlineData("")]
    public async Task Com_chave_configurada_recusa_quem_nao_envia_a_chave_certa(string enviada)
    {
        using var api = new ApiDeTeste(chave: "segredo-de-teste");

        var iniciar = await api.PostAsync("/api/ariba/iniciar", "{}", enviada);
        var requisicaoStatus = new HttpRequestMessage(HttpMethod.Get, "/api/ariba/status");
        if (enviada != null) requisicaoStatus.Headers.Add(ApiControle.CabecalhoChave, enviada);
        var status = await api.Http.SendAsync(requisicaoStatus);

        Assert.Equal(HttpStatusCode.Unauthorized, iniciar.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, status.StatusCode);
        Assert.Null(api.Controle.Prioridade);
    }

    [Fact]
    public async Task Com_chave_configurada_aceita_a_chave_certa()
    {
        using var api = new ApiDeTeste(chave: "segredo-de-teste");

        var resposta = await api.PostAsync("/api/ariba/iniciar", "{\"prioridade\":\"3 1\"}", "segredo-de-teste");

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Equal(new[] { "UNIÃO", "ALIANÇA" }, api.Controle.Prioridade);
    }
}

public class LogTests
{
    [Fact]
    public void Log_rotaciona_por_tamanho_e_mantem_so_a_quantidade_pedida()
    {
        string pasta = Path.Combine(Path.GetTempPath(), "ariba-log-" + Guid.NewGuid().ToString("N"));
        try
        {
            Log.Iniciar(new[] { pasta }, "teste.txt", tamanhoMaximoBytes: 2048, arquivosMantidos: 2);
            for (int i = 0; i < 200; i++) Log.Info($"linha {i} " + new string('x', 80));

            var arquivos = Directory.GetFiles(pasta).Select(Path.GetFileName).OrderBy(n => n).ToArray();

            Assert.Equal(new[] { "teste.1.txt", "teste.2.txt", "teste.txt" }, arquivos);
            Assert.All(arquivos, a => Assert.True(new FileInfo(Path.Combine(pasta, a)).Length < 4096));
            Assert.Contains("linha 199", File.ReadAllText(Path.Combine(pasta, "teste.txt")));
        }
        finally
        {
            Log.Iniciar(Array.Empty<string>(), "teste.txt", 2048, 2);
            try { Directory.Delete(pasta, recursive: true); } catch { }
        }
    }
}

public class ConfiguracaoTests
{
    [Fact]
    public void Arquivo_local_sobrepoe_o_padrao_e_a_url_ganha_barra_final()
    {
        string pasta = Path.Combine(Path.GetTempPath(), "ariba-cfg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(pasta);
        try
        {
            File.WriteAllText(Path.Combine(pasta, "appsettings.json"),
                "{ // comentário\n \"Api\": { \"Url\": \"http://localhost:6005\" }, \"Ciclo\": { \"IntervaloMinutos\": 7 } }");
            File.WriteAllText(Path.Combine(pasta, "appsettings.local.json"),
                "{ \"Api\": { \"Chave\": \" abc \" } }");

            var config = Configuracao.Carregar(pasta);

            Assert.Equal("http://localhost:6005/", config.Api.Url);
            Assert.Equal("abc", config.Api.Chave);
            Assert.Equal(7, config.Ciclo.IntervaloMinutos);
            Assert.Equal(30, config.Ciclo.EsperaAposErroSegundos);
        }
        finally
        {
            try { Directory.Delete(pasta, recursive: true); } catch { }
        }
    }
}
