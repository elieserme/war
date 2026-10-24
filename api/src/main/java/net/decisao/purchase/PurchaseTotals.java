package net.decisao.purchase;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.util.List;
import java.util.function.Function;

import net.decisao.custom.CustomProblem;

/**
 * Totals of the purchase documents (04 §11.1), always computed by the server: item
 * total = round2(quantity × unitCost) − discount; document total = subtotal − discounts
 * + freight + other costs. Money HALF_UP in 2 places, costs in 4.
 */
final class PurchaseTotals {

    record Totals(BigDecimal subtotal, BigDecimal discount, BigDecimal total) {
    }

    private PurchaseTotals() {
    }

    static BigDecimal gross(BigDecimal quantity, BigDecimal unitCost) {
        return quantity.multiply(unitCost).setScale(2, RoundingMode.HALF_UP);
    }

    static BigDecimal itemTotal(int index, BigDecimal quantity, BigDecimal unitCost, BigDecimal discount) {
        BigDecimal gross = gross(quantity, unitCost);
        if (discount.compareTo(gross) > 0) {
            throw CustomProblem.validation("items[" + index + "].discountAmount",
                    "O desconto não pode ser maior que o valor do item.");
        }
        return gross.subtract(discount).setScale(2, RoundingMode.HALF_UP);
    }

    static Totals document(BigDecimal subtotal, BigDecimal discount, BigDecimal freight, BigDecimal other) {
        return new Totals(subtotal, discount, subtotal.subtract(discount).add(freight).add(other));
    }

    /**
     * Splits amount between the items in proportion to their totals (by quantity when every
     * total is zero); the last item gets the cents left by the rounding.
     */
    static <T> BigDecimal[] apportion(BigDecimal amount, List<T> items, Function<T, BigDecimal> total,
            Function<T, BigDecimal> quantity) {
        BigDecimal[] shares = new BigDecimal[items.size()];
        BigDecimal base = items.stream().map(total).reduce(BigDecimal.ZERO, BigDecimal::add);
        Function<T, BigDecimal> weight = base.signum() > 0 ? total : quantity;
        if (base.signum() == 0) {
            base = items.stream().map(quantity).reduce(BigDecimal.ZERO, BigDecimal::add);
        }
        BigDecimal given = BigDecimal.ZERO;
        for (int i = 0; i < items.size(); i++) {
            shares[i] = i == items.size() - 1
                    ? amount.subtract(given)
                    : amount.multiply(weight.apply(items.get(i))).divide(base, 2, RoundingMode.HALF_UP);
            given = given.add(shares[i]);
        }
        return shares;
    }

    // Cost of each unit received: (item total + its share of freight and other costs) / quantity
    static BigDecimal entryCost(BigDecimal total, BigDecimal apportioned, BigDecimal quantity) {
        return total.add(apportioned).divide(quantity, 4, RoundingMode.HALF_UP);
    }
}
