package net.decisao.report;

import java.math.BigDecimal;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;

import net.decisao.custom.CustomWhere;
import net.decisao.partner.Partner;
import net.decisao.util.CustomEnums;

/**
 * Payables or receivables (04 §12.2): the installments due in the period with partner,
 * document, amount, paid and balance, grouped by status with their subtotals. The
 * cancelled ones only when asked for.
 */
final class FinancialTitlesReport extends Report {

    // In the order of the groups
    static final List<String> STATUSES = List.of("open", "partial", "paid", "cancelled");

    FinancialTitlesReport() {
        super("financial-titles", "Contas a pagar e receber", "Parcelas por vencimento, com totais por situação",
                "contas", "reports.financial", true,
                List.of(Column.of("dueDate", "Vencimento", DATE), Column.text("partner", "Parceiro"),
                        Column.text("code", "Título"), Column.text("document", "Documento"),
                        Column.text("description", "Descrição"), Column.money("amount", "Valor"),
                        Column.money("paid", "Pago"), Column.money("remaining", "Saldo")),
                new Param("kind", "Tipo", P_ENUM, true, null, List.of("receivable", "payable")),
                Param.required("dateFrom", "De", P_DATE), Param.required("dateTo", "Até", P_DATE),
                new Param("status", "Situação", P_ENUM, false, null, STATUSES),
                Param.of("partnerId", "Parceiro", P_UUID));
    }

    @Override
    public boolean grouped() {
        return true;
    }

    @Override
    public String groupLabel() {
        return "Situação";
    }

    @Override
    public Data query(Context context) {
        String kind = context.string("kind");
        context.filter("Tipo", CustomEnums.label("financialTitleKind", kind));
        context.filter("Situação", CustomEnums.label("financialInstallmentStatus", context.string("status")));
        context.filter("Parceiro", context.nameOf(Partner.class, "partnerId", "name"));
        String status = context.string("status");
        CustomWhere where = new CustomWhere()
                .and("t.kind = :kind", "kind", kind)
                .and("i.dueDate >= :from", "from", context.date("dateFrom"))
                .and("i.dueDate <= :to", "to", context.date("dateTo"))
                .and("i.status = :status", "status", status)
                .and(status == null, "i.status <> 'cancelled'")
                .and("t.partnerId = :partner", "partner", context.uuid("partnerId"));
        List<Map<String, Object>> rows = new ArrayList<>();
        for (Object[] each : where.query(context.em(), "select i.status, i.dueDate, p.name, t.code,"
                + " i.installmentNumber, i.installmentsCount, t.documentNumber, t.description, i.amount, i.paidAmount"
                + " from FinancialTitle t join t.installments i left join Partner p on p.id = t.partnerId"
                + " where 1 = 1" + where + " order by case i.status when 'open' then 0 when 'partial' then 1"
                + " when 'paid' then 2 else 3 end, i.dueDate, t.number, i.installmentNumber", Object[].class)
                .getResultList()) {
            BigDecimal amount = (BigDecimal) each[8];
            BigDecimal paid = (BigDecimal) each[9];
            rows.add(row("group", CustomEnums.label("financialInstallmentStatus", (String) each[0]), "dueDate",
                    each[1], "partner", each[2], "code", each[3] + " " + each[4] + "/" + each[5], "document", each[6],
                    "description", each[7], "amount", amount, "paid", paid, "remaining",
                    "cancelled".equals(each[0]) ? BigDecimal.ZERO.setScale(2) : amount.subtract(paid)));
        }
        return new Data(columns(), rows);
    }
}
