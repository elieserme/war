using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Decisao.Api.Util;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Decisao.Api.Tests.Support;

/// <summary>
/// The API on its own database for the whole run (%test of the Java API): memory storage,
/// mock mail, the jobs off and the external lookups answered by <see cref="LookupStubs"/>.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public Database Database { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        Database = await Database.Start();
        var keys = Path.Combine(Path.GetTempPath(), "decisao-tests-jwt-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(keys);
        using var rsa = RSA.Create(2048);
        await File.WriteAllTextAsync(Path.Combine(keys, "private.pem"), rsa.ExportPkcs8PrivateKeyPem());
        await File.WriteAllTextAsync(Path.Combine(keys, "public.pem"), rsa.ExportSubjectPublicKeyInfoPem());
        // Read by Settings.From when the host is built
        foreach (var (key, value) in new Dictionary<string, string>
        {
            ["DATABASE_URL"] = Database.AppUrl,
            ["JWT_PRIVATE_KEY_LOCATION"] = Path.Combine(keys, "private.pem"),
            ["JWT_PUBLIC_KEY_LOCATION"] = Path.Combine(keys, "public.pem"),
            ["STORAGE_BACKEND"] = "memory",
            ["MAIL_MOCK"] = "true",
            ["JOBS_ENABLED"] = "false",
            ["MIGRATE_AT_START"] = "true",
            ["BRASILAPI_URL"] = LookupStubs.Base + "/brasilapi",
            ["VIACEP_URL"] = LookupStubs.Base + "/viacep",
            ["IBGE_URL"] = LookupStubs.Base + "/ibge",
            ["EXTERNAL_LOOKUPS_ENABLED"] = "true",
        })
        {
            Environment.SetEnvironmentVariable(key, value);
        }
        _ = Server;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureTestServices(services =>
            services.AddHttpClient<Lookups>().ConfigurePrimaryHttpMessageHandler(() => new LookupStubs()));
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        await Database.DisposeAsync();
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "api";
}

/// <summary>
/// BrasilAPI, ViaCEP and IBGE as the tests see them (UtilStubs): known CEP 01310100, CEP
/// 99999999 failing in BrasilAPI (ViaCEP answers), CEP 00000000 unknown, and the CNPJ
/// 19131243000197.
/// </summary>
public sealed class LookupStubs : HttpMessageHandler
{
    public const string Base = "http://stubs";

    public static int CnpjCalls;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        var parts = path.Trim('/').Split('/');
        object? body = null;
        var status = HttpStatusCode.OK;
        switch (parts)
        {
            case ["brasilapi", "cep", "v2", var cep]:
                (status, body) = cep switch
                {
                    "01310100" => (HttpStatusCode.OK, (object)new Dictionary<string, object>
                    {
                        ["cep"] = "01310100",
                        ["state"] = "SP",
                        ["city"] = "São Paulo",
                        ["neighborhood"] = "Bela Vista",
                        ["street"] = "Avenida Paulista",
                        ["ibge"] = new Dictionary<string, string> { ["city"] = "3550308" },
                    }),
                    "99999999" => (HttpStatusCode.BadGateway, null),
                    _ => (HttpStatusCode.NotFound, new Dictionary<string, string> { ["message"] = "CEP não encontrado" }),
                };
                break;
            case ["viacep", "ws", var cep, "json"]:
                body = cep == "99999999"
                    ? new Dictionary<string, string>
                    {
                        ["cep"] = "99999-999",
                        ["logradouro"] = "Rua do Fallback",
                        ["bairro"] = "Centro",
                        ["localidade"] = "Curitiba",
                        ["uf"] = "PR",
                        ["ibge"] = "4106902",
                    }
                    : new Dictionary<string, string> { ["erro"] = "true" };
                break;
            case ["brasilapi", "cnpj", "v1", var cnpj]:
                Interlocked.Increment(ref CnpjCalls);
                if (cnpj != "19131243000197")
                {
                    status = HttpStatusCode.NotFound;
                    break;
                }
                body = new Dictionary<string, object>
                {
                    ["cnpj"] = cnpj,
                    ["razao_social"] = "EMPRESA TESTE LTDA",
                    ["nome_fantasia"] = "TESTE",
                    ["descricao_situacao_cadastral"] = "ATIVA",
                    ["data_inicio_atividade"] = "2013-10-03",
                    ["cnae_fiscal"] = 9430800,
                    ["cnae_fiscal_descricao"] = "Atividades de associações",
                    ["ddd_telefone_1"] = "1123456789",
                    ["cep"] = "01311902",
                    ["descricao_tipo_de_logradouro"] = "AVENIDA",
                    ["logradouro"] = "PAULISTA",
                    ["numero"] = "37",
                    ["complemento"] = "ANDAR 4",
                    ["bairro"] = "BELA VISTA",
                    ["municipio"] = "SAO PAULO",
                    ["codigo_municipio_ibge"] = 3550308,
                    ["uf"] = "SP",
                };
                break;
            case ["brasilapi", "banks", "v1"]:
                body = new object[]
                {
                    new { ispb = "00360305", name = "CAIXA ECONOMICA FEDERAL", code = 104, fullName = "Caixa Econômica Federal" },
                    new { ispb = "00000000", name = "BCO DO BRASIL S.A.", code = 1, fullName = "Banco do Brasil S.A." },
                    new { ispb = "12345678", name = "SEM CODIGO", fullName = "Sem código COMPE" },
                };
                break;
            case ["ibge", "api", "v1", "localidades", "estados", _, "municipios"]:
                body = new object[] { new { id = 1200401, nome = "Rio Branco" }, new { id = 1200013, nome = "Acrelândia" } };
                break;
            default:
                status = HttpStatusCode.NotFound;
                break;
        }
        var response = new HttpResponseMessage(status);
        if (body is not null)
        {
            response.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }
        return Task.FromResult(response);
    }
}
