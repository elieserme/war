package net.decisao.custom;

import io.quarkus.hibernate.orm.PersistenceUnitExtension;

import io.quarkus.hibernate.orm.runtime.tenant.TenantResolver;
import jakarta.enterprise.context.RequestScoped;
import jakarta.inject.Inject;
import org.eclipse.microprofile.jwt.JsonWebToken;

@PersistenceUnitExtension
@RequestScoped
public class CustomTenantResolver implements TenantResolver {

    @Inject
    JsonWebToken jwt;

    @Override
    public String getDefaultTenantId() {
        return CustomTenantSchemas.PUBLIC_SCHEMA;
    }

    @Override
    public String resolveTenantId() {

        if (jwt.getClaimNames() != null) {
            return CustomTenantSchemas.schemaOf(jwt.getClaim("TenantId").toString());
        } else {
            return getDefaultTenantId();
        }

    }

}