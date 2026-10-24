package net.decisao.user;

import java.util.Arrays;
import java.util.Collection;
import java.util.HashSet;
import java.util.List;
import java.util.Objects;
import java.util.Set;
import java.util.UUID;

import io.quarkus.narayana.jta.QuarkusTransaction;
import jakarta.enterprise.context.ApplicationScoped;
import jakarta.inject.Inject;
import jakarta.persistence.EntityManager;
import net.decisao.auth.RefreshToken;
import net.decisao.auth.UserCompany;
import net.decisao.custom.CustomAccess;
import net.decisao.custom.CustomHistory;
import net.decisao.custom.CustomProblem;
import net.decisao.store.Store;

/**
 * Writes memberships of the current company schema and keeps the global UserCompany index
 * and the access cache in step. The last active owner can never be removed, suspended or
 * lose the owner role (04 §2.2).
 */
@ApplicationScoped
public class MembershipService {

    @Inject
    EntityManager em;

    @Inject
    CustomAccess access;

    // In the company schema's transaction
    public Membership create(UUID userId, Set<Role> roles, Set<Store> stores, boolean isOwner) {
        Membership membership = new Membership();
        membership.userId = userId;
        membership.isOwner = isOwner;
        membership.roles = new HashSet<>(roles);
        membership.stores = new HashSet<>(stores);
        membership.persist();
        membership.flush();
        return membership;
    }

    // In the company schema's transaction, for a create that the public part failed
    public void discard(UUID membershipId) {
        Membership membership = Membership.findById(membershipId);
        if (membership != null) {
            membership.delete();
        }
    }

    public void index(Membership membership, String companyId) {
        UserCompany entry = UserCompany.findById(membership.id);
        if (entry == null) {
            entry = new UserCompany();
            entry.membershipId = membership.id;
            entry.userId = membership.userId;
            entry.companyId = companyId;
        }
        entry.status = membership.status;
        entry.roles = membership.roleCodes();
        entry.persist();
    }

    public Membership update(String companyId, UUID id, Set<UUID> roleIds, Set<UUID> storeIds, String status,
            String jobTitle, java.math.BigDecimal commissionPercent, UUID defaultStoreId, boolean callerIsOwner) {
        Membership updated = QuarkusTransaction.requiringNew().call(() -> {
            Membership membership = Membership.findById(id);
            if (membership == null) {
                throw CustomProblem.notFound();
            }
            Set<Role> roles = roles(roleIds);
            boolean ownerBefore = membership.hasRole(Role.OWNER);
            boolean ownerAfter = roles.stream().anyMatch(role -> Role.OWNER.equals(role.code));
            if (ownerBefore != ownerAfter && !callerIsOwner) {
                throw CustomProblem.forbidden("forbidden", "Só um proprietário pode dar ou tirar o perfil owner.");
            }
            Set<Store> stores = stores(storeIds);
            if (defaultStoreId != null && Store.findById(defaultStoreId) == null) {
                throw invalidReference("defaultStoreId");
            }
            String newStatus = status == null ? membership.status : status;
            if (isActiveOwner(membership) && !(ownerAfter && Membership.ACTIVE.equals(newStatus))) {
                requireOtherOwner();
            }
            membership.roles = roles;
            membership.stores = stores;
            membership.status = newStatus;
            membership.jobTitle = jobTitle;
            membership.commissionPercent = commissionPercent == null ? java.math.BigDecimal.ZERO : commissionPercent;
            membership.defaultStoreId = defaultStoreId;
            membership.flush();
            index(membership, companyId);
            if (!Membership.ACTIVE.equals(membership.status)) {
                RefreshToken.revokeUserInCompany(membership.userId, companyId);
            }
            return membership;
        });
        access.invalidate();
        return updated;
    }

    // The membership goes to the trash; the global user stays
    public void remove(String companyId, UUID id) {
        QuarkusTransaction.requiringNew().run(() -> {
            Membership membership = Membership.findById(id);
            if (membership == null) {
                throw CustomProblem.notFound();
            }
            if (isActiveOwner(membership)) {
                requireOtherOwner();
            }
            membership.delete();
            UserCompany.deleteById(id);
            RefreshToken.revokeUserInCompany(membership.userId, companyId);
        });
        access.invalidate();
    }

    public Membership restore(String companyId, UUID id) {
        Membership restored = QuarkusTransaction.requiringNew().call(() -> {
            if (Membership.findById(id) != null) {
                throw CustomProblem.conflict("conflict", "O registro já existe.");
            }
            Membership membership = new CustomHistory<>(em, Membership.class).deletedSnapshot(id)
                    .orElseThrow(CustomProblem::notFound);
            if (Membership.findByUser(membership.userId).isPresent()) {
                throw CustomProblem.conflict("restore_conflict", "O usuário já faz parte da empresa.");
            }
            em.persist(membership);
            em.flush();
            index(membership, companyId);
            return membership;
        });
        access.invalidate();
        return restored;
    }

    // Every id must exist in this company, or 422 invalid_reference
    public static Set<Role> roles(Collection<UUID> ids) {
        Set<Role> roles = new HashSet<>();
        for (UUID roleId : ids == null ? List.<UUID>of() : ids) {
            Role role = Role.findById(roleId);
            if (role == null) {
                throw invalidReference("roleIds");
            }
            roles.add(role);
        }
        return roles;
    }

    public static Set<Store> stores(Collection<UUID> ids) {
        Set<Store> stores = new HashSet<>();
        for (UUID storeId : ids == null ? List.<UUID>of() : ids) {
            Store store = Store.findById(storeId);
            if (store == null) {
                throw invalidReference("storeIds");
            }
            stores.add(store);
        }
        return stores;
    }

    // Invitation arrays to entities, skipping what was deleted since the invitation
    public static Set<Role> existingRoles(UUID[] ids) {
        Set<Role> roles = new HashSet<>();
        Arrays.stream(ids).map(id -> Role.<Role>findById(id)).filter(Objects::nonNull).forEach(roles::add);
        return roles;
    }

    public static Set<Store> existingStores(UUID[] ids) {
        Set<Store> stores = new HashSet<>();
        Arrays.stream(ids).map(id -> Store.<Store>findById(id)).filter(Objects::nonNull).forEach(stores::add);
        return stores;
    }

    private static boolean isActiveOwner(Membership membership) {
        return membership.hasRole(Role.OWNER) && Membership.ACTIVE.equals(membership.status);
    }

    // Checked before any change, so a refused one leaves nothing to roll back
    private static void requireOtherOwner() {
        if (Membership.activeOwners() <= 1) {
            throw CustomProblem.conflict("last_owner", "A empresa precisa de ao menos um proprietário ativo.");
        }
    }

    private static CustomProblem invalidReference(String field) {
        return new CustomProblem(422, "invalid_reference",
                "Referência inválida", "Um ou mais registros informados não existem.",
                java.util.Map.of(field, List.of("Registro não encontrado.")));
    }
}
