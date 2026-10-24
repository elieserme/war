package net.decisao.custom;

import java.sql.Connection;
import java.sql.PreparedStatement;
import java.sql.ResultSet;
import java.sql.SQLException;
import java.util.ArrayList;
import java.util.List;
import java.util.Set;
import java.util.TreeSet;
import java.util.UUID;

import javax.sql.DataSource;

import io.quarkus.cache.CacheInvalidateAll;
import io.quarkus.cache.CacheResult;
import io.quarkus.runtime.annotations.RegisterForReflection;
import jakarta.enterprise.context.ApplicationScoped;
import jakarta.inject.Inject;

/**
 * What a membership may do in its company: its roles, their permissions and its stores.
 *
 * Plain JDBC with schema-qualified tables, because it runs while the identity is being
 * built (CustomPermissionAugmentor), before the request's Hibernate session and tenant
 * exist. Cached for 60 s (quarkus.cache.caffeine."access") and invalidated on this
 * instance when roles or memberships change; other replicas catch up within the TTL.
 */
@ApplicationScoped
public class CustomAccess {

    // owner passes every check (04 §2.2)
    public static final String OWNER = "owner";

    @RegisterForReflection
    public record Access(boolean active, boolean owner, List<String> roles, Set<String> permissions,
            List<UUID> storeIds) {

        // What clients see: owner is "*" rather than the whole catalog (04 §3)
        public List<String> visiblePermissions() {
            return owner ? List.of("*") : List.copyOf(permissions);
        }
    }

    private static final Access NONE = new Access(false, false, List.of(), Set.of(), List.of());

    @Inject
    DataSource dataSource;

    @CacheResult(cacheName = "access")
    public Access load(String companyId, UUID membershipId) {
        String schema = CustomTenantSchemas.schemaOf(companyId);
        try (Connection connection = dataSource.getConnection()) {
            Boolean active = active(connection, schema, companyId, membershipId);
            if (active == null) {
                return NONE;
            }
            List<String> roles = strings(connection, "select r.code from " + schema + ".membership_role mr join "
                    + schema + ".role r on r.id = mr.role_id where mr.membership_id = ? order by r.code", membershipId);
            boolean owner = roles.contains(OWNER);
            Set<String> permissions = new TreeSet<>(owner
                    ? strings(connection, "select code from public.permission", null)
                    : strings(connection, "select distinct rp.permission_code from " + schema
                            + ".membership_role mr join " + schema
                            + ".role_permission rp on rp.role_id = mr.role_id where mr.membership_id = ?",
                            membershipId));
            List<UUID> stores = strings(connection, "select store_id::text from " + schema
                    + ".membership_store where membership_id = ? order by store_id", membershipId)
                    .stream().map(UUID::fromString).toList();
            return new Access(active, owner, roles, permissions, stores);
        } catch (SQLException e) {
            throw new IllegalStateException(e);
        }
    }

    @CacheInvalidateAll(cacheName = "access")
    public void invalidate() {
    }

    // null when the membership no longer exists
    private static Boolean active(Connection connection, String schema, String companyId, UUID membershipId)
            throws SQLException {
        try (PreparedStatement statement = connection.prepareStatement("select m.status = 'active' and c.status = "
                + "'active' from " + schema + ".membership m, public.company c where m.id = ? and c.id = ?")) {
            statement.setObject(1, membershipId);
            statement.setString(2, companyId);
            try (ResultSet resultSet = statement.executeQuery()) {
                return resultSet.next() ? resultSet.getBoolean(1) : null;
            }
        }
    }

    private static List<String> strings(Connection connection, String sql, UUID parameter) throws SQLException {
        try (PreparedStatement statement = connection.prepareStatement(sql)) {
            if (parameter != null) {
                statement.setObject(1, parameter);
            }
            List<String> values = new ArrayList<>();
            try (ResultSet resultSet = statement.executeQuery()) {
                while (resultSet.next()) {
                    values.add(resultSet.getString(1));
                }
            }
            return values;
        }
    }
}
