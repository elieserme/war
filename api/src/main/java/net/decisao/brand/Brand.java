package net.decisao.brand;

import jakarta.persistence.*;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.annotations.Cache;
import org.hibernate.annotations.CacheConcurrencyStrategy;
import org.hibernate.envers.Audited;

import java.util.ArrayList;
import java.util.List;

@Entity
@Audited
@Table(uniqueConstraints = {
        @UniqueConstraint(columnNames = { "name" }, name = "brand_uni_name") })
@Cache(usage = CacheConcurrencyStrategy.READ_WRITE)
public class Brand extends CustomBaseModel {

    public String name;

    @JoinColumn(name = "brandId", foreignKey=@ForeignKey(name="brand_fk_model"))
    @OneToMany(fetch = FetchType.LAZY, cascade = CascadeType.ALL, orphanRemoval = true)
    public List<Model> models = new ArrayList<>();

    public String getName() {
        return name.toUpperCase();
    }

    public void setName(String name) {
        this.name = name.toUpperCase();
    }

}
