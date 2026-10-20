package net.decisao.color;

import jakarta.persistence.*;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.annotations.Cache;
import org.hibernate.annotations.CacheConcurrencyStrategy;
import org.hibernate.envers.Audited;

@Entity
@Audited
@Table(uniqueConstraints = {
        @UniqueConstraint(columnNames = { "name", "companyId" }, name = "color_uni_name_company") },
    indexes = {
        @Index(name = "idx_color_company", columnList = "companyId"),
        @Index(name = "idx_color_name_company", columnList = "name,companyId")
    })
@Cache(usage = CacheConcurrencyStrategy.READ_WRITE)
public class Color extends CustomBaseModel {

    public String name;

    public String rgb;

    public String getName() {
        return name.toUpperCase();
    }

    public void setName(String name) {
        this.name = name.toUpperCase();
    }

}
