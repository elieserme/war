package net.decisao.auth;

import net.decisao.custom.CustomAuditable;
import jakarta.persistence.*;

import java.time.Instant;
import java.util.Locale;
import java.util.Optional;
import java.util.UUID;
import org.hibernate.annotations.CreationTimestamp;
import org.hibernate.annotations.UpdateTimestamp;
import net.decisao.custom.CustomAuditListener;
import net.decisao.custom.CustomPublicSchemaGuard;
import net.decisao.custom.CustomTenantSchemas;

import com.github.f4b6a3.uuid.UuidCreator;

import io.quarkus.hibernate.orm.panache.PanacheEntityBase;
import com.fasterxml.jackson.annotation.JsonIgnore;
import org.hibernate.envers.AuditTable;
import org.hibernate.envers.Audited;
import org.hibernate.envers.NotAudited;

/**
 * A person, global: one account can be a member of many companies (Membership, in each
 * company schema, with an index in UserCompany).
 *
 * The password hash and the login tracking change on every signin, so they are kept out
 * of the history.
 */
@Entity
@Audited
@EntityListeners({ CustomAuditListener.class, CustomPublicSchemaGuard.class })
@AuditTable(value = "custom_user_rev", schema = CustomTenantSchemas.PUBLIC_SCHEMA)
@Table(schema = CustomTenantSchemas.PUBLIC_SCHEMA, name = "custom_user", uniqueConstraints = {
        @UniqueConstraint(columnNames = { "email" }, name = "user_uni_email") })
public class User extends PanacheEntityBase implements CustomAuditable {

    // Assigned before persist, so signup can create the membership first
    @Id
    public UUID id;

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

    public String name;

    // Always lower case (normalizeEmail), so lookups and the unique constraint ignore case
    public String email;

    @JsonIgnore
    @NotAudited
    public String passwordHash;

    public String phone;

    public String locale = "pt-BR";

    public Instant termsAcceptedAt;

    public Instant passwordChangedAt;

    // Storage key of the avatar (02 §9.2); the thumbnail key comes from it
    public String avatarPath;

    @JsonIgnore
    @NotAudited
    public Instant lastLoginAt;

    // The company signin picks when the user has many and none is asked for
    @JsonIgnore
    @NotAudited
    public String lastTenantId;

    @JsonIgnore
    @NotAudited
    public int failedLoginCount;

    @JsonIgnore
    @NotAudited
    public Instant lockedUntil;

    @PrePersist
    void onPrePersist() {
        if (id == null) {
            id = UuidCreator.getTimeOrderedEpoch();
        }
    }

    public void setCreatedBy(UUID createdBy) {
        this.createdBy = createdBy;
    }

    public void setUpdatedBy(UUID updatedBy) {
        this.updatedBy = updatedBy;
    }

    public boolean isLocked(Instant now) {
        return lockedUntil != null && lockedUntil.isAfter(now);
    }

    public static String normalizeEmail(String email) {
        return email == null ? null : email.trim().toLowerCase(Locale.ROOT);
    }

    public static Optional<User> findByEmailOptional(String email) {
        return find("email", normalizeEmail(email)).singleResultOptional();
    }
}
