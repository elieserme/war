package net.decisao.custom;

import io.quarkus.hibernate.orm.PersistenceUnitExtension;

import io.quarkus.hibernate.orm.runtime.tenant.TenantResolver;
import io.quarkus.vertx.http.runtime.CurrentVertxRequest;
import io.vertx.ext.web.RoutingContext;
import jakarta.enterprise.context.RequestScoped;
import jakarta.inject.Inject;
import org.eclipse.microprofile.jwt.JsonWebToken;

@PersistenceUnitExtension
@RequestScoped
public class CustomTenantResolver implements TenantResolver {

    // AuthResourceV1's path: signin and signup only touch public, even when a token is sent
    private static final String AUTH_PATH = "/v1/auth/";

    @Inject
    JsonWebToken jwt;

    @Inject
    CustomTenantContext context;

    @Inject
    CurrentVertxRequest request;

    @Override
    public String getDefaultTenantId() {
        return CustomTenantSchemas.PUBLIC_SCHEMA;
    }

    @Override
    public String resolveTenantId() {
        if (context.schema() != null) {
            return context.schema();
        }

        RoutingContext routingContext = request.getCurrent();
        if (routingContext != null && routingContext.normalizedPath().startsWith(AUTH_PATH)) {
            return getDefaultTenantId();
        }

        // tid is the company id (02 §5.1)
        String companyId = jwt.getClaimNames() != null ? jwt.getClaim("tid") : null;
        if (companyId != null) {
            return CustomTenantSchemas.schemaOf(companyId);
        } else {
            return getDefaultTenantId();
        }

    }

}
