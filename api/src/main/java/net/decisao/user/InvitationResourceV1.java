package net.decisao.user;

import java.time.Duration;
import java.time.Instant;
import java.util.Arrays;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;

import org.eclipse.microprofile.config.inject.ConfigProperty;
import org.eclipse.microprofile.jwt.JsonWebToken;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import io.quarkus.narayana.jta.QuarkusTransaction;
import io.quarkus.runtime.annotations.RegisterForReflection;
import io.quarkus.security.Authenticated;
import io.quarkus.security.identity.SecurityIdentity;
import io.smallrye.common.annotation.RunOnVirtualThread;
import jakarta.inject.Inject;
import jakarta.validation.Valid;
import jakarta.validation.constraints.Email;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.NotEmpty;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Size;
import jakarta.ws.rs.Consumes;
import jakarta.ws.rs.DELETE;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.POST;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import jakarta.ws.rs.Produces;
import jakarta.ws.rs.core.MediaType;
import jakarta.ws.rs.core.Response;
import net.decisao.auth.Company;
import net.decisao.auth.Invitation;
import net.decisao.auth.OpaqueTokens;
import net.decisao.auth.User;
import net.decisao.auth.UserCompany;
import net.decisao.custom.CustomAccess;
import net.decisao.custom.CustomPermissions;
import net.decisao.custom.CustomProblem;
import net.decisao.mail.EmailOutbox;

/**
 * Invitations of the company (02 §5.4, 04 §4). The e-mail carries the link
 * ${WEB_URL}/auth/accept-invite?token=..., accepted at /v1/auth/invitations/{token}/accept.
 * Only an owner can invite someone as owner.
 */
@Path("/v1/users/invitations")
@Tag(name = "Invitations (v1)", description = "Invitations to join the company")
@Authenticated
@RunOnVirtualThread
@Consumes(MediaType.APPLICATION_JSON)
@Produces(MediaType.APPLICATION_JSON)
public class InvitationResourceV1 {

    @ConfigProperty(name = "auth.invite-ttl-hours")
    long inviteTtlHours;

    @ConfigProperty(name = "auth.web-url")
    String webUrl;

    @Inject
    SecurityIdentity identity;

    @Inject
    JsonWebToken jwt;

    @Inject
    OpaqueTokens tokens;

    @Inject
    CustomAccess access;

    @RegisterForReflection
    public record InvitationView(UUID id, String email, String name, List<UUID> roleIds, List<UUID> storeIds,
            String status, Instant expiresAt, Instant createdAt, Instant acceptedAt) {

        static InvitationView of(Invitation invitation) {
            return new InvitationView(invitation.id, invitation.email, invitation.name,
                    Arrays.asList(invitation.roleIds), Arrays.asList(invitation.storeIds),
                    invitation.currentStatus(Instant.now()), invitation.expiresAt, invitation.createdAt,
                    invitation.acceptedAt);
        }
    }

    public record InvitationRequest(@NotBlank @Email @Size(max = 255) String email, @Size(max = 255) String name,
            @NotEmpty Set<UUID> roleIds, Set<UUID> storeIds) {
    }

    @GET
    public List<InvitationView> list() {
        CustomPermissions.require(identity, "users.read");
        return Invitation.<Invitation>list("companyId = ?1 order by createdAt desc", companyId())
                .stream().map(InvitationView::of).toList();
    }

    @POST
    public Response invite(@NotNull @Valid InvitationRequest request) {
        CustomPermissions.require(identity, "users.invite");
        String email = User.normalizeEmail(request.email());
        Invitation created = QuarkusTransaction.requiringNew().call(() -> {
            Set<Role> roles = MembershipService.roles(request.roleIds());
            if (roles.stream().anyMatch(role -> Role.OWNER.equals(role.code)) && !callerIsOwner()) {
                throw CustomProblem.forbidden("forbidden", "Só um proprietário pode convidar outro proprietário.");
            }
            MembershipService.stores(request.storeIds());
            User.findByEmailOptional(email).flatMap(user -> UserCompany.find(user.id, companyId())).ifPresent(member -> {
                throw CustomProblem.conflict("duplicate", "Este e-mail já faz parte da empresa.");
            });
            if (Invitation.count("companyId = ?1 and email = ?2 and status = ?3 and expiresAt > ?4", companyId(), email,
                    Invitation.PENDING, Instant.now()) > 0) {
                throw CustomProblem.conflict("duplicate", "Já existe um convite pendente para este e-mail.");
            }
            // A pending one that expired gives way to the new one (unique pending per e-mail)
            Invitation.update("status = ?1 where companyId = ?2 and email = ?3 and status = ?4", Invitation.EXPIRED,
                    companyId(), email, Invitation.PENDING);

            Invitation invitation = new Invitation();
            invitation.companyId = companyId();
            invitation.email = email;
            invitation.name = request.name();
            invitation.roleIds = request.roleIds().toArray(UUID[]::new);
            invitation.storeIds = request.storeIds() == null ? new UUID[0] : request.storeIds().toArray(UUID[]::new);
            invitation.createdBy = UUID.fromString(jwt.getSubject());
            send(invitation);
            invitation.persist();
            return invitation;
        });
        return Response.status(Response.Status.CREATED).entity(InvitationView.of(created)).build();
    }

    // A new token and expiry; the old link stops working
    @POST
    @Path("/{id}/resend")
    public InvitationView resend(@PathParam("id") UUID id) {
        CustomPermissions.require(identity, "users.invite");
        return InvitationView.of(QuarkusTransaction.requiringNew().call(() -> {
            Invitation invitation = Invitation.findInCompany(id, companyId()).orElseThrow(CustomProblem::notFound);
            String status = invitation.currentStatus(Instant.now());
            if (!Invitation.PENDING.equals(status) && !Invitation.EXPIRED.equals(status)) {
                throw CustomProblem.conflict("conflict", "Este convite já foi " + (Invitation.ACCEPTED.equals(status)
                        ? "aceito." : "revogado."));
            }
            invitation.status = Invitation.PENDING;
            send(invitation);
            return invitation;
        }));
    }

    @DELETE
    @Path("/{id}")
    public Response revoke(@PathParam("id") UUID id) {
        CustomPermissions.require(identity, "users.invite");
        QuarkusTransaction.requiringNew().run(() -> {
            Invitation invitation = Invitation.findInCompany(id, companyId()).orElseThrow(CustomProblem::notFound);
            if (Invitation.ACCEPTED.equals(invitation.status)) {
                throw CustomProblem.conflict("conflict", "Este convite já foi aceito.");
            }
            invitation.status = Invitation.REVOKED;
        });
        return Response.noContent().build();
    }

    private void send(Invitation invitation) {
        String token = tokens.generate();
        invitation.tokenHash = OpaqueTokens.hash(token);
        invitation.expiresAt = Instant.now().plus(Duration.ofHours(inviteTtlHours));
        Company company = Company.findById(companyId());
        EmailOutbox.enqueue(companyId(), invitation.email, "invite", Map.of(
                "name", invitation.name == null ? "" : invitation.name,
                "company", company.tradeName,
                "link", webUrl + "/auth/accept-invite?token=" + token,
                "hours", String.valueOf(inviteTtlHours)));
    }

    private boolean callerIsOwner() {
        return access.load(companyId(), UUID.fromString(jwt.getClaim("mid"))).owner();
    }

    private String companyId() {
        return jwt.getClaim("tid");
    }
}
