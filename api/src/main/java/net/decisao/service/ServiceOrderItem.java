package net.decisao.service;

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

// A part (product) or a service of the order; services are products of kind service
@Entity
@Audited
@Table(indexes = @Index(name = "idx_service_order_item_order", columnList = "serviceOrderId"))
public class ServiceOrderItem extends CustomBaseModel {

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Short line;

    // product or service: the kind of the product
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String kind;

    @NotNull
    public UUID productId;

    // Snapshot of the product name when blank
    @Size(max = 255)
    public String description;

    @NotNull
    @DecimalMin(value = "0", inclusive = false)
    @Digits(integer = 11, fraction = 4)
    public BigDecimal quantity;

    // The current price of the product when not given
    @DecimalMin("0")
    @Digits(integer = 13, fraction = 2)
    public BigDecimal unitPrice;

    @DecimalMin("0")
    @Digits(integer = 13, fraction = 2)
    public BigDecimal discountAmount = BigDecimal.ZERO;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal total;

    // Average cost when the part went out
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal unitCost = BigDecimal.ZERO;

    public UUID technicianId;

    // The part already left the stock (on completion)
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Boolean stockApplied = false;
}
