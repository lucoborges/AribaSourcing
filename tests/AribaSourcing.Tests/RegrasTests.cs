using CotacoesAriba;
using OfficeOpenXml;
using Xunit;

namespace AribaSourcing.Tests;

public class ControleTentativasLoginTests
{
    private static readonly DateTime T0 = new(2026, 11, 17, 10, 0, 0);

    [Fact]
    public void Pausa_so_depois_do_numero_de_recusas_seguidas()
    {
        var controle = new ControleTentativasLogin(2, TimeSpan.FromMinutes(60), TimeSpan.FromHours(12));

        Assert.Null(controle.RegistrarRecusa("a@x", T0));
        Assert.Null(controle.PausadaAte("a@x", T0));

        Assert.Equal(T0.AddMinutes(60), controle.RegistrarRecusa("a@x", T0));
        Assert.Equal(T0.AddMinutes(60), controle.PausadaAte("a@x", T0.AddMinutes(30)));
        Assert.Null(controle.PausadaAte("a@x", T0.AddMinutes(61)));
        Assert.Null(controle.PausadaAte("outra@x", T0));
    }

    [Fact]
    public void Login_com_sucesso_zera_as_recusas()
    {
        var controle = new ControleTentativasLogin(2, TimeSpan.FromMinutes(60), TimeSpan.FromHours(12));

        controle.RegistrarRecusa("a@x", T0);
        controle.RegistrarSucesso("a@x");

        Assert.Null(controle.RegistrarRecusa("a@x", T0));
    }

    [Fact]
    public void Senha_recusada_volta_a_ser_tentada_depois_do_prazo()
    {
        var controle = new ControleTentativasLogin(2, TimeSpan.FromMinutes(60), TimeSpan.FromHours(12));

        controle.RegistrarSenhaRecusada("A@x", "s1", T0);

        Assert.True(controle.SenhaJaRecusada("a@x", "s1", T0.AddHours(11)));
        Assert.False(controle.SenhaJaRecusada("a@x", "s2", T0));
        Assert.False(controle.SenhaJaRecusada("a@x", "s1", T0.AddHours(13)));
    }

    [Fact]
    public void Pausa_e_senha_recusada_sobrevivem_a_um_reinicio_sem_gravar_a_senha()
    {
        string arquivo = Path.Combine(Path.GetTempPath(), "tentativas-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var agora = DateTime.Now;
            var antes = new ControleTentativasLogin(2, TimeSpan.FromMinutes(60), TimeSpan.FromHours(12), arquivo);
            antes.RegistrarRecusa("a@x", agora);
            var pausa = antes.RegistrarRecusa("a@x", agora);
            antes.RegistrarSenhaRecusada("b@x", "senha-secreta", agora);
            antes.RegistrarRecusa("c@x", agora);

            var depois = new ControleTentativasLogin(2, TimeSpan.FromMinutes(60), TimeSpan.FromHours(12), arquivo);

            Assert.Equal(pausa, depois.PausadaAte("a@x", agora.AddMinutes(1)));
            Assert.True(depois.SenhaJaRecusada("b@x", "senha-secreta", agora.AddHours(1)));
            Assert.NotNull(depois.RegistrarRecusa("c@x", agora)); // a 1ª recusa de antes também contou
            Assert.DoesNotContain("senha-secreta", File.ReadAllText(arquivo));
        }
        finally
        {
            File.Delete(arquivo);
        }
    }
}

public class PlanilhaControleTests : IDisposable
{
    private readonly string _pasta = Path.Combine(Path.GetTempPath(), "ariba-planilha-" + Guid.NewGuid().ToString("N"));

    public PlanilhaControleTests()
    {
        ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
        Directory.CreateDirectory(_pasta);
    }

    public void Dispose()
    {
        try { Directory.Delete(_pasta, recursive: true); } catch { }
    }

    private string CriarPlanilha()
    {
        string caminho = Path.Combine(_pasta, "controle.xlsx");
        using var pacote = new ExcelPackage();
        var antiga = pacote.Workbook.Worksheets.Add("RESUMO");
        antiga.Cells[1, 1].Value = "OBS";
        antiga.Cells[2, 1].Value = "6000111111";
        var aba = pacote.Workbook.Worksheets.Add("COTAÇÕES 2026");
        aba.Cells[1, 1].Value = "Nº COTAÇÃO";
        aba.Cells[1, 2].Value = "PORTAL";
        aba.Cells[1, 3].Value = "CLIENTE";
        pacote.SaveAs(new FileInfo(caminho));
        return caminho;
    }

    [Fact]
    public void Encontra_cotacao_em_qualquer_aba()
    {
        var planilha = new ExcelDatabaseManager(CriarPlanilha(), "COTAÇÕES 2026");

        Assert.True(planilha.CotacaoJaExiste("6000111111"));
        Assert.False(planilha.CotacaoJaExiste("6000999999"));
    }

    [Fact]
    public void Planilha_ilegivel_nao_vira_cotacao_nova()
    {
        string caminho = Path.Combine(_pasta, "corrompida.xlsx");
        File.WriteAllText(caminho, "isto não é uma planilha");
        var planilha = new ExcelDatabaseManager(caminho);

        Assert.Null(planilha.CotacaoJaExiste("6000111111"));
    }

    [Fact]
    public void Grava_na_aba_configurada_e_confere_a_gravacao()
    {
        string caminho = CriarPlanilha();
        var planilha = new ExcelDatabaseManager(caminho, "COTAÇÕES 2026");

        bool gravou = planilha.AdicionarCotacaoNaPlanilha("6000222222", "ARIBA", "AEGEA", "", "", "", "VENTURA");

        Assert.True(gravou);
        using var pacote = new ExcelPackage(new FileInfo(caminho));
        var aba = pacote.Workbook.Worksheets["COTAÇÕES 2026"];
        Assert.Equal("6000222222", aba.Cells[2, 1].Text);
        Assert.Equal("ARIBA", aba.Cells[2, 2].Text);
        Assert.Equal("AEGEA", aba.Cells[2, 3].Text);
        Assert.Equal("6000111111", pacote.Workbook.Worksheets["RESUMO"].Cells[2, 1].Text);
    }
}

public class PlanilhaSenhasTests : IDisposable
{
    private readonly string _caminho = Path.Combine(Path.GetTempPath(), "ariba-senhas-" + Guid.NewGuid().ToString("N") + ".xlsx");

    public PlanilhaSenhasTests()
    {
        ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
        using var pacote = new ExcelPackage();
        var aba = pacote.Workbook.Worksheets.Add("Senhas");
        string[] cabecalho = { "PORTAL", "CLIENTE", "EMPRESA", "LOGIN", "SENHA", "LINK", "E-MAIL DESTINO", "OBSERVAÇÃO" };
        for (int i = 0; i < cabecalho.Length; i++) aba.Cells[1, i + 1].Value = cabecalho[i];
        object[][] linhas =
        {
            new object[] { "SAP ARIBA", "ALLOS ARIBA", "UNIÃO", "conta@x.com", "outra-ariba", "https://supplier.ariba.com", "", "" },
            new object[] { "SAP ARIBA", "AEGEA - UNIAO", "UNIÃO", "conta@x.com", "da-aegea", "", "", "" },
            new object[] { "SENAC", "SENAC", "UNIÃO", "conta@x.com", "do-senac", "https://senac.br", "", "antes era no Ariba" },
            new object[] { "SAP ARIBA", "ESTACIO UNIAO", "UNIÃO", "conta@x.com", "atual", "", "", "" },
        };
        for (int l = 0; l < linhas.Length; l++)
            for (int c = 0; c < linhas[l].Length; c++) aba.Cells[l + 2, c + 1].Value = linhas[l][c];
        var historico = pacote.Workbook.Worksheets.Add("Alterações 04-12");
        historico.Cells[1, 1].Value = "LOGIN";
        historico.Cells[2, 1].Value = "conta@x.com";
        pacote.SaveAs(new FileInfo(_caminho));
    }

    public void Dispose()
    {
        try { File.Delete(_caminho); } catch { }
    }

    [Fact]
    public void Usa_so_linhas_do_ariba_com_aegea_estacio_primeiro()
    {
        var senhas = PlanilhaSenhas.BuscarSenhas(_caminho, " Conta@X.com ", "atual");

        Assert.Equal(new[] { "da-aegea", "outra-ariba" }, senhas);
    }
}
