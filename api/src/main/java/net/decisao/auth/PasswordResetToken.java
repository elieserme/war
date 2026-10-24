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

// Single-use password reset link (02 §5.1); only its SHA-256 is stored
@Entity
@Table(schema = CustomTenantSchemas.PUBLIC_SCHEMA, name = "password_reset_token")
public class PasswordResetToken extends PanacheEntityBase {

    @Id
    public UUID id;

    public UUID userId;

    public String tokenHash;

    public Instant expiresAt;

    public Instant usedAt;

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

    public static Optional<PasswordResetToken> findUsableForUpdate(String tokenHash, Instant now) {
        return find("tokenHash = ?1 and usedAt is null and expiresAt > ?2", tokenHash, now)
                .withLock(LockModeType.PESSIMISTIC_WRITE)
                .singleResultOptional();
    }
}
