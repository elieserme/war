package net.decisao.custom;

import java.util.UUID;

import org.eclipse.microprofile.jwt.JsonWebToken;

import io.quarkus.security.identity.SecurityIdentity;

/**
 * Permission checks (04 §2). CustomPermissionAugmentor adds the permissions of the
 * membership's roles to the identity as roles, so a permission is a role check.
 */
public final class CustomPermissions {

    // Set by CustomPermissionAugmentor when the membership or the company is not active
    public static final String INACTIVE = "membership_inactive";

    private CustomPermissions() {
    }

    public static void require(SecurityIdentity identity, String permission) {
        if (identity.isAnonymous()) {
            throw CustomProblem.unauthorized("unauthorized", "Autenticação necessária.");
        }
        if (Boolean.TRUE.equals(identity.getAttribute(INACTIVE))) {
            throw CustomProblem.forbidden(INACTIVE, "O acesso a esta empresa está suspenso.");
        }
        if (!identity.hasRole(permission)) {
            throw CustomProblem.forbidden("forbidden", "Permissão necessária: " + permission);
        }
    }

    // The user of the token (its subject), null without one
    public static UUID userId(SecurityIdentity identity) {
        return identity.getPrincipal() instanceof JsonWebToken jwt ? UUID.fromString(jwt.getSubject()) : null;
    }
}
