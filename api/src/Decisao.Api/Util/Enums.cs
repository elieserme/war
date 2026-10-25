namespace Decisao.Api.Util;

/// <summary>
/// The enumerated values of the API with their pt-BR labels (04 §13), so the clients do not
/// repeat them. Each list is in the order the screens show it.
/// </summary>
public static class Enums
{
    public sealed record Option(string Value, string Label);

    public static readonly Dictionary<string, List<Option>> All = new()
    {
        ["taxRegime"] = Options(("mei", "MEI"), ("simples_nacional", "Simples Nacional"), ("simples_excesso", "Simples Nacional (excesso de sublimite)"), ("lucro_presumido", "Lucro presumido"), ("lucro_real", "Lucro real")),
        ["membershipStatus"] = Options(("active", "Ativo"), ("suspended", "Suspenso")),
        ["invitationStatus"] = Options(("pending", "Pendente"), ("accepted", "Aceito"), ("revoked", "Revogado"), ("expired", "Expirado")),
        ["personType"] = Options(("individual", "Pessoa física"), ("company", "Pessoa jurídica")),
        ["ieIndicator"] = Options(("contributor", "Contribuinte do ICMS"), ("exempt", "Contribuinte isento"), ("non_contributor", "Não contribuinte")),
        ["addressKind"] = Options(("main", "Principal"), ("billing", "Cobrança"), ("shipping", "Entrega"), ("other", "Outro")),
        ["productKind"] = Options(("product", "Produto"), ("service", "Serviço")),
        ["productOrigin"] = Options(("0", "0 - Nacional"), ("1", "1 - Estrangeira (importação direta)"), ("2", "2 - Estrangeira (mercado interno)"), ("3", "3 - Nacional, conteúdo importado de 40% a 70%"), ("4", "4 - Nacional, processos produtivos básicos"), ("5", "5 - Nacional, conteúdo importado até 40%"), ("6", "6 - Estrangeira (importação direta, sem similar)"), ("7", "7 - Estrangeira (mercado interno, sem similar)"), ("8", "8 - Nacional, conteúdo importado acima de 70%")),
        ["paymentMethodKind"] = Options(("cash", "Dinheiro"), ("pix", "PIX"), ("debit_card", "Cartão de débito"), ("credit_card", "Cartão de crédito"), ("bank_slip", "Boleto"), ("bank_transfer", "Transferência"), ("store_credit", "Crediário"), ("voucher", "Vale"), ("other", "Outro")),
        ["financialAccountKind"] = Options(("cash", "Caixa"), ("checking", "Conta corrente"), ("savings", "Poupança"), ("digital_wallet", "Carteira digital"), ("card_receivables", "Recebíveis de cartão"), ("investment", "Investimento")),
        ["financialCategoryKind"] = Options(("income", "Receita"), ("expense", "Despesa")),
        ["dreGroup"] = Options(("gross_revenue", "Receita bruta"), ("deductions", "Deduções da receita"), ("cogs", "Custo das mercadorias vendidas"), ("operating_expenses", "Despesas operacionais"), ("financial_income", "Receitas financeiras"), ("financial_expenses", "Despesas financeiras"), ("other", "Outros")),
        ["inventoryScope"] = Options(("full", "Todos os produtos"), ("category", "Uma categoria"), ("selected", "Produtos escolhidos")),
        ["stockAdjustmentReason"] = Options(("adjustment", "Ajuste"), ("loss", "Perda"), ("internal_use", "Uso interno"), ("initial", "Saldo inicial")),
        ["stockMovementReason"] = Options(("initial", "Saldo inicial"), ("purchase", "Compra"), ("sale", "Venda"), ("sale_return", "Devolução de venda"), ("service_order", "Ordem de serviço"), ("service_order_return", "Devolução de OS"), ("adjustment", "Ajuste"), ("transfer_in", "Transferência (entrada)"), ("transfer_out", "Transferência (saída)"), ("inventory", "Inventário"), ("loss", "Perda"), ("internal_use", "Uso interno"), ("reversal", "Estorno")),
        ["stockTransferStatus"] = Options(("draft", "Rascunho"), ("completed", "Concluída"), ("cancelled", "Cancelada")),
        ["inventoryCountStatus"] = Options(("open", "Aberto"), ("counting", "Em contagem"), ("closed", "Fechado"), ("cancelled", "Cancelado")),
        ["purchaseOrderStatus"] = Options(("draft", "Rascunho"), ("sent", "Enviado"), ("partially_received", "Recebido em parte"), ("received", "Recebido"), ("cancelled", "Cancelado")),
        ["purchaseReceiptStatus"] = Options(("draft", "Rascunho"), ("confirmed", "Confirmado"), ("cancelled", "Cancelado")),
        ["salesChannel"] = Options(("counter", "Balcão"), ("pos", "PDV"), ("mobile", "Celular"), ("phone", "Telefone"), ("online", "Online"), ("field", "Externa")),
        ["salesOrderStatus"] = Options(("draft", "Rascunho"), ("quote", "Orçamento"), ("confirmed", "Confirmada"), ("completed", "Concluída"), ("cancelled", "Cancelada"), ("expired", "Expirado")),
        ["cashSessionStatus"] = Options(("open", "Aberto"), ("closed", "Fechado")),
        ["financialTitleKind"] = Options(("receivable", "A receber"), ("payable", "A pagar")),
        ["financialTitleStatus"] = Options(("open", "Em aberto"), ("partial", "Pago em parte"), ("paid", "Pago"), ("cancelled", "Cancelado")),
        ["financialInstallmentStatus"] = Options(("open", "Em aberto"), ("partial", "Paga em parte"), ("paid", "Paga"), ("cancelled", "Cancelada")),
        ["financialTransactionKind"] = Options(("settlement", "Baixa"), ("manual", "Lançamento avulso"), ("transfer", "Transferência"), ("cash_opening", "Abertura de caixa"), ("cash_withdrawal", "Sangria"), ("cash_supply", "Suprimento"), ("cash_closing_adjustment", "Diferença de caixa"), ("fee", "Taxa"), ("reversal", "Estorno")),
        ["serviceOrderStatus"] = Options(("open", "Aberta"), ("diagnosing", "Em diagnóstico"), ("awaiting_approval", "Aguardando aprovação"), ("approved", "Aprovada"), ("in_progress", "Em execução"), ("awaiting_parts", "Aguardando peças"), ("completed", "Concluída"), ("delivered", "Entregue"), ("cancelled", "Cancelada")),
        ["serviceOrderPriority"] = Options(("low", "Baixa"), ("normal", "Normal"), ("high", "Alta"), ("urgent", "Urgente")),
        ["serviceLocation"] = Options(("in_store", "Na loja"), ("on_site", "No cliente"), ("remote", "Remoto")),
        ["approvalChannel"] = Options(("presencial", "Presencial"), ("whatsapp", "WhatsApp"), ("telefone", "Telefone"), ("email", "E-mail")),
        ["state"] = Options(("AC", "Acre"), ("AL", "Alagoas"), ("AP", "Amapá"), ("AM", "Amazonas"), ("BA", "Bahia"), ("CE", "Ceará"), ("DF", "Distrito Federal"), ("ES", "Espírito Santo"), ("GO", "Goiás"), ("MA", "Maranhão"), ("MT", "Mato Grosso"), ("MS", "Mato Grosso do Sul"), ("MG", "Minas Gerais"), ("PA", "Pará"), ("PB", "Paraíba"), ("PR", "Paraná"), ("PE", "Pernambuco"), ("PI", "Piauí"), ("RJ", "Rio de Janeiro"), ("RN", "Rio Grande do Norte"), ("RS", "Rio Grande do Sul"), ("RO", "Rondônia"), ("RR", "Roraima"), ("SC", "Santa Catarina"), ("SP", "São Paulo"), ("SE", "Sergipe"), ("TO", "Tocantins")),
    };

    // The label of a value (the value itself when unknown), for the reports
    public static string? Label(string name, string? value)
    {
        if (value is null)
        {
            return null;
        }
        return All.GetValueOrDefault(name)?.FirstOrDefault(o => o.Value == value)?.Label ?? value;
    }

    private static List<Option> Options(params (string Value, string Label)[] pairs) =>
        pairs.Select(p => new Option(p.Value, p.Label)).ToList();
}
