package net.decisao.custom;

import java.util.UUID;

import org.eclipse.microprofile.jwt.JsonWebToken;

import io.quarkus.security.identity.AuthenticationRequestContext;
import io.quarkus.security.identity.SecurityIdentity;
import io.quarkus.security.identity.SecurityIdentityAugmentor;
import io.quarkus.security.runtime.QuarkusSecurityIdentity;
import io.smallrye.mutiny.Uni;
import jakarta.enterprise.context.ApplicationScoped;
import jakarta.inject.Inject;

/**
 * Adds the permissions of the token's membership to the identity as roles (02 §5.1), so
 * CustomPermissions checks a permission with hasRole. Permissions are not in the token, so
 * a change reaches the user within the cache TTL.
 *
 * When the membership or the company is no longer active, the identity gets no permission
 * and the INACTIVE attribute, and CustomPermissions answers 403 membership_inactive.
 */
@ApplicationScoped
public class CustomPermissionAugmentor implements SecurityIdentityAugmentor {

    @Inject
    CustomAccess access;

    @Override
    public Uni<SecurityIdentity> augment(SecurityIdentity identity, AuthenticationRequestContext context) {
        if (identity.isAnonymous() || !(identity.getPrincipal() instanceof JsonWebToken jwt)) {
            return Uni.createFrom().item(identity);
        }
        String companyId = jwt.getClaim("tid");
        String membershipId = jwt.getClaim("mid");
        return context.runBlocking(() -> {
            QuarkusSecurityIdentity.Builder builder = QuarkusSecurityIdentity.builder(identity);
            CustomAccess.Access granted = companyId == null || membershipId == null
                    ? null
                    : access.load(companyId, UUID.fromString(membershipId));
            if (granted != null && granted.active()) {
                builder.addRoles(granted.permissions());
            } else {
                builder.addAttribute(CustomPermissions.INACTIVE, true);
            }
            return builder.build();
        });
    }
}
