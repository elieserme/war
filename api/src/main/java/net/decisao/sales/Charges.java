package net.decisao.sales;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.time.LocalDate;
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
import net.decisao.finance.Finance;
import net.decisao.finance.FinancialInstallment;
import net.decisao.finance.FinancialTitle;
import net.decisao.finance.FinancialTransaction;
import net.decisao.payment.PaymentMethod;
import net.decisao.payment.PaymentTerm;

/**
 * The money of a sale or a service order (04 §11.3): the payments must add up to the
 * total (cash may give change); cash needs the operator's open cash session in the store.
 * Each payment becomes a receivable of the document: open (store credit, bank slip) or
 * settled at once in the account of its method (cash in the session's), less the fee.
 */
@ApplicationScoped
public class Charges {

    /** What is charged: the document (sourceType, sourceId, label as "Venda PV-000001"). */
    public record Charge(String sourceType, UUID sourceId, String label, UUID customerId, UUID storeId,
            LocalDate issueDate, UUID paymentTermId, BigDecimal total, String categoryCode) {
    }

    /** The checked payments: their methods, the change and the cash session they join. */
    public record Checked(List<PaymentMethod> methods, BigDecimal change, CashSession session) {
    }

    @Inject
    EntityManager em;

    @Inject
    SecurityIdentity identity;

    @Inject
    Finance finance;

    public Checked check(Charge charge, List<SalesOrderPayment> payments) {
        List<PaymentMethod> methods = new ArrayList<>();
        BigDecimal paid = BigDecimal.ZERO;
        BigDecimal change = BigDecimal.ZERO;
        for (int i = 0; i < payments.size(); i++) {
            SalesOrderPayment payment = payments.get(i);
            String field = "payments[" + i + "].";
            PaymentMethod method = payment.paymentMethodId == null ? null
                    : em.find(PaymentMethod.class, payment.paymentMethodId);
            if (method == null || !method.active) {
                throw CustomProblem.validation(field + "paymentMethodId", "Forma de pagamento não encontrada ou inativa.");
            }
            if (payment.installments > method.maxInstallments) {
                throw CustomProblem.validation(field + "installments",
                        method.name + " aceita até " + method.maxInstallments + " parcelas.");
            }
            if (method.generatesReceivable && charge.customerId() == null) {
                throw CustomProblem.validation("customerId", method.name + " exige o cliente.");
            }
            if (payment.receivedAmount != null) {
                if (!method.allowsChange) {
                    throw CustomProblem.validation(field + "receivedAmount", method.name + " não dá troco.");
                }
                if (payment.receivedAmount.compareTo(payment.amount) < 0) {
                    throw CustomProblem.validation(field + "receivedAmount", "O valor recebido é menor que o pagamento.");
                }
                change = change.add(payment.receivedAmount.subtract(payment.amount));
            }
            paid = paid.add(payment.amount);
            methods.add(method);
        }
        if (paid.compareTo(charge.total()) != 0) {
            throw CustomProblem.validation("payments", "A soma dos pagamentos (" + paid.toPlainString()
                    + ") deve ser igual ao total (" + charge.total().toPlainString() + ").");
        }
        boolean cash = methods.stream().anyMatch(method -> "cash".equals(method.kind));
        // The document joins the operator's open session; its cash goes to the session's account
        CashSession session = cash && Sales.REQUIRE_CASH_SESSION ? openSession(charge.storeId())
                : findSession(charge.storeId());
        return new Checked(methods, change, session);
    }

    // The open cash session of the user in the store (409 cash_session_required)
    public CashSession openSession(UUID storeId) {
        CashSession session = findSession(storeId);
        if (session == null) {
            throw CustomProblem.conflict("cash_session_required", "Abra o caixa nesta loja para receber em dinheiro.");
        }
        return session;
    }

    public CashSession findSession(UUID storeId) {
        return em.createQuery("from CashSession where operatorId = :operator and storeId = :store"
                + " and status = 'open'", CashSession.class)
                .setParameter("operator", CustomPermissions.userId(identity))
                .setParameter("store", storeId)
                // Shared: the session is not closed while a document takes its money
                .setLockMode(LockModeType.PESSIMISTIC_READ)
                .getResultStream().findFirst().orElse(null);
    }

    public void collect(Charge charge, List<SalesOrderPayment> payments, Checked checked) {
        for (int i = 0; i < payments.size(); i++) {
            collect(charge, payments.get(i), checked.methods().get(i), checked.session(), "payments[" + i + "].");
        }
    }

    // Without payments: one receivable of the total, by the term from the issue date
    public void receivable(Charge charge, PaymentTerm term) {
        if (charge.customerId() == null) {
            throw CustomProblem.validation("customerId", "A conta a receber exige o cliente.");
        }
        finance.createTitle("receivable", charge.customerId(), charge.label(), category(charge, "paymentTermId"),
                charge.storeId(), charge.sourceType(), charge.sourceId(),
                Finance.split(charge.total(), term, charge.issueDate()), null);
    }

    private UUID category(Charge charge, String field) {
        UUID category = finance.categoryByCode(charge.categoryCode());
        if (category == null) {
            throw CustomProblem.validation(field, "O plano de contas não tem a categoria " + charge.categoryCode() + ".");
        }
        return category;
    }

    private void collect(Charge charge, SalesOrderPayment payment, PaymentMethod method, CashSession session,
            String field) {
        UUID category = category(charge, field + "paymentMethodId");
        String description = charge.label() + " (" + method.name + ")";
        LocalDate today = Finance.today();
        if (method.generatesReceivable) {
            LocalDate first = payment.firstDueDate != null ? payment.firstDueDate : today.plusDays(30);
            PaymentTerm term = charge.paymentTermId() == null ? null
                    : em.find(PaymentTerm.class, charge.paymentTermId());
            List<Finance.Due> dues = payment.installments == 1 && term != null
                    ? Finance.split(payment.amount, term, charge.issueDate())
                    : Finance.splitMonthly(payment.amount, payment.installments, first);
            finance.createTitle("receivable", charge.customerId(), description, category, charge.storeId(),
                    charge.sourceType(), charge.sourceId(), dues, method.id);
            return;
        }
        UUID account = "cash".equals(method.kind) && session != null ? session.financialAccountId
                : method.financialAccountId;
        if (account == null) {
            throw CustomProblem.validation(field + "paymentMethodId",
                    method.name + " não tem conta financeira: informe-a na forma de pagamento.");
        }
        FinancialTitle title = finance.createTitle("receivable", charge.customerId(), description, category,
                charge.storeId(), charge.sourceType(), charge.sourceId(),
                List.of(new Finance.Due(today.plusDays(method.daysToSettle), payment.amount)), method.id);
        em.flush();
        FinancialInstallment installment = title.installments.getFirst();
        finance.settle(installment, new Finance.Settlement(account, method.id, today, null, null, null, null,
                "cash".equals(method.kind) && session != null ? session.id : null), field);
        if (method.feePercent.signum() > 0) {
            BigDecimal fee = payment.amount.multiply(method.feePercent).divide(BigDecimal.valueOf(100), 2,
                    RoundingMode.HALF_UP);
            if (fee.signum() > 0) {
                FinancialTransaction transaction = new FinancialTransaction();
                transaction.accountId = account;
                transaction.direction = FinancialTransaction.DEBIT;
                transaction.amount = fee;
                transaction.description = "Taxa " + method.name + " — " + charge.label();
                transaction.categoryId = finance.categoryByCode(Finance.CARD_FEES_CATEGORY);
                transaction.installmentId = installment.id;
                transaction.kind = "fee";
                finance.post(transaction);
                installment.feeAmount = fee;
            }
        }
    }

    /**
     * Undoes the money of the document: the settlements and fees made at once are reversed
     * and the titles cancelled. A receivable already (partly) paid stops it (409): reverse
     * its settlements first.
     */
    public void undo(String sourceType, UUID sourceId, String reason) {
        List<FinancialTitle> titles = em.createQuery("from FinancialTitle where sourceType = :type"
                + " and sourceId = :id order by number", FinancialTitle.class)
                .setParameter("type", sourceType).setParameter("id", sourceId).getResultList();
        for (FinancialTitle title : titles) {
            for (FinancialInstallment installment : title.installments) {
                PaymentMethod method = installment.paymentMethodId == null ? null
                        : em.find(PaymentMethod.class, installment.paymentMethodId);
                List<FinancialTransaction> transactions = em.createQuery("from FinancialTransaction where"
                        + " installmentId = :id and reversedAt is null and kind in ('settlement', 'fee') order by id",
                        FinancialTransaction.class).setParameter("id", installment.id).getResultList();
                if ((method == null || method.generatesReceivable) && !transactions.isEmpty()) {
                    throw CustomProblem.conflict("title_has_settlements", "O título " + title.code
                            + " já tem baixas: estorne-as antes de cancelar.");
                }
                transactions.forEach(transaction -> finance.reverse(transaction, reason));
            }
            finance.cancel(title, reason);
        }
    }
}
