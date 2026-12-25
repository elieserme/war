using System.Globalization;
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
        RowSecurity = true,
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

    private const string DefaultSaleContractBody =
        "Pelo presente instrumento, de um lado **{{empresa.nome}}**, {{empresa.documento}}, com endereço em {{empresa.endereco}}, doravante VENDEDORA, e de outro lado **{{cliente.nome}}**, {{cliente.documento}}, residente em {{cliente.endereco}}, telefone {{cliente.telefone}}, doravante COMPRADOR, firmam o presente contrato de compra e venda, referente à venda **{{venda.numero}}**, de {{venda.data}}, nas condições a seguir.\n\n" +
        "**1. Objeto.** A VENDEDORA vende ao COMPRADOR os produtos e serviços relacionados nesta venda: {{venda.itens}}.\n\n" +
        "**2. Preço e pagamento.** O valor total é de {{venda.total}} ({{venda.total_extenso}}), pago da seguinte forma: {{venda.pagamento}}. O atraso no pagamento de uma parcela sujeita o COMPRADOR a multa de 2% e juros de 1% ao mês sobre o valor em atraso.\n\n" +
        "**3. Entrega.** Os produtos são entregues ao COMPRADOR na data combinada ({{venda.entrega}}), que confere o seu estado no recebimento.\n\n" +
        "**4. Garantia.** Os produtos têm a garantia legal prevista no Código de Defesa do Consumidor e, quando houver, a garantia do fabricante, que não cobrem o mau uso, a instalação inadequada ou a violação por terceiros.\n\n" +
        "**5. Trocas e devoluções.** As trocas e devoluções seguem o Código de Defesa do Consumidor e a política da VENDEDORA informada no momento da venda.\n\n" +
        "**6. Foro.** Fica eleito o foro da comarca de {{empresa.cidade}} para dirimir as questões deste contrato.\n\n" +
        "E, por estarem de acordo, as partes assinam o presente contrato.\n\n" +
        "{{empresa.cidade}}, {{data_extenso}}.";

    private const string DefaultServiceOrderContractBody =
        "Pelo presente instrumento, de um lado **{{empresa.nome}}**, {{empresa.documento}}, com endereço em {{empresa.endereco}}, doravante CONTRATADA, e de outro lado **{{cliente.nome}}**, {{cliente.documento}}, residente em {{cliente.endereco}}, telefone {{cliente.telefone}}, doravante CONTRATANTE, firmam o presente contrato de prestação de serviços, referente à ordem de serviço **{{os.numero}}**, aberta em {{os.abertura}}, nas condições a seguir.\n\n" +
        "**1. Objeto.** A CONTRATADA recebe para diagnóstico e reparo o(s) equipamento(s) {{os.equipamentos}}, com o problema relatado pelo CONTRATANTE: {{os.problema}}. O estado de conservação, os acessórios deixados e as respostas do questionário de entrada constam desta ordem de serviço e foram conferidos pelo CONTRATANTE.\n\n" +
        "**2. Orçamento.** O serviço só é executado depois de aprovado o orçamento pelo CONTRATANTE. Não aprovado o orçamento, o equipamento é devolvido no estado em que foi recebido, podendo ser cobrada a taxa de diagnóstico informada no balcão.\n\n" +
        "**3. Prazo.** A previsão de entrega é {{os.previsao}}, podendo ser alterada pela espera de peças ou por defeitos não aparentes na entrada, com aviso ao CONTRATANTE.\n\n" +
        "**4. Dados e acessórios.** A CONTRATADA não se responsabiliza por dados, arquivos e programas armazenados no equipamento, cabendo ao CONTRATANTE a sua cópia de segurança, nem por acessórios que não constem desta ordem de serviço.\n\n" +
        "**5. Garantia.** O serviço executado e as peças trocadas têm garantia de {{os.garantia_dias}} dias a partir da entrega, que não cobre mau uso, quedas, contato com líquidos, oxidação ou a violação do equipamento por terceiros.\n\n" +
        "**6. Retirada.** Concluído o serviço ou recusado o orçamento, o CONTRATANTE será avisado e deverá retirar o equipamento em até 90 dias, apresentando esta ordem de serviço. Após esse prazo, o equipamento poderá ser considerado abandonado e ter a destinação prevista em lei.\n\n" +
        "**7. Pagamento.** O valor do serviço e das peças é pago na retirada do equipamento, salvo outra condição combinada nesta ordem de serviço.\n\n" +
        "**8. Foro.** Fica eleito o foro da comarca de {{empresa.cidade}} para dirimir as questões deste contrato.\n\n" +
        "E, por estarem de acordo, as partes assinam o presente contrato.\n\n" +
        "{{empresa.cidade}}, {{data_extenso}}.";

    private static readonly string[] Months = ["janeiro", "fevereiro", "março", "abril", "maio", "junho", "julho", "agosto", "setembro", "outubro", "novembro", "dezembro"];

    public static string FormatDocument(string? doc)
    {
        var d = DocumentValidator.NormalizeCnpj(doc ?? string.Empty);
        if (d.Length == 11) return $"CPF {d[..3]}.{d[3..6]}.{d[6..9]}-{d[9..]}";
        if (d.Length == 14) return $"CNPJ {d[..2]}.{d[2..5]}.{d[5..8]}/{d[8..12]}-{d[12..]}";
        return string.IsNullOrWhiteSpace(doc) ? string.Empty : doc.Trim();
    }

    public static string FormatPhone(string? phone)
    {
        var d = DocumentValidator.DigitsOnly(phone ?? string.Empty);
        if (d.Length == 11) return $"({d[..2]}) {d[2..7]}-{d[7..]}";
        if (d.Length == 10) return $"({d[..2]}) {d[2..6]}-{d[6..]}";
        return string.IsNullOrWhiteSpace(phone) ? string.Empty : phone.Trim();
    }

    public static string? FormatAddress(string? street, string? number, string? complement, string? district, string? city, string? state)
    {
        var parts = new List<string>();
        var line = (street ?? string.Empty).Trim();
        if (line.Length > 0 && !string.IsNullOrWhiteSpace(number)) line += ", " + number.Trim();
        if (line.Length > 0 && !string.IsNullOrWhiteSpace(complement)) line += ", " + complement.Trim();
        if (line.Length > 0) parts.Add(line);
        if (!string.IsNullOrWhiteSpace(district)) parts.Add(district.Trim());
        var cityState = FormatCity(city, state);
        if (cityState.Length > 0) parts.Add(cityState);
        return parts.Count == 0 ? null : string.Join(" — ", parts);
    }

    public static string FormatCity(string? city, string? state)
    {
        var c = (city ?? string.Empty).Trim();
        var s = (state ?? string.Empty).Trim();
        return c.Length > 0 && s.Length > 0 ? $"{c}/{s}" : c;
    }

    public static string FormatMoneyPtBr(decimal value) =>
        "R$ " + Math.Round(value, 2, MidpointRounding.AwayFromZero).ToString("N2", CultureInfo.GetCultureInfo("pt-BR"));

    public static void MapContractsEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/v1/contract-templates/defaults", async (HttpContext ctx, CancellationToken ct) =>
        {
            await AuthHelpers.AuthenticateAndRequireAsync(ctx, TemplateSpec.ActionPermission("read"), ct);
            ContractDefaultResponse[] defaults =
            [
                new(KindSale, "Contrato de compra e venda", DefaultSaleContractBody, FieldsFor(KindSale)),
                new(KindServiceOrder, "Contrato de prestação de serviços", DefaultServiceOrderContractBody, FieldsFor(KindServiceOrder))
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
