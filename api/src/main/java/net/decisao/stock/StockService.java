package net.decisao.stock;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.time.Instant;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;

import com.github.f4b6a3.uuid.UuidCreator;

import io.quarkus.security.identity.SecurityIdentity;
import jakarta.enterprise.context.ApplicationScoped;
import jakarta.inject.Inject;
import jakarta.persistence.EntityManager;
import jakarta.persistence.LockModeType;
import net.decisao.custom.CustomPermissions;
import net.decisao.custom.CustomProblem;
import net.decisao.product.Product;

/**
 * The only way the stock changes (04 §11.2): each line becomes a StockMovement and updates
 * the StockBalance of the product in the warehouse, locked (SELECT ... FOR UPDATE) until
 * the commit of the caller's transaction, so concurrent documents never oversell.
 *
 * Entries recompute the weighted average cost; exits take the current one and keep it.
 * Products that do not control stock (services) make no movement.
 */
@ApplicationScoped
public class StockService {

    // Until the company settings exist (02 §11), negative stock is never allowed
    public static final boolean ALLOW_NEGATIVE_STOCK = false;

    /** A product and quantity; unitCost only for entries (null = the current average cost). */
    public record Line(UUID productId, BigDecimal quantity, BigDecimal unitCost, String notes) {

        public Line(UUID productId, BigDecimal quantity) {
            this(productId, quantity, null, null);
        }
    }

    /** The source of the movements: what made them. */
    public record Source(String reason, String sourceType, UUID sourceId, UUID reversalOf) {

        public static Source of(String reason, String sourceType, UUID sourceId) {
            return new Source(reason, sourceType, sourceId, null);
        }
    }

    @Inject
    EntityManager em;

    @Inject
    SecurityIdentity identity;

    public Warehouse requireWarehouse(UUID warehouseId, String field) {
        Warehouse warehouse = warehouseId == null ? null : em.find(Warehouse.class, warehouseId);
        if (warehouse == null) {
            throw CustomProblem.validation(field, "Depósito não encontrado.");
        }
        if (!warehouse.active) {
            throw CustomProblem.validation(field, "O depósito está inativo.");
        }
        return warehouse;
    }

    /**
     * Moves the lines in or out of the warehouse. An exit larger than the available
     * quantity is a 409 insufficient_stock listing every short line ("items[i]"), unless
     * allowNegative (inventory and reversals of entries that were already used).
     * Answers the movements made, in the order of the lines (null for lines without stock control).
     */
    public List<StockMovement> move(UUID warehouseId, String direction, Source source, List<Line> lines,
            boolean allowNegative) {
        // Locks are taken in product order, so two documents never wait for each other
        List<Integer> order = productOrder(lines);

        StockMovement[] movements = new StockMovement[lines.size()];
        Map<String, List<String>> shortages = new LinkedHashMap<>();
        for (int i : order) {
            Line line = lines.get(i);
            Product product = em.find(Product.class, line.productId());
            if (product == null) {
                throw CustomProblem.validation("items[" + i + "].productId", "Produto não encontrado.");
            }
            if (!product.controlsStock || "service".equals(product.kind)) {
                continue;
            }
            if (line.quantity() == null || line.quantity().signum() <= 0) {
                throw CustomProblem.validation("items[" + i + "].quantity", "A quantidade deve ser maior que zero.");
            }
            StockBalance balance = lockBalance(product.id, warehouseId);
            if (StockMovement.OUT.equals(direction) && !(allowNegative || ALLOW_NEGATIVE_STOCK)
                    && balance.available().compareTo(line.quantity()) < 0) {
                shortages.put("items[" + i + "]", List.of(product.sku + ": disponível "
                        + balance.available().stripTrailingZeros().toPlainString() + ", necessário "
                        + line.quantity().stripTrailingZeros().toPlainString() + "."));
                continue;
            }
            movements[i] = apply(product, balance, direction, source, line);
        }
        if (!shortages.isEmpty()) {
            throw new CustomProblem(409, "insufficient_stock", "Estoque insuficiente",
                    "Um ou mais itens não têm saldo disponível.", shortages);
        }
        return java.util.Arrays.asList(movements);
    }

    /**
     * Reserves the lines for a confirmed sale (04 §11.3): reserved_quantity grows, and the
     * available quantity must cover it (409 insufficient_stock as in move).
     */
    public void reserve(UUID warehouseId, List<Line> lines) {
        Map<String, List<String>> shortages = new LinkedHashMap<>();
        for (int i : productOrder(lines)) {
            Line line = lines.get(i);
            Product product = em.find(Product.class, line.productId());
            if (product == null || !product.controlsStock || "service".equals(product.kind)) {
                continue;
            }
            StockBalance balance = lockBalance(product.id, warehouseId);
            if (!ALLOW_NEGATIVE_STOCK && balance.available().compareTo(line.quantity()) < 0) {
                shortages.put("items[" + i + "]", List.of(product.sku + ": disponível "
                        + balance.available().stripTrailingZeros().toPlainString() + ", necessário "
                        + line.quantity().stripTrailingZeros().toPlainString() + "."));
                continue;
            }
            balance.reservedQuantity = balance.reservedQuantity.add(line.quantity());
            balance.updatedAt = Instant.now();
        }
        if (!shortages.isEmpty()) {
            throw new CustomProblem(409, "insufficient_stock", "Estoque insuficiente",
                    "Um ou mais itens não têm saldo disponível.", shortages);
        }
    }

    // Undoes reserve (the sale was completed, changed or cancelled)
    public void release(UUID warehouseId, List<Line> lines) {
        for (int i : productOrder(lines)) {
            Line line = lines.get(i);
            Product product = em.find(Product.class, line.productId());
            if (product == null || !product.controlsStock || "service".equals(product.kind)) {
                continue;
            }
            StockBalance balance = lockBalance(product.id, warehouseId);
            balance.reservedQuantity = balance.reservedQuantity.subtract(line.quantity()).max(BigDecimal.ZERO);
            balance.updatedAt = Instant.now();
        }
    }

    private static List<Integer> productOrder(List<Line> lines) {
        List<Integer> order = new ArrayList<>();
        for (int i = 0; i < lines.size(); i++) {
            order.add(i);
        }
        order.sort(Comparator.comparing(i -> lines.get(i).productId()));
        return order;
    }

    // The balance row, created when missing and locked until the commit
    public StockBalance lockBalance(UUID productId, UUID warehouseId) {
        em.createNativeQuery("""
                insert into stock_balance (id, product_id, warehouse_id, quantity, reserved_quantity, average_cost,
                    updated_at)
                values (?1, ?2, ?3, 0, 0, 0, now())
                on conflict (product_id, warehouse_id) do nothing""")
                .setParameter(1, UuidCreator.getTimeOrderedEpoch())
                .setParameter(2, productId)
                .setParameter(3, warehouseId)
                .executeUpdate();
        return em.createQuery("from StockBalance where productId = :product and warehouseId = :warehouse",
                StockBalance.class)
                .setParameter("product", productId)
                .setParameter("warehouse", warehouseId)
                .setLockMode(LockModeType.PESSIMISTIC_WRITE)
                .getSingleResult();
    }

    private StockMovement apply(Product product, StockBalance balance, String direction, Source source, Line line) {
        BigDecimal quantity = line.quantity().setScale(4, RoundingMode.HALF_UP);
        BigDecimal unitCost;
        if (StockMovement.IN.equals(direction)) {
            unitCost = (line.unitCost() == null ? balance.averageCost : line.unitCost()).setScale(4, RoundingMode.HALF_UP);
            // Weighted average; a balance at or below zero starts over from the entry cost
            balance.averageCost = balance.quantity.signum() <= 0
                    ? unitCost
                    : balance.quantity.multiply(balance.averageCost).add(quantity.multiply(unitCost))
                            .divide(balance.quantity.add(quantity), 4, RoundingMode.HALF_UP);
            balance.quantity = balance.quantity.add(quantity);
        } else {
            unitCost = balance.averageCost;
            balance.quantity = balance.quantity.subtract(quantity);
        }
        Instant now = Instant.now();
        balance.lastMovementAt = now;
        balance.updatedAt = now;

        StockMovement movement = new StockMovement();
        movement.createdBy = userId();
        movement.productId = product.id;
        movement.warehouseId = balance.warehouseId;
        movement.direction = direction;
        movement.reason = source.reason();
        movement.quantity = quantity;
        movement.unitCost = unitCost;
        movement.totalCost = quantity.multiply(unitCost).setScale(2, RoundingMode.HALF_UP);
        movement.balanceAfter = balance.quantity;
        movement.averageCostAfter = balance.averageCost;
        movement.sourceType = source.sourceType();
        movement.sourceId = source.sourceId();
        movement.reversalOf = source.reversalOf();
        movement.notes = line.notes() == null || line.notes().isBlank() ? null : line.notes().trim();
        movement.occurredAt = now;
        em.persist(movement);

        if (StockMovement.IN.equals(direction)) {
            em.flush();
            product.averageCost = consolidatedAverageCost(product.id, balance.averageCost);
        }
        return movement;
    }

    // products.average_cost: the average of the warehouses with stock, weighted by quantity
    private BigDecimal consolidatedAverageCost(UUID productId, BigDecimal fallback) {
        Object[] row = (Object[]) em.createNativeQuery("""
                select sum(quantity * average_cost), sum(quantity) from stock_balance
                where product_id = ?1 and quantity > 0""")
                .setParameter(1, productId)
                .getSingleResult();
        BigDecimal value = (BigDecimal) row[0];
        BigDecimal quantity = (BigDecimal) row[1];
        return value == null || quantity == null || quantity.signum() == 0
                ? fallback
                : value.divide(quantity, 4, RoundingMode.HALF_UP);
    }

    private UUID userId() {
        return CustomPermissions.userId(identity);
    }
}
