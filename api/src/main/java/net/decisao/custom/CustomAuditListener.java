package net.decisao.custom;

import java.util.UUID;
import io.quarkus.security.identity.SecurityIdentity;
import jakarta.enterprise.context.ApplicationScoped;
import jakarta.inject.Inject;
import jakarta.persistence.PrePersist;
import jakarta.persistence.PreRemove;
import jakarta.persistence.PreUpdate;
import org.eclipse.microprofile.jwt.JsonWebToken;
import org.hibernate.FlushMode;
import org.hibernate.Session;

@ApplicationScoped
public class CustomAuditListener {

    @Inject
    SecurityIdentity identity;

    @Inject
    Session session;

    @PrePersist
    public void prePersist(CustomAuditable entity) {
        UUID userId = getCurrentUserUUID();
        entity.setCreatedBy(userId);
        entity.setUpdatedBy(userId);
    }

    @PreUpdate
    public void preUpdate(CustomAuditable entity) {
        UUID userId = getCurrentUserUUID();
        entity.setUpdatedBy(userId);
    }

    @PreRemove
    public void preRemove(CustomAuditable entity) {
        UUID userId = getCurrentUserUUID();
        // @SoftDelete only issues "update ... set deleted_at = ?", so deletedBy has to be written explicitly.
        // Do NOT call entity.setDeletedBy() here: the enhanced entity would mark deletedBy as dirty and,
        // at flush, Hibernate writes the state captured before this callback (deletedBy = null),
        // overwriting the update below.
        // FlushMode.MANUAL avoids triggering an auto-flush while Hibernate is processing the remove.
        session.createMutationQuery(
                "update " + session.getEntityName(entity) + " e set e.deletedBy = :userId where e.id = :id")
                .setParameter("userId", userId)
                .setParameter("id", session.getIdentifier(entity))
                .setHibernateFlushMode(FlushMode.MANUAL)
                .executeUpdate();
    }

    private UUID getCurrentUserUUID() {
        if (identity != null && identity.getPrincipal() instanceof JsonWebToken) {
            JsonWebToken jwt = (JsonWebToken) identity.getPrincipal();
            return UUID.fromString(jwt.getName());
        }
        return UUID.fromString("00000000-0000-0000-0000-000000000000");
    }
}
