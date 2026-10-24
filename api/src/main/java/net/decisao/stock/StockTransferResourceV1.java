package net.decisao.stock;

import java.time.Instant;
import java.util.HashSet;
import java.util.List;
import java.util.Set;
import java.util.UUID;

import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import jakarta.inject.Inject;
import jakarta.ws.rs.POST;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import net.decisao.custom.CustomDocumentResource;
import net.decisao.custom.CustomProblem;
import net.decisao.product.Product;

/**
 * Transfers between warehouses (04 §6): every action needs stock.transfer. Completing it
 * moves the stock out of the origin at its average cost and into the destination with
 * that cost (04 §11.2).
 */
@Path("/v1/stock/transfers")
@Tag(name = "Stock transfer (v1)", description = "Transfers between warehouses")
public class StockTransferResourceV1 extends CustomDocumentResource<StockTransfer> {

    static final String PERMISSION = "stock.transfer";

    @Inject
    StockService stock;

    public StockTransferResourceV1() {
        super(StockTransfer.class, "stock");
    }

    @Override
    protected String permissionFor(String action) {
        return PERMISSION;
    }

    @Override
    protected List<String> searchFields() {
        return List.of("code", "notes");
    }

    @Override
    protected String status(StockTransfer entity) {
        return entity.status;
    }

    @Override
    protected void keepReadOnly(StockTransfer entity, StockTransfer existing) {
        if (existing != null) {
            entity.number = existing.number;
            entity.code = existing.code;
            entity.status = existing.status;
            entity.completedAt = existing.completedAt;
        } else if (entity.number == null) {
            var next = sequences.next("stock_transfer");
            entity.number = next.number();
            entity.code = next.code();
            entity.status = "draft";
            entity.completedAt = null;
        }
    }

    @Override
    protected void validateDocument(StockTransfer entity, StockTransfer existing) {
        stock.requireWarehouse(entity.fromWarehouseId, "fromWarehouseId");
        stock.requireWarehouse(entity.toWarehouseId, "toWarehouseId");
        if (entity.fromWarehouseId.equals(entity.toWarehouseId)) {
            throw CustomProblem.validation("toWarehouseId", "O destino deve ser outro depósito.");
        }
        Set<UUID> products = new HashSet<>();
        for (int i = 0; i < entity.items.size(); i++) {
            StockTransferItem item = entity.items.get(i);
            Product product = em().find(Product.class, item.productId);
            if (product == null || !product.controlsStock) {
                throw CustomProblem.validation("items[" + i + "].productId",
                        product == null ? "Produto não encontrado." : product.sku + " não controla estoque.");
            }
            if (!products.add(item.productId)) {
                throw CustomProblem.validation("items[" + i + "].productId", "Produto repetido na transferência.");
            }
        }
    }

    @POST
    @Path("/{id}/complete")
    @Operation(summary = "Complete", description = "Move the stock: draft → completed")
    public StockTransfer complete(@PathParam("id") UUID id) {
        return transition(id, PERMISSION, transfer -> {
            if (!"draft".equals(transfer.status)) {
                throw invalidStatus(transfer.status, "concluir");
            }
            stock.requireWarehouse(transfer.fromWarehouseId, "fromWarehouseId");
            stock.requireWarehouse(transfer.toWarehouseId, "toWarehouseId");
            List<StockService.Line> lines = transfer.items.stream()
                    .map(item -> new StockService.Line(item.productId, item.quantity)).toList();
            List<StockMovement> out = stock.move(transfer.fromWarehouseId, StockMovement.OUT,
                    StockService.Source.of("transfer_out", "stock_transfer", transfer.id), lines, false);
            // The destination gets the cost the origin had
            List<StockService.Line> in = new java.util.ArrayList<>();
            for (int i = 0; i < lines.size(); i++) {
                in.add(new StockService.Line(lines.get(i).productId(), lines.get(i).quantity(),
                        out.get(i) == null ? null : out.get(i).unitCost, null));
            }
            stock.move(transfer.toWarehouseId, StockMovement.IN,
                    StockService.Source.of("transfer_in", "stock_transfer", transfer.id), in, false);
            transfer.status = "completed";
            transfer.completedAt = Instant.now();
        });
    }

    @POST
    @Path("/{id}/cancel")
    @Operation(summary = "Cancel", description = "Cancel a draft: draft → cancelled")
    public StockTransfer cancel(@PathParam("id") UUID id) {
        return transition(id, PERMISSION, transfer -> {
            if (!"draft".equals(transfer.status)) {
                throw invalidStatus(transfer.status, "cancelar");
            }
            transfer.status = "cancelled";
        });
    }
}
