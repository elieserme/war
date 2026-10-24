package net.decisao.color;

import java.util.Locale;

import jakarta.persistence.*;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.Pattern;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.annotations.Cache;
import org.hibernate.annotations.CacheConcurrencyStrategy;
import org.hibernate.envers.Audited;

@Entity
@Audited
@Table(uniqueConstraints = {
        @UniqueConstraint(columnNames = { "name" }, name = "color_uni_name") })
@Cache(usage = CacheConcurrencyStrategy.READ_WRITE)
public class Color extends CustomBaseModel {

    @NotBlank
    @Size(max = 255)
    public String name;

    // #rgb, #rrggbb or #rrggbbaa, as the admin's color input sends it
    @Pattern(regexp = "#([0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})")
    public String rgb;

    // Names are kept and answered in upper case (02 §7.1)
    public String getName() {
        return name == null ? null : name.toUpperCase(Locale.ROOT);
    }

    public void setName(String name) {
        this.name = name == null ? null : name.toUpperCase(Locale.ROOT);
    }

}
