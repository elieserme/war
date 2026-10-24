package net.decisao.brand;

import java.util.Locale;

import jakarta.persistence.*;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.envers.Audited;

@Entity
@Audited
@Table(uniqueConstraints = {
        @UniqueConstraint(columnNames = { "name", "brandId" }, name = "model_uni_name_brand") },
    indexes = {
        @Index(name = "idx_model_brand", columnList = "brandId"),
        @Index(name = "idx_model_name_brand", columnList = "name,brandId")
    })
public class Model extends CustomBaseModel {

    @NotBlank
    @Size(max = 255)
    public String name;

    // Names are kept and answered in upper case (02 §7.1)
    public String getName() {
        return name == null ? null : name.toUpperCase(Locale.ROOT);
    }

    public void setName(String name) {
        this.name = name == null ? null : name.toUpperCase(Locale.ROOT);
    }

}
