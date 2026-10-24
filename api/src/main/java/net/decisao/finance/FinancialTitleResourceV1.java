package net.decisao.finance;

import java.math.BigDecimal;
import java.time.LocalDate;
import java.util.ArrayList;
import java.util.List;
import java.util.Set;
import java.util.UUID;

import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import io.quarkus.runtime.annotations.RegisterForReflection;
import jakarta.inject.Inject;
import jakarta.persistence.criteria.CriteriaBuilder;
import jakarta.persistence.criteria.CriteriaQuery;
import jakarta.persistence.criteria.Predicate;
import jakarta.persistence.criteria.Root;
import jakarta.persistence.criteria.Subquery;
import jakarta.validation.Valid;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Size;
import jakarta.ws.rs.POST;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import jakarta.ws.rs.core.MultivaluedMap;
import net.decisao.custom.CustomDates;
import net.decisao.custom.CustomDocumentResource;
import net.decisao.custom.CustomProblem;
import net.decisao.partner.Partner;
import net.decisao.payment.PaymentTerm;
import net.decisao.store.Store;

/**
 * Accounts receivable and payable (04 §10). A manual title gives its installments, or a
 * paymentTermId (with firstDueDate) to split the total; it changes and is deleted only
 * while open and without settlements. The titles of sales and receipts follow them.
 */
@Path("/v1/financial-titles")
@Tag(name = "Financial title (v1)", description = "Accounts receivable and payable")
public class FinancialTitleResourceV1 extends CustomDocumentResource<FinancialTitle> {

    @RegisterForReflection
    public record Cancel(@NotBlank @Size(max = 1000) String reason) {
    }

    @Inject
    Finance finance;

    public FinancialTitleResourceV1() {
        super(FinancialTitle.class, "financial_titles");
    }

    @Override
    protected List<String> searchFields() {
        return List.of("code", "description", "documentNumber");
    }

    @Override
    protected Set<String> extraParams() {
        return Set.of("dueFrom", "dueTo", "overdue");
    }

    // Titles with an installment in the dates (or overdue)
    @Override
    protected List<Predicate> extraPredicates(CriteriaBuilder cb, CriteriaQuery<?> query, Root<FinancialTitle> root,
            MultivaluedMap<String, String> params) {
        LocalDate from = CustomDates.date(params, "dueFrom");
        LocalDate to = CustomDates.date(params, "dueTo");
        boolean overdue = "true".equalsIgnoreCase(params.getFirst("overdue"));
        if (from == null && to == null && !overdue) {
            return List.of();
        }
        Subquery<UUID> installments = query.subquery(UUID.class);
        Root<FinancialTitle> title = installments.from(FinancialTitle.class);
        var installment = title.join("installments");
        List<Predicate> where = new ArrayList<>(List.of(cb.equal(title.get("id"), root.get("id"))));
        if (from != null) {
            where.add(cb.greaterThanOrEqualTo(installment.get("dueDate"), from));
        }
        if (to != null) {
            where.add(cb.lessThanOrEqualTo(installment.get("dueDate"), to));
        }
        if (overdue) {
            where.add(cb.lessThan(installment.get("dueDate"), Finance.today()));
            where.add(installment.get("status").in("open", "partial"));
        }
        installments.select(title.get("id")).where(where.toArray(Predicate[]::new));
        return List.of(cb.exists(installments));
    }

    @Override
    protected String status(FinancialTitle entity) {
        return entity.status;
    }

    @Override
    protected Set<String> editableStatuses() {
        return Set.of("open");
    }

    @Override
    protected void keepReadOnly(FinancialTitle entity, FinancialTitle existing) {
        if (existing != null) {
            if (!"manual".equals(existing.sourceType)) {
                throw fromDocument(existing);
            }
            entity.number = existing.number;
            entity.code = existing.code;
            entity.status = existing.status;
            entity.sourceType = existing.sourceType;
            entity.sourceId = existing.sourceId;
            entity.cancelledAt = existing.cancelledAt;
            entity.cancelReason = existing.cancelReason;
        } else if (entity.number == null) {
            finance.number(entity);
            entity.status = "open";
            entity.sourceType = "manual";
            entity.sourceId = null;
            entity.cancelledAt = null;
            entity.cancelReason = null;
        }
        entity.paidAmount = BigDecimal.ZERO;
        entity.installments.forEach(each -> {
            each.paidAmount = BigDecimal.ZERO;
            each.interestAmount = BigDecimal.ZERO;
            each.fineAmount = BigDecimal.ZERO;
            each.discountAmount = BigDecimal.ZERO;
            each.feeAmount = BigDecimal.ZERO;
            each.status = "open";
            each.paidAt = null;
        });
    }

    @Override
    protected void validateDocument(FinancialTitle entity, FinancialTitle existing) {
        finance.requireCategory(entity.categoryId, "receivable".equals(entity.kind) ? "income" : "expense",
                "categoryId");
        if (entity.partnerId != null && em().find(Partner.class, entity.partnerId) == null) {
            throw CustomProblem.validation("partnerId", "Parceiro não encontrado.");
        }
        if (entity.costCenterId != null && em().find(CostCenter.class, entity.costCenterId) == null) {
            throw CustomProblem.validation("costCenterId", "Centro de custo não encontrado.");
        }
        if (entity.storeId != null && em().find(Store.class, entity.storeId) == null) {
            throw CustomProblem.validation("storeId", "Loja não encontrada.");
        }
        if (existing != null && existing.installments.stream().anyMatch(each -> each.paidAmount.signum() > 0)) {
            throw CustomProblem.conflict("title_has_settlements", "O título tem baixas: estorne-as antes de alterar.");
        }
        if (entity.competenceDate == null) {
            entity.competenceDate = entity.issueDate;
        }
        LocalDate first = entity.firstDueDate == null ? entity.issueDate : entity.firstDueDate;
        if (entity.paymentTermId != null) {
            PaymentTerm term = em().find(PaymentTerm.class, entity.paymentTermId);
            if (term == null) {
                throw CustomProblem.validation("paymentTermId", "Condição de pagamento não encontrada.");
            }
            entity.installments.clear();
            installments(entity, Finance.split(entity.totalAmount, term, first));
        } else if (entity.installments.isEmpty()) {
            installments(entity, List.of(new Finance.Due(first, entity.totalAmount)));
        } else {
            BigDecimal sum = entity.installments.stream().map(each -> each.amount).reduce(BigDecimal.ZERO,
                    BigDecimal::add);
            if (sum.compareTo(entity.totalAmount) != 0) {
                throw CustomProblem.validation("installments", "A soma das parcelas (" + sum.toPlainString()
                        + ") deve ser igual ao total.");
            }
            entity.installments.sort(java.util.Comparator.comparing(each -> each.dueDate));
        }
        Finance.numberInstallments(entity);
    }

    private static void installments(FinancialTitle title, List<Finance.Due> dues) {
        for (Finance.Due due : dues) {
            FinancialInstallment installment = new FinancialInstallment();
            installment.dueDate = due.dueDate();
            installment.amount = due.amount();
            title.installments.add(installment);
        }
    }

    @Override
    protected void beforeDelete(FinancialTitle existing) {
        if (!"manual".equals(existing.sourceType)) {
            throw fromDocument(existing);
        }
        super.beforeDelete(existing);
        if (existing.installments.stream().anyMatch(each -> each.paidAmount.signum() > 0)) {
            throw CustomProblem.conflict("title_has_settlements", "O título tem baixas: estorne-as antes de excluir.");
        }
    }

    private static CustomProblem fromDocument(FinancialTitle title) {
        return CustomProblem.conflict("source_document",
                "O título " + title.code + " é de um documento (" + title.sourceType + "): mude o documento.");
    }

    @POST
    @Path("/{id}/cancel")
    @Operation(summary = "Cancel", description = "Cancel a title without settlements")
    public FinancialTitle cancel(@PathParam("id") UUID id, @Valid @NotNull Cancel cancel) {
        return transition(id, "financial_titles.cancel", title -> {
            if ("cancelled".equals(title.status)) {
                throw invalidStatus(title.status, "cancelar");
            }
            if (!"manual".equals(title.sourceType)) {
                throw fromDocument(title);
            }
            finance.cancel(title, cancel.reason().trim());
        });
    }
}
