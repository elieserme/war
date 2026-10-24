package net.decisao.finance;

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
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Pattern;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.envers.AuditJoinTable;
import org.hibernate.envers.Audited;

/**
 * Account receivable or payable (03 §10). The status follows the installments (04 §11.6);
 * the titles of sales and purchase receipts are made by them (sourceType).
 */
@Entity
@Audited
@Table(uniqueConstraints = @UniqueConstraint(columnNames = { "number" }, name = "financial_title_uni_number"),
        indexes = @Index(name = "idx_financial_title_source", columnList = "sourceType,sourceId"))
public class FinancialTitle extends CustomBaseModel {

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Long number;

    // TIT-000001
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String code;

    @NotNull
    @Pattern(regexp = "receivable|payable")
    public String kind;

    public UUID partnerId;

    @NotBlank
    @Size(max = 255)
    public String description;

    @NotNull
    public UUID categoryId;

    public UUID costCenterId;

    public UUID storeId;

    @NotNull
    public LocalDate issueDate = LocalDate.now(Finance.ZONE);

    // Accrual date (DRE); the issue date when not given
    public LocalDate competenceDate;

    @NotNull
    @DecimalMin(value = "0", inclusive = false)
    @Digits(integer = 13, fraction = 2)
    public BigDecimal totalAmount;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal paidAmount = BigDecimal.ZERO;

    // open, partial, paid or cancelled
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String status = "open";

    @Size(max = 60)
    public String documentNumber;

    // manual, sales_order, purchase_receipt or service_order
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String sourceType = "manual";

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public UUID sourceId;

    @Size(max = 5000)
    public String notes;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Instant cancelledAt;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String cancelReason;

    // Instead of the installments: split the total by the term, counting from firstDueDate (or the issue date)
    @Transient
    @JsonProperty(access = JsonProperty.Access.WRITE_ONLY)
    public UUID paymentTermId;

    @Transient
    @JsonProperty(access = JsonProperty.Access.WRITE_ONLY)
    public LocalDate firstDueDate;

    @JoinColumn(name = "titleId", foreignKey = @ForeignKey(name = "financial_title_fk_installment"))
    @OneToMany(fetch = FetchType.LAZY, cascade = CascadeType.ALL, orphanRemoval = true)
    @OrderBy("installmentNumber")
    @AuditJoinTable(name = "financial_installment_link_rev")
    @Valid
    @Size(max = 48)
    public List<FinancialInstallment> installments = new ArrayList<>();
}
