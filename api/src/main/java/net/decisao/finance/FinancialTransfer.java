package net.decisao.finance;

import java.math.BigDecimal;
import java.time.LocalDate;
import java.util.UUID;

import jakarta.persistence.*;
import jakarta.validation.constraints.DecimalMin;
import jakarta.validation.constraints.Digits;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.envers.Audited;

// Money moved between two accounts: a debit and a credit of kind transfer (04 §11.6)
@Entity
@Audited
public class FinancialTransfer extends CustomBaseModel {

    @NotNull
    public UUID fromAccountId;

    @NotNull
    public UUID toAccountId;

    @NotNull
    @DecimalMin(value = "0", inclusive = false)
    @Digits(integer = 13, fraction = 2)
    public BigDecimal amount;

    @NotNull
    public LocalDate transferDate = LocalDate.now(Finance.ZONE);

    @Size(max = 255)
    public String description;
}
