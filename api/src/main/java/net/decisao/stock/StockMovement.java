package net.decisao.stock;

import java.math.BigDecimal;
import java.time.Instant;
import java.util.UUID;

import com.github.f4b6a3.uuid.UuidCreator;

import io.quarkus.hibernate.orm.panache.PanacheEntityBase;
import jakarta.persistence.*;

/**
 * An immutable stock movement (03 §6): a correction is another movement, the reversal.
 * Not audited, as it is the history itself.
 */
@Entity
@Table(indexes = {
        @Index(name = "idx_stock_movement_product", columnList = "productId,occurredAt"),
        @Index(name = "idx_stock_movement_source", columnList = "sourceType,sourceId") })
public class StockMovement extends PanacheEntityBase {

    public static final String IN = "in";
    public static final String OUT = "out";

    @Id
    public UUID id = UuidCreator.getTimeOrderedEpoch();

    public Instant createdAt = Instant.now();

    public UUID createdBy;

    public UUID productId;

    public UUID warehouseId;

    public String direction;

    // initial, purchase, sale, sale_return, service_order, service_order_return, adjustment,
    // transfer_in, transfer_out, inventory, loss, internal_use or reversal
    public String reason;

    public BigDecimal quantity;

    public BigDecimal unitCost;

    public BigDecimal totalCost;

    public BigDecimal balanceAfter;

    public BigDecimal averageCostAfter;

    // sales_order, purchase_receipt, service_order, stock_transfer, inventory_count or manual
    public String sourceType;

    public UUID sourceId;

    public UUID reversalOf;

    public String notes;

    public Instant occurredAt = Instant.now();
}
