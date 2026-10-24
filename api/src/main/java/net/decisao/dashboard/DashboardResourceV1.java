package net.decisao.dashboard;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.time.DayOfWeek;
import java.time.Instant;
import java.time.LocalDate;
import java.time.temporal.ChronoUnit;
import java.time.temporal.TemporalAdjusters;
import java.util.ArrayList;
import java.util.List;
import java.util.TreeMap;
import java.util.UUID;

import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import io.quarkus.runtime.annotations.RegisterForReflection;
import io.quarkus.security.Authenticated;
import io.quarkus.security.identity.SecurityIdentity;
import io.smallrye.common.annotation.RunOnVirtualThread;
import jakarta.inject.Inject;
import jakarta.persistence.EntityManager;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.Produces;
import jakarta.ws.rs.QueryParam;
import jakarta.ws.rs.core.MediaType;
import net.decisao.custom.CustomPermissions;
import net.decisao.custom.CustomProblem;
import net.decisao.custom.CustomWhere;
import net.decisao.finance.Finance;

/**
 * The dashboard (04 §12.1): the sales of the period against the previous one, the open
 * service orders, what is due today and overdue, the balances, the low stock and the top
 * products; and the sales over time. The same visibility as the screens: without
 * sales.view_all only the user's sales, without service_orders.view_all only their
 * orders; titles and balances only with their read permissions.
 */
@Path("/v1/dashboard")
@Tag(name = "Dashboard (v1)", description = "The figures of the home page")
@Authenticated
@RunOnVirtualThread
@Produces(MediaType.APPLICATION_JSON)
public class DashboardResourceV1 {

    static final List<String> OPEN_ORDERS = List.of("open", "diagnosing", "awaiting_approval", "approved",
            "in_progress", "awaiting_parts", "completed");
    static final BigDecimal HUNDRED = BigDecimal.valueOf(100);

    @RegisterForReflection
    public record Figures(long count, BigDecimal total, BigDecimal averageTicket) {
    }

    @RegisterForReflection
    public record Sales(Figures current, Figures previous, BigDecimal totalChangePercent) {
    }

    @RegisterForReflection
    public record StatusCount(String status, long count) {
    }

    @RegisterForReflection
    public record Due(BigDecimal today, BigDecimal overdue) {
    }

    @RegisterForReflection
    public record Balance(UUID id, String name, String kind, BigDecimal balance) {
    }

    @RegisterForReflection
    public record TopProduct(UUID productId, String sku, String name, BigDecimal quantity, BigDecimal total) {
    }

    @RegisterForReflection
    public record Summary(LocalDate dateFrom, LocalDate dateTo, Sales sales, List<StatusCount> serviceOrders,
            Due receivable, Due payable, List<Balance> accounts, long lowStock, List<TopProduct> topProducts) {
    }

    @RegisterForReflection
    public record Point(LocalDate date, long count, BigDecimal total) {
    }

    record Period(LocalDate from, LocalDate to) {

        Instant start() {
            return from.atStartOfDay(Finance.ZONE).toInstant();
        }

        Instant end() {
            return to.plusDays(1).atStartOfDay(Finance.ZONE).toInstant();
        }

        // The period of the same length right before
        Period previous() {
            long days = ChronoUnit.DAYS.between(from, to) + 1;
            return new Period(from.minusDays(days), from.minusDays(1));
        }
    }

    @Inject
    EntityManager em;

    @Inject
    SecurityIdentity identity;

    @GET
    @Path("/summary")
    @Operation(summary = "Summary", description = "period=today|7d|30d|month|custom (custom with dateFrom, dateTo)")
    public Summary summary(@QueryParam("period") String period, @QueryParam("dateFrom") String dateFrom,
            @QueryParam("dateTo") String dateTo, @QueryParam("storeId") UUID storeId) {
        CustomPermissions.require(identity, "dashboard.read");
        Period current = period(period, dateFrom, dateTo);
        Figures now = figures(current, storeId);
        Figures before = figures(current.previous(), storeId);
        BigDecimal change = before.total().signum() == 0 ? null
                : now.total().subtract(before.total()).multiply(HUNDRED).divide(before.total(), 2,
                        RoundingMode.HALF_UP);
        LocalDate today = Finance.today();
        return new Summary(current.from(), current.to(), new Sales(now, before, change), serviceOrders(storeId),
                can("financial_titles.read") ? due("receivable", today) : null,
                can("financial_titles.read") ? due("payable", today) : null,
                can("financial_accounts.read") ? accounts(storeId) : null, lowStock(storeId),
                top(current, storeId));
    }

    @GET
    @Path("/sales-chart")
    @Operation(summary = "Sales chart", description = "The sales of the period by day, week or month")
    public List<Point> salesChart(@QueryParam("period") String period, @QueryParam("dateFrom") String dateFrom,
            @QueryParam("dateTo") String dateTo, @QueryParam("groupBy") String groupBy,
            @QueryParam("storeId") UUID storeId) {
        CustomPermissions.require(identity, "dashboard.read");
        Period current = period(period == null ? "30d" : period, dateFrom, dateTo);
        String by = groupBy == null ? "day" : groupBy;
        if (!List.of("day", "week", "month").contains(by)) {
            throw CustomProblem.validation("groupBy", "Use day, week ou month.");
        }
        // Every bucket of the period, also the ones without sales
        TreeMap<LocalDate, Object[]> points = new TreeMap<>();
        for (LocalDate day = bucket(current.from(), by); !day.isAfter(current.to()); day = next(day, by)) {
            points.put(day, new Object[] { 0L, BigDecimal.ZERO.setScale(2) });
        }
        CustomWhere where = sales(current, storeId);
        for (Object[] each : where.query(em, "select o.completedAt, o.total from SalesOrder o"
                + " where o.status = 'completed'" + where, Object[].class).getResultList()) {
            Object[] point = points.get(bucket(((Instant) each[0]).atZone(Finance.ZONE).toLocalDate(), by));
            point[0] = (Long) point[0] + 1;
            point[1] = ((BigDecimal) point[1]).add((BigDecimal) each[1]);
        }
        List<Point> series = new ArrayList<>();
        points.forEach((day, point) -> series.add(new Point(day, (Long) point[0], (BigDecimal) point[1])));
        return series;
    }

    private static LocalDate bucket(LocalDate day, String by) {
        return switch (by) {
            case "week" -> day.with(TemporalAdjusters.previousOrSame(DayOfWeek.MONDAY));
            case "month" -> day.withDayOfMonth(1);
            default -> day;
        };
    }

    private static LocalDate next(LocalDate day, String by) {
        return switch (by) {
            case "week" -> day.plusWeeks(1);
            case "month" -> day.plusMonths(1);
            default -> day.plusDays(1);
        };
    }

    static Period period(String period, String dateFrom, String dateTo) {
        LocalDate today = Finance.today();
        return switch (period == null ? "today" : period) {
            case "today" -> new Period(today, today);
            case "7d" -> new Period(today.minusDays(6), today);
            case "30d" -> new Period(today.minusDays(29), today);
            case "month" -> new Period(today.withDayOfMonth(1), today);
            case "custom" -> {
                LocalDate from = date("dateFrom", dateFrom);
                LocalDate to = date("dateTo", dateTo);
                if (to.isBefore(from) || ChronoUnit.DAYS.between(from, to) >= 366) {
                    throw CustomProblem.validation("dateTo", "Período inválido (até 366 dias).");
                }
                yield new Period(from, to);
            }
            default -> throw CustomProblem.validation("period", "Use today, 7d, 30d, month ou custom.");
        };
    }

    private static LocalDate date(String name, String value) {
        try {
            return LocalDate.parse(value);
        } catch (RuntimeException e) {
            throw CustomProblem.validation(name, "Informe a data (AAAA-MM-DD).");
        }
    }

    private boolean can(String permission) {
        return identity.hasRole(permission);
    }

    private CustomWhere sales(Period period, UUID storeId) {
        return new CustomWhere()
                .and("o.completedAt >= :start", "start", period.start())
                .and("o.completedAt < :end", "end", period.end())
                .and("o.storeId = :store", "store", storeId)
                .and("o.sellerId = :seller", "seller", can("sales.view_all") ? null
                        : CustomPermissions.userId(identity));
    }

    private Figures figures(Period period, UUID storeId) {
        CustomWhere where = sales(period, storeId);
        Object[] row = where.query(em, "select count(o), coalesce(sum(o.total), 0) from SalesOrder o"
                + " where o.status = 'completed'" + where, Object[].class).getSingleResult();
        long count = (Long) row[0];
        BigDecimal total = ((BigDecimal) row[1]).setScale(2, RoundingMode.HALF_UP);
        return new Figures(count, total, count == 0 ? BigDecimal.ZERO.setScale(2)
                : total.divide(BigDecimal.valueOf(count), 2, RoundingMode.HALF_UP));
    }

    private List<StatusCount> serviceOrders(UUID storeId) {
        if (!can("service_orders.read")) {
            return null;
        }
        UUID user = can("service_orders.view_all") ? null : CustomPermissions.userId(identity);
        CustomWhere where = new CustomWhere()
                .and("o.storeId = :store", "store", storeId)
                .and("(o.technicianId = :user or o.attendantId = :user)", "user", user);
        TreeMap<Integer, StatusCount> counts = new TreeMap<>();
        for (Object[] each : where.query(em, "select o.status, count(o) from ServiceOrder o"
                + " where o.status in :statuses" + where + " group by o.status", Object[].class)
                .setParameter("statuses", OPEN_ORDERS).getResultList()) {
            counts.put(OPEN_ORDERS.indexOf(each[0]), new StatusCount((String) each[0], (Long) each[1]));
        }
        List<StatusCount> all = new ArrayList<>();
        for (int i = 0; i < OPEN_ORDERS.size(); i++) {
            all.add(counts.getOrDefault(i, new StatusCount(OPEN_ORDERS.get(i), 0)));
        }
        return all;
    }

    private Due due(String kind, LocalDate today) {
        Object[] row = em.createQuery("select coalesce(sum(case when i.dueDate = :today then i.amount - i.paidAmount"
                + " else 0 end), 0), coalesce(sum(case when i.dueDate < :today then i.amount - i.paidAmount else 0 end),"
                + " 0) from FinancialTitle t join t.installments i where t.kind = :kind"
                + " and i.status in ('open', 'partial') and i.dueDate <= :today", Object[].class)
                .setParameter("kind", kind).setParameter("today", today).getSingleResult();
        return new Due(((BigDecimal) row[0]).setScale(2), ((BigDecimal) row[1]).setScale(2));
    }

    private List<Balance> accounts(UUID storeId) {
        CustomWhere where = new CustomWhere().and("(a.storeId = :store or a.storeId is null)", "store", storeId);
        return where.query(em, "select a.id, a.name, a.kind, a.currentBalance from FinancialAccount a"
                + " where a.active = true" + where + " order by a.name", Object[].class).getResultList().stream()
                .map(row -> new Balance((UUID) row[0], (String) row[1], (String) row[2], (BigDecimal) row[3]))
                .toList();
    }

    private long lowStock(UUID storeId) {
        CustomWhere where = new CustomWhere().and("w.storeId = :store", "store", storeId);
        return where.query(em, "select count(p) from Product p where p.active = true and p.controlsStock = true"
                + " and p.kind = 'product' and p.minStock > 0 and p.minStock > coalesce((select"
                + " sum(b.quantity - b.reservedQuantity) from StockBalance b, Warehouse w where w.id = b.warehouseId"
                + " and b.productId = p.id" + where + "), 0)", Long.class).getSingleResult();
    }

    private List<TopProduct> top(Period period, UUID storeId) {
        CustomWhere where = sales(period, storeId);
        return where.query(em, "select p.id, p.sku, p.name, sum(i.quantity), sum(i.total - i.apportionedDiscount)"
                + " from SalesOrder o join o.items i join Product p on p.id = i.productId"
                + " where o.status = 'completed'" + where + " group by p.id, p.sku, p.name"
                + " order by sum(i.total - i.apportionedDiscount) desc, p.name", Object[].class)
                .setMaxResults(5).getResultList().stream()
                .map(row -> new TopProduct((UUID) row[0], (String) row[1], (String) row[2], (BigDecimal) row[3],
                        (BigDecimal) row[4]))
                .toList();
    }
}
