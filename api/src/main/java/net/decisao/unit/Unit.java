package net.decisao.unit;

import java.util.Locale;

import jakarta.persistence.*;
import jakarta.validation.constraints.Max;
import jakarta.validation.constraints.Min;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.envers.Audited;

// Unit of measure of the products (03 §5)
@Entity
@Audited
@Table(uniqueConstraints = { @UniqueConstraint(columnNames = { "code" }, name = "unit_uni_code") })
public class Unit extends CustomBaseModel {

    // 'UN', 'KG': kept in upper case
    @NotBlank
    @Size(max = 10)
    public String code;

    @NotBlank
    @Size(max = 255)
    public String description;

    // Decimal places of the quantities in this unit
    @NotNull
    @Min(0)
    @Max(4)
    public Short decimals = 0;

    public void setCode(String code) {
        this.code = code == null ? null : code.trim().toUpperCase(Locale.ROOT);
    }
}
