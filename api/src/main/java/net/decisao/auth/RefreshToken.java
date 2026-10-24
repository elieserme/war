package net.decisao.auth;

import java.time.Instant;
import java.util.Optional;
import java.util.UUID;

import com.github.f4b6a3.uuid.UuidCreator;

import io.quarkus.hibernate.orm.panache.PanacheEntityBase;
import jakarta.persistence.Entity;
import jakarta.persistence.Id;
import jakarta.persistence.LockModeType;
import jakarta.persistence.PrePersist;
import jakarta.persistence.Table;
import net.decisao.custom.CustomTenantSchemas;

/**
 * Rotating refresh token (02 §5.1). Only its SHA-256 is stored. Every refresh revokes the
 * token used and issues the next one in the same family; a family is one session.
 */
@Entity
@Table(schema = CustomTenantSchemas.PUBLIC_SCHEMA, name = "refresh_token")
public class RefreshToken extends PanacheEntityBase {

    @Id
    public UUID id;

    public UUID userId;

    public String companyId;

    public UUID familyId;

    public String tokenHash;

    public Instant expiresAt;

    public Instant revokedAt;

    public UUID replacedBy;

    public String userAgent;

    public String ip;

    public Instant createdAt;

    @PrePersist
    void onPrePersist() {
        if (id == null) {
            id = UuidCreator.getTimeOrderedEpoch();
        }
        if (createdAt == null) {
            createdAt = Instant.now();
        }
    }

    public boolean isActive(Instant now) {
        return revokedAt == null && expiresAt.isAfter(now);
    }

    // Locked, so two refreshes with the same token cannot both rotate it
    public static Optional<RefreshToken> findByHashForUpdate(String tokenHash) {
        return find("tokenHash", tokenHash).withLock(LockModeType.PESSIMISTIC_WRITE).singleResultOptional();
    }

    public static void revokeFamily(UUID familyId) {
        update("revokedAt = ?1 where familyId = ?2 and revokedAt is null", Instant.now(), familyId);
    }

    public static void revokeUser(UUID userId) {
        update("revokedAt = ?1 where userId = ?2 and revokedAt is null", Instant.now(), userId);
    }

    public static void revokeUserExcept(UUID userId, UUID familyId) {
        update("revokedAt = ?1 where userId = ?2 and familyId <> ?3 and revokedAt is null",
                Instant.now(), userId, familyId);
    }

    public static void revokeUserInCompany(UUID userId, String companyId) {
        update("revokedAt = ?1 where userId = ?2 and companyId = ?3 and revokedAt is null",
                Instant.now(), userId, companyId);
    }
}
