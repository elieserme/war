package net.decisao.purchase;

import java.math.BigDecimal;
import java.time.Instant;
import java.time.LocalDate;
import java.util.ArrayList;
import java.util.List;
import java.util.UUID;

import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import jakarta.inject.Inject;
import jakarta.persistence.LockModeType;
import jakarta.ws.rs.POST;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import net.decisao.custom.CustomDocumentResource;
import net.decisao.custom.CustomProblem;
import net.decisao.finance.Finance;
import net.decisao.finance.FinancialCategory;
import net.decisao.finance.FinancialTitle;
import net.decisao.payment.PaymentTerm;
import net.decisao.product.Product;
import net.decisao.stock.StockMovement;
import net.decisao.stock.StockService;
import net.decisao.stock.Warehouse;

/**
 * Receipts of goods (04 §7, §11.5). Confirming moves the stock in at the cost of each item
 * with its share of freight and other costs, updates the product costs (and the sale price
 * when asked) and the received quantities of the order. The payable title of
 * generatePayable is made with them.
 */
@Path("/v1/purchase-receipts")
@Tag(name = "Purchase receipt (v1)", description = "Receipts of goods")
public class PurchaseReceiptResourceV1 extends CustomDocumentResource<PurchaseReceipt> {

    @Inject
    StockService stock;

    @Inject
    Finance finance;

    public PurchaseReceiptResourceV1() {
        super(PurchaseReceipt.class, "purchase_receipts");
    }

    @Override
    protected List<String> searchFields() {
        return List.of("code", "invoiceNumber", "invoiceKey");
    }

    @Override
    protected String status(PurchaseReceipt entity) {
        return entity.status;
    }

    @Override
    protected void keepReadOnly(PurchaseReceipt entity, PurchaseReceipt existing) {
        if (existing != null) {
            entity.number = existing.number;
            entity.code = existing.code;
            entity.status = existing.status;
            entity.receivedAt = existing.receivedAt;
        } else if (entity.number == null) {
            var next = sequences.next("purchase_receipt");
            entity.number = next.number();
            entity.code = next.code();
            entity.status = "draft";
            entity.receivedAt = null;
        }
    }

    @Override
    protected void validateDocument(PurchaseReceipt entity, PurchaseReceipt existing) {
        Purchases.requireSupplier(em(), entity.supplierId);
        stock.requireWarehouse(entity.warehouseId, "warehouseId");
        if (entity.paymentTermId != null && em().find(PaymentTerm.class, entity.paymentTermId) == null) {
            throw CustomProblem.validation("paymentTermId", "Condição de pagamento não encontrada.");
        }
        if (entity.financialCategoryId != null) {
            FinancialCategory category = em().find(FinancialCategory.class, entity.financialCategoryId);
            if (category == null || !"expense".equals(category.kind)) {
                throw CustomProblem.validation("financialCategoryId", "Informe uma categoria de despesa.");
            }
        }
        PurchaseOrder order = null;
        if (entity.purchaseOrderId != null) {
            order = em().find(PurchaseOrder.class, entity.purchaseOrderId);
            if (order == null) {
                throw CustomProblem.validation("purchaseOrderId", "Pedido de compra não encontrado.");
            }
            if (!order.supplierId.equals(entity.supplierId)) {
                throw CustomProblem.validation("supplierId", "O fornecedor deve ser o do pedido.");
            }
        }
        for (int i = 0; i < entity.items.size(); i++) {
            PurchaseReceiptItem item = entity.items.get(i);
            Product product = Purchases.requireProduct(em(), item.productId, i);
            item.description = item.description == null || item.description.isBlank() ? product.name : item.description;
            if (item.purchaseOrderItemId != null) {
                PurchaseOrderItem orderItem = order == null ? null
                        : order.items.stream().filter(each -> each.id.equals(item.purchaseOrderItemId)).findFirst()
                                .orElse(null);
                if (orderItem == null || !orderItem.productId.equals(item.productId)) {
                    throw CustomProblem.validation("items[" + i + "].purchaseOrderItemId",
                            "Item do pedido não encontrado para este produto.");
                }
            }
            if (item.updateSalePrice && item.newSalePrice == null) {
                throw CustomProblem.validation("items[" + i + "].newSalePrice", "Informe o novo preço de venda.");
            }
        }
        Purchases.totals(entity);
    }

    @POST
    @Path("/{id}/confirm")
    @Operation(summary = "Confirm", description = "Stock in, costs and the order: draft → confirmed")
    public PurchaseReceipt confirm(@PathParam("id") UUID id) {
        return transition(id, "purchase_receipts.confirm", receipt -> {
            if (!"draft".equals(receipt.status)) {
                throw invalidStatus(receipt.status, "confirmar");
            }
            PurchaseOrder order = lockOrder(receipt);
            if (order != null && !"sent".equals(order.status) && !"partially_received".equals(order.status)) {
                throw CustomProblem.conflict("invalid_status",
                        "O pedido " + order.code + " está em " + order.status + " e não pode ser recebido.");
            }
            stock.requireWarehouse(receipt.warehouseId, "warehouseId");
            Purchases.totals(receipt);
            if (order != null) {
                receive(order, receipt, BigDecimal.ONE);
            }
            List<StockService.Line> lines = new ArrayList<>();
            for (PurchaseReceiptItem item : receipt.items) {
                BigDecimal cost = PurchaseTotals.entryCost(item.total, item.apportionedCosts, item.quantity);
                lines.add(new StockService.Line(item.productId, item.quantity, cost, null));
                Product product = em().find(Product.class, item.productId);
                product.costPrice = cost;
                if (item.updateSalePrice) {
                    product.salePrice = item.newSalePrice;
                }
            }
            stock.move(receipt.warehouseId, StockMovement.IN,
                    StockService.Source.of("purchase", "purchase_receipt", receipt.id), lines, false);
            if (receipt.generatePayable) {
                payable(receipt);
            }
            receipt.status = "confirmed";
            receipt.receivedAt = Instant.now();
        });
    }

    /**
     * The payable of the receipt (04 §11.5): installments by the term from the invoice date
     * (or today), in the category given or "Compras de mercadorias".
     */
    private void payable(PurchaseReceipt receipt) {
        UUID category = receipt.financialCategoryId != null ? receipt.financialCategoryId
                : finance.categoryByCode(Finance.PURCHASES_CATEGORY);
        if (category == null) {
            throw CustomProblem.validation("financialCategoryId", "Informe a categoria da conta a pagar.");
        }
        if (receipt.total.signum() <= 0) {
            return;
        }
        LocalDate base = receipt.invoiceDate == null ? Finance.today() : receipt.invoiceDate;
        PaymentTerm term = receipt.paymentTermId == null ? null : em().find(PaymentTerm.class, receipt.paymentTermId);
        List<Finance.Due> dues = term == null ? List.of(new Finance.Due(base, receipt.total))
                : Finance.split(receipt.total, term, base);
        String description = "Compra " + receipt.code
                + (receipt.invoiceNumber == null ? "" : " (NF " + receipt.invoiceNumber + ")");
        FinancialTitle title = finance.createTitle("payable", receipt.supplierId, description, category,
                em().find(Warehouse.class, receipt.warehouseId).storeId, "purchase_receipt", receipt.id, dues, null);
        title.documentNumber = receipt.invoiceNumber;
    }

    // A confirmed receipt takes its goods back out (409 insufficient_stock when they were used)
    @POST
    @Path("/{id}/cancel")
    @Operation(summary = "Cancel", description = "draft → cancelled; confirmed → cancelled, reversing the stock")
    public PurchaseReceipt cancel(@PathParam("id") UUID id) {
        return transition(id, "purchase_receipts.confirm", receipt -> {
            if ("confirmed".equals(receipt.status)) {
                PurchaseOrder order = lockOrder(receipt);
                if (order != null) {
                    receive(order, receipt, BigDecimal.ONE.negate());
                }
                // Exits take the current average cost (04 §11.2)
                List<StockService.Line> lines = receipt.items.stream()
                        .map(item -> new StockService.Line(item.productId, item.quantity, null,
                                "Cancelamento de " + receipt.code))
                        .toList();
                stock.move(receipt.warehouseId, StockMovement.OUT,
                        StockService.Source.of("reversal", "purchase_receipt", receipt.id), lines, false);
                // The payable goes with it, unless something was paid (reverse it first)
                em().createQuery("from FinancialTitle where sourceType = 'purchase_receipt' and sourceId = :id",
                        FinancialTitle.class).setParameter("id", receipt.id).getResultList()
                        .forEach(title -> finance.cancel(title, "Cancelamento de " + receipt.code));
            } else if (!"draft".equals(receipt.status)) {
                throw invalidStatus(receipt.status, "cancelar");
            }
            receipt.status = "cancelled";
        });
    }

    private PurchaseOrder lockOrder(PurchaseReceipt receipt) {
        return receipt.purchaseOrderId == null ? null
                : em().find(PurchaseOrder.class, receipt.purchaseOrderId, LockModeType.PESSIMISTIC_WRITE);
    }

    // Adds (sign 1) or takes back (sign -1) the received quantities of the order and updates its status
    private void receive(PurchaseOrder order, PurchaseReceipt receipt, BigDecimal sign) {
        for (int i = 0; i < receipt.items.size(); i++) {
            PurchaseReceiptItem item = receipt.items.get(i);
            if (item.purchaseOrderItemId == null) {
                continue;
            }
            PurchaseOrderItem orderItem = order.items.stream()
                    .filter(each -> each.id.equals(item.purchaseOrderItemId)).findFirst().orElseThrow();
            BigDecimal received = orderItem.receivedQuantity.add(item.quantity.multiply(sign));
            if (received.compareTo(orderItem.quantity) > 0) {
                throw CustomProblem.validation("items[" + i + "].quantity", "Recebimento maior que o saldo do pedido ("
                        + orderItem.quantity.subtract(orderItem.receivedQuantity).stripTrailingZeros().toPlainString()
                        + ").");
            }
            orderItem.receivedQuantity = received.max(BigDecimal.ZERO);
        }
        boolean all = order.items.stream().allMatch(each -> each.receivedQuantity.compareTo(each.quantity) >= 0);
        boolean any = order.items.stream().anyMatch(each -> each.receivedQuantity.signum() > 0);
        order.status = all ? "received" : any ? "partially_received" : "sent";
    }
}
