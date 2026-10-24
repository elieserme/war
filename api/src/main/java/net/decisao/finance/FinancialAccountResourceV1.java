package net.decisao.finance;

import java.math.BigDecimal;
import java.time.LocalDate;
import java.util.List;
import java.util.UUID;

import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import io.quarkus.runtime.annotations.RegisterForReflection;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.NotFoundException;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import jakarta.ws.rs.QueryParam;
import net.decisao.custom.CustomPermissions;
import net.decisao.custom.CustomBaseResource;
import net.decisao.custom.CustomProblem;
import net.decisao.store.Store;

@Path("/v1/financial-accounts")
@Tag(name = "Financial account (v1)", description = "Cash, bank and wallet accounts")
public class FinancialAccountResourceV1 extends CustomBaseResource<FinancialAccount> {

    public FinancialAccountResourceV1() {
        super(FinancialAccount.class, "financial_accounts");
    }

    @Override
    protected List<String> searchFields() {
        return List.of("name", "bankName");
    }

    /**
     * The current balance starts at the opening balance and moves with the transactions;
     * the opening balance only changes while the account has none.
     */
    @Override
    protected void validate(FinancialAccount entity, FinancialAccount existing) {
        if (entity.storeId != null && em().find(Store.class, entity.storeId) == null) {
            throw CustomProblem.validation("storeId", "Loja não encontrada.");
        }
        if (existing == null) {
            entity.currentBalance = entity.openingBalance;
            return;
        }
        if (entity.openingBalance.compareTo(existing.openingBalance) != 0 && hasTransactions(existing.id)) {
            throw CustomProblem.validation("openingBalance",
                    "A conta já tem lançamentos: o saldo inicial não pode mais mudar.");
        }
        entity.currentBalance = existing.currentBalance.add(entity.openingBalance.subtract(existing.openingBalance));
    }

    private boolean hasTransactions(UUID id) {
        return em().createQuery("select count(t) from FinancialTransaction t where t.accountId = :id", Long.class)
                .setParameter("id", id).getSingleResult() > 0;
    }

    @RegisterForReflection
    public record Statement(UUID accountId, String name, LocalDate dateFrom, LocalDate dateTo,
            BigDecimal openingBalance, BigDecimal credits, BigDecimal debits, BigDecimal closingBalance,
            List<FinancialTransaction> transactions) {
    }

    /**
     * The statement of the days (the last 30 by default): the balance before them, the
     * entries by date and the balance at the end.
     */
    @GET
    @Path("/{id}/statement")
    @Operation(summary = "Statement", description = "Opening balance, entries and closing balance of the dates")
    public Statement statement(@PathParam("id") UUID id, @QueryParam("dateFrom") LocalDate dateFrom,
            @QueryParam("dateTo") LocalDate dateTo) {
        CustomPermissions.require(identity(), "financial_transactions.read");
        FinancialAccount account = em().find(FinancialAccount.class, id);
        if (account == null) {
            throw new NotFoundException();
        }
        LocalDate to = dateTo == null ? Finance.today() : dateTo;
        LocalDate from = dateFrom == null ? to.minusDays(29) : dateFrom;
        if (from.isAfter(to)) {
            throw CustomProblem.validation("dateFrom", "A data inicial deve ser até a final.");
        }
        BigDecimal before = em().createQuery("select coalesce(sum(case when t.direction = 'credit' then t.amount"
                + " else -t.amount end), 0) from FinancialTransaction t where t.accountId = :id"
                + " and t.transactionDate < :from", BigDecimal.class)
                .setParameter("id", id).setParameter("from", from).getSingleResult();
        List<FinancialTransaction> transactions = em().createQuery("from FinancialTransaction where accountId = :id"
                + " and transactionDate between :from and :to order by transactionDate, id", FinancialTransaction.class)
                .setParameter("id", id).setParameter("from", from).setParameter("to", to).getResultList();
        BigDecimal credits = BigDecimal.ZERO;
        BigDecimal debits = BigDecimal.ZERO;
        for (FinancialTransaction each : transactions) {
            if (FinancialTransaction.CREDIT.equals(each.direction)) {
                credits = credits.add(each.amount);
            } else {
                debits = debits.add(each.amount);
            }
        }
        BigDecimal opening = account.openingBalance.add(before).setScale(2);
        return new Statement(id, account.name, from, to, opening, credits.setScale(2), debits.setScale(2),
                opening.add(credits).subtract(debits), transactions);
    }
}
