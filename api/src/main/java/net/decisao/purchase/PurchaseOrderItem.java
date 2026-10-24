package net.decisao.purchase;

import java.math.BigDecimal;
import java.util.UUID;

import com.fasterxml.jackson.annotation.JsonProperty;

import jakarta.persistence.*;
import jakarta.validation.constraints.DecimalMin;
import jakarta.validation.constraints.Digits;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.envers.Audited;

@Entity
@Audited
@Table(indexes = @Index(name = "idx_purchase_order_item_order", columnList = "purchaseOrderId"))
public class PurchaseOrderItem extends CustomBaseModel {

    // 1, 2, ...: the position in the order
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Short line;

    @NotNull
    public UUID productId;

    // Snapshot of the product name when blank
    @Size(max = 255)
    public String description;

    @Size(max = 60)
    public String supplierSku;

    @NotNull
    @DecimalMin(value = "0", inclusive = false)
    @Digits(integer = 11, fraction = 4)
    public BigDecimal quantity;

    // Accumulated by the confirmed receipts
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal receivedQuantity = BigDecimal.ZERO;

    @NotNull
    @DecimalMin("0")
    @Digits(integer = 11, fraction = 4)
    public BigDecimal unitCost;

    @NotNull
    @DecimalMin("0")
    @Digits(integer = 13, fraction = 2)
    public BigDecimal discountAmount = BigDecimal.ZERO;

    // round2(quantity × unitCost) − discountAmount
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal total;
}
