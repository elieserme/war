package net.decisao.auth;

import io.quarkus.hibernate.orm.panache.PanacheEntityBase;
import jakarta.persistence.*;
import org.hibernate.annotations.BatchSize;
import org.hibernate.annotations.Cache;
import org.hibernate.annotations.CacheConcurrencyStrategy;
import org.hibernate.annotations.CreationTimestamp;
import org.hibernate.annotations.UpdateTimestamp;
import java.util.UUID;
import net.decisao.custom.CustomAuditListener;
import net.decisao.custom.CustomAuditable;
import net.decisao.custom.CustomPublicSchemaGuard;
import net.decisao.custom.CustomTenantSchemas;

import org.eclipse.microprofile.openapi.annotations.media.Schema;
import com.fasterxml.jackson.annotation.JsonIgnore;
import org.hibernate.envers.AuditTable;
import org.hibernate.envers.Audited;

@Entity
@Audited
@EntityListeners({ CustomAuditListener.class, CustomPublicSchemaGuard.class })
@AuditTable(value = "company_rev", schema = CustomTenantSchemas.PUBLIC_SCHEMA)
@Table(schema = CustomTenantSchemas.PUBLIC_SCHEMA)
@Cache(usage = CacheConcurrencyStrategy.READ_WRITE)
@BatchSize(size = 20)
public class Company extends PanacheEntityBase implements CustomAuditable {

    public static final String ACTIVE = "active";

    @Id
    @Column(length = 14, updatable = false, nullable = false)
    @Schema(description = "The unique identifier for the company, aka CNPJ or CPF")
    public String id;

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

    // Razão social and nome fantasia
    public String legalName;

    public String tradeName;

    // mei, simples_nacional, simples_excesso, lucro_presumido or lucro_real
    public String taxRegime;

    public String stateRegistration;

    public String email;

    public String phone;

    public String zipCode;

    public String street;

    public String number;

    public String complement;

    public String district;

    public String city;

    public String cityIbgeCode;

    public String state;

    // active, suspended or cancelled: only active companies can be signed in to
    public String status = ACTIVE;

    public String termsVersion;

    // Storage key of the logo (02 §9.2); the thumbnail key comes from it
    public String logoPath;

    public void setCreatedBy(UUID createdBy) {
        this.createdBy = createdBy;
    }

    public void setUpdatedBy(UUID updatedBy) {
        this.updatedBy = updatedBy;
    }

}
