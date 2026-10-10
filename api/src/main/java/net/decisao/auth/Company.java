package net.decisao.auth;

import io.quarkus.hibernate.orm.panache.PanacheEntityBase;
import jakarta.persistence.*;
import org.hibernate.annotations.BatchSize;
import org.hibernate.annotations.Cache;
import org.hibernate.annotations.CacheConcurrencyStrategy;
import org.hibernate.annotations.CreationTimestamp;
import org.hibernate.annotations.SoftDelete;
import org.hibernate.annotations.SoftDeleteType;
import org.hibernate.annotations.UpdateTimestamp;
import java.util.UUID;
import net.decisao.custom.CustomAuditListener;
import net.decisao.custom.CustomAuditable;

import org.eclipse.microprofile.openapi.annotations.media.Schema;
import com.fasterxml.jackson.annotation.JsonIgnore;
import org.hibernate.envers.Audited;

@Entity
@Audited
@SoftDelete(columnName = "deletedAt", strategy = SoftDeleteType.TIMESTAMP)
@EntityListeners(CustomAuditListener.class)
@Table(uniqueConstraints = {
        @UniqueConstraint(columnNames = { "name" }, name = "company_uni_name") },
    indexes = {
        @Index(name = "idx_company_name", columnList = "name")
    })
@Cache(usage = CacheConcurrencyStrategy.READ_WRITE)
@BatchSize(size = 20)
public class Company extends PanacheEntityBase implements CustomAuditable {

    @Id
    @Column(length = 14, updatable = false, nullable = false)
    @Schema(description = "The unique identifier for the company, aka CNPJ or CPF")
    public String id;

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

    public String name;

    public String getName() {
        return name.toUpperCase();
    }

    public void setName(String name) {
        this.name = name.toUpperCase();
    }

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
