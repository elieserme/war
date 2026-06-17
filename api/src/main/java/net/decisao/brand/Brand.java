package net.decisao.brand;

import jakarta.persistence.*;
import net.decisao.auth.Company;
import net.decisao.custom.CustomUuid7Id;
import io.quarkus.hibernate.orm.panache.PanacheEntityBase;

import org.hibernate.annotations.TenantId;
import org.hibernate.envers.Audited;

import com.fasterxml.jackson.annotation.JsonIgnore;

import java.util.ArrayList;
import java.util.List;
import java.util.UUID;

@Entity
@Audited()
@Table(uniqueConstraints = {
        @UniqueConstraint(columnNames = { "name", "companyId" }, name = "brand_uni_name_company") })
public class Brand extends PanacheEntityBase {

    @Id
    @CustomUuid7Id
    public UUID id;

    @JsonIgnore
    @Version
    public int version;    

    @JsonIgnore
    @ManyToOne(targetEntity = Company.class, fetch = FetchType.LAZY)
    @JoinColumn(name = "companyId", insertable = false, updatable = false, foreignKey=@ForeignKey(name="brand_fk_company"))
    public Company company;

    @JsonIgnore
    @TenantId
    @Column(length = 14)
    public String companyId;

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
