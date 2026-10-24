package net.decisao.payment;

import java.math.BigDecimal;
import java.util.ArrayList;
import java.util.List;

import org.hibernate.annotations.JdbcTypeCode;
import org.hibernate.envers.Audited;
import org.hibernate.type.SqlTypes;

import io.quarkus.runtime.annotations.RegisterForReflection;
import jakarta.persistence.*;
import jakarta.validation.Valid;
import jakarta.validation.constraints.DecimalMax;
import jakarta.validation.constraints.DecimalMin;
import jakarta.validation.constraints.Digits;
import jakarta.validation.constraints.Max;
import jakarta.validation.constraints.Min;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.NotEmpty;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;

// Payment term: installments due some days after the date, whose percents add to 100 (03 §8)
@Entity
@Audited
public class PaymentTerm extends CustomBaseModel {

    @RegisterForReflection
    public static class Installment {

        @NotNull
        @Min(0)
        @Max(3650)
        public Integer days;

        @NotNull
        @DecimalMin(value = "0", inclusive = false)
        @DecimalMax("100")
        @Digits(integer = 3, fraction = 4)
        public BigDecimal percent;
    }

    // '30/60/90'
    @NotBlank
    @Size(max = 255)
    public String name;

    @NotEmpty
    @Size(max = 48)
    @Valid
    @JdbcTypeCode(SqlTypes.JSON)
    public List<Installment> installments = new ArrayList<>();

    @NotNull
    public Boolean active = true;
}
