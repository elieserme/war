package net.decisao.service;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.time.Instant;
import java.util.ArrayList;
import java.util.Base64;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.UUID;

import org.eclipse.microprofile.jwt.JsonWebToken;
import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;
import org.jboss.resteasy.reactive.RestForm;
import org.jboss.resteasy.reactive.multipart.FileUpload;

import io.quarkus.runtime.annotations.RegisterForReflection;
import jakarta.inject.Inject;
import jakarta.persistence.LockModeType;
import jakarta.persistence.criteria.CriteriaBuilder;
import jakarta.persistence.criteria.CriteriaQuery;
import jakarta.persistence.criteria.Predicate;
import jakarta.persistence.criteria.Root;
import jakarta.persistence.criteria.Subquery;
import jakarta.validation.Valid;
import jakarta.validation.constraints.Max;
import jakarta.validation.constraints.Min;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Pattern;
import jakarta.validation.constraints.Size;
import jakarta.ws.rs.Consumes;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.NotFoundException;
import jakarta.ws.rs.POST;
import jakarta.ws.rs.PUT;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import jakarta.ws.rs.core.MediaType;
import jakarta.ws.rs.core.MultivaluedMap;
import net.decisao.auth.AuthResourceV1;
import net.decisao.custom.CustomDates;
import net.decisao.custom.CustomDocumentResource;
import net.decisao.custom.CustomPermissions;
import net.decisao.custom.CustomProblem;
import net.decisao.finance.Finance;
import net.decisao.partner.Partner;
import net.decisao.payment.PaymentTerm;
import net.decisao.product.Product;
import net.decisao.sales.Charges;
import net.decisao.sales.SalesOrderPayment;
import net.decisao.stock.StockMovement;
import net.decisao.stock.StockService;
import net.decisao.stock.Warehouse;
import net.decisao.storage.Images;
import net.decisao.store.Store;
import net.decisao.user.Membership;

/**
 * Service orders (04 §9, §11.4). The order changes (header, equipments, items) until it is
 * completed; the status moves by the actions, each one recorded in the history. Without
 * service_orders.view_all a user sees only the orders assigned to or opened by them.
 */
@Path("/v1/service-orders")
@Tag(name = "Service order (v1)", description = "Service orders")
public class ServiceOrderResourceV1 extends CustomDocumentResource<ServiceOrder> {

    static final String VIEW_ALL = "service_orders.view_all";
    static final String VIEW_COST = "products.view_cost";

    // What POST /status may do; approved, completed and delivered have their own actions
    static final Map<String, Set<String>> TRANSITIONS = Map.of(
            "open", Set.of("diagnosing", "in_progress", "cancelled"),
            "diagnosing", Set.of("awaiting_approval", "in_progress", "cancelled"),
            "awaiting_approval", Set.of("cancelled"),
            "approved", Set.of("in_progress", "cancelled"),
            "in_progress", Set.of("awaiting_parts", "cancelled"),
            "awaiting_parts", Set.of("in_progress", "cancelled"),
            "completed", Set.of("in_progress", "cancelled"));

    static final List<String> BOARD = List.of("open", "diagnosing", "awaiting_approval", "approved", "in_progress",
            "awaiting_parts", "completed");

    @RegisterForReflection
    public record Status(@NotNull @Pattern(regexp = "diagnosing|awaiting_approval|in_progress|awaiting_parts|cancelled")
            String status, @Size(max = 1000) String notes) {
    }

    @RegisterForReflection
    public record Assign(@NotNull UUID technicianId) {
    }

    @RegisterForReflection
    public record Approval(@NotNull Boolean approved, @Size(max = 255) String approvedByName,
            @Pattern(regexp = "presencial|whatsapp|telefone|email") String channel) {
    }

    @RegisterForReflection
    public record Complete(@Size(max = 5000) String diagnosis, @Size(max = 5000) String solution,
            @Min(0) @Max(3650) Integer warrantyDays) {
    }

    @RegisterForReflection
    public record Deliver(@Size(max = 20) List<@Valid @NotNull SalesOrderPayment> payments, UUID paymentTermId,
            // PNG of the customer's signature, in base64
            String signature) {
    }

    @RegisterForReflection
    public record Cancel(@NotBlank @Size(max = 1000) String reason) {
    }

    @RegisterForReflection
    public record Items(@NotNull @Size(max = 500) List<@Valid @NotNull ServiceOrderItem> items) {
    }

    @RegisterForReflection
    public record Equipments(@NotNull @Size(max = 50) List<@Valid @NotNull ServiceOrderEquipment> equipments) {
    }

    @RegisterForReflection
    public record Card(UUID id, String code, String priority, UUID customerId, String customerName,
            UUID technicianId, Instant promisedAt, boolean overdue, java.math.BigDecimal total) {
    }

    @RegisterForReflection
    public record Column(String status, long count, List<Card> orders) {
    }

    @Inject
    StockService stock;

    @Inject
    Charges charges;

    @Inject
    Images images;

    @Inject
    JsonWebToken jwt;

    public ServiceOrderResourceV1() {
        super(ServiceOrder.class, "service_orders");
    }

    // q is handled by extraPredicates: it also looks in the customer and the equipments
    @Override
    protected List<String> searchFields() {
        return List.of();
    }

    @Override
    protected Set<String> extraParams() {
        return Set.of("openedFrom", "openedTo", "promisedFrom", "promisedTo", "overdue");
    }

    @Override
    protected List<Predicate> extraPredicates(CriteriaBuilder cb, CriteriaQuery<?> query, Root<ServiceOrder> root,
            MultivaluedMap<String, String> params) {
        List<Predicate> predicates = new ArrayList<>();
        if (!can(VIEW_ALL)) {
            predicates.add(cb.or(cb.equal(root.get("technicianId"), userId()),
                    cb.equal(root.get("attendantId"), userId())));
        }
        range(cb, predicates, root.get("openedAt"), params, "openedFrom", "openedTo");
        range(cb, predicates, root.get("promisedAt"), params, "promisedFrom", "promisedTo");
        if ("true".equalsIgnoreCase(params.getFirst("overdue"))) {
            predicates.add(cb.lessThan(root.get("promisedAt"), Instant.now()));
            predicates.add(cb.not(root.get("status").in("completed", "delivered", "cancelled")));
        }
        String q = params.getFirst("q");
        if (q != null && !q.isBlank()) {
            String like = "%" + q.trim().toLowerCase(Locale.ROOT).replace("%", "\\%").replace("_", "\\_") + "%";
            Subquery<UUID> customers = query.subquery(UUID.class);
            Root<Partner> partner = customers.from(Partner.class);
            customers.select(partner.get("id")).where(cb.like(cb.lower(partner.get("name")), like));
            Subquery<UUID> equipments = query.subquery(UUID.class);
            Root<ServiceOrder> order = equipments.from(ServiceOrder.class);
            var equipment = order.join("equipments");
            equipments.select(order.get("id")).where(cb.or(
                    cb.like(cb.lower(equipment.get("serialNumber")), like),
                    cb.like(cb.lower(equipment.get("imei")), like),
                    cb.like(cb.lower(equipment.get("model")), like),
                    cb.like(cb.lower(equipment.get("equipmentType")), like)));
            predicates.add(cb.or(cb.like(cb.lower(root.get("code")), like),
                    cb.like(cb.lower(root.get("contactName")), like),
                    cb.like(cb.lower(root.get("reportedIssue")), like),
                    root.get("customerId").in(customers), root.get("id").in(equipments)));
        }
        return predicates;
    }

    private static void range(CriteriaBuilder cb, List<Predicate> predicates,
            jakarta.persistence.criteria.Path<Instant> path, MultivaluedMap<String, String> params, String from,
            String to) {
        var start = CustomDates.date(params, from);
        var end = CustomDates.date(params, to);
        if (start != null) {
            predicates.add(cb.greaterThanOrEqualTo(path, start.atStartOfDay(Finance.ZONE).toInstant()));
        }
        if (end != null) {
            predicates.add(cb.lessThan(path, end.plusDays(1).atStartOfDay(Finance.ZONE).toInstant()));
        }
    }

    // Others' orders do not exist without view_all; passwords only for the technician; costs need view_cost
    @Override
    protected void present(ServiceOrder entity) {
        visible(entity);
        boolean technician = can(VIEW_ALL) || userId().equals(entity.technicianId);
        if (!technician) {
            entity.equipments.forEach(each -> each.passwordHint = null);
        }
        if (!can(VIEW_COST)) {
            entity.items.forEach(each -> each.unitCost = null);
        }
        entity.history = em().createQuery("from ServiceOrderStatusHistory where serviceOrderId = :id"
                + " order by changedAt, id", ServiceOrderStatusHistory.class)
                .setParameter("id", entity.id).getResultList();
    }

    private void visible(ServiceOrder order) {
        if (!can(VIEW_ALL) && !userId().equals(order.technicianId) && !userId().equals(order.attendantId)) {
            throw new NotFoundException();
        }
    }

    @Override
    protected String status(ServiceOrder entity) {
        return entity.status;
    }

    @Override
    protected Set<String> editableStatuses() {
        return Set.of("open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts");
    }

    @Override
    protected void keepReadOnly(ServiceOrder entity, ServiceOrder existing) {
        if (existing != null) {
            visible(existing);
            entity.number = existing.number;
            entity.code = existing.code;
            entity.status = existing.status;
            entity.attendantId = existing.attendantId;
            // The technician changes by /assign
            entity.technicianId = existing.technicianId;
            entity.openedAt = existing.openedAt;
            entity.startedAt = existing.startedAt;
            entity.approvalStatus = existing.approvalStatus;
            entity.approvedAt = existing.approvedAt;
            entity.approvedByName = existing.approvedByName;
            entity.approvalChannel = existing.approvalChannel;
            entity.stockReserved = existing.stockReserved;
            entity.customerSignaturePath = existing.customerSignaturePath;
            entity.technicianSignaturePath = existing.technicianSignaturePath;
            entity.salesOrderId = existing.salesOrderId;
        } else if (entity.number == null) {
            var next = sequences.next("service_order");
            entity.number = next.number();
            entity.code = next.code();
            entity.status = "open";
            entity.attendantId = entity.attendantId == null || !can(VIEW_ALL) ? userId() : entity.attendantId;
            if (entity.technicianId != null && !can("service_orders.assign")) {
                throw CustomProblem.forbidden("forbidden", "Permissão necessária: service_orders.assign");
            }
            entity.openedAt = Instant.now();
            entity.startedAt = null;
            entity.approvalStatus = null;
            entity.approvedAt = null;
            entity.approvedByName = null;
            entity.approvalChannel = null;
            entity.stockReserved = false;
            entity.customerSignaturePath = null;
            entity.technicianSignaturePath = null;
            entity.salesOrderId = null;
        }
        entity.completedAt = null;
        entity.deliveredAt = null;
        entity.cancelledAt = null;
        entity.cancelReason = null;
        entity.warrantyUntil = null;
        entity.paidAmount = BigDecimal.ZERO;
        entity.items.forEach(item -> {
            item.unitCost = BigDecimal.ZERO;
            item.stockApplied = false;
        });
    }

    @Override
    protected void validateDocument(ServiceOrder entity, ServiceOrder existing) {
        Partner customer = em().find(Partner.class, entity.customerId);
        if (customer == null || !customer.active) {
            throw CustomProblem.validation("customerId", "Cliente não encontrado.");
        }
        if (entity.contactName == null || entity.contactName.isBlank()) {
            entity.contactName = customer.name;
        }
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
            throw CustomProblem.validation("warehouseId", "O depósito deve ser da loja da OS.");
        }
        if (entity.technicianId != null) {
            requireMember(entity.technicianId, "technicianId");
        }
        if (entity.paymentTermId != null && em().find(PaymentTerm.class, entity.paymentTermId) == null) {
            throw CustomProblem.validation("paymentTermId", "Condição de pagamento não encontrada.");
        }
        totals(entity);
        // While the work is on, the reservation follows the parts
        if (existing != null && existing.stockReserved) {
            stock.release(existing.warehouseId, parts(existing));
            stock.reserve(entity.warehouseId, parts(entity));
        }
    }

    private void requireMember(UUID userId, String field) {
        Membership member = Membership.findByUser(userId).orElse(null);
        if (member == null || !Membership.ACTIVE.equals(member.status)) {
            throw CustomProblem.validation(field, "O usuário não é um membro ativo da empresa.");
        }
    }

    // Item total = round2(quantity × price) − discount; subtotals by kind; total less the general discount
    private void totals(ServiceOrder order) {
        BigDecimal products = BigDecimal.ZERO;
        BigDecimal services = BigDecimal.ZERO;
        for (int i = 0; i < order.items.size(); i++) {
            ServiceOrderItem item = order.items.get(i);
            String field = "items[" + i + "]";
            Product product = em().find(Product.class, item.productId);
            if (product == null || !product.active) {
                throw CustomProblem.validation(field + ".productId", "Produto não encontrado ou inativo.");
            }
            if (item.technicianId != null) {
                requireMember(item.technicianId, field + ".technicianId");
            }
            item.line = (short) (i + 1);
            item.kind = "service".equals(product.kind) ? "service" : "product";
            item.description = item.description == null || item.description.isBlank() ? product.name
                    : item.description.trim();
            if (item.unitPrice == null) {
                item.unitPrice = product.salePrice;
            }
            if (item.discountAmount == null) {
                item.discountAmount = BigDecimal.ZERO;
            }
            BigDecimal gross = item.quantity.multiply(item.unitPrice).setScale(2, RoundingMode.HALF_UP);
            if (item.discountAmount.compareTo(gross) > 0) {
                throw CustomProblem.validation(field + ".discountAmount",
                        "O desconto não pode ser maior que o valor do item.");
            }
            item.total = gross.subtract(item.discountAmount);
            if ("service".equals(item.kind)) {
                services = services.add(item.total);
            } else {
                products = products.add(item.total);
            }
        }
        if (order.discountAmount.compareTo(products.add(services)) > 0) {
            throw CustomProblem.validation("discountAmount", "O desconto não pode ser maior que os itens.");
        }
        order.subtotalProducts = products;
        order.subtotalServices = services;
        order.total = products.add(services).subtract(order.discountAmount).add(order.otherAmount);
    }

    // The parts (products) not yet out of the stock
    private static List<StockService.Line> parts(ServiceOrder order) {
        return order.items.stream().filter(item -> "product".equals(item.kind) && !item.stockApplied)
                .map(item -> new StockService.Line(item.productId, item.quantity)).toList();
    }

    @Override
    protected void beforeDelete(ServiceOrder existing) {
        visible(existing);
        if (!"open".equals(existing.status)) {
            throw CustomProblem.conflict("invalid_status", "Só uma OS aberta é excluída; cancele as demais.");
        }
        em().createQuery("delete from ServiceOrderStatusHistory where serviceOrderId = :id")
                .setParameter("id", existing.id).executeUpdate();
    }

    @Override
    protected void afterCreate(ServiceOrder entity) {
        history(entity, null, "open", null);
    }

    private void history(ServiceOrder order, String from, String to, String notes) {
        ServiceOrderStatusHistory history = new ServiceOrderStatusHistory();
        history.createdBy = userId();
        history.serviceOrderId = order.id;
        history.fromStatus = from;
        history.toStatus = to;
        history.notes = notes == null || notes.isBlank() ? null : notes.trim();
        em().persist(history);
    }

    // Moves the status, recording it
    private void move(ServiceOrder order, String to, String notes) {
        String from = order.status;
        order.status = to;
        history(order, from, to, notes);
    }

    @PUT
    @Path("/{id}/items")
    @Operation(summary = "Items", description = "Replace the items")
    public ServiceOrder items(@PathParam("id") UUID id, @Valid @NotNull Items items) {
        return replace(id, order -> {
            order.items.clear();
            order.items.addAll(items.items());
        });
    }

    @PUT
    @Path("/{id}/equipments")
    @Operation(summary = "Equipments", description = "Replace the equipments")
    public ServiceOrder equipments(@PathParam("id") UUID id, @Valid @NotNull Equipments equipments) {
        return replace(id, order -> {
            order.equipments.clear();
            order.equipments.addAll(equipments.equipments());
        });
    }

    // Changes a part of the order with the checks of a PUT
    private ServiceOrder replace(UUID id, java.util.function.Consumer<ServiceOrder> change) {
        return transition(id, "service_orders.update", order -> {
            visible(order);
            if (!editableStatuses().contains(order.status)) {
                throw invalidStatus(order.status, "alterar");
            }
            List<StockService.Line> before = parts(order);
            change.accept(order);
            totals(order);
            if (order.stockReserved) {
                stock.release(order.warehouseId, before);
                stock.reserve(order.warehouseId, parts(order));
            }
        });
    }

    @POST
    @Path("/{id}/assign")
    @Operation(summary = "Assign", description = "Assign the technician")
    public ServiceOrder assign(@PathParam("id") UUID id, @Valid @NotNull Assign assign) {
        return transition(id, "service_orders.assign", order -> {
            if (List.of("delivered", "cancelled").contains(order.status)) {
                throw invalidStatus(order.status, "atribuir");
            }
            requireMember(assign.technicianId(), "technicianId");
            order.technicianId = assign.technicianId();
        });
    }

    /**
     * The transitions of 04 §11.4 that need no data: into in_progress the parts are
     * reserved (and startedAt set the first time); reopening a completed order brings its
     * parts back to the stock and needs service_orders.complete; cancelled is /cancel.
     */
    @POST
    @Path("/{id}/status")
    @Operation(summary = "Status", description = "Move the status (04 §11.4)")
    public ServiceOrder status(@PathParam("id") UUID id, @Valid @NotNull Status status) {
        if ("cancelled".equals(status.status())) {
            return cancel(id, new Cancel(status.notes() == null || status.notes().isBlank() ? "Cancelada"
                    : status.notes()));
        }
        return transition(id, "service_orders.update", order -> {
            visible(order);
            if (!TRANSITIONS.getOrDefault(order.status, Set.of()).contains(status.status())) {
                throw CustomProblem.conflict("invalid_transition",
                        "A OS não vai de " + order.status + " para " + status.status() + ".");
            }
            if ("completed".equals(order.status)) {
                CustomPermissions.require(identity(), "service_orders.complete");
                returnParts(order);
                order.completedAt = null;
                order.warrantyUntil = null;
            }
            if ("in_progress".equals(status.status())) {
                if (order.startedAt == null) {
                    order.startedAt = Instant.now();
                }
                if (!order.stockReserved) {
                    stock.reserve(order.warehouseId, parts(order));
                    order.stockReserved = true;
                }
            }
            if ("awaiting_approval".equals(status.status())) {
                order.approvalStatus = "pending";
            }
            move(order, status.status(), status.notes());
        });
    }

    @POST
    @Path("/{id}/approval")
    @Operation(summary = "Approval", description = "The customer's answer to the quote")
    public ServiceOrder approval(@PathParam("id") UUID id, @Valid @NotNull Approval approval) {
        return transition(id, "service_orders.update", order -> {
            visible(order);
            if (!"awaiting_approval".equals(order.status)) {
                throw invalidStatus(order.status, "aprovar");
            }
            order.approvalStatus = approval.approved() ? "approved" : "rejected";
            order.approvedAt = Instant.now();
            order.approvedByName = approval.approvedByName();
            order.approvalChannel = approval.channel();
            // Rejected, it stays waiting: it is completed with what was done (the diagnosis fee)
            if (approval.approved()) {
                move(order, "approved", "Aprovada por " + (approval.approvedByName() == null ? "cliente"
                        : approval.approvedByName()));
            } else {
                history(order, order.status, order.status, "Orçamento recusado");
            }
        });
    }

    @POST
    @Path("/{id}/complete")
    @Operation(summary = "Complete", description = "Parts out of the stock: → completed")
    public ServiceOrder complete(@PathParam("id") UUID id, @Valid @NotNull Complete complete) {
        return transition(id, "service_orders.complete", order -> {
            visible(order);
            boolean rejected = "awaiting_approval".equals(order.status) && "rejected".equals(order.approvalStatus);
            if (!"in_progress".equals(order.status) && !rejected) {
                throw invalidStatus(order.status, "concluir");
            }
            if (complete.diagnosis() != null) {
                order.diagnosis = complete.diagnosis();
            }
            if (complete.solution() != null) {
                order.solution = complete.solution();
            }
            if (complete.warrantyDays() != null) {
                order.warrantyDays = complete.warrantyDays();
            }
            if ((order.diagnosis == null || order.diagnosis.isBlank())
                    && (order.solution == null || order.solution.isBlank())) {
                throw CustomProblem.validation("solution", "Informe o diagnóstico ou a solução.");
            }
            if (order.stockReserved) {
                stock.release(order.warehouseId, parts(order));
                order.stockReserved = false;
            }
            List<ServiceOrderItem> pieces = order.items.stream()
                    .filter(item -> "product".equals(item.kind) && !item.stockApplied).toList();
            List<StockMovement> movements = stock.move(order.warehouseId, StockMovement.OUT,
                    StockService.Source.of("service_order", "service_order", order.id),
                    pieces.stream().map(item -> new StockService.Line(item.productId, item.quantity)).toList(), false);
            for (int i = 0; i < pieces.size(); i++) {
                ServiceOrderItem item = pieces.get(i);
                item.unitCost = movements.get(i) != null ? movements.get(i).unitCost
                        : em().find(Product.class, item.productId).averageCost;
                item.stockApplied = true;
            }
            order.completedAt = Instant.now();
            order.warrantyUntil = Finance.today().plusDays(order.warrantyDays);
            move(order, "completed", null);
        });
    }

    // The parts that left the stock come back at the cost they left with
    private void returnParts(ServiceOrder order) {
        List<ServiceOrderItem> applied = order.items.stream().filter(item -> item.stockApplied).toList();
        stock.move(order.warehouseId, StockMovement.IN,
                StockService.Source.of("service_order_return", "service_order", order.id),
                applied.stream().map(item -> new StockService.Line(item.productId, item.quantity, item.unitCost, null))
                        .toList(), false);
        applied.forEach(item -> item.stockApplied = false);
    }

    /**
     * Delivers a completed order: payments covering the total or a payment term (one
     * receivable), with the rules of the sale (04 §11.3), in the category of what weighs
     * more (services or parts). The signature, when sent, is stored with it.
     */
    @POST
    @Path("/{id}/deliver")
    @Operation(summary = "Deliver", description = "Money in: completed → delivered")
    public ServiceOrder deliver(@PathParam("id") UUID id, @Valid @NotNull Deliver deliver) {
        CustomPermissions.require(identity(), "service_orders.complete");
        byte[] signature = null;
        if (deliver.signature() != null && !deliver.signature().isBlank()) {
            try {
                String data = deliver.signature().replaceFirst("^data:image/[a-z]+;base64,", "");
                signature = Base64.getDecoder().decode(data);
            } catch (IllegalArgumentException e) {
                throw CustomProblem.validation("signature", "A assinatura deve ser uma imagem PNG em base64.");
            }
        }
        java.util.function.Consumer<ServiceOrder> work = order -> {
            visible(order);
            if (!"completed".equals(order.status)) {
                throw invalidStatus(order.status, "entregar");
            }
            Charges.Charge charge = new Charges.Charge("service_order", order.id, "OS " + order.code,
                    order.customerId, order.storeId, Finance.today(),
                    deliver.paymentTermId() != null ? deliver.paymentTermId() : order.paymentTermId, order.total,
                    order.subtotalServices.compareTo(order.subtotalProducts) >= 0 ? Finance.SERVICES_CATEGORY
                            : Finance.SALES_CATEGORY);
            List<SalesOrderPayment> payments = deliver.payments() == null ? List.of() : deliver.payments();
            if (payments.isEmpty() && order.total.signum() > 0) {
                PaymentTerm term = charge.paymentTermId() == null ? null
                        : em().find(PaymentTerm.class, charge.paymentTermId());
                if (term == null) {
                    throw CustomProblem.validation("payments", "Informe os pagamentos ou a condição de pagamento.");
                }
                charges.receivable(charge, term);
            } else if (!payments.isEmpty()) {
                charges.collect(charge, payments, charges.check(charge, payments));
            }
            order.paidAmount = order.total;
            order.deliveredAt = Instant.now();
            move(order, "delivered", null);
        };
        if (signature == null) {
            return transition(id, "service_orders.complete", work);
        }
        images.replaceBytes(jwt.getClaim("tid") + "/service-orders/" + id + "/signature", signature, key -> {
            ServiceOrder order = em().find(ServiceOrder.class, id, LockModeType.PESSIMISTIC_WRITE);
            if (order == null) {
                throw new NotFoundException();
            }
            work.accept(order);
            String previous = order.customerSignaturePath;
            order.customerSignaturePath = key;
            em().flush();
            return previous;
        });
        return get(id);
    }

    @POST
    @Path("/{id}/cancel")
    @Operation(summary = "Cancel", description = "Any status before delivered → cancelled")
    public ServiceOrder cancel(@PathParam("id") UUID id, @Valid @NotNull Cancel cancel) {
        return transition(id, "service_orders.cancel", order -> {
            visible(order);
            if (List.of("delivered", "cancelled").contains(order.status)) {
                throw invalidStatus(order.status, "cancelar");
            }
            if (order.stockReserved) {
                stock.release(order.warehouseId, parts(order));
                order.stockReserved = false;
            }
            returnParts(order);
            order.cancelledAt = Instant.now();
            order.cancelReason = cancel.reason().trim();
            move(order, "cancelled", order.cancelReason);
        });
    }

    @PUT
    @Path("/{id}/signature")
    @Consumes(MediaType.MULTIPART_FORM_DATA)
    @Operation(summary = "Signature", description = "PNG of the customer's or the technician's signature")
    public ServiceOrder signature(@PathParam("id") UUID id, @RestForm("file") FileUpload file,
            @RestForm("kind") String kind) {
        CustomPermissions.require(identity(), "service_orders.update");
        if (!"customer".equals(kind) && !"technician".equals(kind)) {
            throw CustomProblem.validation("kind", "Informe customer ou technician.");
        }
        images.replace(jwt.getClaim("tid") + "/service-orders/" + id + "/signature", AuthResourceV1.requireFile(file),
                key -> {
                    ServiceOrder order = em().find(ServiceOrder.class, id, LockModeType.PESSIMISTIC_WRITE);
                    if (order == null) {
                        throw new NotFoundException();
                    }
                    visible(order);
                    if ("cancelled".equals(order.status)) {
                        throw invalidStatus(order.status, "assinar");
                    }
                    String previous;
                    if ("customer".equals(kind)) {
                        previous = order.customerSignaturePath;
                        order.customerSignaturePath = key;
                    } else {
                        previous = order.technicianSignaturePath;
                        order.technicianSignaturePath = key;
                    }
                    em().flush();
                    return previous;
                });
        return get(id);
    }

    @GET
    @Path("/board")
    @Operation(summary = "Board", description = "The open orders by status, with the counts")
    public List<Column> board() {
        require(".read");
        Map<String, Column> columns = new LinkedHashMap<>();
        String visibility = can(VIEW_ALL) ? "" : " and (o.technicianId = :user or o.attendantId = :user)";
        for (String status : BOARD) {
            var count = em().createQuery("select count(o) from ServiceOrder o where o.status = :status" + visibility,
                    Long.class).setParameter("status", status);
            var list = em().createQuery("select o, p.name from ServiceOrder o, Partner p where p.id = o.customerId"
                    + " and o.status = :status" + visibility + " order by o.promisedAt nulls last, o.number",
                    Object[].class).setParameter("status", status).setMaxResults(50);
            if (!can(VIEW_ALL)) {
                count.setParameter("user", userId());
                list.setParameter("user", userId());
            }
            List<Card> cards = list.getResultList().stream().map(row -> {
                ServiceOrder o = (ServiceOrder) row[0];
                return new Card(o.id, o.code, o.priority, o.customerId, (String) row[1], o.technicianId, o.promisedAt,
                        o.getOverdue(), o.total);
            }).toList();
            columns.put(status, new Column(status, count.getSingleResult(), cards));
        }
        return new ArrayList<>(columns.values());
    }

    @GET
    @Path("/{id}/print")
    @Operation(summary = "Print", description = "The data of the printed order (entry and delivery)")
    public ServiceOrderPrint.Document print(@PathParam("id") UUID id) {
        require(".read");
        return ServiceOrderPrint.of(em(), jwt.getClaim("tid"), get(id));
    }
}
