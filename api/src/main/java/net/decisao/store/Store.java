package net.decisao.store;

import jakarta.persistence.*;
import net.decisao.custom.CustomBaseModel;
import org.hibernate.annotations.Cache;
import org.hibernate.annotations.CacheConcurrencyStrategy;
import org.hibernate.envers.Audited;

@Entity
@Audited
@Table(uniqueConstraints = {
        @UniqueConstraint(columnNames = { "name", "companyId" }, name = "store_uni_name_company") },
    indexes = {
        @Index(name = "idx_store_company", columnList = "companyId"),
        @Index(name = "idx_store_name_company", columnList = "name,companyId")
    })
@Cache(usage = CacheConcurrencyStrategy.READ_WRITE)
public class Store extends CustomBaseModel {

    public String name;

    public String cnpj;

    public String getName() {
        return name.toUpperCase();
    }

    public void setName(String name) {
        this.name = name.toUpperCase();
    }

}
