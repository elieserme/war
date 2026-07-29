package net.decisao.custom;

import java.util.UUID;
import io.quarkus.security.identity.SecurityIdentity;
import jakarta.enterprise.inject.spi.CDI;
import jakarta.persistence.PrePersist;
import jakarta.persistence.PreUpdate;
import org.eclipse.microprofile.jwt.JsonWebToken;
import jakarta.enterprise.context.ApplicationScoped;

@ApplicationScoped
public class CustomAuditListener {

    @PrePersist
    public void prePersist(CustomBaseModel entity) {
        UUID userId = getCurrentUserUUID();
        entity.setCreatedBy(userId);
        entity.setUpdatedBy(userId);
    }

    @PreUpdate
    public void preUpdate(CustomBaseModel entity) {
        UUID userId = getCurrentUserUUID();
        entity.setUpdatedBy(userId);
    }
    
    // For soft deletes, you would manually trigger this before calling .delete()
    public void preDelete(CustomBaseModel entity) {
        UUID userId = getCurrentUserUUID();
        entity.setDeletedBy(userId);
    }

    private UUID getCurrentUserUUID() {
        // SecurityIdentity identity = CDI.current().select(SecurityIdentity.class).get();
        // if (identity != null && identity.getPrincipal() instanceof JsonWebToken) {
        //     JsonWebToken jwt = (JsonWebToken) identity.getPrincipal();
        //     return UUID.fromString(jwt.getName()); 
        // }
        return UUID.fromString("00000000-0000-0000-0000-000000000000");
    }
}