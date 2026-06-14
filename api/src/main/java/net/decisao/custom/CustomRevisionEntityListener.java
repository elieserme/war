package net.decisao.custom;

import jakarta.enterprise.context.ContextNotActiveException;
import jakarta.enterprise.inject.Instance;
import jakarta.enterprise.inject.UnsatisfiedResolutionException;
import jakarta.enterprise.inject.spi.CDI;
import jakarta.ws.rs.core.SecurityContext;
import org.hibernate.envers.RevisionListener;
import java.util.UUID;

public class CustomRevisionEntityListener implements RevisionListener {

    public void newRevision(Object revisionEntity) {
        SecurityContext securityContext = null;
        try {
            Instance<SecurityContext> instance = CDI.current().select(SecurityContext.class);
            if (!instance.isUnsatisfied() && !instance.isAmbiguous()) {
                securityContext = instance.get();
            }
        } catch (UnsatisfiedResolutionException | ContextNotActiveException e) {
            System.err.println("Security Context not available");
        }
        if (securityContext != null) {
            if (securityContext.getUserPrincipal() == null) {
                System.err.println("Security Context is empty");
            } else {
                CustomRevisionEntity customRevEntity = (CustomRevisionEntity) revisionEntity;
                customRevEntity.setUserId(UUID.fromString(securityContext.getUserPrincipal().getName()));
            }
        }
    }
}
