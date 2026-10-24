package net.decisao.sales;

import java.time.Instant;
import java.util.ArrayList;
import java.util.List;
import java.util.Set;
import java.util.UUID;

import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import io.quarkus.narayana.jta.QuarkusTransaction;
import io.quarkus.runtime.annotations.RegisterForReflection;
import jakarta.inject.Inject;
import jakarta.persistence.criteria.CriteriaBuilder;
import jakarta.persistence.criteria.CriteriaQuery;
import jakarta.persistence.criteria.Predicate;
import jakarta.persistence.criteria.Root;
import jakarta.validation.Valid;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Size;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.NotFoundException;
import jakarta.ws.rs.POST;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import jakarta.ws.rs.core.MultivaluedMap;
import jakarta.ws.rs.core.Response;
import net.decisao.custom.CustomDates;
import net.decisao.custom.CustomDocumentResource;
import net.decisao.custom.CustomPermissions;
import net.decisao.custom.CustomProblem;
import net.decisao.finance.Finance;
import net.decisao.partner.Partner;
import net.decisao.payment.PaymentTerm;
import net.decisao.stock.StockService;
import net.decisao.stock.Warehouse;
import net.decisao.store.Store;

/**
 * Sales (04 §8, §11.3). Items and payments change while draft, quote or confirmed (the
 * reservation follows); POST with "complete": true creates and completes it at once (POS,
 * mobile). Without sales.view_all a seller only sees their own sales.
 */
@Path("/v1/sales-orders")
@Tag(name = "Sales order (v1)", description = "Quotes and sales")
public class SalesOrderResourceV1 extends CustomDocumentResource<SalesOrder> {

    static final String VIEW_ALL = "sales.view_all";
    static final String VIEW_COST = "products.view_cost";

    @RegisterForReflection
    public record Payments(@NotNull @Size(max = 20) List<@Valid @NotNull SalesOrderPayment> payments) {
    }

    @RegisterForReflection
    public record Cancel(@NotBlank @Size(max = 1000) String reason) {
    }

    @Inject
    Sales sales;

    @Inject
    StockService stock;

    public SalesOrderResourceV1() {
        super(SalesOrder.class, "sales");
    }

    @Override
    protected List<String> searchFields() {
        return List.of("code", "customerName", "customerDocument");
    }

    @Override
    protected Set<String> extraParams() {
        return Set.of("dateFrom", "dateTo");
    }

    @Override
    protected List<Predicate> extraPredicates(CriteriaBuilder cb, CriteriaQuery<?> query, Root<SalesOrder> root,
            MultivaluedMap<String, String> params) {
        List<Predicate> predicates = new ArrayList<>();
        if (!can(VIEW_ALL)) {
            predicates.add(cb.equal(root.get("sellerId"), userId()));
        }
        var from = CustomDates.date(params, "dateFrom");
        var to = CustomDates.date(params, "dateTo");
        if (from != null) {
            predicates.add(cb.greaterThanOrEqualTo(root.get("issueDate"), from));
        }
        if (to != null) {
            predicates.add(cb.lessThanOrEqualTo(root.get("issueDate"), to));
        }
        return predicates;
    }

    // Another seller's sale does not exist for whoever cannot see them all; costs need view_cost
    @Override
    protected void present(SalesOrder entity) {
        visible(entity);
        if (!can(VIEW_COST)) {
            entity.totalCost = null;
            entity.items.forEach(item -> item.unitCost = null);
        }
    }

    private void visible(SalesOrder order) {
        if (!can(VIEW_ALL) && !userId().equals(order.sellerId)) {
            throw new NotFoundException();
        }
    }

    @Override
    protected String status(SalesOrder entity) {
        return entity.status;
    }

    @Override
    protected Set<String> editableStatuses() {
        return Set.of("draft", "quote", "confirmed");
    }

    @Override
    protected void keepReadOnly(SalesOrder entity, SalesOrder existing) {
        if (existing != null) {
            visible(existing);
            entity.number = existing.number;
            entity.code = existing.code;
            entity.status = existing.status;
            entity.sellerId = can(VIEW_ALL) && entity.sellerId != null ? entity.sellerId : existing.sellerId;
            entity.cashSessionId = existing.cashSessionId;
            entity.serviceOrderId = existing.serviceOrderId;
            entity.approvedDiscountBy = existing.approvedDiscountBy;
            entity.confirmedAt = existing.confirmedAt;
            entity.complete = null;
        } else if (entity.number == null) {
            var next = sequences.next("sales_order");
            entity.number = next.number();
            entity.code = next.code();
            if (!"quote".equals(entity.status)) {
                entity.status = "draft";
            }
            // Only who sees every sale sells in another's name
            if (entity.sellerId == null || !can(VIEW_ALL)) {
                entity.sellerId = userId();
            }
            entity.cashSessionId = null;
            entity.serviceOrderId = null;
            entity.approvedDiscountBy = null;
            entity.confirmedAt = null;
        }
        entity.completedAt = null;
        entity.cancelledAt = null;
        entity.cancelReason = null;
        entity.paidAmount = java.math.BigDecimal.ZERO;
        entity.changeAmount = java.math.BigDecimal.ZERO;
        entity.totalCost = java.math.BigDecimal.ZERO;
        entity.items.forEach(item -> item.unitCost = java.math.BigDecimal.ZERO);
    }

    @Override
    protected void validateDocument(SalesOrder entity, SalesOrder existing) {
        if (em().find(Store.class, entity.storeId) == null) {
            throw CustomProblem.validation("storeId", "Loja não encontrada.");
        }
        if (entity.warehouseId == null) {
            entity.warehouseId = em().createQuery("select id from Warehouse where storeId = :store and isDefault = true",
                    UUID.class).setParameter("store", entity.storeId).getResultStream().findFirst()
                    .orElseThrow(() -> CustomProblem.validation("warehouseId", "A loja não tem depósito padrão."));
        }
        Warehouse warehouse = stock.requireWarehouse(entity.warehouseId, "warehouseId");
        if (!warehouse.storeId.equals(entity.storeId)) {
            throw CustomProblem.validation("warehouseId", "O depósito deve ser da loja da venda.");
        }
        if (!warehouse.allowSale) {
            throw CustomProblem.validation("warehouseId", "O depósito não permite venda.");
        }
        if (entity.customerId != null) {
            Partner customer = em().find(Partner.class, entity.customerId);
            if (customer == null || !customer.isCustomer || !customer.active) {
                throw CustomProblem.validation("customerId", "O parceiro não é um cliente ativo.");
            }
            if (entity.customerName == null || entity.customerName.isBlank()) {
                entity.customerName = customer.name;
            }
            if (entity.customerDocument == null) {
                entity.customerDocument = customer.document;
            }
        }
        if (entity.paymentTermId != null && em().find(PaymentTerm.class, entity.paymentTermId) == null) {
            throw CustomProblem.validation("paymentTermId", "Condição de pagamento não encontrada.");
        }
        if ("quote".equals(entity.status) && entity.validUntil == null) {
            entity.validUntil = entity.issueDate.plusDays(Sales.QUOTE_VALIDITY_DAYS);
        }
        SalesTotals.compute(em(), entity);
        approveDiscount(entity, existing);
        // A confirmed sale moves its reservation to the new items
        if (existing != null && "confirmed".equals(existing.status)) {
            sales.release(existing);
            sales.reserve(entity);
        }
    }

    /**
     * A discount above the limit needs sales.discount_override (04 §11.1); who grants it is
     * recorded. The manager's approval token (POST /auth/verify-approval) is still to come.
     */
    private void approveDiscount(SalesOrder entity, SalesOrder existing) {
        if (SalesTotals.discountPercentOf(entity).compareTo(Sales.MAX_DISCOUNT_PERCENT_WITHOUT_APPROVAL) <= 0) {
            entity.approvedDiscountBy = null;
            return;
        }
        if (!can("sales.discount_override")) {
            throw CustomProblem.forbidden("discount_requires_approval", "Desconto acima de "
                    + Sales.MAX_DISCOUNT_PERCENT_WITHOUT_APPROVAL.toPlainString() + "% exige aprovação.");
        }
        entity.approvedDiscountBy = userId();
    }

    // POST with "complete": true
    @Override
    protected void afterCreate(SalesOrder entity) {
        if (Boolean.TRUE.equals(entity.complete)) {
            CustomPermissions.require(identity(), "sales.complete");
            em().flush();
            sales.complete(entity, false);
        }
    }

    @Override
    protected void beforeDelete(SalesOrder existing) {
        visible(existing);
        super.beforeDelete(existing);
        if ("confirmed".equals(existing.status)) {
            sales.release(existing);
        }
    }

    @POST
    @Path("/{id}/quote")
    @Operation(summary = "Quote", description = "draft → quote")
    public SalesOrder quote(@PathParam("id") UUID id) {
        return transition(id, "sales.update", order -> {
            visible(order);
            if (!"draft".equals(order.status)) {
                throw invalidStatus(order.status, "orçar");
            }
            order.status = "quote";
            if (order.validUntil == null) {
                order.validUntil = Finance.today().plusDays(Sales.QUOTE_VALIDITY_DAYS);
            }
        });
    }

    @POST
    @Path("/{id}/confirm")
    @Operation(summary = "Confirm", description = "draft or quote → confirmed, reserving the stock")
    public SalesOrder confirm(@PathParam("id") UUID id) {
        return transition(id, "sales.update", order -> {
            visible(order);
            if (!"draft".equals(order.status) && !"quote".equals(order.status)) {
                throw invalidStatus(order.status, "confirmar");
            }
            if ("quote".equals(order.status) && order.validUntil != null
                    && order.validUntil.isBefore(Finance.today())) {
                throw CustomProblem.conflict("quote_expired", "O orçamento venceu em " + order.validUntil + ".");
            }
            sales.reserve(order);
            order.status = "confirmed";
            order.confirmedAt = Instant.now();
        });
    }

    // The payments given replace the sale's; without them, the sale's are used
    @POST
    @Path("/{id}/complete")
    @Operation(summary = "Complete", description = "Stock out and money in: → completed")
    public SalesOrder complete(@PathParam("id") UUID id, @Valid Payments payments) {
        return transition(id, "sales.complete", order -> {
            visible(order);
            if (!editableStatuses().contains(order.status)) {
                throw invalidStatus(order.status, "concluir");
            }
            if (payments != null) {
                order.payments.clear();
                order.payments.addAll(payments.payments());
            }
            em().flush();
            sales.complete(order, "confirmed".equals(order.status));
        });
    }

    @POST
    @Path("/{id}/cancel")
    @Operation(summary = "Cancel", description = "→ cancelled, undoing the reservation or the completion")
    public SalesOrder cancel(@PathParam("id") UUID id, @Valid @NotNull Cancel cancel) {
        return transition(id, "sales.cancel", order -> {
            visible(order);
            switch (order.status) {
                case "draft", "quote", "expired" -> {
                }
                case "confirmed" -> sales.release(order);
                case "completed" -> sales.cancelCompleted(order);
                default -> throw invalidStatus(order.status, "cancelar");
            }
            order.status = "cancelled";
            order.cancelledAt = Instant.now();
            order.cancelReason = cancel.reason().trim();
        });
    }

    @POST
    @Path("/{id}/duplicate")
    @Operation(summary = "Duplicate", description = "A new draft with the items at the current prices")
    public Response duplicate(@PathParam("id") UUID id) {
        CustomPermissions.require(identity(), "sales.create");
        UUID copy = QuarkusTransaction.requiringNew().call(() -> {
            SalesOrder original = em().find(SalesOrder.class, id);
            if (original == null) {
                throw new NotFoundException();
            }
            visible(original);
            SalesOrder order = new SalesOrder();
            order.channel = original.channel;
            order.customerId = original.customerId;
            order.customerName = original.customerName;
            order.customerDocument = original.customerDocument;
            order.storeId = original.storeId;
            order.warehouseId = original.warehouseId;
            order.paymentTermId = original.paymentTermId;
            order.discountPercent = original.discountPercent;
            order.generalDiscountAmount = original.discountPercent.signum() > 0 ? null : original.generalDiscountAmount;
            order.freightAmount = original.freightAmount;
            order.otherAmount = original.otherAmount;
            order.shippingAddress = original.shippingAddress;
            order.notes = original.notes;
            order.internalNotes = original.internalNotes;
            for (SalesOrderItem each : original.items) {
                SalesOrderItem item = new SalesOrderItem();
                item.productId = each.productId;
                item.quantity = each.quantity;
                item.discountPercent = each.discountPercent;
                item.discountAmount = each.discountPercent.signum() > 0 ? null : each.discountAmount;
                item.commissionPercent = each.commissionPercent;
                item.notes = each.notes;
                order.items.add(item);
            }
            validate(order, null);
            em().persist(order);
            em().flush();
            return order.id;
        });
        return Response.created(uriInfo().getBaseUriBuilder().path("v1/sales-orders").path(copy.toString()).build())
                .entity(get(copy)).build();
    }

    // The cart of the POS: the totals of the sale, nothing saved
    @POST
    @Path("/calculate")
    @Operation(summary = "Calculate", description = "Totals of a sale without saving it")
    public SalesOrder calculate(@Valid @NotNull SalesOrder order) {
        CustomPermissions.require(identity(), "sales.create");
        SalesTotals.compute(em(), order);
        order.complete = null;
        if (!can(VIEW_COST)) {
            order.totalCost = null;
            order.items.forEach(item -> item.unitCost = null);
        }
        return order;
    }

    @GET
    @Path("/{id}/print")
    @Operation(summary = "Print", description = "The data of the printed sale")
    public SalesPrint.Document print(@PathParam("id") UUID id) {
        CustomPermissions.require(identity(), "sales.read");
        String companyId = identity().getPrincipal() instanceof org.eclipse.microprofile.jwt.JsonWebToken jwt
                ? jwt.getClaim("tid")
                : null;
        return SalesPrint.of(em(), companyId, get(id));
    }
}
