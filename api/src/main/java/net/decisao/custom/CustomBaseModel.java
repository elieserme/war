package net.decisao.custom;

import jakarta.persistence.*;
import net.decisao.auth.Company;
import io.quarkus.hibernate.orm.panache.PanacheEntityBase;

import java.util.UUID;

import com.github.f4b6a3.uuid.UuidCreator;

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
public abstract class CustomBaseModel extends PanacheEntityBase implements CustomAuditable {

    @Id
    public UUID id;

    public void setId(String id) {
        if (id == null || id.trim().isEmpty()) {
            this.id = null;
        } else {
            this.id = UUID.fromString(id.trim());
            validateUuidV7(this.id);
        }
    }

    public void setId(UUID id) {
        if (id != null) {
            validateUuidV7(id);
        }
        this.id = id;
    }

    private static void validateUuidV7(UUID uuid) {
        // Version is in bits 12-15 of most significant bits (bits 4-7 of time_hi_and_version field)
        int version = (int) ((uuid.getMostSignificantBits() >> 12) & 0xF);
        if (version != 7) {
            throw new IllegalArgumentException("Invalid UUID version: expected version 7, got version " + version);
        }
        // Variant is in bits 62-63 of least significant bits (bits 0-1 of clock_seq_hi_res field)
        // RFC 4122 variant = 0b10 = 2
        int variant = (int) ((uuid.getLeastSignificantBits() >> 62) & 0x3);
        if (variant != 2) {
            throw new IllegalArgumentException("Invalid UUID variant: expected RFC 4122 variant (2), got " + variant);
        }
    }

    @PrePersist
    protected void onPrePersist() {
        if (id == null || id.equals(new UUID(0L, 0L))) {
            id = generateUuidV7();
        }
    }

    private static UUID generateUuidV7() {
        // UuidCreator produces RFC 9562 UUIDv7 (Unix-epoch time-ordered) identifiers.
        // It is GraalVM Native Image friendly: its random generator is initialized
        // lazily at runtime, so no Random/SecureRandom instance is placed in the
        // native image heap (unlike a static final SecureRandom field, which makes
        // native-image fail with "Detected an instance of Random/SplittableRandom
        // class in the image heap").
        return UuidCreator.getTimeOrderedEpoch();
    }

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
    @Column(name = "deletedAt", insertable = false, updatable = false)
    public java.time.Instant deletedAt;

    @JsonIgnore
    public UUID deletedBy;

    @JsonIgnore
    @ManyToOne(targetEntity = Company.class, fetch = FetchType.EAGER)
    @JoinColumn(name = "companyId", insertable = false, updatable = false)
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
