package net.decisao.sales;

import java.math.BigDecimal;
import java.time.Instant;
import java.time.LocalDate;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.UUID;

import org.hibernate.annotations.JdbcTypeCode;
import org.hibernate.envers.AuditJoinTable;
import org.hibernate.envers.Audited;
import org.hibernate.type.SqlTypes;

import com.fasterxml.jackson.annotation.JsonProperty;

import jakarta.persistence.*;
import jakarta.validation.Valid;
import jakarta.validation.constraints.DecimalMax;
import jakarta.validation.constraints.DecimalMin;
import jakarta.validation.constraints.Digits;
import jakarta.validation.constraints.NotEmpty;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Pattern;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import net.decisao.finance.Finance;

/**
 * A sale (03 §8): draft, quote, confirmed (stock reserved), completed (stock out, money
 * in) or cancelled/expired (04 §11.3).
 */
@Entity
@Audited
@Table(uniqueConstraints = @UniqueConstraint(columnNames = { "number" }, name = "sales_order_uni_number"),
        indexes = {
                @Index(name = "idx_sales_order_customer", columnList = "customerId"),
                @Index(name = "idx_sales_order_date", columnList = "issueDate"),
                @Index(name = "idx_sales_order_status", columnList = "status") })
public class SalesOrder extends CustomBaseModel {

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Long number;

    // PV-000001
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String code;

    @NotNull
    @Pattern(regexp = "counter|pos|mobile|phone|online|field")
    public String channel = "counter";

    // On create draft (default) or quote; afterwards changed by the actions only
    @Pattern(regexp = "draft|quote|confirmed|completed|cancelled|expired")
    public String status = "draft";

    // null: the final consumer
    public UUID customerId;

    @Size(max = 255)
    public String customerName;

    @Pattern(regexp = "[0-9]{11}|[0-9]{14}", message = "Informe o CPF ou o CNPJ com 11 ou 14 dígitos.")
    public String customerDocument;

    @NotNull
    public UUID storeId;

    // The default warehouse of the store when not given
    public UUID warehouseId;

    // The user who creates it when not given
    public UUID sellerId;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public UUID cashSessionId;

    // When the sale comes from a service order (F7)
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public UUID serviceOrderId;

    @NotNull
    public LocalDate issueDate = LocalDate.now(Finance.ZONE);

    // Of a quote: 15 days after it when not given
    public LocalDate validUntil;

    public LocalDate deliveryDate;

    public UUID paymentTermId;

    // Σ round2(quantity × unitPrice)
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal subtotal = BigDecimal.ZERO;

    // General discount in percent of the items' total; gives generalDiscountAmount when set
    @DecimalMin("0")
    @DecimalMax("100")
    @Digits(integer = 3, fraction = 4)
    public BigDecimal discountPercent = BigDecimal.ZERO;

    // General discount (beyond the items'), apportioned between them
    @DecimalMin("0")
    @Digits(integer = 13, fraction = 2)
    public BigDecimal generalDiscountAmount = BigDecimal.ZERO;

    // Σ discount of the items + general discount
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal discountAmount = BigDecimal.ZERO;

    @NotNull
    @DecimalMin("0")
    @Digits(integer = 13, fraction = 2)
    public BigDecimal freightAmount = BigDecimal.ZERO;

    @NotNull
    @DecimalMin("0")
    @Digits(integer = 13, fraction = 2)
    public BigDecimal otherAmount = BigDecimal.ZERO;

    // subtotal − discountAmount + freightAmount + otherAmount
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal total = BigDecimal.ZERO;

    // Σ quantity × unitCost, for the margin
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal totalCost = BigDecimal.ZERO;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal paidAmount = BigDecimal.ZERO;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal changeAmount = BigDecimal.ZERO;

    @JdbcTypeCode(SqlTypes.JSON)
    public Map<String, String> shippingAddress;

    // Printed on the document
    @Size(max = 5000)
    public String notes;

    @Size(max = 5000)
    public String internalNotes;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public UUID approvedDiscountBy;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Instant confirmedAt;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Instant completedAt;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Instant cancelledAt;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String cancelReason;

    // On create: complete the sale in the same transaction with the payments (POS, mobile)
    @Transient
    @JsonProperty(access = JsonProperty.Access.WRITE_ONLY)
    public Boolean complete;

    @JoinColumn(name = "salesOrderId", foreignKey = @ForeignKey(name = "sales_order_fk_item"))
    @OneToMany(fetch = FetchType.LAZY, cascade = CascadeType.ALL, orphanRemoval = true)
    @OrderBy("line")
    @AuditJoinTable(name = "sales_order_item_link_rev")
    @Valid
    @NotEmpty
    @Size(max = 500)
    public List<SalesOrderItem> items = new ArrayList<>();

    @JoinColumn(name = "salesOrderId", foreignKey = @ForeignKey(name = "sales_order_fk_payment"))
    @OneToMany(fetch = FetchType.LAZY, cascade = CascadeType.ALL, orphanRemoval = true)
    @OrderBy("id")
    @AuditJoinTable(name = "sales_order_payment_link_rev")
    @Valid
    @Size(max = 20)
    public List<SalesOrderPayment> payments = new ArrayList<>();
}
