package net.decisao.purchase;

import java.math.BigDecimal;
import java.util.UUID;

import jakarta.persistence.EntityManager;
import net.decisao.custom.CustomProblem;
import net.decisao.partner.Partner;
import net.decisao.product.Product;

// Checks and totals shared by the orders and the receipts
final class Purchases {

    private Purchases() {
    }

    static Partner requireSupplier(EntityManager em, UUID supplierId) {
        Partner supplier = supplierId == null ? null : em.find(Partner.class, supplierId);
        if (supplier == null) {
            throw CustomProblem.validation("supplierId", "Fornecedor não encontrado.");
        }
        if (!supplier.isSupplier || !supplier.active) {
            throw CustomProblem.validation("supplierId", "O parceiro não é um fornecedor ativo.");
        }
        return supplier;
    }

    static Product requireProduct(EntityManager em, UUID productId, int index) {
        Product product = productId == null ? null : em.find(Product.class, productId);
        if (product == null) {
            throw CustomProblem.validation("items[" + index + "].productId", "Produto não encontrado.");
        }
        return product;
    }

    // Item totals, the share of freight and other costs, and the document totals
    static void totals(PurchaseReceipt receipt) {
        BigDecimal subtotal = BigDecimal.ZERO;
        BigDecimal discount = BigDecimal.ZERO;
        for (int i = 0; i < receipt.items.size(); i++) {
            PurchaseReceiptItem item = receipt.items.get(i);
            item.total = PurchaseTotals.itemTotal(i, item.quantity, item.unitCost, item.discountAmount);
            subtotal = subtotal.add(PurchaseTotals.gross(item.quantity, item.unitCost));
            discount = discount.add(item.discountAmount);
        }
        BigDecimal[] shares = PurchaseTotals.apportion(receipt.freightAmount.add(receipt.otherCosts), receipt.items,
                item -> item.total, item -> item.quantity);
        for (int i = 0; i < shares.length; i++) {
            receipt.items.get(i).apportionedCosts = shares[i];
        }
        var totals = PurchaseTotals.document(subtotal, discount, receipt.freightAmount, receipt.otherCosts);
        receipt.subtotal = totals.subtotal();
        receipt.discountAmount = totals.discount();
        receipt.total = totals.total();
    }
}
