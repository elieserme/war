package net.decisao.custom;

import jakarta.persistence.*;
import net.decisao.auth.Company;
import net.decisao.custom.CustomUuid7Id;
import io.quarkus.hibernate.orm.panache.PanacheEntityBase;

import java.util.UUID;

import org.hibernate.annotations.CreationTimestamp;
import org.hibernate.annotations.SoftDelete;
import org.hibernate.annotations.SoftDeleteType;
import org.hibernate.annotations.TenantId;
import org.hibernate.annotations.UpdateTimestamp;

import com.fasterxml.jackson.annotation.JsonIgnore;
import jakarta.persistence.MappedSuperclass;

@MappedSuperclass
@SoftDelete(columnName = "deletedAt", strategy = SoftDeleteType.TIMESTAMP)
@EntityListeners(CustomAuditListener.class)
public abstract class CustomBaseModel extends PanacheEntityBase {

    @Id
    @CustomUuid7Id
    public UUID id;

    @JsonIgnore
    @Version
    public int version;
    
    @JsonIgnore
    @CreationTimestamp
    public java.time.Instant createdAt;

    @JsonIgnore
    public UUID createdBy;

    @JsonIgnore
    @UpdateTimestamp
    public java.time.Instant updatedAt;

    @JsonIgnore
    public UUID updatedBy;

    @JsonIgnore
    public UUID deletedBy;

    @JsonIgnore
    @ManyToOne(targetEntity = Company.class, fetch = FetchType.LAZY)
    @JoinColumn(name = "companyId", insertable = false, updatable = false, foreignKey = @ForeignKey(name = "color_fk_company"))
    public Company company;

    @JsonIgnore
    @TenantId
    @Column(length = 14)
    public String companyId;

    public void setCreatedBy(UUID createdBy) {
        this.createdBy = createdBy;
    }

    public void setUpdatedBy(UUID updatedBy) {
        this.updatedBy = updatedBy;
    }

    public void setDeletedBy(UUID deletedBy) {
        this.deletedBy = deletedBy;
    }

}
