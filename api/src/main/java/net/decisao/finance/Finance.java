package net.decisao.finance;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.time.Instant;
import java.time.LocalDate;
import java.time.ZoneId;
import java.util.ArrayList;
import java.util.List;
import java.util.UUID;

import io.quarkus.security.identity.SecurityIdentity;
import jakarta.enterprise.context.ApplicationScoped;
import jakarta.inject.Inject;
import jakarta.persistence.EntityManager;
import jakarta.persistence.LockModeType;
import net.decisao.custom.CustomPermissions;
import net.decisao.custom.CustomProblem;
import net.decisao.custom.CustomSequences;
import net.decisao.payment.PaymentTerm;

/**
 * The only way money moves (04 §11.6): every transaction locks its account until the
 * commit of the caller's transaction, keeps its current balance and records the balance
 * after it. Titles, installments and their settlements and reversals are kept here too.
 */
@ApplicationScoped
public class Finance {

    public static final ZoneId ZONE = ZoneId.of("America/Sao_Paulo");

    // Codes of the seeded chart of accounts (02 §11)
    public static final String SALES_CATEGORY = "1.01";
    public static final String SERVICES_CATEGORY = "1.02";
    public static final String PURCHASES_CATEGORY = "2.01";
    public static final String CARD_FEES_CATEGORY = "2.11";

    public record Due(LocalDate dueDate, BigDecimal amount) {
    }

    /** A settlement of an installment: amount is the principal (null = what is left). */
    public record Settlement(UUID accountId, UUID paymentMethodId, LocalDate paidAt, BigDecimal amount,
            BigDecimal interest, BigDecimal fine, BigDecimal discount, UUID cashSessionId) {
    }

    @Inject
    EntityManager em;

    @Inject
    SecurityIdentity identity;

    @Inject
    CustomSequences sequences;

    public static LocalDate today() {
        return LocalDate.now(ZONE);
    }

    public FinancialAccount requireAccount(UUID accountId, String field) {
        FinancialAccount account = accountId == null ? null : em.find(FinancialAccount.class, accountId);
        if (account == null) {
            throw CustomProblem.validation(field, "Conta financeira não encontrada.");
        }
        if (!account.active) {
            throw CustomProblem.validation(field, "A conta financeira está inativa.");
        }
        return account;
    }

    public FinancialCategory requireCategory(UUID categoryId, String kind, String field) {
        FinancialCategory category = categoryId == null ? null : em.find(FinancialCategory.class, categoryId);
        if (category == null) {
            throw CustomProblem.validation(field, "Categoria financeira não encontrada.");
        }
        if (kind != null && !kind.equals(category.kind)) {
            throw CustomProblem.validation(field, "income".equals(kind)
                    ? "Informe uma categoria de receita."
                    : "Informe uma categoria de despesa.");
        }
        return category;
    }

    // A category of the seed by its code; null when the company removed or recoded it
    public UUID categoryByCode(String code) {
        return em.createQuery("select id from FinancialCategory where code = :code", UUID.class)
                .setParameter("code", code).getResultStream().findFirst().orElse(null);
    }

    /**
     * Posts the transaction on its account: locks the account, moves its current balance
     * and records the balance after. The caller fills the rest.
     */
    public FinancialTransaction post(FinancialTransaction transaction) {
        if (transaction.amount == null || transaction.amount.signum() <= 0) {
            throw CustomProblem.validation("amount", "O valor deve ser maior que zero.");
        }
        FinancialAccount account = em.find(FinancialAccount.class, transaction.accountId,
                LockModeType.PESSIMISTIC_WRITE);
        if (account == null) {
            throw CustomProblem.validation("accountId", "Conta financeira não encontrada.");
        }
        transaction.amount = transaction.amount.setScale(2, RoundingMode.HALF_UP);
        account.currentBalance = account.currentBalance.add(transaction.signed());
        transaction.balanceAfter = account.currentBalance;
        transaction.createdBy = CustomPermissions.userId(identity);
        if (transaction.transactionDate == null) {
            transaction.transactionDate = today();
        }
        em.persist(transaction);
        return transaction;
    }

    public FinancialTransaction post(UUID accountId, String direction, BigDecimal amount, String kind,
            String description) {
        FinancialTransaction transaction = new FinancialTransaction();
        transaction.accountId = accountId;
        transaction.direction = direction;
        transaction.amount = amount;
        transaction.kind = kind;
        transaction.description = description;
        return post(transaction);
    }

    /**
     * The opposite transaction (kind reversal), once; a settlement reopens its installment.
     */
    public FinancialTransaction reverse(FinancialTransaction original, String description) {
        if ("reversal".equals(original.kind)) {
            throw CustomProblem.conflict("not_reversible", "Um estorno não é estornado.");
        }
        if (original.reversedAt != null) {
            throw CustomProblem.conflict("already_reversed", "Este lançamento já foi estornado.");
        }
        FinancialTransaction reversal = new FinancialTransaction();
        reversal.accountId = original.accountId;
        reversal.direction = FinancialTransaction.CREDIT.equals(original.direction)
                ? FinancialTransaction.DEBIT
                : FinancialTransaction.CREDIT;
        reversal.amount = original.amount;
        reversal.description = description == null ? "Estorno: " + original.description : description;
        reversal.categoryId = original.categoryId;
        reversal.costCenterId = original.costCenterId;
        reversal.partnerId = original.partnerId;
        reversal.installmentId = original.installmentId;
        reversal.transferId = original.transferId;
        reversal.cashSessionId = original.cashSessionId;
        reversal.kind = "reversal";
        reversal.reversalOf = original.id;
        post(reversal);
        original.reversedAt = Instant.now();

        if (original.installmentId != null && "settlement".equals(original.kind)) {
            FinancialInstallment installment = em.find(FinancialInstallment.class, original.installmentId,
                    LockModeType.PESSIMISTIC_WRITE);
            installment.paidAmount = installment.paidAmount.subtract(zero(original.principalAmount));
            installment.interestAmount = installment.interestAmount.subtract(zero(original.interestAmount));
            installment.fineAmount = installment.fineAmount.subtract(zero(original.fineAmount));
            installment.discountAmount = installment.discountAmount.subtract(zero(original.discountAmount));
            if (!"cancelled".equals(installment.status)) {
                installment.status = installment.paidAmount.signum() == 0 ? "open" : "partial";
            }
            installment.paidAt = installment.paidAmount.signum() == 0 ? null : installment.paidAt;
            refresh(titleOf(installment));
        }
        return reversal;
    }

    /**
     * Settles (part of) the installment: the principal, plus interest and fine, less the
     * discount, enters (receivable) or leaves (payable) the account in one transaction.
     */
    public FinancialTransaction settle(FinancialInstallment installment, Settlement settlement, String field) {
        FinancialTitle title = titleOf(installment);
        if ("cancelled".equals(title.status) || "cancelled".equals(installment.status)) {
            throw CustomProblem.conflict("invalid_status", "O título " + title.code + " está cancelado.");
        }
        if ("paid".equals(installment.status)) {
            throw CustomProblem.conflict("invalid_status", "A parcela já está paga.");
        }
        requireAccount(settlement.accountId(), field + "accountId");
        BigDecimal remaining = installment.getRemaining();
        BigDecimal principal = settlement.amount() == null ? remaining : settlement.amount();
        BigDecimal interest = zero(settlement.interest());
        BigDecimal fine = zero(settlement.fine());
        BigDecimal discount = zero(settlement.discount());
        if (principal.signum() <= 0 || principal.compareTo(remaining) > 0) {
            throw CustomProblem.validation(field + "amount", "O valor deve ser maior que zero e até "
                    + remaining.toPlainString() + ".");
        }
        BigDecimal paid = principal.add(interest).add(fine).subtract(discount);
        if (paid.signum() <= 0) {
            throw CustomProblem.validation(field + "discount", "O desconto deve ser menor que o valor da baixa.");
        }
        LocalDate paidAt = settlement.paidAt() == null ? today() : settlement.paidAt();
        if (paidAt.isAfter(today())) {
            throw CustomProblem.validation(field + "paidAt", "A data da baixa não pode ser futura.");
        }

        FinancialTransaction transaction = new FinancialTransaction();
        transaction.accountId = settlement.accountId();
        transaction.direction = "receivable".equals(title.kind) ? FinancialTransaction.CREDIT
                : FinancialTransaction.DEBIT;
        transaction.amount = paid;
        transaction.transactionDate = paidAt;
        transaction.description = title.description + " (" + installment.installmentNumber + "/"
                + installment.installmentsCount + ")";
        transaction.categoryId = title.categoryId;
        transaction.costCenterId = title.costCenterId;
        transaction.partnerId = title.partnerId;
        transaction.installmentId = installment.id;
        transaction.principalAmount = principal;
        transaction.interestAmount = interest;
        transaction.fineAmount = fine;
        transaction.discountAmount = discount;
        transaction.cashSessionId = settlement.cashSessionId();
        transaction.kind = "settlement";
        post(transaction);

        installment.paidAmount = installment.paidAmount.add(principal);
        installment.interestAmount = installment.interestAmount.add(interest);
        installment.fineAmount = installment.fineAmount.add(fine);
        installment.discountAmount = installment.discountAmount.add(discount);
        installment.status = installment.paidAmount.compareTo(installment.amount) >= 0 ? "paid" : "partial";
        installment.paidAt = paidAt;
        if (settlement.paymentMethodId() != null) {
            installment.paymentMethodId = settlement.paymentMethodId();
        }
        refresh(title);
        return transaction;
    }

    // The status of the title follows its installments
    public void refresh(FinancialTitle title) {
        title.paidAmount = title.installments.stream().map(each -> each.paidAmount).reduce(BigDecimal.ZERO,
                BigDecimal::add);
        if ("cancelled".equals(title.status)) {
            return;
        }
        boolean all = title.installments.stream().allMatch(each -> "paid".equals(each.status));
        boolean any = title.installments.stream().anyMatch(each -> each.paidAmount.signum() > 0);
        title.status = all ? "paid" : any ? "partial" : "open";
    }

    public FinancialTitle titleOf(FinancialInstallment installment) {
        return em.createQuery("select t from FinancialTitle t join t.installments i where i.id = :id",
                FinancialTitle.class).setParameter("id", installment.id).getSingleResult();
    }

    /**
     * A new title with its installments (number from the sequence), persisted. The
     * installments come from dues, in order.
     */
    public FinancialTitle createTitle(String kind, UUID partnerId, String description, UUID categoryId,
            UUID storeId, String sourceType, UUID sourceId, List<Due> dues, UUID paymentMethodId) {
        FinancialTitle title = new FinancialTitle();
        title.kind = kind;
        title.partnerId = partnerId;
        title.description = description;
        title.categoryId = categoryId;
        title.storeId = storeId;
        title.sourceType = sourceType;
        title.sourceId = sourceId;
        title.totalAmount = dues.stream().map(Due::amount).reduce(BigDecimal.ZERO, BigDecimal::add);
        title.competenceDate = title.issueDate;
        number(title);
        for (Due due : dues) {
            FinancialInstallment installment = new FinancialInstallment();
            installment.dueDate = due.dueDate();
            installment.amount = due.amount();
            installment.paymentMethodId = paymentMethodId;
            title.installments.add(installment);
        }
        numberInstallments(title);
        em.persist(title);
        return title;
    }

    public void number(FinancialTitle title) {
        var next = sequences.next("financial_title");
        title.number = next.number();
        title.code = next.code();
    }

    public static void numberInstallments(FinancialTitle title) {
        for (int i = 0; i < title.installments.size(); i++) {
            title.installments.get(i).installmentNumber = (short) (i + 1);
            title.installments.get(i).installmentsCount = (short) title.installments.size();
        }
    }

    // Only without settlements (reverse them first)
    public void cancel(FinancialTitle title, String reason) {
        if ("cancelled".equals(title.status)) {
            return;
        }
        if (title.installments.stream().anyMatch(each -> each.paidAmount.signum() > 0)) {
            throw CustomProblem.conflict("title_has_settlements",
                    "O título " + title.code + " tem baixas: estorne-as antes de cancelar.");
        }
        title.status = "cancelled";
        title.cancelledAt = Instant.now();
        title.cancelReason = reason;
        title.installments.forEach(each -> each.status = "cancelled");
    }

    /**
     * Splits the total by the term (04 §11.6): each installment is its percent of the
     * total, due its days after base; the cents left go to the first.
     */
    public static List<Due> split(BigDecimal total, PaymentTerm term, LocalDate base) {
        List<Due> dues = new ArrayList<>();
        BigDecimal given = BigDecimal.ZERO;
        for (PaymentTerm.Installment each : term.installments) {
            // Down, so what is left is never negative
            BigDecimal amount = total.multiply(each.percent).divide(BigDecimal.valueOf(100), 2, RoundingMode.DOWN);
            dues.add(new Due(base.plusDays(each.days), amount));
            given = given.add(amount);
        }
        return firstTakesTheCents(dues, total.subtract(given));
    }

    // count equal monthly installments from first; the cents left go to the first
    public static List<Due> splitMonthly(BigDecimal total, int count, LocalDate first) {
        BigDecimal each = total.divide(BigDecimal.valueOf(count), 2, RoundingMode.DOWN);
        List<Due> dues = new ArrayList<>();
        for (int i = 0; i < count; i++) {
            dues.add(new Due(first.plusMonths(i), each));
        }
        return firstTakesTheCents(dues, total.subtract(each.multiply(BigDecimal.valueOf(count))));
    }

    private static List<Due> firstTakesTheCents(List<Due> dues, BigDecimal left) {
        if (left.signum() != 0 && !dues.isEmpty()) {
            Due first = dues.getFirst();
            dues.set(0, new Due(first.dueDate(), first.amount().add(left)));
        }
        if (dues.stream().anyMatch(due -> due.amount().signum() <= 0)) {
            throw CustomProblem.validation("installments", "O valor é pequeno demais para tantas parcelas.");
        }
        return dues;
    }

    private static BigDecimal zero(BigDecimal value) {
        return value == null ? BigDecimal.ZERO : value;
    }
}
