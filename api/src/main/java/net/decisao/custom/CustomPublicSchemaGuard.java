package net.decisao.custom;

import org.hibernate.Session;

import jakarta.enterprise.context.ApplicationScoped;
import jakarta.inject.Inject;
import jakarta.persistence.PrePersist;
import jakarta.persistence.PreRemove;
import jakarta.persistence.PreUpdate;

/**
 * Refuses writes to the public entities (Company, User) from a company schema session.
 *
 * Their tables are pinned to public, but Envers writes the revision to the rev table of
 * the session's schema, so company_rev and custom_user_rev would point at a revision of
 * another schema. CustomTenantResolver keeps /v1/auth on public, where they are written.
 */
@ApplicationScoped
public class CustomPublicSchemaGuard {

    @Inject
    Session session;

    @PrePersist
    @PreUpdate
    @PreRemove
    public void check(Object entity) {
        if (!CustomTenantSchemas.PUBLIC_SCHEMA.equals(session.getTenantIdentifier())) {
            throw new IllegalStateException(entity.getClass().getSimpleName()
                    + " can only be written from the public schema, not " + session.getTenantIdentifier());
        }
    }
}
