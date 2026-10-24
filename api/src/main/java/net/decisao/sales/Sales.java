package net.decisao.sales;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.time.Duration;
import java.time.Instant;
import java.util.List;
import java.util.UUID;

import jakarta.enterprise.context.ApplicationScoped;
import jakarta.inject.Inject;
import jakarta.persistence.EntityManager;
import net.decisao.custom.CustomProblem;
import net.decisao.finance.Finance;
import net.decisao.product.Product;
import net.decisao.stock.StockMovement;
import net.decisao.stock.StockService;

/**
 * The effects of a sale (04 §11.3): the reservation of a confirmed sale, and the stock and
 * money of completing and cancelling it.
 */
@ApplicationScoped
public class Sales {

    // Until the company settings exist (02 §11)
    public static final boolean REQUIRE_CASH_SESSION = true;
    public static final BigDecimal MAX_DISCOUNT_PERCENT_WITHOUT_APPROVAL = BigDecimal.TEN;
    public static final int QUOTE_VALIDITY_DAYS = 15;
    public static final Duration CANCEL_WINDOW = Duration.ofDays(7);

    @Inject
    EntityManager em;

    @Inject
    StockService stock;

    @Inject
    Charges charges;

    static Charges.Charge charge(SalesOrder order) {
        return new Charges.Charge("sales_order", order.id, "Venda " + order.code, order.customerId, order.storeId,
                order.issueDate, order.paymentTermId, order.total, Finance.SALES_CATEGORY);
    }

    static List<StockService.Line> lines(SalesOrder order) {
        return order.items.stream().map(item -> new StockService.Line(item.productId, item.quantity)).toList();
    }

    public void reserve(SalesOrder order) {
        stock.reserve(order.warehouseId, lines(order));
    }

    public void release(SalesOrder order) {
        stock.release(order.warehouseId, lines(order));
    }

    /**
     * Completes the sale with its payments (Charges): the stock goes out at the average
     * cost, and each payment becomes a receivable of the sale.
     */
    public void complete(SalesOrder order, boolean wasConfirmed) {
        if (order.validUntil != null && "quote".equals(order.status) && order.validUntil.isBefore(Finance.today())) {
            throw CustomProblem.conflict("quote_expired", "O orçamento venceu em " + order.validUntil + ".");
        }
        Charges.Charge charge = charge(order);
        Charges.Checked checked = charges.check(charge, order.payments);
        order.changeAmount = checked.change();
        order.cashSessionId = checked.session() == null ? null : checked.session().id;

        if (wasConfirmed) {
            release(order);
        }
        List<StockMovement> movements = stock.move(order.warehouseId, StockMovement.OUT,
                StockService.Source.of("sale", "sales_order", order.id), lines(order), false);
        BigDecimal totalCost = BigDecimal.ZERO;
        for (int i = 0; i < order.items.size(); i++) {
            SalesOrderItem item = order.items.get(i);
            StockMovement movement = movements.get(i);
            item.unitCost = movement != null ? movement.unitCost : em.find(Product.class, item.productId).averageCost;
            totalCost = totalCost.add(item.quantity.multiply(item.unitCost));
        }
        order.totalCost = totalCost.setScale(2, RoundingMode.HALF_UP);

        charges.collect(charge, order.payments, checked);
        order.paidAmount = order.total;
        order.status = "completed";
        order.completedAt = Instant.now();
    }

    /**
     * Cancels a completed sale within the window: the goods come back at the cost they
     * left with, the money paid at once is reversed and the titles are cancelled. A
     * receivable already (partly) paid stops it: reverse its settlements first.
     */
    public void cancelCompleted(SalesOrder order) {
        if (order.completedAt != null && order.completedAt.plus(CANCEL_WINDOW).isBefore(Instant.now())) {
            throw CustomProblem.conflict("cancel_window",
                    "A venda só pode ser cancelada até " + CANCEL_WINDOW.toDays() + " dias depois de concluída.");
        }
        charges.undo("sales_order", order.id, "Cancelamento da venda " + order.code);
        List<StockService.Line> back = order.items.stream()
                .map(item -> new StockService.Line(item.productId, item.quantity, item.unitCost, null)).toList();
        stock.move(order.warehouseId, StockMovement.IN,
                StockService.Source.of("sale_return", "sales_order", order.id), back, false);
    }
}
