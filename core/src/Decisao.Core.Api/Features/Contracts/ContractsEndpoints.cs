using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Contracts;

public sealed record ContractFieldDef(
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("example")] string Example,
    [property: JsonIgnore] string? OnlyKind = null);

public sealed record ContractDefaultResponse(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("body")] string Body,
    [property: JsonPropertyName("fields")] ContractFieldDef[] Fields);

/// <summary>
/// Port of api/internal/contracts: personalized sale and service_order contracts with placeholder validation & rendering.
/// </summary>
public static partial class ContractsEndpoints
{
    public const string KindSale = "sale";
    public const string KindServiceOrder = "service_order";
    public const string BlankPlaceholder = "________________";

    [GeneratedRegex(@"\{\{\s*([a-zA-Z0-9_.]+)\s*\}\}")]
    private static partial Regex PlaceholderRegex();

    public static readonly ContractFieldDef[] AllFields =
    [
        new("cliente.nome", "Nome do cliente", "Maria da Silva"),
        new("cliente.documento", "CPF ou CNPJ do cliente", "CPF 123.456.789-09"),
        new("cliente.rg_ie", "Inscrição estadual do cliente", "123.456.789.110"),
        new("cliente.endereco", "Endereço do cliente", "Rua das Flores, 100 — Centro — São Paulo/SP"),
        new("cliente.telefone", "Telefone do cliente", "(11) 98765-4321"),
        new("cliente.email", "E-mail do cliente", "maria@exemplo.com.br"),
        new("empresa.nome", "Razão social da empresa", "Assistência Exemplo Ltda"),
        new("empresa.fantasia", "Nome fantasia da empresa", "Assistência Exemplo"),
        new("empresa.documento", "CNPJ ou CPF da empresa", "CNPJ 12.345.678/0001-95"),
        new("empresa.endereco", "Endereço da empresa", "Av. Brasil, 500 — Centro — São Paulo/SP"),
        new("empresa.telefone", "Telefone da empresa", "(11) 3333-4444"),
        new("empresa.email", "E-mail da empresa", "contato@exemplo.com.br"),
        new("empresa.cidade", "Cidade da empresa", "São Paulo/SP"),
        new("loja.nome", "Loja", "Loja Centro"),
        new("data", "Data da impressão", "03/12/2026"),
        new("data_extenso", "Data da impressão por extenso", "3 de dezembro de 2026"),
        new("os.numero", "Número da OS", "OS-000123", KindServiceOrder),
        new("os.abertura", "Data de abertura da OS", "03/12/2026 14:30", KindServiceOrder),
        new("os.previsao", "Previsão de entrega da OS", "10/12/2026", KindServiceOrder),
        new("os.equipamentos", "Equipamentos deixados", "Celular Samsung Galaxy A54", KindServiceOrder),
        new("os.problema", "Problema relatado", "Não liga", KindServiceOrder),
        new("os.garantia_dias", "Dias de garantia", "90", KindServiceOrder),
        new("os.total", "Valor total da OS", "R$ 350,00", KindServiceOrder),
        new("os.total_extenso", "Valor total da OS por extenso", "trezentos e cinquenta reais", KindServiceOrder),
        new("venda.numero", "Número da venda", "PV-000123", KindSale),
        new("venda.data", "Data de emissão da venda", "03/12/2026", KindSale),
        new("venda.entrega", "Data de entrega da venda", "10/12/2026", KindSale),
        new("venda.itens", "Itens da venda", "1 UN Geladeira Frost Free 450 L", KindSale),
        new("venda.pagamento", "Forma de pagamento da venda", "Cartão de crédito em 10x: R$ 3.500,00", KindSale),
        new("venda.total", "Valor total da venda", "R$ 3.500,00", KindSale),
        new("venda.total_extenso", "Valor total da venda por extenso", "três mil e quinhentos reais", KindSale),
    ];

    public static ContractFieldDef[] FieldsFor(string kind) =>
        AllFields.Where(f => f.OnlyKind is null || f.OnlyKind == kind).ToArray();

    public static string[] FindUnknownPlaceholders(string kind, string body)
    {
        var allowed = FieldsFor(kind).Select(f => f.Key).ToHashSet(StringComparer.Ordinal);
        var unknown = new List<string>();
        foreach (Match m in PlaceholderRegex().Matches(body))
        {
            var key = m.Groups[1].Value.ToLowerInvariant();
            if (!allowed.Contains(key) && !unknown.Contains(m.Value))
                unknown.Add(m.Value);
        }
        return [.. unknown];
    }

    public static string RenderTemplate(string body, IReadOnlyDictionary<string, string> values) =>
        PlaceholderRegex().Replace(body, m =>
        {
            var key = m.Groups[1].Value.ToLowerInvariant();
            return values.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val)
                ? val.Trim()
                : BlankPlaceholder;
        });

    public static readonly ResourceSpec TemplateSpec = new()
    {
        Entity = "ContractTemplate",
        Table = "contract_template",
        Permission = "contract_templates",
        Fields =
        [
            new("kind", "kind", ColumnKind.Text, Required: true, ExactFilter: true, Pattern: "sale|service_order"),
            new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255),
            new("body", "body", ColumnKind.Text, NotBlank: true, MaxLength: 50000),
        ],
        SearchJsonFields = ["name"],
        Hooks = new TemplateHooks()
    };

    private const string DefaultSaleContractBody = """
        # CONTRATO DE COMPRA E VENDA — {{venda.numero}}

        **VENDEDORA:** {{empresa.nome}} ({{empresa.documento}}), com sede em {{empresa.endereco}}.
        **COMPRADOR(A):** {{cliente.nome}} ({{cliente.documento}}), residente em {{cliente.endereco}}.

        Pelo presente instrumento, a VENDEDORA comercializa ao COMPRADOR(A) os itens descritos na venda **{{venda.numero}}** emitida em {{venda.data}}:
        {{venda.itens}}

        **Valor total:** {{venda.total}} ({{venda.total_extenso}}).
        **Pagamento:** {{venda.pagamento}}.

        {{empresa.cidade}}, {{data_extenso}}.
        """;

    private const string DefaultServiceOrderContractBody = """
        # CONTRATO DE PRESTAÇÃO DE SERVIÇOS — {{os.numero}}

        **CONTRATADA:** {{empresa.nome}} ({{empresa.documento}}), com sede em {{empresa.endereco}}.
        **CONTRATANTE:** {{cliente.nome}} ({{cliente.documento}}), residente em {{cliente.endereco}}.

        Equipamento(s): {{os.equipamentos}}.
        Problema relatado: {{os.problema}}.
        Garantia dos serviços: {{os.garantia_dias}} dias.
        **Valor total:** {{os.total}} ({{os.total_extenso}}).

        {{empresa.cidade}}, {{data_extenso}}.
        """;

    public static void MapContractsEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/v1/contract-templates/defaults", async (HttpContext ctx, CancellationToken ct) =>
        {
            await AuthHelpers.AuthenticateAndRequireAsync(ctx, TemplateSpec.ActionPermission("read"), ct);
            ContractDefaultResponse[] defaults =
            [
                new(KindSale, "Contrato de Compra e Venda", DefaultSaleContractBody, FieldsFor(KindSale)),
                new(KindServiceOrder, "Contrato de Prestação de Serviços", DefaultServiceOrderContractBody, FieldsFor(KindServiceOrder))
            ];
            return Results.Ok(defaults);
        }).WithTags("ContractTemplates").WithSummary("Get default contract templates and available placeholders");

        routes.MapCrudResource("/v1/contract-templates", TemplateSpec, "ContractTemplates");
    }

    private sealed class TemplateHooks : IResourceHooks
    {
        public Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            var kind = record.GetString("kind") ?? string.Empty;
            if (existing is not null && existing.GetString("kind") != kind)
                throw ProblemException.Invalid("kind", "O tipo do contrato não muda: exclua este e personalize o outro.");

            record.Set("name", (record.GetString("name") ?? string.Empty).Trim());
            var body = (record.GetString("body") ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
            record.Set("body", body);

            var unknown = FindUnknownPlaceholders(kind, body);
            if (unknown.Length > 0)
                throw ProblemException.Invalid("body", $"Campo desconhecido no contrato: {string.Join(", ", unknown)}.");

            return Task.CompletedTask;
        }
    }
}
