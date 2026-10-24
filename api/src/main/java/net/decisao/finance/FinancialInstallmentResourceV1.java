package net.decisao.finance;

import java.math.BigDecimal;
import java.time.LocalDate;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.List;
import java.util.Locale;
import java.util.UUID;

import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import io.quarkus.narayana.jta.QuarkusTransaction;
import io.quarkus.runtime.annotations.RegisterForReflection;
import io.quarkus.security.Authenticated;
import io.quarkus.security.identity.SecurityIdentity;
import io.smallrye.common.annotation.RunOnVirtualThread;
import jakarta.inject.Inject;
import jakarta.persistence.EntityManager;
import jakarta.persistence.LockModeType;
import jakarta.validation.Valid;
import jakarta.validation.constraints.DecimalMin;
import jakarta.validation.constraints.Digits;
import jakarta.validation.constraints.NotEmpty;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Size;
import jakarta.ws.rs.Consumes;
import jakarta.ws.rs.DefaultValue;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.NotFoundException;
import jakarta.ws.rs.POST;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import jakarta.ws.rs.Produces;
import jakarta.ws.rs.QueryParam;
import jakarta.ws.rs.core.Context;
import jakarta.ws.rs.core.MediaType;
import jakarta.ws.rs.core.Response;
import jakarta.ws.rs.core.UriInfo;
import net.decisao.custom.CustomPages;
import net.decisao.custom.CustomPermissions;
import net.decisao.custom.CustomProblem;
import net.decisao.custom.CustomWhere;
import net.decisao.payment.PaymentMethod;

/**
 * The installments as an agenda of receivables and payables, and their settlements
 * (04 §10, §11.6). A settlement may be partial; its reversal (financial-transactions)
 * reopens the installment.
 */
@Path("/v1/financial-installments")
@Tag(name = "Financial installment (v1)", description = "Agenda and settlements of the titles")
@Authenticated
@RunOnVirtualThread
@Consumes(MediaType.APPLICATION_JSON)
@Produces(MediaType.APPLICATION_JSON)
public class FinancialInstallmentResourceV1 {

    @RegisterForReflection
    public record InstallmentView(UUID id, UUID titleId, String titleCode, String kind, String description,
            UUID partnerId, String partnerName, UUID categoryId, Short installmentNumber, Short installmentsCount,
            LocalDate dueDate, BigDecimal amount, BigDecimal paidAmount, BigDecimal remaining, String status,
            boolean overdue, LocalDate paidAt, UUID paymentMethodId, String sourceType, UUID sourceId) {
    }

    @RegisterForReflection
    public record Settle(@NotNull UUID accountId, UUID paymentMethodId, LocalDate paidAt,
            @DecimalMin(value = "0", inclusive = false) @Digits(integer = 13, fraction = 2) BigDecimal amount,
            @DecimalMin("0") @Digits(integer = 13, fraction = 2) BigDecimal interest,
            @DecimalMin("0") @Digits(integer = 13, fraction = 2) BigDecimal fine,
            @DecimalMin("0") @Digits(integer = 13, fraction = 2) BigDecimal discount) {
    }

    @RegisterForReflection
    public record BatchItem(@NotNull UUID installmentId,
            @DecimalMin(value = "0", inclusive = false) @Digits(integer = 13, fraction = 2) BigDecimal amount,
            @DecimalMin("0") @Digits(integer = 13, fraction = 2) BigDecimal interest,
            @DecimalMin("0") @Digits(integer = 13, fraction = 2) BigDecimal fine,
            @DecimalMin("0") @Digits(integer = 13, fraction = 2) BigDecimal discount) {
    }

    // Every item in the same account, method and date; all or none
    @RegisterForReflection
    public record SettleBatch(@NotNull UUID accountId, UUID paymentMethodId, LocalDate paidAt,
            @NotEmpty @Size(max = 200) List<@Valid @NotNull BatchItem> items) {
    }

    @Inject
    EntityManager em;

    @Inject
    SecurityIdentity identity;

    @Inject
    Finance finance;

    @Context
    UriInfo uriInfo;

    @GET
    @Operation(summary = "Agenda", description = "Installments by due date")
    public Response list(@QueryParam("kind") String kind, @QueryParam("status") String status,
            @QueryParam("partnerId") UUID partnerId, @QueryParam("categoryId") UUID categoryId,
            @QueryParam("dueFrom") LocalDate dueFrom, @QueryParam("dueTo") LocalDate dueTo,
            @QueryParam("overdue") boolean overdue, @QueryParam("sourceType") String sourceType,
            @QueryParam("q") String q,
            @QueryParam("page") @DefaultValue("0") int page, @QueryParam("size") @DefaultValue("20") int size) {
        CustomPermissions.require(identity, "financial_titles.read");
        CustomPages.check(page, size);
        var where = new CustomWhere()
                .and("t.kind = :kind", "kind", kind)
                .and("i.status = :status", "status", status)
                .and("t.partnerId = :partner", "partner", partnerId)
                .and("t.categoryId = :category", "category", categoryId)
                .and("i.dueDate >= :from", "from", dueFrom)
                .and("i.dueDate <= :to", "to", dueTo)
                .and("t.sourceType = :sourceType", "sourceType", sourceType)
                .and("(lower(t.code) like :q or lower(t.description) like :q or lower(p.name) like :q)", "q",
                        q == null || q.isBlank() ? null : "%" + q.trim().toLowerCase(Locale.ROOT) + "%");
        if (overdue) {
            where.and("i.dueDate < :today and i.status in ('open', 'partial')", "today", Finance.today());
        }
        var result = where.page(em, "select t, i, p.name",
                " from FinancialTitle t join t.installments i left join Partner p on p.id = t.partnerId where 1 = 1",
                "order by i.dueDate, t.number, i.installmentNumber", Object[].class, page, size);
        List<InstallmentView> items = result.items().stream().map(row -> view((FinancialTitle) row[0],
                (FinancialInstallment) row[1], (String) row[2])).toList();
        return CustomPages.response(uriInfo, items, page, size, result.total());
    }

    private static InstallmentView view(FinancialTitle t, FinancialInstallment i, String partnerName) {
        return new InstallmentView(i.id, t.id, t.code, t.kind, t.description, t.partnerId, partnerName, t.categoryId,
                i.installmentNumber, i.installmentsCount, i.dueDate, i.amount, i.paidAmount, i.getRemaining(),
                i.status, i.getOverdue(), i.paidAt, i.paymentMethodId, t.sourceType, t.sourceId);
    }

    @POST
    @Path("/{id}/settle")
    @Operation(summary = "Settle", description = "Settle (part of) an installment")
    public InstallmentView settle(@PathParam("id") UUID id, @Valid @NotNull Settle settle) {
        CustomPermissions.require(identity, "financial_titles.settle");
        QuarkusTransaction.requiringNew().run(() -> {
            settleOne(id, new Finance.Settlement(settle.accountId(), settle.paymentMethodId(), settle.paidAt(),
                    settle.amount(), settle.interest(), settle.fine(), settle.discount(), null), "");
            em.flush();
        });
        return get(id);
    }

    @POST
    @Path("/settle-batch")
    @Operation(summary = "Settle batch", description = "Settle several installments at once")
    public List<InstallmentView> settleBatch(@Valid @NotNull SettleBatch batch) {
        CustomPermissions.require(identity, "financial_titles.settle");
        QuarkusTransaction.requiringNew().run(() -> {
            // Locks in id order, as the stock does
            List<Integer> order = new ArrayList<>();
            for (int i = 0; i < batch.items().size(); i++) {
                order.add(i);
            }
            order.sort(Comparator.comparing(i -> batch.items().get(i).installmentId()));
            for (int i : order) {
                BatchItem item = batch.items().get(i);
                settleOne(item.installmentId(), new Finance.Settlement(batch.accountId(), batch.paymentMethodId(),
                        batch.paidAt(), item.amount(), item.interest(), item.fine(), item.discount(), null),
                        "items[" + i + "].");
            }
            em.flush();
        });
        return batch.items().stream().map(item -> get(item.installmentId())).toList();
    }

    private void settleOne(UUID id, Finance.Settlement settlement, String field) {
        FinancialInstallment installment = em.find(FinancialInstallment.class, id, LockModeType.PESSIMISTIC_WRITE);
        if (installment == null) {
            if (field.isEmpty()) {
                throw new NotFoundException();
            }
            throw CustomProblem.validation(field + "installmentId", "Parcela não encontrada.");
        }
        if (settlement.paymentMethodId() != null && em.find(PaymentMethod.class, settlement.paymentMethodId()) == null) {
            throw CustomProblem.validation(field + "paymentMethodId", "Forma de pagamento não encontrada.");
        }
        finance.settle(installment, settlement, field);
    }

    @GET
    @Path("/{id}")
    @Operation(summary = "Get", description = "An installment with its title")
    public InstallmentView one(@PathParam("id") UUID id) {
        CustomPermissions.require(identity, "financial_titles.read");
        return get(id);
    }

    private InstallmentView get(UUID id) {
        return em.createQuery("select t, i, p.name from FinancialTitle t join t.installments i"
                + " left join Partner p on p.id = t.partnerId where i.id = :id", Object[].class)
                .setParameter("id", id).getResultStream().findFirst()
                .map(row -> view((FinancialTitle) row[0], (FinancialInstallment) row[1], (String) row[2]))
                .orElseThrow(NotFoundException::new);
    }
}
