// Converted from api/internal/contracts (defaults.go, contracts.go): the texts of the platform,
// used by a company that did not personalize its own, and the fields the text of a contract takes.

namespace Decisao.Api.Features.ContractTemplates;

/// <summary>A field the text of a contract takes; Kind null: both kinds have it</summary>
public sealed record ContractField(string Key, string Label, string Example, string? Kind);

public sealed record ContractDefault(string Kind, string Name, string Body);

public static class ContractDefaults
{
    public static readonly ContractDefault[] All =
    [
        new(ContractTemplates.Sale, "Contrato de compra e venda", SaleBody),
        new(ContractTemplates.ServiceOrder, "Contrato de prestação de serviços", ServiceOrderBody),
    ];

    /// <summary>The fields of the contracts, in the order the editor offers them</summary>
    public static readonly ContractField[] Fields =
    [
        new("cliente.nome", "Nome do cliente", "Maria da Silva", null),
        new("cliente.documento", "CPF ou CNPJ do cliente", "CPF 123.456.789-09", null),
        new("cliente.rg_ie", "Inscrição estadual do cliente", "123.456.789.110", null),
        new("cliente.endereco", "Endereço do cliente", "Rua das Flores, 100 — Centro — São Paulo/SP", null),
        new("cliente.telefone", "Telefone do cliente", "(11) 98765-4321", null),
        new("cliente.email", "E-mail do cliente", "maria@exemplo.com.br", null),
        new("empresa.nome", "Razão social da empresa", "Assistência Exemplo Ltda", null),
        new("empresa.fantasia", "Nome fantasia da empresa", "Assistência Exemplo", null),
        new("empresa.documento", "CNPJ ou CPF da empresa", "CNPJ 12.345.678/0001-95", null),
        new("empresa.endereco", "Endereço da empresa", "Av. Brasil, 500 — Centro — São Paulo/SP", null),
        new("empresa.telefone", "Telefone da empresa", "(11) 3333-4444", null),
        new("empresa.email", "E-mail da empresa", "contato@exemplo.com.br", null),
        new("empresa.cidade", "Cidade da empresa", "São Paulo/SP", null),
        new("loja.nome", "Loja", "Loja Centro", null),
        new("data", "Data da impressão", "03/12/2026", null),
        new("data_extenso", "Data da impressão por extenso", "3 de dezembro de 2026", null),
        new("os.numero", "Número da OS", "OS-000123", ContractTemplates.ServiceOrder),
        new("os.abertura", "Data de abertura da OS", "03/12/2026 14:30", ContractTemplates.ServiceOrder),
        new("os.previsao", "Previsão de entrega da OS", "10/12/2026", ContractTemplates.ServiceOrder),
        new("os.equipamentos", "Equipamentos deixados", "Celular Samsung Galaxy A54 (série R58N123)", ContractTemplates.ServiceOrder),
        new("os.problema", "Problema relatado", "Não liga", ContractTemplates.ServiceOrder),
        new("os.garantia_dias", "Dias de garantia", "90", ContractTemplates.ServiceOrder),
        new("os.total", "Valor total da OS", "R$ 350,00", ContractTemplates.ServiceOrder),
        new("os.total_extenso", "Valor total da OS por extenso", "trezentos e cinquenta reais", ContractTemplates.ServiceOrder),
        new("venda.numero", "Número da venda", "PV-000123", ContractTemplates.Sale),
        new("venda.data", "Data de emissão da venda", "03/12/2026", ContractTemplates.Sale),
        new("venda.entrega", "Data de entrega da venda", "10/12/2026", ContractTemplates.Sale),
        new("venda.itens", "Itens da venda", "1 UN Geladeira Frost Free 450 L", ContractTemplates.Sale),
        new("venda.pagamento", "Forma de pagamento da venda", "Cartão de crédito em 10x: R$ 3.500,00", ContractTemplates.Sale),
        new("venda.total", "Valor total da venda", "R$ 3.500,00", ContractTemplates.Sale),
        new("venda.total_extenso", "Valor total da venda por extenso", "três mil e quinhentos reais", ContractTemplates.Sale),
    ];

    private const string ServiceOrderBody = "Pelo presente instrumento, de um lado **{{empresa.nome}}**, {{empresa.documento}}, com endereço em {{empresa.endereco}}, doravante CONTRATADA, e de outro lado **{{cliente.nome}}**, {{cliente.documento}}, residente em {{cliente.endereco}}, telefone {{cliente.telefone}}, doravante CONTRATANTE, firmam o presente contrato de prestação de serviços, referente à ordem de serviço **{{os.numero}}**, aberta em {{os.abertura}}, nas condições a seguir.\n\n**1. Objeto.** A CONTRATADA recebe para diagnóstico e reparo o(s) equipamento(s) {{os.equipamentos}}, com o problema relatado pelo CONTRATANTE: {{os.problema}}. O estado de conservação, os acessórios deixados e as respostas do questionário de entrada constam desta ordem de serviço e foram conferidos pelo CONTRATANTE.\n\n**2. Orçamento.** O serviço só é executado depois de aprovado o orçamento pelo CONTRATANTE. Não aprovado o orçamento, o equipamento é devolvido no estado em que foi recebido, podendo ser cobrada a taxa de diagnóstico informada no balcão.\n\n**3. Prazo.** A previsão de entrega é {{os.previsao}}, podendo ser alterada pela espera de peças ou por defeitos não aparentes na entrada, com aviso ao CONTRATANTE.\n\n**4. Dados e acessórios.** A CONTRATADA não se responsabiliza por dados, arquivos e programas armazenados no equipamento, cabendo ao CONTRATANTE a sua cópia de segurança, nem por acessórios que não constem desta ordem de serviço.\n\n**5. Garantia.** O serviço executado e as peças trocadas têm garantia de {{os.garantia_dias}} dias a partir da entrega, que não cobre mau uso, quedas, contato com líquidos, oxidação ou a violação do equipamento por terceiros.\n\n**6. Retirada.** Concluído o serviço ou recusado o orçamento, o CONTRATANTE será avisado e deverá retirar o equipamento em até 90 dias, apresentando esta ordem de serviço. Após esse prazo, o equipamento poderá ser considerado abandonado e ter a destinação prevista em lei.\n\n**7. Pagamento.** O valor do serviço e das peças é pago na retirada do equipamento, salvo outra condição combinada nesta ordem de serviço.\n\n**8. Foro.** Fica eleito o foro da comarca de {{empresa.cidade}} para dirimir as questões deste contrato.\n\nE, por estarem de acordo, as partes assinam o presente contrato.\n\n{{empresa.cidade}}, {{data_extenso}}.";

    private const string SaleBody = "Pelo presente instrumento, de um lado **{{empresa.nome}}**, {{empresa.documento}}, com endereço em {{empresa.endereco}}, doravante VENDEDORA, e de outro lado **{{cliente.nome}}**, {{cliente.documento}}, residente em {{cliente.endereco}}, telefone {{cliente.telefone}}, doravante COMPRADOR, firmam o presente contrato de compra e venda, referente à venda **{{venda.numero}}**, de {{venda.data}}, nas condições a seguir.\n\n**1. Objeto.** A VENDEDORA vende ao COMPRADOR os produtos e serviços relacionados nesta venda: {{venda.itens}}.\n\n**2. Preço e pagamento.** O valor total é de {{venda.total}} ({{venda.total_extenso}}), pago da seguinte forma: {{venda.pagamento}}. O atraso no pagamento de uma parcela sujeita o COMPRADOR a multa de 2% e juros de 1% ao mês sobre o valor em atraso.\n\n**3. Entrega.** Os produtos são entregues ao COMPRADOR na data combinada ({{venda.entrega}}), que confere o seu estado no recebimento.\n\n**4. Garantia.** Os produtos têm a garantia legal prevista no Código de Defesa do Consumidor e, quando houver, a garantia do fabricante, que não cobrem o mau uso, a instalação inadequada ou a violação por terceiros.\n\n**5. Trocas e devoluções.** As trocas e devoluções seguem o Código de Defesa do Consumidor e a política da VENDEDORA informada no momento da venda.\n\n**6. Foro.** Fica eleito o foro da comarca de {{empresa.cidade}} para dirimir as questões deste contrato.\n\nE, por estarem de acordo, as partes assinam o presente contrato.\n\n{{empresa.cidade}}, {{data_extenso}}.";
}
