package net.decisao.brand;

import io.quarkus.hibernate.orm.panache.PanacheEntityBase;
import io.quarkus.logging.Log;
import jakarta.persistence.*;
import net.decisao.auth.Company;
import net.decisao.custom.CustomUuid7Id;

import java.util.UUID;

import org.hibernate.annotations.TenantId;
import org.hibernate.envers.Audited;

import com.fasterxml.jackson.annotation.JsonIgnore;

@Entity
@Audited
@Table(uniqueConstraints = {
        @UniqueConstraint(columnNames = { "name", "brandId" }, name = "model_uni_name_brand") })
public class Model extends PanacheEntityBase {

    @Id
    @CustomUuid7Id
    public UUID id;

    @JsonIgnore
    @Version
    public int version;    

    @JsonIgnore
    @ManyToOne(targetEntity = Company.class, fetch = FetchType.LAZY)
    @JoinColumn(name = "companyId", insertable = false, updatable = false, foreignKey=@ForeignKey(name="model_fk_company"))
    public Company company;

    @JsonIgnore
    @TenantId
    @Column(length = 14)
    public String companyId;

    public String name;

    public String getName() {
        return name.toUpperCase();
    }

    public void setName(String name) {
        this.name = name.toUpperCase();
    }

    @PrePersist
    @PreUpdate
    public void checkWrite() {
        Log.warn("Write Model: " + this.getName());
    }

    @PreRemove
    public void checkDelete() {
        Log.warn("Delete Model: " + this.getName());
    }

}
