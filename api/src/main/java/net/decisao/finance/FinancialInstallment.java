package net.decisao.finance;

import java.math.BigDecimal;
import java.time.LocalDate;
import java.util.UUID;

import com.fasterxml.jackson.annotation.JsonProperty;

import jakarta.persistence.*;
import jakarta.validation.constraints.DecimalMin;
import jakarta.validation.constraints.Digits;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.envers.Audited;

// An installment of a title (03 §10): paid by settlements, reopened by their reversal
@Entity
@Audited
@Table(uniqueConstraints = @UniqueConstraint(columnNames = { "titleId", "installmentNumber" },
        name = "financial_installment_uni_number"),
        indexes = @Index(name = "idx_financial_installment_due", columnList = "status,dueDate"))
public class FinancialInstallment extends CustomBaseModel {

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Short installmentNumber;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public Short installmentsCount;

    @NotNull
    public LocalDate dueDate;

    @NotNull
    @DecimalMin(value = "0", inclusive = false)
    @Digits(integer = 13, fraction = 2)
    public BigDecimal amount;

    // Principal settled so far (with what the discounts waived)
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal paidAmount = BigDecimal.ZERO;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal interestAmount = BigDecimal.ZERO;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal fineAmount = BigDecimal.ZERO;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal discountAmount = BigDecimal.ZERO;

    // Card fee of a sale
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal feeAmount = BigDecimal.ZERO;

    // open, partial, paid or cancelled; overdue is computed (getOverdue)
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public String status = "open";

    public UUID paymentMethodId;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public LocalDate paidAt;

    @Size(max = 100)
    public String barCode;

    @Size(max = 1000)
    public String pixCopyPaste;

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public BigDecimal getRemaining() {
        return amount == null ? null : amount.subtract(paidAmount);
    }

    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    public boolean getOverdue() {
        return ("open".equals(status) || "partial".equals(status)) && dueDate != null
                && dueDate.isBefore(LocalDate.now(Finance.ZONE));
    }
}
