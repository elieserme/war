using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Decisao.Api.Tests.Infrastructure;

/// <summary>BrasilAPI, ViaCEP and IBGE as the tests need them, on a real HTTP server</summary>
public sealed class LookupStubs : IAsyncDisposable
{
    private readonly WebApplication app;
    private int cnpjCalls;

    public string Url { get; private set; } = "";

    public int CnpjCalls => cnpjCalls;

    private LookupStubs()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        app = builder.Build();
        static IResult Json(int status, string body) => Results.Content(body, "application/json", null, status);
        app.MapGet("/brasilapi/cep/v2/{cep}", (string cep) => cep switch
        {
            "01310100" => Json(200, """
                {"cep": "01310100", "state": "SP", "city": "São Paulo", "neighborhood": "Bela Vista",
                 "street": "Avenida Paulista", "ibge": {"city": "3550308"}}
                """),
            "99999999" => Results.StatusCode(502),
            _ => Json(404, """{"message": "CEP não encontrado"}"""),
        });
        app.MapGet("/viacep/ws/{cep}/json/", (string cep) => cep == "99999999"
            ? Json(200, """{"cep": "99999-999", "logradouro": "Rua do Fallback", "bairro": "Centro", "localidade": "Curitiba", "uf": "PR", "ibge": "4106902"}""")
            : Json(200, """{"erro": "true"}"""));
        app.MapGet("/brasilapi/cnpj/v1/{cnpj}", (string cnpj) =>
        {
            Interlocked.Increment(ref cnpjCalls);
            return cnpj != "19131243000197" ? Results.NotFound() : Json(200, $$"""
                {"cnpj": "{{cnpj}}", "razao_social": "EMPRESA TESTE LTDA", "nome_fantasia": "TESTE",
                 "descricao_situacao_cadastral": "ATIVA", "data_inicio_atividade": "2013-10-03",
                 "cnae_fiscal": 9430800, "cnae_fiscal_descricao": "Atividades de associações",
                 "ddd_telefone_1": "1123456789", "cep": "01311902", "descricao_tipo_de_logradouro": "AVENIDA",
                 "logradouro": "PAULISTA", "numero": "37", "complemento": "ANDAR 4", "bairro": "BELA VISTA",
                 "municipio": "SAO PAULO", "codigo_municipio_ibge": 3550308, "uf": "SP"}
                """);
        });
        app.MapGet("/brasilapi/banks/v1", () => Json(200, """
            [{"ispb": "00360305", "name": "CAIXA ECONOMICA FEDERAL", "code": 104, "fullName": "Caixa Econômica Federal"},
             {"ispb": "00000000", "name": "BCO DO BRASIL S.A.", "code": 1, "fullName": "Banco do Brasil S.A."},
             {"ispb": "12345678", "name": "SEM CODIGO", "fullName": "Sem código COMPE"}]
            """));
        app.MapGet("/ibge/api/v1/localidades/estados/{state}/municipios", () =>
            Json(200, """[{"id": 1200401, "nome": "Rio Branco"}, {"id": 1200013, "nome": "Acrelândia"}]"""));
    }

    public static async Task<LookupStubs> Start()
    {
        var stubs = new LookupStubs();
        await stubs.app.StartAsync();
        stubs.Url = stubs.app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return stubs;
    }

    /// <summary>The settings that point the lookups of an API at these stubs</summary>
    public string[] Settings() =>
    [
        "EXTERNAL_LOOKUPS_ENABLED", "true", "BRASILAPI_URL", Url + "/brasilapi", "VIACEP_URL", Url + "/viacep", "IBGE_URL", Url + "/ibge",
    ];

    public async ValueTask DisposeAsync() => await app.DisposeAsync();
}
