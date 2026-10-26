//! The enumerated values of the API with their pt-BR labels (04 §13), so the clients do not
//! repeat them. Each list is in the order the screens show it.

pub const ENUMS: &[(&str, &[(&str, &str)])] = &[
    (
        "taxRegime",
        &[
            ("mei", "MEI"),
            ("simples_nacional", "Simples Nacional"),
            ("simples_excesso", "Simples Nacional (excesso de sublimite)"),
            ("lucro_presumido", "Lucro presumido"),
            ("lucro_real", "Lucro real"),
        ],
    ),
    (
        "membershipStatus",
        &[("active", "Ativo"), ("suspended", "Suspenso")],
    ),
    (
        "invitationStatus",
        &[
            ("pending", "Pendente"),
            ("accepted", "Aceito"),
            ("revoked", "Revogado"),
            ("expired", "Expirado"),
        ],
    ),
    (
        "personType",
        &[
            ("individual", "Pessoa física"),
            ("company", "Pessoa jurídica"),
        ],
    ),
    (
        "ieIndicator",
        &[
            ("contributor", "Contribuinte do ICMS"),
            ("exempt", "Contribuinte isento"),
            ("non_contributor", "Não contribuinte"),
        ],
    ),
    (
        "addressKind",
        &[
            ("main", "Principal"),
            ("billing", "Cobrança"),
            ("shipping", "Entrega"),
            ("other", "Outro"),
        ],
    ),
    (
        "productKind",
        &[("product", "Produto"), ("service", "Serviço")],
    ),
    (
        "productOrigin",
        &[
            ("0", "0 - Nacional"),
            ("1", "1 - Estrangeira (importação direta)"),
            ("2", "2 - Estrangeira (mercado interno)"),
            ("3", "3 - Nacional, conteúdo importado de 40% a 70%"),
            ("4", "4 - Nacional, processos produtivos básicos"),
            ("5", "5 - Nacional, conteúdo importado até 40%"),
            ("6", "6 - Estrangeira (importação direta, sem similar)"),
            ("7", "7 - Estrangeira (mercado interno, sem similar)"),
            ("8", "8 - Nacional, conteúdo importado acima de 70%"),
        ],
    ),
    (
        "paymentMethodKind",
        &[
            ("cash", "Dinheiro"),
            ("pix", "PIX"),
            ("debit_card", "Cartão de débito"),
            ("credit_card", "Cartão de crédito"),
            ("bank_slip", "Boleto"),
            ("bank_transfer", "Transferência"),
            ("store_credit", "Crediário"),
            ("voucher", "Vale"),
            ("other", "Outro"),
        ],
    ),
    (
        "financialAccountKind",
        &[
            ("cash", "Caixa"),
            ("checking", "Conta corrente"),
            ("savings", "Poupança"),
            ("digital_wallet", "Carteira digital"),
            ("card_receivables", "Recebíveis de cartão"),
            ("investment", "Investimento"),
        ],
    ),
    (
        "financialCategoryKind",
        &[("income", "Receita"), ("expense", "Despesa")],
    ),
    (
        "dreGroup",
        &[
            ("gross_revenue", "Receita bruta"),
            ("deductions", "Deduções da receita"),
            ("cogs", "Custo das mercadorias vendidas"),
            ("operating_expenses", "Despesas operacionais"),
            ("financial_income", "Receitas financeiras"),
            ("financial_expenses", "Despesas financeiras"),
            ("other", "Outros"),
        ],
    ),
    (
        "inventoryScope",
        &[
            ("full", "Todos os produtos"),
            ("category", "Uma categoria"),
            ("selected", "Produtos escolhidos"),
        ],
    ),
    (
        "stockAdjustmentReason",
        &[
            ("adjustment", "Ajuste"),
            ("loss", "Perda"),
            ("internal_use", "Uso interno"),
            ("initial", "Saldo inicial"),
        ],
    ),
    (
        "stockMovementReason",
        &[
            ("initial", "Saldo inicial"),
            ("purchase", "Compra"),
            ("sale", "Venda"),
            ("sale_return", "Devolução de venda"),
            ("service_order", "Ordem de serviço"),
            ("service_order_return", "Devolução de OS"),
            ("adjustment", "Ajuste"),
            ("transfer_in", "Transferência (entrada)"),
            ("transfer_out", "Transferência (saída)"),
            ("inventory", "Inventário"),
            ("loss", "Perda"),
            ("internal_use", "Uso interno"),
            ("reversal", "Estorno"),
        ],
    ),
    (
        "stockTransferStatus",
        &[
            ("draft", "Rascunho"),
            ("completed", "Concluída"),
            ("cancelled", "Cancelada"),
        ],
    ),
    (
        "inventoryCountStatus",
        &[
            ("open", "Aberto"),
            ("counting", "Em contagem"),
            ("closed", "Fechado"),
            ("cancelled", "Cancelado"),
        ],
    ),
    (
        "purchaseOrderStatus",
        &[
            ("draft", "Rascunho"),
            ("sent", "Enviado"),
            ("partially_received", "Recebido em parte"),
            ("received", "Recebido"),
            ("cancelled", "Cancelado"),
        ],
    ),
    (
        "purchaseReceiptStatus",
        &[
            ("draft", "Rascunho"),
            ("confirmed", "Confirmado"),
            ("cancelled", "Cancelado"),
        ],
    ),
    (
        "salesChannel",
        &[
            ("counter", "Balcão"),
            ("pos", "PDV"),
            ("mobile", "Celular"),
            ("phone", "Telefone"),
            ("online", "Online"),
            ("field", "Externa"),
        ],
    ),
    (
        "salesOrderStatus",
        &[
            ("draft", "Rascunho"),
            ("quote", "Orçamento"),
            ("confirmed", "Confirmada"),
            ("completed", "Concluída"),
            ("cancelled", "Cancelada"),
            ("expired", "Expirado"),
        ],
    ),
    (
        "cashSessionStatus",
        &[("open", "Aberto"), ("closed", "Fechado")],
    ),
    (
        "financialTitleKind",
        &[("receivable", "A receber"), ("payable", "A pagar")],
    ),
    (
        "financialTitleStatus",
        &[
            ("open", "Em aberto"),
            ("partial", "Pago em parte"),
            ("paid", "Pago"),
            ("cancelled", "Cancelado"),
        ],
    ),
    (
        "financialInstallmentStatus",
        &[
            ("open", "Em aberto"),
            ("partial", "Paga em parte"),
            ("paid", "Paga"),
            ("cancelled", "Cancelada"),
        ],
    ),
    (
        "financialTransactionKind",
        &[
            ("settlement", "Baixa"),
            ("manual", "Lançamento avulso"),
            ("transfer", "Transferência"),
            ("cash_opening", "Abertura de caixa"),
            ("cash_withdrawal", "Sangria"),
            ("cash_supply", "Suprimento"),
            ("cash_closing_adjustment", "Diferença de caixa"),
            ("fee", "Taxa"),
            ("reversal", "Estorno"),
        ],
    ),
    (
        "serviceOrderStatus",
        &[
            ("open", "Aberta"),
            ("diagnosing", "Em diagnóstico"),
            ("awaiting_approval", "Aguardando aprovação"),
            ("approved", "Aprovada"),
            ("in_progress", "Em execução"),
            ("awaiting_parts", "Aguardando peças"),
            ("completed", "Concluída"),
            ("delivered", "Entregue"),
            ("cancelled", "Cancelada"),
        ],
    ),
    (
        "serviceOrderPriority",
        &[
            ("low", "Baixa"),
            ("normal", "Normal"),
            ("high", "Alta"),
            ("urgent", "Urgente"),
        ],
    ),
    (
        "serviceLocation",
        &[
            ("in_store", "Na loja"),
            ("on_site", "No cliente"),
            ("remote", "Remoto"),
        ],
    ),
    (
        "approvalChannel",
        &[
            ("presencial", "Presencial"),
            ("whatsapp", "WhatsApp"),
            ("telefone", "Telefone"),
            ("email", "E-mail"),
        ],
    ),
    (
        "state",
        &[
            ("AC", "Acre"),
            ("AL", "Alagoas"),
            ("AP", "Amapá"),
            ("AM", "Amazonas"),
            ("BA", "Bahia"),
            ("CE", "Ceará"),
            ("DF", "Distrito Federal"),
            ("ES", "Espírito Santo"),
            ("GO", "Goiás"),
            ("MA", "Maranhão"),
            ("MT", "Mato Grosso"),
            ("MS", "Mato Grosso do Sul"),
            ("MG", "Minas Gerais"),
            ("PA", "Pará"),
            ("PB", "Paraíba"),
            ("PR", "Paraná"),
            ("PE", "Pernambuco"),
            ("PI", "Piauí"),
            ("RJ", "Rio de Janeiro"),
            ("RN", "Rio Grande do Norte"),
            ("RS", "Rio Grande do Sul"),
            ("RO", "Rondônia"),
            ("RR", "Roraima"),
            ("SC", "Santa Catarina"),
            ("SP", "São Paulo"),
            ("SE", "Sergipe"),
            ("TO", "Tocantins"),
        ],
    ),
];

/// The label of a value (the value itself when unknown), for the reports
pub fn label<'a>(name: &str, value: &'a str) -> &'a str {
    ENUMS
        .iter()
        .find(|(n, _)| *n == name)
        .and_then(|(_, options)| options.iter().find(|(v, _)| *v == value))
        .map(|(_, label)| *label)
        .unwrap_or(value)
}

/// The values of an enum
pub fn values(name: &str) -> Vec<&'static str> {
    ENUMS
        .iter()
        .find(|(n, _)| *n == name)
        .map(|(_, options)| options.iter().map(|(v, _)| *v).collect())
        .unwrap_or_default()
}

/// GET /v1/enums: {name: [{value, label}]}
pub fn all() -> serde_json::Value {
    let mut map = serde_json::Map::new();
    for (name, options) in ENUMS {
        let list = options
            .iter()
            .map(|(value, label)| serde_json::json!({"value": value, "label": label}))
            .collect();
        map.insert(name.to_string(), serde_json::Value::Array(list));
    }
    serde_json::Value::Object(map)
}
