package net.decisao.stock;

import java.math.BigDecimal;
import java.time.Instant;
import java.time.LocalDate;
import java.time.ZoneId;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.UUID;

import io.quarkus.runtime.annotations.RegisterForReflection;
import jakarta.enterprise.context.ApplicationScoped;
import jakarta.inject.Inject;
import jakarta.persistence.EntityManager;
import jakarta.persistence.TypedQuery;

/**
 * Reads of the stock: balances and movements with their product and warehouse, filtered
 * and paginated (04 §6). Costs are left null for whoever cannot see them.
 */
@ApplicationScoped
public class StockQueries {

    // Dates of the filters are days of the company (01 §5): São Paulo until the company has a timezone
    public static final ZoneId ZONE = ZoneId.of("America/Sao_Paulo");

    @RegisterForReflection
    public record BalanceView(UUID productId, String sku, String name, UUID warehouseId, String warehouseCode,
            String warehouseName, UUID storeId, BigDecimal quantity, BigDecimal reserved, BigDecimal available,
            BigDecimal averageCost, BigDecimal minStock, Instant lastMovementAt) {
    }

    @RegisterForReflection
    public record MovementView(UUID id, UUID productId, String sku, String name, UUID warehouseId,
            String warehouseCode, String direction, String reason, BigDecimal quantity, BigDecimal unitCost,
            BigDecimal totalCost, BigDecimal balanceAfter, BigDecimal averageCostAfter, String sourceType,
            UUID sourceId, UUID reversalOf, String notes, Instant occurredAt, UUID createdBy) {
    }

    public record Page<T>(List<T> items, long total) {
    }

    public record BalanceFilter(UUID warehouseId, UUID storeId, UUID productId, List<UUID> categoryIds, String q,
            boolean belowMin, boolean nonZero) {
    }

    public record MovementFilter(UUID productId, UUID warehouseId, String reason, String direction,
            String sourceType, UUID sourceId, LocalDate dateFrom, LocalDate dateTo) {
    }

    @Inject
    EntityManager em;

    public Page<BalanceView> balances(BalanceFilter filter, int page, int size, boolean withCost) {
        StringBuilder where = new StringBuilder();
        Map<String, Object> params = new HashMap<>();
        if (filter.warehouseId() != null) {
            where.append(" and b.warehouseId = :warehouse");
            params.put("warehouse", filter.warehouseId());
        }
        if (filter.storeId() != null) {
            where.append(" and w.storeId = :store");
            params.put("store", filter.storeId());
        }
        if (filter.productId() != null) {
            where.append(" and b.productId = :product");
            params.put("product", filter.productId());
        }
        if (filter.categoryIds() != null) {
            where.append(" and p.categoryId in :categories");
            params.put("categories", filter.categoryIds());
        }
        if (filter.q() != null && !filter.q().isBlank()) {
            where.append(" and (lower(p.name) like :q or lower(p.sku) like :q or p.barcode like :q)");
            params.put("q", "%" + filter.q().trim().toLowerCase(Locale.ROOT) + "%");
        }
        if (filter.belowMin()) {
            where.append(" and b.quantity < p.minStock");
        }
        if (filter.nonZero()) {
            where.append(" and b.quantity <> 0");
        }
        String sql = " from StockBalance b, Product p, Warehouse w where p.id = b.productId and w.id = b.warehouseId"
                + where;
        TypedQuery<Object[]> query = em.createQuery("select b, p.sku, p.name, w.code, w.name, w.storeId, p.minStock"
                + sql + " order by p.name, w.code", Object[].class);
        params.forEach(query::setParameter);
        List<BalanceView> items = new ArrayList<>();
        for (Object[] row : query.setFirstResult(page * size).setMaxResults(size).getResultList()) {
            StockBalance b = (StockBalance) row[0];
            items.add(new BalanceView(b.productId, (String) row[1], (String) row[2], b.warehouseId, (String) row[3],
                    (String) row[4], (UUID) row[5], b.quantity, b.reservedQuantity, b.available(),
                    withCost ? b.averageCost : null, (BigDecimal) row[6], b.lastMovementAt));
        }
        TypedQuery<Long> count = em.createQuery("select count(b)" + sql, Long.class);
        params.forEach(count::setParameter);
        return new Page<>(items, count.getSingleResult());
    }

    public Page<MovementView> movements(MovementFilter filter, int page, int size, boolean withCost) {
        StringBuilder where = new StringBuilder();
        Map<String, Object> params = new HashMap<>();
        if (filter.productId() != null) {
            where.append(" and m.productId = :product");
            params.put("product", filter.productId());
        }
        if (filter.warehouseId() != null) {
            where.append(" and m.warehouseId = :warehouse");
            params.put("warehouse", filter.warehouseId());
        }
        if (filter.reason() != null) {
            where.append(" and m.reason = :reason");
            params.put("reason", filter.reason());
        }
        if (filter.direction() != null) {
            where.append(" and m.direction = :direction");
            params.put("direction", filter.direction());
        }
        if (filter.sourceType() != null) {
            where.append(" and m.sourceType = :sourceType");
            params.put("sourceType", filter.sourceType());
        }
        if (filter.sourceId() != null) {
            where.append(" and m.sourceId = :sourceId");
            params.put("sourceId", filter.sourceId());
        }
        if (filter.dateFrom() != null) {
            where.append(" and m.occurredAt >= :from");
            params.put("from", filter.dateFrom().atStartOfDay(ZONE).toInstant());
        }
        if (filter.dateTo() != null) {
            where.append(" and m.occurredAt < :to");
            params.put("to", filter.dateTo().plusDays(1).atStartOfDay(ZONE).toInstant());
        }
        String sql = MOVEMENTS + where;
        TypedQuery<Object[]> query = em.createQuery("select m, p.sku, p.name, w.code" + sql
                + " order by m.occurredAt desc, m.id desc", Object[].class);
        params.forEach(query::setParameter);
        List<MovementView> items = query.setFirstResult(page * size).setMaxResults(size).getResultList().stream()
                .map(row -> view(row, withCost)).toList();
        TypedQuery<Long> count = em.createQuery("select count(m)" + sql, Long.class);
        params.forEach(count::setParameter);
        return new Page<>(items, count.getSingleResult());
    }

    // The given movements, in the given order
    public List<MovementView> movements(List<UUID> ids, boolean withCost) {
        if (ids.isEmpty()) {
            return List.of();
        }
        Map<UUID, MovementView> byId = new HashMap<>();
        em.createQuery("select m, p.sku, p.name, w.code" + MOVEMENTS + " and m.id in :ids", Object[].class)
                .setParameter("ids", ids).getResultList()
                .forEach(row -> byId.put(((StockMovement) row[0]).id, view(row, withCost)));
        return ids.stream().map(byId::get).toList();
    }

    private static final String MOVEMENTS =
            " from StockMovement m, Product p, Warehouse w where p.id = m.productId and w.id = m.warehouseId";

    private static MovementView view(Object[] row, boolean withCost) {
        StockMovement m = (StockMovement) row[0];
        return new MovementView(m.id, m.productId, (String) row[1], (String) row[2], m.warehouseId,
                (String) row[3], m.direction, m.reason, m.quantity, withCost ? m.unitCost : null,
                withCost ? m.totalCost : null, m.balanceAfter, withCost ? m.averageCostAfter : null,
                m.sourceType, m.sourceId, m.reversalOf, m.notes, m.occurredAt, m.createdBy);
    }
}
