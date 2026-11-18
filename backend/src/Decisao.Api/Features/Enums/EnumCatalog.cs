namespace Decisao.Api.Features.Enums;

public sealed record EnumOption(string Value, string Label);

public sealed record EnumDefinition(string Name, IReadOnlyList<EnumOption> Options);

/// <summary>The enumerated values of the API with their pt-BR labels (04 §13), in the order the screens show them</summary>
public static class EnumCatalog
{
    public static readonly IReadOnlyList<EnumDefinition> All =
    [
        new("taxRegime", [new("mei", "MEI"), new("simples_nacional", "Simples Nacional"), new("simples_excesso", "Simples Nacional (excesso de sublimite)"), new("lucro_presumido", "Lucro presumido")]),
        new("membershipStatus", [new("active", "Ativo")]),
        new("invitationStatus", [new("pending", "Pendente"), new("accepted", "Aceito"), new("revoked", "Revogado")]),
        new("personType", [new("individual", "Pessoa física")]),
        new("ieIndicator", [new("contributor", "Contribuinte do ICMS"), new("exempt", "Contribuinte isento")]),
        new("addressKind", [new("main", "Principal"), new("billing", "Cobrança"), new("shipping", "Entrega")]),
        new("productKind", [new("product", "Produto")]),
        new("productOrigin", [new("0", "0 - Nacional"), new("1", "1 - Estrangeira (importação direta)"), new("2", "2 - Estrangeira (mercado interno)"), new("3", "3 - Nacional, conteúdo importado de 40% a 70%"), new("4", "4 - Nacional, processos produtivos básicos"), new("5", "5 - Nacional, conteúdo importado até 40%"), new("6", "6 - Estrangeira (importação direta, sem similar)"), new("7", "7 - Estrangeira (mercado interno, sem similar)")]),
        new("paymentMethodKind", [new("cash", "Dinheiro"), new("pix", "PIX"), new("debit_card", "Cartão de débito"), new("credit_card", "Cartão de crédito"), new("bank_slip", "Boleto"), new("bank_transfer", "Transferência"), new("store_credit", "Crediário"), new("voucher", "Vale")]),
        new("financialAccountKind", [new("cash", "Caixa"), new("checking", "Conta corrente"), new("savings", "Poupança"), new("digital_wallet", "Carteira digital"), new("card_receivables", "Recebíveis de cartão")]),
        new("financialCategoryKind", [new("income", "Receita")]),
        new("dreGroup", [new("gross_revenue", "Receita bruta"), new("deductions", "Deduções da receita"), new("cogs", "Custo das mercadorias vendidas"), new("operating_expenses", "Despesas operacionais"), new("financial_income", "Receitas financeiras"), new("financial_expenses", "Despesas financeiras")]),
        new("inventoryScope", [new("full", "Todos os produtos"), new("category", "Uma categoria")]),
        new("stockAdjustmentReason", [new("adjustment", "Ajuste"), new("loss", "Perda"), new("internal_use", "Uso interno")]),
        new("stockMovementReason", [new("initial", "Saldo inicial"), new("purchase", "Compra"), new("sale", "Venda"), new("sale_return", "Devolução de venda"), new("service_order", "Ordem de serviço"), new("service_order_return", "Devolução de OS"), new("adjustment", "Ajuste"), new("transfer_in", "Transferência (entrada)"), new("transfer_out", "Transferência (saída)"), new("inventory", "Inventário"), new("loss", "Perda"), new("internal_use", "Uso interno")]),
        new("stockTransferStatus", [new("draft", "Rascunho"), new("completed", "Concluída")]),
        new("inventoryCountStatus", [new("open", "Aberto"), new("counting", "Em contagem"), new("closed", "Fechado")]),
        new("purchaseOrderStatus", [new("draft", "Rascunho"), new("sent", "Enviado"), new("partially_received", "Recebido em parte"), new("received", "Recebido")]),
        new("purchaseReceiptStatus", [new("draft", "Rascunho"), new("confirmed", "Confirmado")]),
        new("salesChannel", [new("counter", "Balcão"), new("pos", "PDV"), new("mobile", "Celular"), new("phone", "Telefone"), new("online", "Online")]),
        new("salesOrderStatus", [new("draft", "Rascunho"), new("quote", "Orçamento"), new("confirmed", "Confirmada"), new("completed", "Concluída"), new("cancelled", "Cancelada")]),
        new("cashSessionStatus", [new("open", "Aberto")]),
        new("financialTitleKind", [new("receivable", "A receber")]),
        new("financialTitleStatus", [new("open", "Em aberto"), new("partial", "Pago em parte"), new("paid", "Pago")]),
        new("financialInstallmentStatus", [new("open", "Em aberto"), new("partial", "Paga em parte"), new("paid", "Paga")]),
        new("financialTransactionKind", [new("settlement", "Baixa"), new("manual", "Lançamento avulso"), new("transfer", "Transferência"), new("cash_opening", "Abertura de caixa"), new("cash_withdrawal", "Sangria"), new("cash_supply", "Suprimento"), new("cash_closing_adjustment", "Diferença de caixa"), new("fee", "Taxa")]),
        new("serviceOrderStatus", [new("open", "Aberta"), new("diagnosing", "Em diagnóstico"), new("awaiting_approval", "Aguardando aprovação"), new("approved", "Aprovada"), new("in_progress", "Em execução"), new("awaiting_parts", "Aguardando peças"), new("completed", "Concluída"), new("delivered", "Entregue")]),
        new("serviceOrderPriority", [new("low", "Baixa"), new("normal", "Normal"), new("high", "Alta")]),
        new("serviceLocation", [new("in_store", "Na loja"), new("on_site", "No cliente")]),
        new("approvalChannel", [new("presencial", "Presencial"), new("whatsapp", "WhatsApp"), new("telefone", "Telefone")]),
        new("state", [new("AC", "Acre"), new("AL", "Alagoas"), new("AP", "Amapá"), new("AM", "Amazonas"), new("BA", "Bahia"), new("CE", "Ceará"), new("DF", "Distrito Federal"), new("ES", "Espírito Santo"), new("GO", "Goiás"), new("MA", "Maranhão"), new("MT", "Mato Grosso"), new("MS", "Mato Grosso do Sul"), new("MG", "Minas Gerais"), new("PA", "Pará"), new("PB", "Paraíba"), new("PR", "Paraná"), new("PE", "Pernambuco"), new("PI", "Piauí"), new("RJ", "Rio de Janeiro"), new("RN", "Rio Grande do Norte"), new("RS", "Rio Grande do Sul"), new("RO", "Rondônia"), new("RR", "Roraima"), new("SC", "Santa Catarina"), new("SP", "São Paulo"), new("SE", "Sergipe")]),
    ];

    /// <summary>The pt-BR label of a value of an enum, or the value itself</summary>
    public static string Label(string name, string value) =>
        All.FirstOrDefault(e => e.Name == name)?.Options.FirstOrDefault(o => o.Value == value)?.Label ?? value;

    /// <summary>The values of an enum, in order (empty for an unknown one)</summary>
    public static IReadOnlyList<string> Values(string name) =>
        All.FirstOrDefault(e => e.Name == name)?.Options.Select(o => o.Value).ToList() ?? [];
}
