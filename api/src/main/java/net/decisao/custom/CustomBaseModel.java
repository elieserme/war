package net.decisao.custom;

import jakarta.persistence.*;
import net.decisao.auth.Company;
import io.quarkus.hibernate.orm.panache.PanacheEntityBase;

import java.util.UUID;
import java.time.Instant;
import java.nio.ByteBuffer;
import java.security.SecureRandom;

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

    private static final SecureRandom random = new SecureRandom();

    private static UUID generateUuidV7() {
        long timestamp = Instant.now().toEpochMilli();
        byte[] bytes = new byte[16];
        
        random.nextBytes(bytes);
        
        // 48-bit timestamp in bytes 0-5 (big endian)
        ByteBuffer.wrap(bytes, 0, 6).putInt((int) (timestamp >>> 16)).putShort((short) timestamp);
        
        // Version 7 in byte 6 (bits 4-7)
        bytes[6] = (byte) ((bytes[6] & 0x0f) | 0x70);
        // Variant RFC 4122 in byte 8 (bits 6-7)
        bytes[8] = (byte) ((bytes[8] & 0x3f) | 0x80);
        
        long mostSigBits = ByteBuffer.wrap(bytes, 0, 8).getLong();
        long leastSigBits = ByteBuffer.wrap(bytes, 8, 8).getLong();
        
        return new UUID(mostSigBits, leastSigBits);
    }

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
