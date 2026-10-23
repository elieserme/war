package net.decisao.color;

import jakarta.persistence.*;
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

    public String name;

    public String rgb;

    public String getName() {
        return name.toUpperCase();
    }

    public void setName(String name) {
        this.name = name.toUpperCase();
    }

}
