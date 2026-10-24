package net.decisao.auth;

import io.smallrye.common.annotation.RunOnVirtualThread;
import org.eclipse.microprofile.jwt.JsonWebToken;
import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;
import org.jboss.resteasy.reactive.RestForm;
import org.jboss.resteasy.reactive.multipart.FileUpload;

import io.quarkus.security.Authenticated;
import io.quarkus.security.identity.SecurityIdentity;
import jakarta.annotation.security.PermitAll;
import jakarta.inject.Inject;
import jakarta.validation.Valid;
import jakarta.validation.constraints.Email;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Size;
import jakarta.ws.rs.Consumes;
import jakarta.ws.rs.DELETE;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.POST;
import jakarta.ws.rs.PUT;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import jakarta.ws.rs.Produces;
import jakarta.ws.rs.core.MediaType;
import jakarta.ws.rs.core.Response;

import java.util.List;
import java.util.UUID;

import net.decisao.auth.AuthViews.AuthResponse;
import net.decisao.auth.AuthViews.InvitationPreview;
import net.decisao.auth.AuthViews.MeResponse;
import net.decisao.auth.AuthViews.SessionView;
import net.decisao.custom.CustomProblem;

/**
 * Authentication and account (04 §3). Access tokens are JWTs of 15 min with the company
 * (tid), the membership (mid) and the session (sid); refresh tokens are opaque and rotate.
 * Failures answer application/problem+json with a code (invalid_credentials,
 * account_locked, token_invalid, token_expired, membership_inactive, ...).
 */
@Path("/v1/auth")
@Tag(name = "Auth (v1)", description = "Authentication endpoints")
@Consumes(MediaType.APPLICATION_JSON)
@Produces(MediaType.APPLICATION_JSON)
@RunOnVirtualThread
public class AuthResourceV1 {

    @Inject
    AuthService auth;

    @Inject
    JsonWebToken jwt;

    @Inject
    SecurityIdentity identity;

    record SignUpUser(@NotBlank @Size(max = 255) String name, @NotBlank @Email @Size(max = 255) String email,
            @NotNull String password, @Size(max = 30) String phone, Boolean acceptTerms) {

        @Override
        public String toString() {
            return "SignUpUser{email='" + email + "', password='*********'}";
        }
    }

    record SignUpAddress(@Size(max = 8) String zipCode, @Size(max = 255) String street, @Size(max = 255) String number,
            @Size(max = 255) String complement, @Size(max = 255) String district, @Size(max = 255) String city,
            @Size(max = 7) String cityIbgeCode, @Size(max = 2) String state) {
    }

    record SignUpCompany(@NotBlank String cnpj, @NotBlank @Size(max = 255) String legalName,
            @NotBlank @Size(max = 255) String tradeName, String taxRegime, @Size(max = 255) String stateRegistration,
            @Email @Size(max = 255) String email, @Size(max = 30) String phone, @Valid SignUpAddress address) {
    }

    record SignUpRequest(@NotNull @Valid SignUpUser user, @NotNull @Valid SignUpCompany company) {
    }

    record SignInRequest(@NotBlank String email, @NotBlank String password, String tenantId) {

        @Override
        public String toString() {
            return "SignInRequest{" +
                    "email='" + email + '\'' +
                    ", password='*********'" +
                    '}';
        }
    }

    record RefreshRequest(@NotBlank String refreshToken) {
    }

    record SignOutRequest(String refreshToken, Boolean allDevices) {
    }

    record RecoverPasswordRequest(@NotBlank @Email String email) {
    }

    record ResetPasswordRequest(@NotBlank String token, @NotNull String newPassword) {
    }

    record ChangePasswordRequest(@NotNull String currentPassword, @NotNull String newPassword) {
    }

    record UpdateMeRequest(@NotBlank @Size(max = 255) String name, @Size(max = 30) String phone,
            @Size(max = 10) String locale) {
    }

    record SwitchTenantRequest(@NotBlank String tenantId) {
    }

    record AcceptInvitationRequest(String name, String password) {
    }

    @POST
    @Operation(summary = "SignUp", description = "Create a company, its owner and a session")
    @PermitAll
    @Path("/signup")
    public Response signup(@NotNull @Valid final SignUpRequest request) {
        SignUpUser user = request.user();
        SignUpCompany company = request.company();
        SignUpAddress address = company.address() == null
                ? new SignUpAddress(null, null, null, null, null, null, null, null)
                : company.address();
        AuthResponse response = auth.signup(new AuthService.SignupData(user.name(), user.email(), user.password(),
                user.phone(), user.acceptTerms(), company.cnpj(), company.legalName(), company.tradeName(),
                company.taxRegime(), company.stateRegistration(), company.email(), company.phone(),
                address.zipCode(), address.street(), address.number(), address.complement(), address.district(),
                address.city(), address.cityIbgeCode(), address.state()));
        return Response.status(Response.Status.CREATED).entity(response).build();
    }

    @POST
    @Operation(summary = "Signin", description = "Login user and give the tokens")
    @PermitAll
    @Path("/signin")
    public AuthResponse signin(@NotNull @Valid final SignInRequest request) {
        return auth.signin(request.email(), request.password(), request.tenantId());
    }

    @POST
    @Operation(summary = "Refresh", description = "Rotate the refresh token and give new tokens")
    @PermitAll
    @Path("/refresh")
    public AuthResponse refresh(@NotNull @Valid final RefreshRequest request) {
        return auth.refresh(request.refreshToken());
    }

    @POST
    @Operation(summary = "Signout", description = "End this session, or every session with allDevices")
    @Authenticated
    @Path("/signout")
    public Response signout(@Valid final SignOutRequest request) {
        auth.signout(userId(), sessionId(), request == null ? null : request.refreshToken(),
                request != null && Boolean.TRUE.equals(request.allDevices()));
        return Response.noContent().build();
    }

    @POST
    @Operation(summary = "Recover password", description = "E-mail a password reset link, if the account exists")
    @PermitAll
    @Path("/recover-password")
    public Response recoverPassword(@NotNull @Valid final RecoverPasswordRequest request) {
        auth.recoverPassword(request.email());
        return Response.accepted().build();
    }

    @POST
    @Operation(summary = "Reset password", description = "Set a new password from the e-mailed link")
    @PermitAll
    @Path("/reset-password")
    public Response resetPassword(@NotNull @Valid final ResetPasswordRequest request) {
        auth.resetPassword(request.token(), request.newPassword());
        return Response.noContent().build();
    }

    @POST
    @Operation(summary = "Change password", description = "Change the password and end the other sessions")
    @Authenticated
    @Path("/change-password")
    public Response changePassword(@NotNull @Valid final ChangePasswordRequest request) {
        auth.changePassword(userId(), sessionId(), request.currentPassword(), request.newPassword());
        return Response.noContent().build();
    }

    @GET
    @Operation(summary = "Me", description = "The user, the current company, roles, permissions and companies")
    @Authenticated
    @Path("/me")
    public MeResponse me() {
        return auth.me(userId(), jwt.getClaim("tid"), UUID.fromString(jwt.getClaim("mid")));
    }

    @PUT
    @Operation(summary = "Update me", description = "Change the user's name, phone and locale")
    @Authenticated
    @Path("/me")
    public MeResponse updateMe(@NotNull @Valid final UpdateMeRequest request) {
        auth.updateMe(userId(), request.name(), request.phone(), request.locale());
        return me();
    }

    @PUT
    @Operation(summary = "Update avatar", description = "Set the user's avatar from an image in the file field")
    @Authenticated
    @Path("/me/avatar")
    @Consumes(MediaType.MULTIPART_FORM_DATA)
    public MeResponse updateAvatar(@RestForm("file") FileUpload file) {
        auth.updateAvatar(userId(), requireFile(file));
        return me();
    }

    @DELETE
    @Operation(summary = "Remove avatar", description = "Remove the user's avatar")
    @Authenticated
    @Path("/me/avatar")
    public Response removeAvatar() {
        auth.updateAvatar(userId(), null);
        return Response.noContent().build();
    }

    @POST
    @Operation(summary = "Switch tenant", description = "New tokens for another company of the user")
    @Authenticated
    @Path("/switch-tenant")
    public AuthResponse switchTenant(@NotNull @Valid final SwitchTenantRequest request) {
        return auth.switchTenant(userId(), sessionId(), request.tenantId());
    }

    @GET
    @Operation(summary = "Sessions", description = "The user's active sessions (refresh token families)")
    @Authenticated
    @Path("/sessions")
    public List<SessionView> sessions() {
        return auth.sessions(userId(), sessionId());
    }

    @DELETE
    @Operation(summary = "End session", description = "Revoke one of the user's sessions")
    @Authenticated
    @Path("/sessions/{familyId}")
    public Response endSession(@PathParam("familyId") UUID familyId) {
        auth.endSession(userId(), familyId);
        return Response.noContent().build();
    }

    @GET
    @Operation(summary = "Invitation", description = "What an invitation link is for")
    @PermitAll
    @Path("/invitations/{token}")
    public InvitationPreview invitation(@PathParam("token") String token) {
        return auth.invitation(token);
    }

    @POST
    @Operation(summary = "Accept invitation", description = "Join the company, creating the account if needed")
    @PermitAll
    @Path("/invitations/{token}/accept")
    public AuthResponse acceptInvitation(@PathParam("token") String token, final AcceptInvitationRequest request) {
        UUID signedIn = identity.isAnonymous() ? null : userId();
        return auth.acceptInvitation(token, request == null ? null : request.name(),
                request == null ? null : request.password(), signedIn);
    }

    public static FileUpload requireFile(FileUpload file) {
        if (file == null) {
            throw CustomProblem.validation("file", "Envie a imagem no campo file.");
        }
        return file;
    }

    private UUID userId() {
        return UUID.fromString(jwt.getSubject());
    }

    private UUID sessionId() {
        String sid = jwt.getClaim("sid");
        return sid == null ? null : UUID.fromString(sid);
    }
}
