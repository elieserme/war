package net.decisao.stock;

import java.math.BigDecimal;
import java.time.Instant;
import java.util.UUID;

import io.quarkus.hibernate.orm.panache.PanacheEntityBase;
import jakarta.persistence.*;

/**
 * Balance of a product in a warehouse, kept by StockService in the transaction of each
 * movement (03 §6); derived, so not audited. available = quantity - reservedQuantity.
 */
@Entity
@Table(uniqueConstraints = @UniqueConstraint(columnNames = { "productId", "warehouseId" },
        name = "stock_balance_uni_product_warehouse"))
public class StockBalance extends PanacheEntityBase {

    @Id
    public UUID id;

    public UUID productId;

    public UUID warehouseId;

    public BigDecimal quantity = BigDecimal.ZERO;

    public BigDecimal reservedQuantity = BigDecimal.ZERO;

    public BigDecimal averageCost = BigDecimal.ZERO;

    public Instant lastMovementAt;

    public Instant updatedAt;

    public BigDecimal available() {
        return quantity.subtract(reservedQuantity);
    }
}
