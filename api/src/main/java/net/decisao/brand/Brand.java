package net.decisao.brand;

import jakarta.persistence.*;
import jakarta.validation.Valid;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.Size;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.annotations.Cache;
import org.hibernate.annotations.CacheConcurrencyStrategy;
import org.hibernate.envers.Audited;

import java.util.ArrayList;
import java.util.Locale;
import java.util.List;

@Entity
@Audited
@Table(uniqueConstraints = {
        @UniqueConstraint(columnNames = { "name" }, name = "brand_uni_name") })
@Cache(usage = CacheConcurrencyStrategy.READ_WRITE)
public class Brand extends CustomBaseModel {

    @NotBlank
    @Size(max = 255)
    public String name;

    @JoinColumn(name = "brandId", foreignKey=@ForeignKey(name="brand_fk_model"))
    @OneToMany(fetch = FetchType.LAZY, cascade = CascadeType.ALL, orphanRemoval = true)
    @Valid
    public List<Model> models = new ArrayList<>();

    // Names are kept and answered in upper case (02 §7.1)
    public String getName() {
        return name == null ? null : name.toUpperCase(Locale.ROOT);
    }

    public void setName(String name) {
        this.name = name == null ? null : name.toUpperCase(Locale.ROOT);
    }

}
