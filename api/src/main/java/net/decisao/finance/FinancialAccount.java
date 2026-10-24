package net.decisao.finance;

import java.math.BigDecimal;
import java.time.LocalDate;
import java.util.UUID;

import com.fasterxml.jackson.annotation.JsonProperty;

import jakarta.persistence.*;
import jakarta.validation.constraints.Digits;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Pattern;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.envers.Audited;
import org.hibernate.envers.NotAudited;

// Cash, bank or wallet account where the money is (03 §10)
@Entity
@Audited
public class FinancialAccount extends CustomBaseModel {

    @NotBlank
    @Size(max = 255)
    public String name;

    @NotNull
    @Pattern(regexp = "cash|checking|savings|digital_wallet|card_receivables|investment")
    public String kind;

    // Optional store of the account (e.g. the cash of a store)
    public UUID storeId;

    // COMPE code of the bank
    @Pattern(regexp = "[0-9]{3}")
    public String bankCode;

    @Size(max = 255)
    public String bankName;

    @Size(max = 20)
    public String agency;

    @Size(max = 30)
    public String accountNumber;

    @Size(max = 255)
    public String pixKey;

    @NotNull
    @Digits(integer = 13, fraction = 2)
    public BigDecimal openingBalance = BigDecimal.ZERO;

    @NotNull
    public LocalDate openingDate = LocalDate.now();

    // Kept by the financial transactions: read only in the API, and not audited (the statement is its history)
    @JsonProperty(access = JsonProperty.Access.READ_ONLY)
    @NotAudited
    public BigDecimal currentBalance = BigDecimal.ZERO;

    @Pattern(regexp = "#([0-9a-fA-F]{3}|[0-9a-fA-F]{6})")
    public String color;

    @NotNull
    public Boolean active = true;
}
