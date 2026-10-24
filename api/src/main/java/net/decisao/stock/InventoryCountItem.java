package net.decisao.stock;

import java.math.BigDecimal;
import java.time.Instant;
import java.util.UUID;

import com.fasterxml.jackson.annotation.JsonProperty;

import jakarta.persistence.*;
import jakarta.validation.constraints.NotNull;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.envers.Audited;

// A product of an inventory count: expected when the count starts, counted by PUT /items
@Entity
@Audited
@Table(uniqueConstraints = @UniqueConstraint(columnNames = { "inventoryCountId", "productId" },
        name = "inventory_count_item_uni_product"))
public class InventoryCountItem extends CustomBaseModel {

    @NotNull
    public UUID productId;

    // Snapshot of the balance when the count started
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal expectedQuantity;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal countedQuantity;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public UUID countedBy;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Instant countedAt;

    // counted - expected; null while not counted
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal getDifference() {
        return countedQuantity == null || expectedQuantity == null ? null : countedQuantity.subtract(expectedQuantity);
    }
}
