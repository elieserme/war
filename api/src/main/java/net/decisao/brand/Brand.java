package net.decisao.brand;

import jakarta.persistence.*;
import net.decisao.custom.CustomBaseModel;

import java.util.ArrayList;
import java.util.List;

@Entity
@Table(uniqueConstraints = {
        @UniqueConstraint(columnNames = { "name", "companyId" }, name = "brand_uni_name_company") })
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
