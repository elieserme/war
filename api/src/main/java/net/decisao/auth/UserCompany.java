package net.decisao.auth;

import java.util.List;
import java.util.Optional;
import java.util.UUID;

import org.hibernate.annotations.JdbcTypeCode;
import org.hibernate.type.SqlTypes;

import io.quarkus.hibernate.orm.panache.PanacheEntityBase;
import jakarta.persistence.Entity;
import jakarta.persistence.Id;
import jakarta.persistence.Table;
import net.decisao.custom.CustomTenantSchemas;

/**
 * Global index of the memberships (one row per Membership of a company schema), so
 * signin and switch-tenant list the companies of a user without opening every schema.
 *
 * Kept in step by MembershipService; status and roles are a copy for that listing, the
 * company schema is the source of truth. Not audited: the membership's history is.
 */
@Entity
@Table(schema = CustomTenantSchemas.PUBLIC_SCHEMA, name = "user_company")
public class UserCompany extends PanacheEntityBase {

    public static final String ACTIVE = "active";

    @Id
    public UUID membershipId;

    public UUID userId;

    public String companyId;

    public String status;

    @JdbcTypeCode(SqlTypes.ARRAY)
    public String[] roles;

    public static Optional<UserCompany> find(UUID userId, String companyId) {
        return find("userId = ?1 and companyId = ?2", userId, companyId).singleResultOptional();
    }

    // Active memberships of active companies, by trade name
    public static List<Object[]> activeWithCompany(UUID userId) {
        return getEntityManager().createQuery("""
                select uc, c from UserCompany uc, Company c
                where c.id = uc.companyId and uc.userId = ?1 and uc.status = 'active' and c.status = 'active'
                order by c.tradeName""", Object[].class)
                .setParameter(1, userId)
                .getResultList();
    }
}
