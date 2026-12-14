use serde::Serialize;
use serde_json::{Map, Value};
use utoipa::ToSchema;

#[derive(Debug, Clone, Copy, Serialize, ToSchema)]
pub struct EnumOption {
    pub value: &'static str,
    pub label: &'static str,
}

#[derive(Debug, Clone, Copy)]
pub struct EnumDef {
    pub name: &'static str,
    pub options: &'static [EnumOption],
}

const fn opt(value: &'static str, label: &'static str) -> EnumOption {
    EnumOption { value, label }
}

pub const ENUMS: &[EnumDef] = &[
    EnumDef {
        name: "taxRegime",
        options: &[
            opt("mei", "MEI"),
            opt("simples_nacional", "Simples Nacional"),
            opt("simples_excesso", "Simples Nacional (excesso de sublimite)"),
            opt("lucro_presumido", "Lucro presumido"),
            opt("lucro_real", "Lucro real"),
        ],
    },
    EnumDef {
        name: "membershipStatus",
        options: &[opt("active", "Ativo"), opt("suspended", "Suspenso")],
    },
    EnumDef {
        name: "invitationStatus",
        options: &[
            opt("pending", "Pendente"),
            opt("accepted", "Aceito"),
            opt("revoked", "Revogado"),
            opt("expired", "Expirado"),
        ],
    },
    EnumDef {
        name: "personType",
        options: &[
            opt("individual", "Pessoa física"),
            opt("company", "Pessoa jurídica"),
        ],
    },
    EnumDef {
        name: "ieIndicator",
        options: &[
            opt("contributor", "Contribuinte do ICMS"),
            opt("exempt", "Contribuinte isento"),
            opt("non_contributor", "Não contribuinte"),
        ],
    },
    EnumDef {
        name: "addressKind",
        options: &[
            opt("main", "Principal"),
            opt("billing", "Cobrança"),
            opt("shipping", "Entrega"),
            opt("other", "Outro"),
        ],
    },
    EnumDef {
        name: "productKind",
        options: &[opt("product", "Produto"), opt("service", "Serviço")],
    },
    EnumDef {
        name: "productOrigin",
        options: &[
            opt("0", "0 - Nacional"),
            opt("1", "1 - Estrangeira (importação direta)"),
            opt("2", "2 - Estrangeira (mercado interno)"),
            opt("3", "3 - Nacional, conteúdo importado de 40% a 70%"),
            opt("4", "4 - Nacional, processos produtivos básicos"),
            opt("5", "5 - Nacional, conteúdo importado até 40%"),
            opt("6", "6 - Estrangeira (importação direta, sem similar)"),
            opt("7", "7 - Estrangeira (mercado interno, sem similar)"),
            opt("8", "8 - Nacional, conteúdo importado acima de 70%"),
        ],
    },
    EnumDef {
        name: "paymentMethodKind",
        options: &[
            opt("cash", "Dinheiro"),
            opt("pix", "PIX"),
            opt("debit_card", "Cartão de débito"),
            opt("credit_card", "Cartão de crédito"),
            opt("bank_slip", "Boleto"),
            opt("bank_transfer", "Transferência"),
            opt("store_credit", "Crediário"),
            opt("voucher", "Vale"),
            opt("other", "Outro"),
        ],
    },
    EnumDef {
        name: "financialAccountKind",
        options: &[
            opt("cash", "Caixa"),
            opt("checking", "Conta corrente"),
            opt("savings", "Poupança"),
            opt("digital_wallet", "Carteira digital"),
            opt("card_receivables", "Recebíveis de cartão"),
            opt("investment", "Investimento"),
        ],
    },
    EnumDef {
        name: "financialCategoryKind",
        options: &[opt("income", "Receita"), opt("expense", "Despesa")],
    },
    EnumDef {
        name: "dreGroup",
        options: &[
            opt("gross_revenue", "Receita bruta"),
            opt("deductions", "Deduções da receita"),
            opt("cogs", "Custo das mercadorias vendidas"),
            opt("operating_expenses", "Despesas operacionais"),
            opt("financial_income", "Receitas financeiras"),
            opt("financial_expenses", "Despesas financeiras"),
            opt("other", "Outros"),
        ],
    },
    EnumDef {
        name: "inventoryScope",
        options: &[
            opt("full", "Todos os produtos"),
            opt("category", "Uma categoria"),
            opt("selected", "Produtos escolhidos"),
        ],
    },
    EnumDef {
        name: "stockAdjustmentReason",
        options: &[
            opt("adjustment", "Ajuste"),
            opt("loss", "Perda"),
            opt("internal_use", "Uso interno"),
            opt("initial", "Saldo inicial"),
        ],
    },
    EnumDef {
        name: "stockMovementReason",
        options: &[
            opt("initial", "Saldo inicial"),
            opt("purchase", "Compra"),
            opt("sale", "Venda"),
            opt("sale_return", "Devolução de venda"),
            opt("service_order", "Ordem de serviço"),
            opt("service_order_return", "Devolução de OS"),
            opt("adjustment", "Ajuste"),
            opt("transfer_in", "Transferência (entrada)"),
            opt("transfer_out", "Transferência (saída)"),
            opt("inventory", "Inventário"),
            opt("loss", "Perda"),
            opt("internal_use", "Uso interno"),
            opt("reversal", "Estorno"),
        ],
    },
    EnumDef {
        name: "stockTransferStatus",
        options: &[
            opt("draft", "Rascunho"),
            opt("completed", "Concluída"),
            opt("cancelled", "Cancelada"),
        ],
    },
    EnumDef {
        name: "inventoryCountStatus",
        options: &[
            opt("open", "Aberto"),
            opt("counting", "Em contagem"),
            opt("closed", "Fechado"),
            opt("cancelled", "Cancelado"),
        ],
    },
    EnumDef {
        name: "purchaseOrderStatus",
        options: &[
            opt("draft", "Rascunho"),
            opt("sent", "Enviado"),
            opt("partially_received", "Recebido em parte"),
            opt("received", "Recebido"),
            opt("cancelled", "Cancelado"),
        ],
    },
    EnumDef {
        name: "purchaseReceiptStatus",
        options: &[
            opt("draft", "Rascunho"),
            opt("confirmed", "Confirmado"),
            opt("cancelled", "Cancelado"),
        ],
    },
    EnumDef {
        name: "salesChannel",
        options: &[
            opt("counter", "Balcão"),
            opt("pos", "PDV"),
            opt("mobile", "Celular"),
            opt("phone", "Telefone"),
            opt("online", "Online"),
            opt("field", "Externa"),
        ],
    },
    EnumDef {
        name: "salesOrderStatus",
        options: &[
            opt("draft", "Rascunho"),
            opt("quote", "Orçamento"),
            opt("confirmed", "Confirmada"),
            opt("completed", "Concluída"),
            opt("cancelled", "Cancelada"),
            opt("expired", "Expirado"),
        ],
    },
    EnumDef {
        name: "cashSessionStatus",
        options: &[opt("open", "Aberto"), opt("closed", "Fechado")],
    },
    EnumDef {
        name: "financialTitleKind",
        options: &[opt("receivable", "A receber"), opt("payable", "A pagar")],
    },
    EnumDef {
        name: "financialTitleStatus",
        options: &[
            opt("open", "Em aberto"),
            opt("partial", "Pago em parte"),
            opt("paid", "Pago"),
            opt("cancelled", "Cancelado"),
        ],
    },
    EnumDef {
        name: "financialInstallmentStatus",
        options: &[
            opt("open", "Em aberto"),
            opt("partial", "Paga em parte"),
            opt("paid", "Paga"),
            opt("cancelled", "Cancelada"),
        ],
    },
    EnumDef {
        name: "financialTransactionKind",
        options: &[
            opt("settlement", "Baixa"),
            opt("manual", "Lançamento avulso"),
            opt("transfer", "Transferência"),
            opt("cash_opening", "Abertura de caixa"),
            opt("cash_withdrawal", "Sangria"),
            opt("cash_supply", "Suprimento"),
            opt("cash_closing_adjustment", "Diferença de caixa"),
            opt("fee", "Taxa"),
            opt("reversal", "Estorno"),
        ],
    },
    EnumDef {
        name: "serviceOrderStatus",
        options: &[
            opt("open", "Aberta"),
            opt("diagnosing", "Em diagnóstico"),
            opt("awaiting_approval", "Aguardando aprovação"),
            opt("approved", "Aprovada"),
            opt("in_progress", "Em execução"),
            opt("awaiting_parts", "Aguardando peças"),
            opt("completed", "Concluída"),
            opt("delivered", "Entregue"),
            opt("cancelled", "Cancelada"),
        ],
    },
    EnumDef {
        name: "serviceOrderPriority",
        options: &[
            opt("low", "Baixa"),
            opt("normal", "Normal"),
            opt("high", "Alta"),
            opt("urgent", "Urgente"),
        ],
    },
    EnumDef {
        name: "serviceLocation",
        options: &[
            opt("in_store", "Na loja"),
            opt("on_site", "No cliente"),
            opt("remote", "Remoto"),
        ],
    },
    EnumDef {
        name: "approvalChannel",
        options: &[
            opt("presencial", "Presencial"),
            opt("whatsapp", "WhatsApp"),
            opt("telefone", "Telefone"),
            opt("email", "E-mail"),
        ],
    },
    EnumDef {
        name: "state",
        options: &[
            opt("AC", "Acre"),
            opt("AL", "Alagoas"),
            opt("AP", "Amapá"),
            opt("AM", "Amazonas"),
            opt("BA", "Bahia"),
            opt("CE", "Ceará"),
            opt("DF", "Distrito Federal"),
            opt("ES", "Espírito Santo"),
            opt("GO", "Goiás"),
            opt("MA", "Maranhão"),
            opt("MT", "Mato Grosso"),
            opt("MS", "Mato Grosso do Sul"),
            opt("MG", "Minas Gerais"),
            opt("PA", "Pará"),
            opt("PB", "Paraíba"),
            opt("PR", "Paraná"),
            opt("PE", "Pernambuco"),
            opt("PI", "Piauí"),
            opt("RJ", "Rio de Janeiro"),
            opt("RN", "Rio Grande do Norte"),
            opt("RS", "Rio Grande do Sul"),
            opt("RO", "Rondônia"),
            opt("RR", "Roraima"),
            opt("SC", "Santa Catarina"),
            opt("SP", "São Paulo"),
            opt("SE", "Sergipe"),
            opt("TO", "Tocantins"),
        ],
    },
];

pub fn label<'a>(enum_name: &str, value: &'a str) -> &'a str {
    for def in ENUMS {
        if def.name == enum_name {
            for opt in def.options {
                if opt.value == value {
                    return opt.label;
                }
            }
        }
    }
    value
}

pub fn all_enums_json() -> Value {
    let mut map = Map::with_capacity(ENUMS.len());
    for def in ENUMS {
        let items: Vec<Value> = def
            .options
            .iter()
            .map(|o| serde_json::json!({ "value": o.value, "label": o.label }))
            .collect();
        map.insert(def.name.to_string(), Value::Array(items));
    }
    Value::Object(map)
}
