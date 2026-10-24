package net.decisao.payment;

import java.math.BigDecimal;
import java.util.UUID;

import jakarta.persistence.*;
import jakarta.validation.constraints.DecimalMax;
import jakarta.validation.constraints.DecimalMin;
import jakarta.validation.constraints.Digits;
import jakarta.validation.constraints.Max;
import jakarta.validation.constraints.Min;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Pattern;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.envers.Audited;

// How a sale is paid (03 §8)
@Entity
@Audited
public class PaymentMethod extends CustomBaseModel {

    @NotBlank
    @Size(max = 255)
    public String name;

    @NotNull
    @Pattern(regexp = "cash|pix|debit_card|credit_card|bank_slip|bank_transfer|store_credit|voucher|other")
    public String kind;

    // Account where the money goes
    public UUID financialAccountId;

    // Fee of the card operator
    @NotNull
    @DecimalMin("0")
    @DecimalMax("100")
    @Digits(integer = 3, fraction = 4)
    public BigDecimal feePercent = BigDecimal.ZERO;

    // D+N
    @NotNull
    @Min(0)
    @Max(365)
    public Integer daysToSettle = 0;

    @NotNull
    @Min(1)
    @Max(48)
    public Short maxInstallments = 1;

    // Store credit and bank slip: the sale leaves an open receivable
    @NotNull
    public Boolean generatesReceivable = false;

    // Cash: the payment may be larger, with change
    @NotNull
    public Boolean allowsChange = false;

    @NotNull
    public Boolean availableInPos = true;

    @NotNull
    public Integer sortOrder = 0;

    @NotNull
    public Boolean active = true;
}
