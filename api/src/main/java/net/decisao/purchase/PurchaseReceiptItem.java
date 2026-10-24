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
@Table(indexes = @Index(name = "idx_purchase_receipt_item_receipt", columnList = "receiptId"))
public class PurchaseReceiptItem extends CustomBaseModel {

    // The item of the order it receives, when the receipt is of an order
    public UUID purchaseOrderItemId;

    @NotNull
    public UUID productId;

    // Snapshot of the product name when blank
    @Size(max = 255)
    public String description;

    @NotNull
    @DecimalMin(value = "0", inclusive = false)
    @Digits(integer = 11, fraction = 4)
    public BigDecimal quantity;

    @NotNull
    @DecimalMin("0")
    @Digits(integer = 11, fraction = 4)
    public BigDecimal unitCost;

    @NotNull
    @DecimalMin("0")
    @Digits(integer = 13, fraction = 2)
    public BigDecimal discountAmount = BigDecimal.ZERO;

    // Share of the freight and other costs, by the value of the item
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal apportionedCosts = BigDecimal.ZERO;

    // round2(quantity × unitCost) − discountAmount
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal total;

    // On confirm, the product gets newSalePrice
    @NotNull
    public Boolean updateSalePrice = false;

    @DecimalMin("0")
    @Digits(integer = 13, fraction = 2)
    public BigDecimal newSalePrice;
}
