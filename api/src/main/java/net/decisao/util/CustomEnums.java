package net.decisao.util;

import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

import io.quarkus.runtime.annotations.RegisterForReflection;

/**
 * The enumerated values of the API with their pt-BR labels (04 §13), so the clients do not
 * repeat them. Each list is in the order the screens show it. A new enum of an entity
 * (the @Pattern of its field) is added here too; EnumsTest checks they match.
 */
public final class CustomEnums {

    @RegisterForReflection
    public record Option(String value, String label) {
    }

    public static final Map<String, List<Option>> ALL = build();

    private CustomEnums() {
    }

    private static Map<String, List<Option>> build() {
        Map<String, List<Option>> all = new LinkedHashMap<>();
        all.put("taxRegime", options("mei", "MEI", "simples_nacional", "Simples Nacional",
                "simples_excesso", "Simples Nacional (excesso de sublimite)", "lucro_presumido", "Lucro presumido",
                "lucro_real", "Lucro real"));
        all.put("membershipStatus", options("active", "Ativo", "suspended", "Suspenso"));
        all.put("invitationStatus", options("pending", "Pendente", "accepted", "Aceito", "revoked", "Revogado",
                "expired", "Expirado"));
        all.put("personType", options("individual", "Pessoa física", "company", "Pessoa jurídica"));
        all.put("ieIndicator", options("contributor", "Contribuinte do ICMS", "exempt", "Contribuinte isento",
                "non_contributor", "Não contribuinte"));
        all.put("addressKind", options("main", "Principal", "billing", "Cobrança", "shipping", "Entrega",
                "other", "Outro"));
        all.put("productKind", options("product", "Produto", "service", "Serviço"));
        all.put("productOrigin", options("0", "0 - Nacional", "1", "1 - Estrangeira (importação direta)",
                "2", "2 - Estrangeira (mercado interno)", "3", "3 - Nacional, conteúdo importado de 40% a 70%",
                "4", "4 - Nacional, processos produtivos básicos", "5", "5 - Nacional, conteúdo importado até 40%",
                "6", "6 - Estrangeira (importação direta, sem similar)",
                "7", "7 - Estrangeira (mercado interno, sem similar)", "8", "8 - Nacional, conteúdo importado acima de 70%"));
        all.put("paymentMethodKind", options("cash", "Dinheiro", "pix", "PIX", "debit_card", "Cartão de débito",
                "credit_card", "Cartão de crédito", "bank_slip", "Boleto", "bank_transfer", "Transferência",
                "store_credit", "Crediário", "voucher", "Vale", "other", "Outro"));
        all.put("financialAccountKind", options("cash", "Caixa", "checking", "Conta corrente", "savings",
                "Poupança", "digital_wallet", "Carteira digital", "card_receivables", "Recebíveis de cartão",
                "investment", "Investimento"));
        all.put("financialCategoryKind", options("income", "Receita", "expense", "Despesa"));
        all.put("dreGroup", options("gross_revenue", "Receita bruta", "deductions", "Deduções da receita",
                "cogs", "Custo das mercadorias vendidas", "operating_expenses", "Despesas operacionais",
                "financial_income", "Receitas financeiras", "financial_expenses", "Despesas financeiras",
                "other", "Outros"));
        all.put("inventoryScope", options("full", "Todos os produtos", "category", "Uma categoria",
                "selected", "Produtos escolhidos"));
        all.put("stockAdjustmentReason", options("adjustment", "Ajuste", "loss", "Perda", "internal_use",
                "Uso interno", "initial", "Saldo inicial"));
        all.put("stockMovementReason", options("initial", "Saldo inicial", "purchase", "Compra", "sale", "Venda",
                "sale_return", "Devolução de venda", "service_order", "Ordem de serviço", "service_order_return",
                "Devolução de OS", "adjustment", "Ajuste", "transfer_in", "Transferência (entrada)", "transfer_out",
                "Transferência (saída)", "inventory", "Inventário", "loss", "Perda", "internal_use", "Uso interno",
                "reversal", "Estorno"));
        all.put("stockTransferStatus", options("draft", "Rascunho", "completed", "Concluída", "cancelled", "Cancelada"));
        all.put("inventoryCountStatus", options("open", "Aberto", "counting", "Em contagem", "closed", "Fechado",
                "cancelled", "Cancelado"));
        all.put("purchaseOrderStatus", options("draft", "Rascunho", "sent", "Enviado", "partially_received",
                "Recebido em parte", "received", "Recebido", "cancelled", "Cancelado"));
        all.put("purchaseReceiptStatus", options("draft", "Rascunho", "confirmed", "Confirmado", "cancelled",
                "Cancelado"));
        all.put("salesChannel", options("counter", "Balcão", "pos", "PDV", "mobile", "Celular", "phone", "Telefone",
                "online", "Online", "field", "Externa"));
        all.put("salesOrderStatus", options("draft", "Rascunho", "quote", "Orçamento", "confirmed", "Confirmada",
                "completed", "Concluída", "cancelled", "Cancelada", "expired", "Expirado"));
        all.put("cashSessionStatus", options("open", "Aberto", "closed", "Fechado"));
        all.put("financialTitleKind", options("receivable", "A receber", "payable", "A pagar"));
        all.put("financialTitleStatus", options("open", "Em aberto", "partial", "Pago em parte", "paid", "Pago",
                "cancelled", "Cancelado"));
        all.put("financialInstallmentStatus", options("open", "Em aberto", "partial", "Paga em parte", "paid", "Paga",
                "cancelled", "Cancelada"));
        all.put("financialTransactionKind", options("settlement", "Baixa", "manual", "Lançamento avulso", "transfer",
                "Transferência", "cash_opening", "Abertura de caixa", "cash_withdrawal", "Sangria", "cash_supply",
                "Suprimento", "cash_closing_adjustment", "Diferença de caixa", "fee", "Taxa", "reversal", "Estorno"));
        all.put("serviceOrderStatus", options("open", "Aberta", "diagnosing", "Em diagnóstico", "awaiting_approval",
                "Aguardando aprovação", "approved", "Aprovada", "in_progress", "Em execução", "awaiting_parts",
                "Aguardando peças", "completed", "Concluída", "delivered", "Entregue", "cancelled", "Cancelada"));
        all.put("serviceOrderPriority", options("low", "Baixa", "normal", "Normal", "high", "Alta", "urgent", "Urgente"));
        all.put("serviceLocation", options("in_store", "Na loja", "on_site", "No cliente", "remote", "Remoto"));
        all.put("approvalChannel", options("presencial", "Presencial", "whatsapp", "WhatsApp", "telefone", "Telefone",
                "email", "E-mail"));
        all.put("state", options("AC", "Acre", "AL", "Alagoas", "AP", "Amapá", "AM", "Amazonas", "BA", "Bahia",
                "CE", "Ceará", "DF", "Distrito Federal", "ES", "Espírito Santo", "GO", "Goiás", "MA", "Maranhão",
                "MT", "Mato Grosso", "MS", "Mato Grosso do Sul", "MG", "Minas Gerais", "PA", "Pará", "PB", "Paraíba",
                "PR", "Paraná", "PE", "Pernambuco", "PI", "Piauí", "RJ", "Rio de Janeiro", "RN", "Rio Grande do Norte",
                "RS", "Rio Grande do Sul", "RO", "Rondônia", "RR", "Roraima", "SC", "Santa Catarina", "SP", "São Paulo",
                "SE", "Sergipe", "TO", "Tocantins"));
        return all;
    }

    // The label of a value (the value itself when unknown), for the reports
    public static String label(String name, String value) {
        if (value == null) {
            return null;
        }
        return ALL.getOrDefault(name, List.of()).stream().filter(option -> option.value().equals(value))
                .map(Option::label).findFirst().orElse(value);
    }

    // value, label, value, label, ...
    static List<Option> options(String... pairs) {
        Option[] options = new Option[pairs.length / 2];
        for (int i = 0; i < pairs.length; i += 2) {
            options[i / 2] = new Option(pairs[i], pairs[i + 1]);
        }
        return List.of(options);
    }
}
