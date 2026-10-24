package net.decisao.user;

import java.math.BigDecimal;
import java.time.Instant;
import java.util.HashSet;
import java.util.Optional;
import java.util.Set;
import java.util.UUID;

import org.hibernate.envers.Audited;

import jakarta.persistence.Entity;
import jakarta.persistence.FetchType;
import jakarta.persistence.JoinColumn;
import jakarta.persistence.JoinTable;
import jakarta.persistence.ManyToMany;
import jakarta.persistence.Table;
import jakarta.persistence.UniqueConstraint;
import net.decisao.custom.CustomBaseModel;
import net.decisao.store.Store;

/**
 * A user in this company (company_users in the docs, 03 §2): its roles, the stores it may
 * operate (none means all) and whether it is active. The user itself is global.
 */
@Entity
@Audited
@Table(uniqueConstraints = {
        @UniqueConstraint(columnNames = { "userId" }, name = "membership_uni_user") })
public class Membership extends CustomBaseModel {

    public static final String ACTIVE = "active";
    public static final String SUSPENDED = "suspended";

    public UUID userId;

    // active or suspended
    public String status = ACTIVE;

    // The user who created the company
    public boolean isOwner;

    public String jobTitle;

    public BigDecimal commissionPercent = BigDecimal.ZERO;

    public UUID defaultStoreId;

    public Instant joinedAt = Instant.now();

    @ManyToMany(fetch = FetchType.EAGER)
    @JoinTable(name = "membership_role", joinColumns = @JoinColumn(name = "membership_id"),
            inverseJoinColumns = @JoinColumn(name = "role_id"))
    public Set<Role> roles = new HashSet<>();

    @ManyToMany(fetch = FetchType.EAGER)
    @JoinTable(name = "membership_store", joinColumns = @JoinColumn(name = "membership_id"),
            inverseJoinColumns = @JoinColumn(name = "store_id"))
    public Set<Store> stores = new HashSet<>();

    public boolean hasRole(String code) {
        return roles.stream().anyMatch(role -> role.code.equals(code));
    }

    public String[] roleCodes() {
        return roles.stream().map(role -> role.code).sorted().toArray(String[]::new);
    }

    public static Optional<Membership> findByUser(UUID userId) {
        return find("userId", userId).singleResultOptional();
    }

    // Active members with the owner role, which must never drop to zero (04 §2.2)
    public static long activeOwners() {
        return getEntityManager().createQuery("""
                select count(distinct m) from Membership m join m.roles r
                where r.code = ?1 and m.status = ?2""", Long.class)
                .setParameter(1, Role.OWNER)
                .setParameter(2, ACTIVE)
                .getSingleResult();
    }
}
