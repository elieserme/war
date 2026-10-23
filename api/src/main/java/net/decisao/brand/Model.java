package net.decisao.brand;

import jakarta.persistence.*;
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

    public String name;

    public String getName() {
        return name.toUpperCase();
    }

    public void setName(String name) {
        this.name = name.toUpperCase();
    }

}
