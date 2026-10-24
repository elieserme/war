package net.decisao.sales;

import java.math.BigDecimal;
import java.util.UUID;

import com.fasterxml.jackson.annotation.JsonProperty;

import jakarta.persistence.*;
import jakarta.validation.constraints.DecimalMax;
import jakarta.validation.constraints.DecimalMin;
import jakarta.validation.constraints.Digits;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.envers.Audited;

@Entity
@Audited
@Table(indexes = @Index(name = "idx_sales_order_item_order", columnList = "salesOrderId"))
public class SalesOrderItem extends CustomBaseModel {

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Short line;

    @NotNull
    public UUID productId;

    // Snapshot of the product name when blank
    @Size(max = 255)
    public String description;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String unitCode;

    @NotNull
    @DecimalMin(value = "0", inclusive = false)
    @Digits(integer = 11, fraction = 4)
    public BigDecimal quantity;

    // The current price of the product (the promotion while it runs) when not given
    @DecimalMin("0")
    @Digits(integer = 13, fraction = 2)
    public BigDecimal unitPrice;

    // Gives discountAmount when set
    @DecimalMin("0")
    @DecimalMax("100")
    @Digits(integer = 3, fraction = 4)
    public BigDecimal discountPercent = BigDecimal.ZERO;

    @DecimalMin("0")
    @Digits(integer = 13, fraction = 2)
    public BigDecimal discountAmount = BigDecimal.ZERO;

    // Share of the general discount of the order (04 §11.1)
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal apportionedDiscount = BigDecimal.ZERO;

    // round2(quantity × unitPrice) − discountAmount
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal total;

    // Average cost when the sale was completed
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal unitCost = BigDecimal.ZERO;

    @DecimalMin("0")
    @DecimalMax("100")
    @Digits(integer = 3, fraction = 4)
    public BigDecimal commissionPercent = BigDecimal.ZERO;

    @Size(max = 5000)
    public String notes;
}
