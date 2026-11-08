//! The enumerated values of the API with their pt-BR labels (04 §13), in the order the
//! screens show them

pub struct Enum {
    pub name: &'static str,
    pub options: &'static [(&'static str, &'static str)],
}

pub const ENUMS: &[Enum] = &[
    Enum { name: "taxRegime", options: &[("mei", "MEI"), ("simples_nacional", "Simples Nacional"), ("simples_excesso", "Simples Nacional (excesso de sublimite)"), ("lucro_presumido", "Lucro presumido"), ("lucro_real", "Lucro real")] },
    Enum { name: "membershipStatus", options: &[("active", "Ativo"), ("suspended", "Suspenso")] },
    Enum { name: "invitationStatus", options: &[("pending", "Pendente"), ("accepted", "Aceito"), ("revoked", "Revogado"), ("expired", "Expirado")] },
    Enum { name: "personType", options: &[("individual", "Pessoa física"), ("company", "Pessoa jurídica")] },
    Enum { name: "ieIndicator", options: &[("contributor", "Contribuinte do ICMS"), ("exempt", "Contribuinte isento"), ("non_contributor", "Não contribuinte")] },
    Enum { name: "addressKind", options: &[("main", "Principal"), ("billing", "Cobrança"), ("shipping", "Entrega"), ("other", "Outro")] },
    Enum { name: "productKind", options: &[("product", "Produto"), ("service", "Serviço")] },
    Enum { name: "productOrigin", options: &[("0", "0 - Nacional"), ("1", "1 - Estrangeira (importação direta)"), ("2", "2 - Estrangeira (mercado interno)"), ("3", "3 - Nacional, conteúdo importado de 40% a 70%"), ("4", "4 - Nacional, processos produtivos básicos"), ("5", "5 - Nacional, conteúdo importado até 40%"), ("6", "6 - Estrangeira (importação direta, sem similar)"), ("7", "7 - Estrangeira (mercado interno, sem similar)"), ("8", "8 - Nacional, conteúdo importado acima de 70%")] },
    Enum { name: "paymentMethodKind", options: &[("cash", "Dinheiro"), ("pix", "PIX"), ("debit_card", "Cartão de débito"), ("credit_card", "Cartão de crédito"), ("bank_slip", "Boleto"), ("bank_transfer", "Transferência"), ("store_credit", "Crediário"), ("voucher", "Vale"), ("other", "Outro")] },
    Enum { name: "financialAccountKind", options: &[("cash", "Caixa"), ("checking", "Conta corrente"), ("savings", "Poupança"), ("digital_wallet", "Carteira digital"), ("card_receivables", "Recebíveis de cartão"), ("investment", "Investimento")] },
    Enum { name: "financialCategoryKind", options: &[("income", "Receita"), ("expense", "Despesa")] },
    Enum { name: "dreGroup", options: &[("gross_revenue", "Receita bruta"), ("deductions", "Deduções da receita"), ("cogs", "Custo das mercadorias vendidas"), ("operating_expenses", "Despesas operacionais"), ("financial_income", "Receitas financeiras"), ("financial_expenses", "Despesas financeiras"), ("other", "Outros")] },
    Enum { name: "inventoryScope", options: &[("full", "Todos os produtos"), ("category", "Uma categoria"), ("selected", "Produtos escolhidos")] },
    Enum { name: "stockAdjustmentReason", options: &[("adjustment", "Ajuste"), ("loss", "Perda"), ("internal_use", "Uso interno"), ("initial", "Saldo inicial")] },
    Enum { name: "stockMovementReason", options: &[("initial", "Saldo inicial"), ("purchase", "Compra"), ("sale", "Venda"), ("sale_return", "Devolução de venda"), ("service_order", "Ordem de serviço"), ("service_order_return", "Devolução de OS"), ("adjustment", "Ajuste"), ("transfer_in", "Transferência (entrada)"), ("transfer_out", "Transferência (saída)"), ("inventory", "Inventário"), ("loss", "Perda"), ("internal_use", "Uso interno"), ("reversal", "Estorno")] },
    Enum { name: "stockTransferStatus", options: &[("draft", "Rascunho"), ("completed", "Concluída"), ("cancelled", "Cancelada")] },
    Enum { name: "inventoryCountStatus", options: &[("open", "Aberto"), ("counting", "Em contagem"), ("closed", "Fechado"), ("cancelled", "Cancelado")] },
    Enum { name: "purchaseOrderStatus", options: &[("draft", "Rascunho"), ("sent", "Enviado"), ("partially_received", "Recebido em parte"), ("received", "Recebido"), ("cancelled", "Cancelado")] },
    Enum { name: "purchaseReceiptStatus", options: &[("draft", "Rascunho"), ("confirmed", "Confirmado"), ("cancelled", "Cancelado")] },
    Enum { name: "salesChannel", options: &[("counter", "Balcão"), ("pos", "PDV"), ("mobile", "Celular"), ("phone", "Telefone"), ("online", "Online"), ("field", "Externa")] },
    Enum { name: "salesOrderStatus", options: &[("draft", "Rascunho"), ("quote", "Orçamento"), ("confirmed", "Confirmada"), ("completed", "Concluída"), ("cancelled", "Cancelada"), ("expired", "Expirado")] },
    Enum { name: "cashSessionStatus", options: &[("open", "Aberto"), ("closed", "Fechado")] },
    Enum { name: "financialTitleKind", options: &[("receivable", "A receber"), ("payable", "A pagar")] },
    Enum { name: "financialTitleStatus", options: &[("open", "Em aberto"), ("partial", "Pago em parte"), ("paid", "Pago"), ("cancelled", "Cancelado")] },
    Enum { name: "financialInstallmentStatus", options: &[("open", "Em aberto"), ("partial", "Paga em parte"), ("paid", "Paga"), ("cancelled", "Cancelada")] },
    Enum { name: "financialTransactionKind", options: &[("settlement", "Baixa"), ("manual", "Lançamento avulso"), ("transfer", "Transferência"), ("cash_opening", "Abertura de caixa"), ("cash_withdrawal", "Sangria"), ("cash_supply", "Suprimento"), ("cash_closing_adjustment", "Diferença de caixa"), ("fee", "Taxa"), ("reversal", "Estorno")] },
    Enum { name: "serviceOrderStatus", options: &[("open", "Aberta"), ("diagnosing", "Em diagnóstico"), ("awaiting_approval", "Aguardando aprovação"), ("approved", "Aprovada"), ("in_progress", "Em execução"), ("awaiting_parts", "Aguardando peças"), ("completed", "Concluída"), ("delivered", "Entregue"), ("cancelled", "Cancelada")] },
    Enum { name: "serviceOrderPriority", options: &[("low", "Baixa"), ("normal", "Normal"), ("high", "Alta"), ("urgent", "Urgente")] },
    Enum { name: "serviceLocation", options: &[("in_store", "Na loja"), ("on_site", "No cliente"), ("remote", "Remoto")] },
    Enum { name: "approvalChannel", options: &[("presencial", "Presencial"), ("whatsapp", "WhatsApp"), ("telefone", "Telefone"), ("email", "E-mail")] },
    Enum { name: "state", options: &[("AC", "Acre"), ("AL", "Alagoas"), ("AP", "Amapá"), ("AM", "Amazonas"), ("BA", "Bahia"), ("CE", "Ceará"), ("DF", "Distrito Federal"), ("ES", "Espírito Santo"), ("GO", "Goiás"), ("MA", "Maranhão"), ("MT", "Mato Grosso"), ("MS", "Mato Grosso do Sul"), ("MG", "Minas Gerais"), ("PA", "Pará"), ("PB", "Paraíba"), ("PR", "Paraná"), ("PE", "Pernambuco"), ("PI", "Piauí"), ("RJ", "Rio de Janeiro"), ("RN", "Rio Grande do Norte"), ("RS", "Rio Grande do Sul"), ("RO", "Rondônia"), ("RR", "Roraima"), ("SC", "Santa Catarina"), ("SP", "São Paulo"), ("SE", "Sergipe"), ("TO", "Tocantins")] },
];

/// The options of an enum; none for an unknown one
pub fn values(name: &str) -> Vec<&'static str> {
    ENUMS.iter().find(|e| e.name == name).map(|e| e.options.iter().map(|o| o.0).collect()).unwrap_or_default()
}

/// The label of a value; the value itself when unknown
pub fn label(name: &str, value: &str) -> String {
    ENUMS.iter().find(|e| e.name == name).and_then(|e| e.options.iter().find(|o| o.0 == value)).map_or_else(|| value.to_string(), |o| o.1.to_string())
}
