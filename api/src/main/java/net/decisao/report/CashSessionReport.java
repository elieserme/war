package net.decisao.report;

import java.util.ArrayList;
import java.util.List;
import java.util.Map;

import io.quarkus.security.identity.SecurityIdentity;
import jakarta.ws.rs.NotFoundException;
import net.decisao.sales.CashSession;
import net.decisao.sales.CashSessionResourceV1;

/**
 * Cash closing (04 §12.2): the sales of a session by payment method, and the opening,
 * withdrawals, supplies, expected, declared and difference. The operator of the session,
 * or whoever has cash_sessions.read_all.
 */
final class CashSessionReport extends Report {

    static final String READ_ALL = "cash_sessions.read_all";

    CashSessionReport() {
        super("cash-session", "Fechamento de caixa", "Vendas por forma de pagamento e conferência do dinheiro",
                "fechamento-de-caixa", null, false,
                List.of(Column.text("method", "Forma de pagamento"), Column.money("amount", "Valor")),
                Param.required("sessionId", "Sessão de caixa", P_UUID));
    }

    @Override
    public boolean allowed(SecurityIdentity identity) {
        return identity.hasRole(READ_ALL) || identity.hasRole("cash_sessions.open");
    }

    @Override
    public Data query(Context context) {
        CashSession session = context.em().find(CashSession.class, context.uuid("sessionId"));
        if (session == null || !context.can(READ_ALL) && !session.operatorId.equals(context.userId())) {
            throw new NotFoundException();
        }
        CashSessionResourceV1.Summary summary = CashSessionResourceV1.summaryOf(context.em(), session);
        context.filter("Operador", Sales.userName(context, session.operatorId));
        context.filter("Aberto em", ReportCsv.text(session.openedAt));
        context.filter("Fechado em", session.closedAt == null ? "em aberto" : ReportCsv.text(session.closedAt));
        List<Map<String, Object>> rows = new ArrayList<>();
        summary.methods().forEach(method -> rows.add(row("method", method.name, "amount", method.amount)));
        List<String> notes = new ArrayList<>(List.of(
                "Abertura: " + ReportCsv.money(summary.openingAmount()),
                "Vendas em dinheiro: " + ReportCsv.money(summary.cashSales()),
                "Suprimentos: " + ReportCsv.money(summary.supplies()),
                "Sangrias: " + ReportCsv.money(summary.withdrawals()),
                "Esperado em dinheiro: " + ReportCsv.money(summary.expected())));
        if (session.closingAmountDeclared != null) {
            notes.add("Declarado: " + ReportCsv.money(session.closingAmountDeclared));
            notes.add("Diferença: " + ReportCsv.money(session.difference));
        }
        return new Data(columns(), rows, notes);
    }
}
