package net.decisao.custom;

import jakarta.enterprise.context.ApplicationScoped;
import jakarta.enterprise.inject.spi.CDI;
import org.hibernate.envers.RevisionListener;
import io.quarkus.security.identity.SecurityIdentity;

import io.quarkus.arc.Arc;
import io.quarkus.arc.ManagedContext;

import java.util.UUID;

@ApplicationScoped
public class CustomRevisionEntityListener implements RevisionListener {

    @Override
    public void newRevision(Object revisionEntity) {
        CustomRevisionEntity customRevisionEntity = (CustomRevisionEntity) revisionEntity;

        ManagedContext requestContext = Arc.container().requestContext();
        if (requestContext.isActive()) {
            try {
                SecurityIdentity identity = CDI.current().select(SecurityIdentity.class).get();
                if (identity != null && identity.getPrincipal() != null) {
                    customRevisionEntity.setUserId(UUID.fromString(identity.getPrincipal().getName()));
                }
            } catch (IllegalStateException e) {
                customRevisionEntity.setUserId(UUID.fromString("00000000-0000-0000-0000-000000000000"));
            }
        } else {
            customRevisionEntity.setUserId(UUID.fromString("00000000-0000-0000-0000-000000000000"));
        }
    }
}
