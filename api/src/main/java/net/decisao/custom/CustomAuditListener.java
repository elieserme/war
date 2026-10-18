package net.decisao.custom;

import java.util.UUID;
import io.quarkus.security.identity.SecurityIdentity;
import jakarta.enterprise.context.ApplicationScoped;
import jakarta.inject.Inject;
import jakarta.persistence.PrePersist;
import jakarta.persistence.PreRemove;
import jakarta.persistence.PreUpdate;
import org.eclipse.microprofile.jwt.JsonWebToken;

@ApplicationScoped
public class CustomAuditListener {

    @Inject
    SecurityIdentity identity;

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
        
        // Detect soft delete: when deletedAt is being set from null to a value
        if (entity instanceof CustomBaseModel) {
            CustomBaseModel model = (CustomBaseModel) entity;
            if (model.deletedAt != null && model.deletedBy == null) {
                model.setDeletedBy(userId);
            }
        }
    }

    @PreRemove
    public void preRemove(CustomAuditable entity) {
        UUID userId = getCurrentUserUUID();
        entity.setDeletedBy(userId);
    }

    private UUID getCurrentUserUUID() {
        if (identity != null && identity.getPrincipal() instanceof JsonWebToken) {
            JsonWebToken jwt = (JsonWebToken) identity.getPrincipal();
            return UUID.fromString(jwt.getName()); 
        }
        return UUID.fromString("00000000-0000-0000-0000-000000000000");
    }
}