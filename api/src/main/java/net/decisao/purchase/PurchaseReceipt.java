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
import jakarta.validation.constraints.Pattern;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.envers.AuditJoinTable;
import org.hibernate.envers.Audited;

/**
 * Receipt of goods from a supplier, of an order or on its own (03 §7): draft, then
 * confirmed (stock, costs and the order, 04 §11.5) or cancelled (reverses them).
 */
@Entity
@Audited
@Table(uniqueConstraints = @UniqueConstraint(columnNames = { "number" }, name = "purchase_receipt_uni_number"),
        indexes = @Index(name = "idx_purchase_receipt_order", columnList = "purchaseOrderId"))
public class PurchaseReceipt extends CustomBaseModel {

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Long number;

    // REC-000001
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String code;

    // null: a receipt without an order
    public UUID purchaseOrderId;

    @NotNull
    public UUID supplierId;

    @NotNull
    public UUID warehouseId;

    // draft, confirmed or cancelled
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String status = "draft";

    // Invoice (NF-e) of the supplier
    @Size(max = 20)
    public String invoiceNumber;

    @Size(max = 5)
    public String invoiceSeries;

    @Pattern(regexp = "[0-9]{44}", message = "A chave de acesso tem 44 dígitos.")
    public String invoiceKey;

    public LocalDate invoiceDate;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Instant receivedAt;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal subtotal = BigDecimal.ZERO;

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

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal total = BigDecimal.ZERO;

    // On confirm, a payable title with the installments of paymentTermId
    @NotNull
    public Boolean generatePayable = true;

    public UUID paymentTermId;

    // Category of the payable; "Compras de mercadorias" when not given
    public UUID financialCategoryId;

    @Size(max = 5000)
    public String notes;

    @JoinColumn(name = "receiptId", foreignKey = @ForeignKey(name = "purchase_receipt_fk_item"))
    @OneToMany(fetch = FetchType.LAZY, cascade = CascadeType.ALL, orphanRemoval = true)
    @OrderBy("id")
    @AuditJoinTable(name = "purchase_receipt_item_link_rev")
    @Valid
    @NotEmpty
    @Size(max = 500)
    public List<PurchaseReceiptItem> items = new ArrayList<>();

    public void setInvoiceKey(String invoiceKey) {
        this.invoiceKey = invoiceKey == null || invoiceKey.isBlank() ? null : invoiceKey.replaceAll("[^0-9]", "");
    }
}
