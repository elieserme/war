package net.decisao.store;

import jakarta.persistence.*;
import io.quarkus.hibernate.orm.panache.PanacheEntityBase;

import java.util.UUID;

import org.hibernate.annotations.TenantId;
import org.hibernate.envers.Audited;

import com.fasterxml.jackson.annotation.JsonIgnore;

import net.decisao.auth.Company;
import net.decisao.custom.CustomUuid7Id;

@Entity
@Audited
@Table(uniqueConstraints = {
        @UniqueConstraint(columnNames = { "name", "companyId" }, name = "store_uni_name_company") })
public class Store extends PanacheEntityBase {

    @Id
    @CustomUuid7Id
    public UUID id;

    @JsonIgnore
    @Version
    public int version;    

    @JsonIgnore
    @ManyToOne(targetEntity = Company.class, fetch = FetchType.LAZY)
    @JoinColumn(name = "companyId", insertable = false, updatable = false, foreignKey=@ForeignKey(name="store_fk_company"))
    public Company company;

    @JsonIgnore
    @TenantId
    @Column(length = 14)
    public String companyId;

    public String name;

    public String cpfCnpj;

    public String getName() {
        return name.toUpperCase();
    }

    public void setName(String name) {
        this.name = name.toUpperCase();
    }

}
