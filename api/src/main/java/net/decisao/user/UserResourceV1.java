package net.decisao.user;

import java.math.BigDecimal;
import java.time.Instant;
import java.util.Comparator;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import java.util.function.Function;
import java.util.stream.Collectors;

import org.eclipse.microprofile.jwt.JsonWebToken;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import io.quarkus.panache.common.Page;
import io.quarkus.panache.common.Sort;
import io.quarkus.runtime.annotations.RegisterForReflection;
import io.quarkus.security.Authenticated;
import io.quarkus.security.identity.SecurityIdentity;
import io.smallrye.common.annotation.RunOnVirtualThread;
import jakarta.inject.Inject;
import jakarta.persistence.EntityManager;
import jakarta.validation.Valid;
import jakarta.validation.constraints.DecimalMax;
import jakarta.validation.constraints.DecimalMin;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Pattern;
import jakarta.validation.constraints.Size;
import jakarta.ws.rs.Consumes;
import jakarta.ws.rs.DELETE;
import jakarta.ws.rs.DefaultValue;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.POST;
import jakarta.ws.rs.PUT;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import jakarta.ws.rs.Produces;
import jakarta.ws.rs.QueryParam;
import jakarta.ws.rs.core.Context;
import jakarta.ws.rs.core.MediaType;
import jakarta.ws.rs.core.Response;
import jakarta.ws.rs.core.UriInfo;
import net.decisao.auth.User;
import net.decisao.custom.CustomAccess;
import net.decisao.custom.CustomHistory;
import net.decisao.custom.CustomPages;
import net.decisao.custom.CustomPermissions;
import net.decisao.custom.CustomProblem;

/**
 * The members of the company (04 §4): {id} is the membership id. Members join by
 * invitation (/v1/users/invitations), so there is no POST. A delete removes the membership
 * (to the trash) and its sessions in this company, never the global user.
 */
@Path("/v1/users")
@Tag(name = "Users (v1)", description = "Members of the company")
@Authenticated
@RunOnVirtualThread
@Consumes(MediaType.APPLICATION_JSON)
@Produces(MediaType.APPLICATION_JSON)
public class UserResourceV1 {

    @Inject
    SecurityIdentity identity;

    @Inject
    JsonWebToken jwt;

    @Inject
    EntityManager em;

    @Inject
    MembershipService memberships;

    @Inject
    CustomAccess access;

    @Context
    UriInfo uriInfo;

    @RegisterForReflection
    public record UserSummary(UUID id, String name, String email) {
    }

    @RegisterForReflection
    public record RoleSummary(UUID id, String code, String name) {
    }

    @RegisterForReflection
    public record MemberView(UUID id, UserSummary user, List<RoleSummary> roles, List<UUID> storeIds, String status,
            boolean isOwner, String jobTitle, BigDecimal commissionPercent, UUID defaultStoreId, Instant joinedAt) {
    }

    public record MemberUpdate(@NotNull Set<UUID> roleIds, Set<UUID> storeIds,
            @Pattern(regexp = "active|suspended") String status, @Size(max = 255) String jobTitle,
            @DecimalMin("0") @DecimalMax("100") BigDecimal commissionPercent, UUID defaultStoreId) {
    }

    @GET
    public Response list(@QueryParam("page") @DefaultValue("0") int page,
            @QueryParam("size") @DefaultValue("20") int size) {
        CustomPermissions.require(identity, "users.read");
        CustomPages.check(page, size);
        List<Membership> members = Membership.findAll(Sort.by("joinedAt")).page(Page.of(page, size)).list();
        return CustomPages.response(uriInfo, views(members), page, size, Membership.count());
    }

    @GET
    @Path("/{id}")
    public MemberView get(@PathParam("id") UUID id) {
        CustomPermissions.require(identity, "users.read");
        Membership membership = Membership.findById(id);
        if (membership == null) {
            throw CustomProblem.notFound();
        }
        return views(List.of(membership)).getFirst();
    }

    @PUT
    @Path("/{id}")
    public MemberView update(@PathParam("id") UUID id, @NotNull @Valid MemberUpdate update) {
        CustomPermissions.require(identity, "users.update");
        Membership membership = memberships.update(companyId(), id, update.roleIds(), update.storeIds(),
                update.status(), update.jobTitle(), update.commissionPercent(), update.defaultStoreId(), callerIsOwner());
        return views(List.of(membership)).getFirst();
    }

    @DELETE
    @Path("/{id}")
    public Response delete(@PathParam("id") UUID id) {
        CustomPermissions.require(identity, "users.delete");
        memberships.remove(companyId(), id);
        return Response.noContent().build();
    }

    @GET
    @Path("/trash")
    public Response trash(@QueryParam("page") @DefaultValue("0") int page,
            @QueryParam("size") @DefaultValue("20") int size) {
        CustomPermissions.require(identity, "users.delete");
        CustomPages.check(page, size);
        CustomHistory.Page<CustomHistory.Revision<Membership>> trash = history().trash(page, size);
        return CustomPages.response(uriInfo, trash.items(), page, size, trash.total());
    }

    @POST
    @Path("/{id}/restore")
    public MemberView restore(@PathParam("id") UUID id) {
        CustomPermissions.require(identity, "users.delete");
        return views(List.of(memberships.restore(companyId(), id))).getFirst();
    }

    @GET
    @Path("/{id}/revisions")
    public List<CustomHistory.Revision<Membership>> revisions(@PathParam("id") UUID id) {
        CustomPermissions.require(identity, "users.audit");
        List<CustomHistory.Revision<Membership>> revisions = history().revisions(id);
        if (revisions.isEmpty()) {
            throw CustomProblem.notFound();
        }
        return revisions;
    }

    private List<MemberView> views(List<Membership> list) {
        Map<UUID, User> users = list.isEmpty() ? Map.of()
                : User.<User>list("id in ?1", list.stream().map(membership -> membership.userId).toList())
                        .stream().collect(Collectors.toMap(user -> user.id, Function.identity()));
        return list.stream().map(membership -> {
            User user = users.get(membership.userId);
            return new MemberView(membership.id,
                    user == null ? null : new UserSummary(user.id, user.name, user.email),
                    membership.roles.stream().sorted(Comparator.comparing(role -> role.code))
                            .map(role -> new RoleSummary(role.id, role.code, role.name)).toList(),
                    membership.stores.stream().map(store -> store.id).sorted().toList(),
                    membership.status, membership.isOwner, membership.jobTitle, membership.commissionPercent,
                    membership.defaultStoreId, membership.joinedAt);
        }).toList();
    }

    private boolean callerIsOwner() {
        return access.load(companyId(), UUID.fromString(jwt.getClaim("mid"))).owner();
    }

    private String companyId() {
        return jwt.getClaim("tid");
    }

    private CustomHistory<Membership> history() {
        return new CustomHistory<>(em, Membership.class);
    }
}
