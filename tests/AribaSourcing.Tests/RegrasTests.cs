using CotacoesAriba;
using OfficeOpenXml;
using Xunit;

namespace AribaSourcing.Tests;

public class ControleTentativasLoginTests
{
    private static readonly DateTime T0 = new(2026, 11, 17, 10, 0, 0);

    [Fact]
    public void Senha_recusada_volta_a_ser_tentada_depois_do_prazo_e_senha_nova_na_hora()
    {
        var controle = new ControleTentativasLogin();

        controle.RegistrarSenhaRecusada("A@x", "s1", T0, TimeSpan.FromHours(1));

        Assert.True(controle.SenhaJaRecusada("a@x", "s1", T0.AddMinutes(59)));
        Assert.Equal(T0.AddHours(1), controle.RecusadaAte("a@x", "s1", T0));
        Assert.False(controle.SenhaJaRecusada("a@x", "s2", T0));       // senha trocada na planilha
        Assert.False(controle.SenhaJaRecusada("outra@x", "s1", T0));
        Assert.False(controle.SenhaJaRecusada("a@x", "s1", T0.AddMinutes(61)));
    }

    [Fact]
    public void Senha_recusada_sobrevive_a_um_reinicio_sem_gravar_a_senha()
    {
        string arquivo = Path.Combine(Path.GetTempPath(), "tentativas-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var agora = DateTime.Now;
            new ControleTentativasLogin(arquivo).RegistrarSenhaRecusada("b@x", "senha-secreta", agora, TimeSpan.FromHours(12));

            var depois = new ControleTentativasLogin(arquivo);

            Assert.True(depois.SenhaJaRecusada("b@x", "senha-secreta", agora.AddHours(1)));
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
    public void Contas_saem_das_linhas_do_ariba_agrupadas_por_login()
    {
        using (var pacote = new ExcelPackage(new FileInfo(_caminho)))
        {
            var aba = pacote.Workbook.Worksheets["Senhas"];
            object[][] linhas =
            {
                new object[] { "SAP ARIBA", "ESTACIO ALIANÇA", "Aliança", "alianca@x.com", "s-al", "", "", "" },
                new object[] { "SAP ARIBA", "AEGEA VENTURA", "VENTURA", "ventura@x.com", "s-ve", "", "", "" },
                new object[] { "SAP ARIBA", "EDP ARIBA", "VENTURA", "edp@x.com", "s-edp", "", "", "" },          // outro cliente
                new object[] { "SAP ARIBA", "AEGEA NOVA", "OUTRA LTDA", "nova@x.com", "s-nova", "", "", "" },     // empresa desconhecida
                new object[] { "SAP ARIBA", "AEGEA ALIANÇA", "ALIANCA", "alianca2@x.com", "", "", "", "" },       // sem senha
            };
            for (int l = 0; l < linhas.Length; l++)
                for (int c = 0; c < linhas[l].Length; c++) aba.Cells[l + 6, c + 1].Value = linhas[l][c];
            pacote.Save();
        }

        var (contas, avisos) = PlanilhaSenhas.CarregarContas(_caminho);

        Assert.Equal(new[] { "UNIÃO (AEGEA+ESTÁCIO)", "ALIANÇA (ESTÁCIO)", "VENTURA (AEGEA)" }, contas.Select(c => c.Rotulo));
        var uniao = contas[0];
        Assert.Equal("conta@x.com", uniao.Login);
        Assert.Equal("da-aegea", uniao.Senha);      // a da primeira linha do login (a 2 é de outro cliente)
        Assert.Equal(3, uniao.Linha);
        Assert.Equal("UNIÃO", uniao.Empresa);
        Assert.Equal("ALIANÇA", contas[1].Empresa);
        Assert.DoesNotContain(contas, c => c.Login == "edp@x.com" || c.Login == "nova@x.com" || c.Login == "alianca2@x.com");
        Assert.Contains(avisos, a => a.StartsWith("Linha 5 ") && a.Contains("outra senha"));
        Assert.Contains(avisos, a => a.StartsWith("Linha 9 ") && a.Contains("OUTRA LTDA"));
        Assert.Contains(avisos, a => a.StartsWith("Linha 10 ") && a.Contains("sem LOGIN ou SENHA"));
        Assert.DoesNotContain(avisos, a => a.Contains("s-") || a.Contains("outra-ariba") || a.Contains("@")); // sem senha nem login no log
    }

    [Fact]
    public void Usa_so_linhas_do_ariba_com_aegea_estacio_primeiro()
    {
        var senhas = PlanilhaSenhas.BuscarSenhas(_caminho, " Conta@X.com ", "atual");

        Assert.Equal(new[] { "da-aegea", "outra-ariba" }, senhas);
    }
}
