package net.decisao.sales;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.time.Instant;

import jakarta.persistence.EntityManager;
import net.decisao.custom.CustomProblem;
import net.decisao.product.Product;
import net.decisao.unit.Unit;

/**
 * Totals of a sale (04 §11.1), always by the server: item total = round2(quantity × unit
 * price) − discount (the percent gives the discount); the general discount (percent of
 * the items' total, or an amount) is apportioned between the items by their totals, the
 * last taking the cents; total = subtotal − discounts + freight + other.
 */
public final class SalesTotals {

    private SalesTotals() {
    }

    // Fills the snapshot of each product (description, unit, current price) and every total
    static void compute(EntityManager em, SalesOrder order) {
        BigDecimal subtotal = BigDecimal.ZERO;
        BigDecimal itemsDiscount = BigDecimal.ZERO;
        BigDecimal itemsTotal = BigDecimal.ZERO;
        for (int i = 0; i < order.items.size(); i++) {
            SalesOrderItem item = order.items.get(i);
            String field = "items[" + i + "]";
            Product product = item.productId == null ? null : em.find(Product.class, item.productId);
            if (product == null) {
                throw CustomProblem.validation(field + ".productId", "Produto não encontrado.");
            }
            if (!product.active) {
                throw CustomProblem.validation(field + ".productId", product.sku + " está inativo.");
            }
            if (!product.allowFraction && item.quantity.stripTrailingZeros().scale() > 0) {
                throw CustomProblem.validation(field + ".quantity", product.sku + " não é vendido fracionado.");
            }
            item.line = (short) (i + 1);
            item.description = item.description == null || item.description.isBlank() ? product.name
                    : item.description.trim();
            Unit unit = em.find(Unit.class, product.unitId);
            item.unitCode = unit == null ? null : unit.code;
            if (item.unitPrice == null) {
                item.unitPrice = currentPrice(product);
            }
            BigDecimal gross = item.quantity.multiply(item.unitPrice).setScale(2, RoundingMode.HALF_UP);
            if (item.discountPercent != null && item.discountPercent.signum() > 0) {
                item.discountAmount = percentOf(gross, item.discountPercent);
            } else {
                item.discountPercent = BigDecimal.ZERO;
                item.discountAmount = item.discountAmount == null ? BigDecimal.ZERO : item.discountAmount;
            }
            if (item.discountAmount.compareTo(gross) > 0) {
                throw CustomProblem.validation(field + ".discountAmount",
                        "O desconto não pode ser maior que o valor do item.");
            }
            item.total = gross.subtract(item.discountAmount);
            subtotal = subtotal.add(gross);
            itemsDiscount = itemsDiscount.add(item.discountAmount);
            itemsTotal = itemsTotal.add(item.total);
        }

        if (order.discountPercent != null && order.discountPercent.signum() > 0) {
            order.generalDiscountAmount = percentOf(itemsTotal, order.discountPercent);
        } else {
            order.discountPercent = BigDecimal.ZERO;
            order.generalDiscountAmount = order.generalDiscountAmount == null ? BigDecimal.ZERO
                    : order.generalDiscountAmount;
        }
        if (order.generalDiscountAmount.compareTo(itemsTotal) > 0) {
            throw CustomProblem.validation("generalDiscountAmount", "O desconto não pode ser maior que os itens.");
        }
        apportion(order, itemsTotal);

        order.subtotal = subtotal;
        order.discountAmount = itemsDiscount.add(order.generalDiscountAmount);
        order.total = subtotal.subtract(order.discountAmount).add(order.freightAmount).add(order.otherAmount);
    }

    // The general discount by the totals of the items; the last one takes the cents
    private static void apportion(SalesOrder order, BigDecimal itemsTotal) {
        BigDecimal given = BigDecimal.ZERO;
        for (int i = 0; i < order.items.size(); i++) {
            SalesOrderItem item = order.items.get(i);
            if (i == order.items.size() - 1) {
                item.apportionedDiscount = order.generalDiscountAmount.subtract(given);
            } else {
                item.apportionedDiscount = itemsTotal.signum() == 0 ? BigDecimal.ZERO
                        : order.generalDiscountAmount.multiply(item.total).divide(itemsTotal, 2, RoundingMode.HALF_UP);
            }
            given = given.add(item.apportionedDiscount);
        }
    }

    // The promotional price while it runs, else the sale price
    public static BigDecimal currentPrice(Product product) {
        Instant now = Instant.now();
        boolean promo = product.promoPrice != null
                && (product.promoStartsAt == null || !product.promoStartsAt.isAfter(now))
                && (product.promoEndsAt == null || product.promoEndsAt.isAfter(now));
        return promo ? product.promoPrice : product.salePrice;
    }

    // Discount over the subtotal, in percent (4 places)
    static BigDecimal discountPercentOf(SalesOrder order) {
        return order.subtotal.signum() == 0 ? BigDecimal.ZERO
                : order.discountAmount.multiply(BigDecimal.valueOf(100)).divide(order.subtotal, 4, RoundingMode.HALF_UP);
    }

    private static BigDecimal percentOf(BigDecimal value, BigDecimal percent) {
        return value.multiply(percent).divide(BigDecimal.valueOf(100), 2, RoundingMode.HALF_UP);
    }
}
