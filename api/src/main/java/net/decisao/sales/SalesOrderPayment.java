package net.decisao.sales;

import java.math.BigDecimal;
import java.time.LocalDate;
import java.util.UUID;

import jakarta.persistence.*;
import jakarta.validation.constraints.DecimalMin;
import jakarta.validation.constraints.Digits;
import jakarta.validation.constraints.Max;
import jakarta.validation.constraints.Min;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.envers.Audited;

@Entity
@Audited
@Table(indexes = @Index(name = "idx_sales_order_payment_order", columnList = "salesOrderId"))
public class SalesOrderPayment extends CustomBaseModel {

    @NotNull
    public UUID paymentMethodId;

    @NotNull
    @DecimalMin(value = "0", inclusive = false)
    @Digits(integer = 13, fraction = 2)
    public BigDecimal amount;

    @NotNull
    @Min(1)
    @Max(48)
    public Short installments = 1;

    // Cash handed over: the change is receivedAmount - amount
    @DecimalMin("0")
    @Digits(integer = 13, fraction = 2)
    public BigDecimal receivedAmount;

    @Size(max = 60)
    public String authorizationCode;

    @Size(max = 30)
    public String cardBrand;

    @Size(max = 100)
    public String pixTxid;

    // First due date of a receivable (store credit, bank slip); 30 days after the sale when not given
    public LocalDate firstDueDate;

    @Size(max = 1000)
    public String notes;
}
