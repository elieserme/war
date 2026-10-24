package net.decisao.purchase;

import java.math.BigDecimal;
import java.time.Instant;
import java.util.List;
import java.util.UUID;

import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import io.quarkus.narayana.jta.QuarkusTransaction;
import io.quarkus.runtime.annotations.RegisterForReflection;
import jakarta.inject.Inject;
import jakarta.persistence.LockModeType;
import jakarta.validation.Valid;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Size;
import jakarta.ws.rs.NotFoundException;
import jakarta.ws.rs.POST;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import jakarta.ws.rs.core.Response;
import net.decisao.custom.CustomDocumentResource;
import net.decisao.custom.CustomPermissions;
import net.decisao.custom.CustomProblem;
import net.decisao.payment.PaymentTerm;
import net.decisao.product.Product;
import net.decisao.stock.StockService;
import net.decisao.stock.Warehouse;
import net.decisao.store.Store;

@Path("/v1/purchase-orders")
@Tag(name = "Purchase order (v1)", description = "Purchase orders")
public class PurchaseOrderResourceV1 extends CustomDocumentResource<PurchaseOrder> {

    @RegisterForReflection
    public record Cancel(@NotBlank @Size(max = 1000) String reason) {
    }

    @Inject
    StockService stock;

    public PurchaseOrderResourceV1() {
        super(PurchaseOrder.class, "purchase_orders");
    }

    @Override
    protected List<String> searchFields() {
        return List.of("code", "notes");
    }

    @Override
    protected String status(PurchaseOrder entity) {
        return entity.status;
    }

    @Override
    protected void keepReadOnly(PurchaseOrder entity, PurchaseOrder existing) {
        if (existing != null) {
            entity.number = existing.number;
            entity.code = existing.code;
            entity.status = existing.status;
            entity.sentAt = existing.sentAt;
            entity.cancelledAt = existing.cancelledAt;
            entity.cancelReason = existing.cancelReason;
        } else if (entity.number == null) {
            var next = sequences.next("purchase_order");
            entity.number = next.number();
            entity.code = next.code();
            entity.status = "draft";
            entity.sentAt = null;
            entity.cancelledAt = null;
            entity.cancelReason = null;
        }
    }

    @Override
    protected void validateDocument(PurchaseOrder entity, PurchaseOrder existing) {
        Purchases.requireSupplier(em(), entity.supplierId);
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
            throw CustomProblem.validation("warehouseId", "O depósito deve ser da loja do pedido.");
        }
        if (entity.paymentTermId != null && em().find(PaymentTerm.class, entity.paymentTermId) == null) {
            throw CustomProblem.validation("paymentTermId", "Condição de pagamento não encontrada.");
        }
        if (entity.expectedDate != null && entity.expectedDate.isBefore(entity.issueDate)) {
            throw CustomProblem.validation("expectedDate", "A previsão deve ser depois da emissão.");
        }
        BigDecimal subtotal = BigDecimal.ZERO;
        BigDecimal discount = BigDecimal.ZERO;
        for (int i = 0; i < entity.items.size(); i++) {
            PurchaseOrderItem item = entity.items.get(i);
            Product product = Purchases.requireProduct(em(), item.productId, i);
            item.line = (short) (i + 1);
            item.description = item.description == null || item.description.isBlank() ? product.name : item.description;
            item.receivedQuantity = BigDecimal.ZERO;
            item.total = PurchaseTotals.itemTotal(i, item.quantity, item.unitCost, item.discountAmount);
            subtotal = subtotal.add(PurchaseTotals.gross(item.quantity, item.unitCost));
            discount = discount.add(item.discountAmount);
        }
        var totals = PurchaseTotals.document(subtotal, discount, entity.freightAmount, entity.otherCosts);
        entity.subtotal = totals.subtotal();
        entity.discountAmount = totals.discount();
        entity.total = totals.total();
    }

    @POST
    @Path("/{id}/send")
    @Operation(summary = "Send", description = "draft → sent")
    public PurchaseOrder send(@PathParam("id") UUID id) {
        return transition(id, "purchase_orders.approve", order -> {
            if (!"draft".equals(order.status)) {
                throw invalidStatus(order.status, "enviar");
            }
            order.status = "sent";
            order.sentAt = Instant.now();
        });
    }

    // Only without confirmed receipts; its draft receipts can no longer be confirmed
    @POST
    @Path("/{id}/cancel")
    @Operation(summary = "Cancel", description = "draft or sent → cancelled")
    public PurchaseOrder cancel(@PathParam("id") UUID id, @Valid @NotNull Cancel cancel) {
        return transition(id, "purchase_orders.approve", order -> {
            if (!"draft".equals(order.status) && !"sent".equals(order.status)) {
                throw invalidStatus(order.status, "cancelar");
            }
            order.status = "cancelled";
            order.cancelledAt = Instant.now();
            order.cancelReason = cancel.reason().trim();
        });
    }

    /**
     * A draft receipt of what is still to be received, in the order's warehouse; the freight
     * and other costs of the order come with the first receipt.
     */
    @POST
    @Path("/{id}/receive")
    @Operation(summary = "Receive", description = "Create a draft receipt with what is left to receive")
    public Response receive(@PathParam("id") UUID id) {
        CustomPermissions.require(identity(), "purchase_receipts.create");
        UUID receiptId = QuarkusTransaction.requiringNew().call(() -> {
            PurchaseOrder order = em().find(PurchaseOrder.class, id, LockModeType.PESSIMISTIC_WRITE);
            if (order == null) {
                throw new NotFoundException();
            }
            if (!"sent".equals(order.status) && !"partially_received".equals(order.status)) {
                throw invalidStatus(order.status, "receber");
            }
            Long receipts = em().createQuery("select count(r) from PurchaseReceipt r where r.purchaseOrderId = :order"
                    + " and r.status = 'confirmed'", Long.class).setParameter("order", id).getSingleResult();
            PurchaseReceipt receipt = new PurchaseReceipt();
            var next = sequences.next("purchase_receipt");
            receipt.number = next.number();
            receipt.code = next.code();
            receipt.purchaseOrderId = order.id;
            receipt.supplierId = order.supplierId;
            receipt.warehouseId = order.warehouseId;
            receipt.paymentTermId = order.paymentTermId;
            receipt.freightAmount = receipts == 0 ? order.freightAmount : BigDecimal.ZERO;
            receipt.otherCosts = receipts == 0 ? order.otherCosts : BigDecimal.ZERO;
            for (PurchaseOrderItem orderItem : order.items) {
                BigDecimal left = orderItem.quantity.subtract(orderItem.receivedQuantity);
                if (left.signum() <= 0) {
                    continue;
                }
                PurchaseReceiptItem item = new PurchaseReceiptItem();
                item.purchaseOrderItemId = orderItem.id;
                item.productId = orderItem.productId;
                item.description = orderItem.description;
                item.quantity = left;
                item.unitCost = orderItem.unitCost;
                // The discount of the order item, in proportion to what is left
                item.discountAmount = orderItem.discountAmount.multiply(left)
                        .divide(orderItem.quantity, 2, java.math.RoundingMode.HALF_UP);
                receipt.items.add(item);
            }
            Purchases.totals(receipt);
            em().persist(receipt);
            em().flush();
            return receipt.id;
        });
        return Response.status(Response.Status.CREATED)
                .header("Location", uriInfo().getBaseUriBuilder().path("v1/purchase-receipts").path(receiptId.toString())
                        .build())
                .entity(em().find(PurchaseReceipt.class, receiptId))
                .build();
    }
}
