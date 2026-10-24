package net.decisao.auth;

import java.time.Instant;
import java.util.Optional;
import java.util.UUID;

import org.hibernate.annotations.JdbcTypeCode;
import org.hibernate.type.SqlTypes;

import com.github.f4b6a3.uuid.UuidCreator;

import io.quarkus.hibernate.orm.panache.PanacheEntityBase;
import jakarta.persistence.Entity;
import jakarta.persistence.Id;
import jakarta.persistence.PrePersist;
import jakarta.persistence.Table;
import net.decisao.custom.CustomTenantSchemas;

/**
 * Invitation to join a company (02 §5.4). Global, unlike the docs (a tenant table there),
 * because the public accept link finds it by the token alone, before any company is known.
 * Only the SHA-256 of the token is stored.
 */
@Entity
@Table(schema = CustomTenantSchemas.PUBLIC_SCHEMA, name = "invitation")
public class Invitation extends PanacheEntityBase {

    public static final String PENDING = "pending";
    public static final String ACCEPTED = "accepted";
    public static final String REVOKED = "revoked";
    public static final String EXPIRED = "expired";

    @Id
    public UUID id;

    public String companyId;

    public String email;

    public String name;

    @JdbcTypeCode(SqlTypes.ARRAY)
    public UUID[] roleIds;

    @JdbcTypeCode(SqlTypes.ARRAY)
    public UUID[] storeIds;

    public String tokenHash;

    public String status = PENDING;

    public Instant expiresAt;

    public Instant acceptedAt;

    public UUID acceptedUserId;

    public Instant createdAt;

    public UUID createdBy;

    @PrePersist
    void onPrePersist() {
        if (id == null) {
            id = UuidCreator.getTimeOrderedEpoch();
        }
        if (createdAt == null) {
            createdAt = Instant.now();
        }
    }

    // pending past its expiry reads as expired, before the cleanup job marks it
    public String currentStatus(Instant now) {
        return PENDING.equals(status) && !expiresAt.isAfter(now) ? EXPIRED : status;
    }

    public static Optional<Invitation> findPending(String tokenHash, Instant now) {
        return find("tokenHash = ?1 and status = ?2 and expiresAt > ?3", tokenHash, PENDING, now)
                .singleResultOptional();
    }

    public static Optional<Invitation> findInCompany(UUID id, String companyId) {
        return find("id = ?1 and companyId = ?2", id, companyId).singleResultOptional();
    }
}
