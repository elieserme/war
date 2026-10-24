package net.decisao.purchase;

import java.math.BigDecimal;
import java.time.Instant;
import java.time.LocalDate;
import java.util.ArrayList;
import java.util.List;
import java.util.UUID;

import com.fasterxml.jackson.annotation.JsonProperty;

import jakarta.persistence.*;
import jakarta.validation.Valid;
import jakarta.validation.constraints.DecimalMin;
import jakarta.validation.constraints.Digits;
import jakarta.validation.constraints.NotEmpty;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.envers.AuditJoinTable;
import org.hibernate.envers.Audited;

/**
 * Purchase order to a supplier (03 §7): draft → sent → partially_received/received (by the
 * confirmed receipts), or cancelled without confirmed receipts (04 §11.5).
 */
@Entity
@Audited
@Table(uniqueConstraints = @UniqueConstraint(columnNames = { "number" }, name = "purchase_order_uni_number"),
        indexes = @Index(name = "idx_purchase_order_supplier", columnList = "supplierId"))
public class PurchaseOrder extends CustomBaseModel {

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Long number;

    // PC-000001
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String code;

    @NotNull
    public UUID supplierId;

    @NotNull
    public UUID storeId;

    // Where the goods go; the default warehouse of the store when not given
    public UUID warehouseId;

    // draft, sent, partially_received, received or cancelled
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String status = "draft";

    @NotNull
    public LocalDate issueDate = LocalDate.now();

    public LocalDate expectedDate;

    public UUID paymentTermId;

    // Σ round2(quantity × unitCost)
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal subtotal = BigDecimal.ZERO;

    // Σ discount of the items
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal discountAmount = BigDecimal.ZERO;

    @NotNull
    @DecimalMin("0")
    @Digits(integer = 13, fraction = 2)
    public BigDecimal freightAmount = BigDecimal.ZERO;

    @NotNull
    @DecimalMin("0")
    @Digits(integer = 13, fraction = 2)
    public BigDecimal otherCosts = BigDecimal.ZERO;

    // subtotal − discountAmount + freightAmount + otherCosts
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal total = BigDecimal.ZERO;

    @Size(max = 5000)
    public String notes;

    @Size(max = 5000)
    public String internalNotes;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Instant sentAt;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Instant cancelledAt;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String cancelReason;

    @JoinColumn(name = "purchaseOrderId", foreignKey = @ForeignKey(name = "purchase_order_fk_item"))
    @OneToMany(fetch = FetchType.LAZY, cascade = CascadeType.ALL, orphanRemoval = true)
    @OrderBy("line")
    @AuditJoinTable(name = "purchase_order_item_link_rev")
    @Valid
    @NotEmpty
    @Size(max = 500)
    public List<PurchaseOrderItem> items = new ArrayList<>();
}
