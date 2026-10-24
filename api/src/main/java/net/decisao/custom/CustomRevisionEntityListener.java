package net.decisao.custom;

import io.quarkus.arc.Arc;
import io.quarkus.arc.InstanceHandle;
import io.quarkus.security.identity.SecurityIdentity;
import jakarta.enterprise.context.ContextNotActiveException;
import org.eclipse.microprofile.jwt.JsonWebToken;
import org.hibernate.envers.RevisionListener;
import java.util.UUID;

public class CustomRevisionEntityListener implements RevisionListener {

    public void newRevision(Object revisionEntity) {
        CustomRevisionEntity customRevEntity = (CustomRevisionEntity) revisionEntity;
        customRevEntity.setUserId(getCurrentUserUUID());
    }

    // JAX-RS SecurityContext is not a CDI bean in Quarkus REST, so it can't be looked up here.
    // SecurityIdentity is, and is the same source CustomAuditListener uses for createdBy/updatedBy.
    private UUID getCurrentUserUUID() {
        try (InstanceHandle<SecurityIdentity> handle = Arc.container().instance(SecurityIdentity.class)) {
            if (handle.isAvailable() && handle.get().getPrincipal() instanceof JsonWebToken jwt) {
                return UUID.fromString(jwt.getSubject());
            }
        } catch (ContextNotActiveException e) {
            // No request context (e.g. scheduled job or test transaction)
        }
        return UUID.fromString("00000000-0000-0000-0000-000000000000");
    }
}
