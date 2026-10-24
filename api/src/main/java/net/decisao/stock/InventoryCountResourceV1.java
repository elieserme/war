package net.decisao.stock;

import java.math.BigDecimal;
import java.time.Instant;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;

import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import io.quarkus.runtime.annotations.RegisterForReflection;
import jakarta.inject.Inject;
import jakarta.validation.Valid;
import jakarta.validation.constraints.DecimalMin;
import jakarta.validation.constraints.NotEmpty;
import jakarta.validation.constraints.NotNull;
import jakarta.ws.rs.POST;
import jakarta.ws.rs.PUT;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import net.decisao.category.Categories;
import net.decisao.category.ProductCategory;
import net.decisao.custom.CustomDocumentResource;
import net.decisao.custom.CustomProblem;
import net.decisao.product.Product;

/**
 * Inventory counts (04 §6, §11.2), all under stock.inventory: start takes the snapshot of
 * the balances, PUT /items records the counts, close moves each difference (reason
 * inventory, at the current average cost).
 */
@Path("/v1/inventory-counts")
@Tag(name = "Inventory count (v1)", description = "Inventory counts")
public class InventoryCountResourceV1 extends CustomDocumentResource<InventoryCount> {

    static final String PERMISSION = "stock.inventory";

    @RegisterForReflection
    public record Count(@NotNull UUID productId, @NotNull @DecimalMin("0") BigDecimal countedQuantity) {
    }

    @RegisterForReflection
    public record Counts(@NotEmpty List<@Valid @NotNull Count> items) {
    }

    @Inject
    StockService stock;

    public InventoryCountResourceV1() {
        super(InventoryCount.class, "inventory");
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
    protected String status(InventoryCount entity) {
        return entity.status;
    }

    @Override
    protected Set<String> editableStatuses() {
        return Set.of("open");
    }

    @Override
    protected void keepReadOnly(InventoryCount entity, InventoryCount existing) {
        if (existing != null) {
            entity.number = existing.number;
            entity.code = existing.code;
            entity.status = existing.status;
            entity.startedAt = existing.startedAt;
            entity.closedAt = existing.closedAt;
        } else if (entity.number == null) {
            var next = sequences.next("inventory_count");
            entity.number = next.number();
            entity.code = next.code();
            entity.status = "open";
            entity.startedAt = null;
            entity.closedAt = null;
        }
        // Nothing is counted before the count starts
        entity.items.forEach(item -> {
            item.expectedQuantity = null;
            item.countedQuantity = null;
            item.countedBy = null;
            item.countedAt = null;
        });
    }

    @Override
    protected void validateDocument(InventoryCount entity, InventoryCount existing) {
        stock.requireWarehouse(entity.warehouseId, "warehouseId");
        if ("category".equals(entity.scope)
                && (entity.categoryId == null || em().find(ProductCategory.class, entity.categoryId) == null)) {
            throw CustomProblem.validation("categoryId", "Informe uma categoria existente.");
        }
        if ("selected".equals(entity.scope) ? entity.items.isEmpty() : !entity.items.isEmpty()) {
            throw CustomProblem.validation("items", "selected".equals(entity.scope)
                    ? "Informe os produtos da contagem."
                    : "Os itens vêm dos saldos ao iniciar a contagem.");
        }
        Set<UUID> products = new HashSet<>();
        for (int i = 0; i < entity.items.size(); i++) {
            Product product = em().find(Product.class, entity.items.get(i).productId);
            if (product == null || !product.controlsStock) {
                throw CustomProblem.validation("items[" + i + "].productId",
                        product == null ? "Produto não encontrado." : product.sku + " não controla estoque.");
            }
            if (!products.add(product.id)) {
                throw CustomProblem.validation("items[" + i + "].productId", "Produto repetido na contagem.");
            }
        }
    }

    @POST
    @Path("/{id}/start")
    @Operation(summary = "Start", description = "Snapshot of the balances: open → counting")
    public InventoryCount start(@PathParam("id") UUID id) {
        return transition(id, PERMISSION, count -> {
            if (!"open".equals(count.status)) {
                throw invalidStatus(count.status, "iniciar");
            }
            stock.requireWarehouse(count.warehouseId, "warehouseId");
            List<UUID> products = switch (count.scope) {
                case "selected" -> count.items.stream().map(item -> item.productId).toList();
                case "category" -> em().createQuery("select id from Product where controlsStock = true and active = true"
                        + " and categoryId in :categories order by name", UUID.class)
                        .setParameter("categories", Categories.withSubcategories(em(), count.categoryId))
                        .getResultList();
                default -> em().createQuery(
                        "select id from Product where controlsStock = true and active = true order by name", UUID.class)
                        .getResultList();
            };
            Map<UUID, BigDecimal> balances = balances(count.warehouseId);
            Map<UUID, InventoryCountItem> current = new HashMap<>();
            count.items.forEach(item -> current.put(item.productId, item));
            List<InventoryCountItem> items = new ArrayList<>();
            for (UUID productId : products) {
                InventoryCountItem item = current.getOrDefault(productId, new InventoryCountItem());
                item.productId = productId;
                item.expectedQuantity = balances.getOrDefault(productId, BigDecimal.ZERO);
                items.add(item);
            }
            count.items.clear();
            count.items.addAll(items);
            count.status = "counting";
            count.startedAt = Instant.now();
        });
    }

    // A product out of the snapshot (e.g. found on the shelf) joins the count with its current balance
    @PUT
    @Path("/{id}/items")
    @Operation(summary = "Count", description = "Record counted quantities while counting")
    public InventoryCount count(@PathParam("id") UUID id, @Valid @NotNull Counts counts) {
        return transition(id, PERMISSION, count -> {
            if (!"counting".equals(count.status)) {
                throw invalidStatus(count.status, "contar");
            }
            Map<UUID, InventoryCountItem> items = new HashMap<>();
            count.items.forEach(item -> items.put(item.productId, item));
            Instant now = Instant.now();
            for (int i = 0; i < counts.items().size(); i++) {
                Count each = counts.items().get(i);
                InventoryCountItem item = items.get(each.productId());
                if (item == null) {
                    Product product = em().find(Product.class, each.productId());
                    if (product == null || !product.controlsStock) {
                        throw CustomProblem.validation("items[" + i + "].productId",
                                product == null ? "Produto não encontrado." : product.sku + " não controla estoque.");
                    }
                    item = new InventoryCountItem();
                    item.productId = product.id;
                    item.expectedQuantity = balances(count.warehouseId).getOrDefault(product.id, BigDecimal.ZERO);
                    count.items.add(item);
                    items.put(product.id, item);
                }
                item.countedQuantity = each.countedQuantity();
                item.countedBy = userId();
                item.countedAt = now;
            }
        });
    }

    // Items not counted are left as they are
    @POST
    @Path("/{id}/close")
    @Operation(summary = "Close", description = "Adjust the differences: counting → closed")
    public InventoryCount close(@PathParam("id") UUID id) {
        return transition(id, PERMISSION, count -> {
            if (!"counting".equals(count.status)) {
                throw invalidStatus(count.status, "fechar");
            }
            List<StockService.Line> in = new ArrayList<>();
            List<StockService.Line> out = new ArrayList<>();
            for (InventoryCountItem item : count.items) {
                BigDecimal difference = item.getDifference();
                if (difference == null || difference.signum() == 0) {
                    continue;
                }
                (difference.signum() > 0 ? in : out).add(new StockService.Line(item.productId, difference.abs()));
            }
            var source = StockService.Source.of("inventory", "inventory_count", count.id);
            // The count is the truth: it may take the balance below zero
            stock.move(count.warehouseId, StockMovement.IN, source, in, true);
            stock.move(count.warehouseId, StockMovement.OUT, source, out, true);
            count.status = "closed";
            count.closedAt = Instant.now();
        });
    }

    @POST
    @Path("/{id}/cancel")
    @Operation(summary = "Cancel", description = "open or counting → cancelled")
    public InventoryCount cancel(@PathParam("id") UUID id) {
        return transition(id, PERMISSION, count -> {
            if (!"open".equals(count.status) && !"counting".equals(count.status)) {
                throw invalidStatus(count.status, "cancelar");
            }
            count.status = "cancelled";
        });
    }

    private Map<UUID, BigDecimal> balances(UUID warehouseId) {
        Map<UUID, BigDecimal> balances = new HashMap<>();
        em().createQuery("select productId, quantity from StockBalance where warehouseId = :warehouse", Object[].class)
                .setParameter("warehouse", warehouseId).getResultList()
                .forEach(row -> balances.put((UUID) row[0], (BigDecimal) row[1]));
        return balances;
    }
}
