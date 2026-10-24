package net.decisao.auth;

import java.time.Duration;
import java.time.Instant;
import java.util.Arrays;
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;

import org.eclipse.microprofile.config.inject.ConfigProperty;
import org.eclipse.microprofile.jwt.Claims;
import org.jboss.resteasy.reactive.multipart.FileUpload;

import com.github.f4b6a3.uuid.UuidCreator;

import io.quarkus.narayana.jta.QuarkusTransaction;
import io.quarkus.vertx.http.runtime.CurrentVertxRequest;
import io.smallrye.jwt.build.Jwt;
import io.vertx.ext.web.RoutingContext;
import jakarta.enterprise.context.ApplicationScoped;
import jakarta.inject.Inject;
import jakarta.persistence.LockModeType;
import net.decisao.auth.AuthViews.AuthResponse;
import net.decisao.auth.AuthViews.CompanyAccess;
import net.decisao.auth.AuthViews.CompanyView;
import net.decisao.auth.AuthViews.InvitationPreview;
import net.decisao.auth.AuthViews.MeResponse;
import net.decisao.auth.AuthViews.SessionView;
import net.decisao.auth.AuthViews.UserView;
import net.decisao.custom.CustomAccess;
import net.decisao.custom.CustomProblem;
import net.decisao.custom.CustomTenantContext;
import net.decisao.custom.CustomTenantSchemas;
import net.decisao.mail.EmailOutbox;
import net.decisao.storage.Images;
import net.decisao.user.Membership;
import net.decisao.user.MembershipService;
import net.decisao.user.Role;

/**
 * The flows of /v1/auth (02 §5.4, 04 §3). Requests to /v1/auth resolve to public, so the
 * global tables are written in the request's session, and the company schema only through
 * CustomTenantContext (the owner membership at signup, the new member when accepting).
 *
 * Writes that must survive a failure answered right after them (a lockout, the revocation
 * of a reused refresh family) commit in their own transaction before the problem is thrown.
 */
@ApplicationScoped
public class AuthService {

    private static final int MAX_FAILED_LOGINS = 5;
    private static final Duration LOCK = Duration.ofMinutes(15);
    // Version of the terms of use and privacy policy accepted at signup (01 §7)
    static final String TERMS_VERSION = "1";

    private static final Set<String> TAX_REGIMES = Set.of("mei", "simples_nacional", "simples_excesso",
            "lucro_presumido", "lucro_real");

    @ConfigProperty(name = "mp.jwt.verify.issuer")
    String issuer;

    @ConfigProperty(name = "auth.audience")
    String audience;

    @ConfigProperty(name = "auth.access-token-ttl-seconds")
    long accessTokenTtlSeconds;

    @ConfigProperty(name = "auth.refresh-token-ttl-days")
    long refreshTokenTtlDays;

    @ConfigProperty(name = "auth.password-reset-ttl-minutes")
    long passwordResetTtlMinutes;

    @ConfigProperty(name = "auth.web-url")
    String webUrl;

    @Inject
    PasswordHasher passwords;

    @Inject
    OpaqueTokens tokens;

    @Inject
    CustomAccess access;

    @Inject
    CustomTenantContext tenants;

    @Inject
    CustomTenantSchemas schemas;

    @Inject
    MembershipService memberships;

    @Inject
    CurrentVertxRequest request;

    @Inject
    Images images;

    public record SignupData(String name, String email, String password, String phone, Boolean acceptTerms,
            String cnpj, String legalName, String tradeName, String taxRegime, String stateRegistration,
            String companyEmail, String companyPhone, String zipCode, String street, String number,
            String complement, String district, String city, String cityIbgeCode, String state) {
    }

    // Tokens and the refresh token row, so a rotation can point at its successor
    private record Issued(AuthResponse response, UUID refreshTokenId) {
    }

    // ---- signup and signin

    public AuthResponse signup(SignupData data) {
        String cnpj = Cnpj.normalize(data.cnpj());
        String email = User.normalizeEmail(data.email());
        Map<String, List<String>> errors = new LinkedHashMap<>();
        if (!Cnpj.isValid(cnpj)) {
            errors.put("company.cnpj", List.of("CNPJ inválido."));
        }
        if (!Boolean.TRUE.equals(data.acceptTerms())) {
            errors.put("user.acceptTerms", List.of("É preciso aceitar os termos de uso."));
        }
        List<String> passwordErrors = passwords.policyErrors(data.password(), email);
        if (!passwordErrors.isEmpty()) {
            errors.put("user.password", passwordErrors);
        }
        String taxRegime = data.taxRegime() == null ? "simples_nacional" : data.taxRegime();
        if (!TAX_REGIMES.contains(taxRegime)) {
            errors.put("company.taxRegime", List.of("Regime tributário inválido."));
        }
        if (!errors.isEmpty()) {
            throw CustomProblem.validation(errors);
        }
        if (Company.findByIdOptional(cnpj).isPresent()) {
            throw CustomProblem.conflict("company_already_registered", "Empresa já cadastrada.");
        }
        if (User.findByEmailOptional(email).isPresent()) {
            throw CustomProblem.conflict("email_already_registered", "E-mail já cadastrado.");
        }

        // Schema first: if Flyway fails nothing is saved and the signup can be retried.
        // Outside any transaction, since Flyway commits on its own connections.
        schemas.migrate(cnpj);
        UUID userId = UuidCreator.getTimeOrderedEpoch();
        Membership owner = tenants.inCompany(cnpj,
                () -> memberships.create(userId, Set.of(Role.findByCode(Role.OWNER)), Set.of(), true));
        try {
            QuarkusTransaction.requiringNew().run(() -> {
                Company company = new Company();
                company.id = cnpj;
                company.legalName = data.legalName();
                company.tradeName = data.tradeName();
                company.taxRegime = taxRegime;
                company.stateRegistration = data.stateRegistration();
                company.email = User.normalizeEmail(data.companyEmail());
                company.phone = data.companyPhone();
                company.zipCode = data.zipCode();
                company.street = data.street();
                company.number = data.number();
                company.complement = data.complement();
                company.district = data.district();
                company.city = data.city();
                company.cityIbgeCode = data.cityIbgeCode();
                company.state = data.state();
                company.termsVersion = TERMS_VERSION;
                company.persist();

                User user = new User();
                user.id = userId;
                user.name = data.name();
                user.email = email;
                user.phone = data.phone();
                user.passwordHash = passwords.hash(data.password());
                user.termsAcceptedAt = Instant.now();
                user.persist();

                memberships.index(owner, cnpj);
                EmailOutbox.enqueue(cnpj, email, "welcome",
                        Map.of("name", user.name, "company", company.tradeName, "link", webUrl));
                // A duplicate company or e-mail (a concurrent signup) fails here: 409
                user.flush();
            });
        } catch (RuntimeException e) {
            tenants.inCompany(cnpj, () -> memberships.discard(owner.id));
            throw e;
        }
        // After the commit: CustomAccess reads the company with its own connection
        return QuarkusTransaction.requiringNew().call(() -> issue(User.findById(userId), cnpj, null).response());
    }

    public AuthResponse signin(String email, String password, String tenantId) {
        Instant now = Instant.now();
        User found = User.findByEmailOptional(email).orElse(null);
        if (found == null) {
            passwords.matchDummy(password);
            throw invalidCredentials();
        }
        if (found.isLocked(now)) {
            throw CustomProblem.unauthorized("account_locked",
                    "Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos.");
        }
        if (!passwords.matches(password, found.passwordHash)) {
            QuarkusTransaction.requiringNew().run(() -> registerFailedLogin(found.id, now));
            throw invalidCredentials();
        }
        return QuarkusTransaction.requiringNew().call(() -> {
            User user = User.findById(found.id);
            if (passwords.needsRehash(user.passwordHash)) {
                user.passwordHash = passwords.hash(password);
            }
            user.failedLoginCount = 0;
            user.lockedUntil = null;
            user.lastLoginAt = now;
            return issue(user, chooseCompany(user, tenantId), null).response();
        });
    }

    // ---- refresh token rotation and sessions

    public AuthResponse refresh(String refreshToken) {
        Instant now = Instant.now();
        CustomProblem[] problem = new CustomProblem[1];
        AuthResponse response = QuarkusTransaction.requiringNew().call(() -> {
            RefreshToken token = RefreshToken.findByHashForUpdate(OpaqueTokens.hash(refreshToken)).orElse(null);
            if (token == null) {
                problem[0] = invalidRefreshToken();
                return null;
            }
            if (token.revokedAt != null) {
                // Reuse of a rotated token: it may have been stolen, so the session ends
                RefreshToken.revokeFamily(token.familyId);
                problem[0] = invalidRefreshToken();
                return null;
            }
            if (!token.expiresAt.isAfter(now)) {
                problem[0] = CustomProblem.unauthorized("token_expired", "Sessão expirada. Entre de novo.");
                return null;
            }
            token.revokedAt = now;
            Issued issued = issue(User.findById(token.userId), token.companyId, token.familyId);
            token.replacedBy = issued.refreshTokenId();
            return issued.response();
        });
        if (problem[0] != null) {
            throw problem[0];
        }
        return response;
    }

    public void signout(UUID userId, UUID currentFamily, String refreshToken, boolean allDevices) {
        QuarkusTransaction.requiringNew().run(() -> {
            if (allDevices) {
                RefreshToken.revokeUser(userId);
                return;
            }
            UUID family = currentFamily;
            if (refreshToken != null) {
                RefreshToken token = RefreshToken.<RefreshToken>find("tokenHash", OpaqueTokens.hash(refreshToken))
                        .firstResult();
                if (token != null && token.userId.equals(userId)) {
                    family = token.familyId;
                }
            }
            if (family != null) {
                RefreshToken.revokeFamily(family);
            }
        });
    }

    public List<SessionView> sessions(UUID userId, UUID currentFamily) {
        Instant now = Instant.now();
        Map<UUID, Instant> startedAt = new HashMap<>();
        RefreshToken.getEntityManager().createQuery(
                "select familyId, min(createdAt) from RefreshToken where userId = ?1 group by familyId", Object[].class)
                .setParameter(1, userId)
                .getResultList()
                .forEach(row -> startedAt.put((UUID) row[0], (Instant) row[1]));
        // The live token of each family is the latest one, the only one not revoked
        List<RefreshToken> live = RefreshToken.list("userId = ?1 and revokedAt is null and expiresAt > ?2 "
                + "order by createdAt desc", userId, now);
        return live.stream().map(token -> {
            Company company = Company.findById(token.companyId);
            return new SessionView(token.familyId, token.companyId, company == null ? null : company.tradeName,
                    startedAt.get(token.familyId), token.createdAt, token.expiresAt, token.userAgent, token.ip,
                    token.familyId.equals(currentFamily));
        }).toList();
    }

    public void endSession(UUID userId, UUID familyId) {
        QuarkusTransaction.requiringNew().run(() -> {
            long live = RefreshToken.count("userId = ?1 and familyId = ?2 and revokedAt is null", userId, familyId);
            if (live == 0) {
                throw CustomProblem.notFound();
            }
            RefreshToken.revokeFamily(familyId);
        });
    }

    public AuthResponse switchTenant(UUID userId, UUID currentFamily, String tenantId) {
        return QuarkusTransaction.requiringNew().call(() -> {
            AuthResponse response = issue(User.findById(userId), tenantId, null).response();
            if (currentFamily != null) {
                RefreshToken.revokeFamily(currentFamily);
            }
            return response;
        });
    }

    // ---- passwords

    public void changePassword(UUID userId, UUID currentFamily, String currentPassword, String newPassword) {
        QuarkusTransaction.requiringNew().run(() -> {
            User user = User.findById(userId, LockModeType.PESSIMISTIC_WRITE);
            if (!passwords.matches(currentPassword, user.passwordHash)) {
                throw CustomProblem.validation("currentPassword", "Senha atual incorreta.");
            }
            setPassword(user, newPassword, "newPassword");
            if (currentFamily != null) {
                RefreshToken.revokeUserExcept(userId, currentFamily);
            } else {
                RefreshToken.revokeUser(userId);
            }
        });
    }

    // Always accepted, so the answer does not tell whether the e-mail has an account
    public void recoverPassword(String email) {
        QuarkusTransaction.requiringNew().run(() -> User.findByEmailOptional(email).ifPresent(user -> {
            String token = tokens.generate();
            PasswordResetToken reset = new PasswordResetToken();
            reset.userId = user.id;
            reset.tokenHash = OpaqueTokens.hash(token);
            reset.expiresAt = Instant.now().plus(Duration.ofMinutes(passwordResetTtlMinutes));
            reset.ip = ip();
            reset.persist();
            EmailOutbox.enqueue(null, user.email, "reset_password", Map.of("name", user.name,
                    "link", webUrl + "/auth/change-password?token=" + token,
                    "minutes", String.valueOf(passwordResetTtlMinutes)));
        }));
    }

    // Ends every session: whoever had the old password is signed out
    public void resetPassword(String token, String newPassword) {
        QuarkusTransaction.requiringNew().run(() -> {
            PasswordResetToken reset = PasswordResetToken.findUsableForUpdate(OpaqueTokens.hash(token), Instant.now())
                    .orElseThrow(() -> CustomProblem.validation("token", "Link inválido ou expirado."));
            User user = User.findById(reset.userId, LockModeType.PESSIMISTIC_WRITE);
            setPassword(user, newPassword, "newPassword");
            user.failedLoginCount = 0;
            user.lockedUntil = null;
            reset.usedAt = Instant.now();
            RefreshToken.revokeUser(user.id);
        });
    }

    // ---- profile

    public MeResponse me(UUID userId, String companyId, UUID membershipId) {
        User user = User.findById(userId);
        CustomAccess.Access granted = access.load(companyId, membershipId);
        return new MeResponse(UserView.of(user, images), CompanyView.of(Company.findById(companyId), images), granted.roles(),
                granted.visiblePermissions(), granted.storeIds(), companies(userId));
    }

    public void updateMe(UUID userId, String name, String phone, String locale) {
        QuarkusTransaction.requiringNew().run(() -> {
            User user = User.findById(userId);
            user.name = name;
            user.phone = phone;
            user.locale = locale == null ? user.locale : locale;
        });
    }

    // In {userId}/avatar: the user is global, so the key has no company prefix
    public void updateAvatar(UUID userId, FileUpload file) {
        images.replace("users/" + userId + "/avatar", file, key -> {
            User user = User.findById(userId);
            String previous = user.avatarPath;
            user.avatarPath = key;
            return previous;
        });
    }

    // ---- invitations (the public side; /v1/users/invitations creates them)

    public InvitationPreview invitation(String token) {
        Invitation invitation = Invitation.findPending(OpaqueTokens.hash(token), Instant.now())
                .orElseThrow(CustomProblem::notFound);
        Company company = Company.findById(invitation.companyId);
        return new InvitationPreview(company.tradeName, invitation.email,
                User.findByEmailOptional(invitation.email).isPresent(), invitation.expiresAt);
    }

    /**
     * Without an account, name and password create one. With an account, the caller must
     * be signed in as that user (authenticatedUserId) or give its password.
     */
    public AuthResponse acceptInvitation(String token, String name, String password, UUID authenticatedUserId) {
        Invitation invitation = Invitation.findPending(OpaqueTokens.hash(token), Instant.now())
                .orElseThrow(CustomProblem::notFound);
        String companyId = invitation.companyId;
        User existing = User.findByEmailOptional(invitation.email).orElse(null);
        UUID userId;
        if (existing == null) {
            Map<String, List<String>> errors = new LinkedHashMap<>();
            if (name == null || name.isBlank()) {
                errors.put("name", List.of("Informe o nome."));
            }
            List<String> passwordErrors = passwords.policyErrors(password, invitation.email);
            if (!passwordErrors.isEmpty()) {
                errors.put("password", passwordErrors);
            }
            if (!errors.isEmpty()) {
                throw CustomProblem.validation(errors);
            }
            userId = QuarkusTransaction.requiringNew().call(() -> {
                User user = new User();
                user.name = name.trim();
                user.email = invitation.email;
                user.passwordHash = passwords.hash(password);
                user.persist();
                user.flush();
                return user.id;
            });
        } else {
            if (!existing.id.equals(authenticatedUserId) && !passwords.matches(password, existing.passwordHash)) {
                throw invalidCredentials();
            }
            if (UserCompany.find(existing.id, companyId).isPresent()) {
                throw CustomProblem.conflict("duplicate", "Você já faz parte desta empresa.");
            }
            userId = existing.id;
        }

        Membership member = tenants.inCompany(companyId, () -> memberships.create(userId,
                MembershipService.existingRoles(invitation.roleIds),
                MembershipService.existingStores(invitation.storeIds), false));
        try {
            QuarkusTransaction.requiringNew().run(() -> {
                memberships.index(member, companyId);
                Invitation accepted = Invitation.findById(invitation.id, LockModeType.PESSIMISTIC_WRITE);
                if (!Invitation.PENDING.equals(accepted.status)) {
                    throw CustomProblem.notFound();
                }
                accepted.status = Invitation.ACCEPTED;
                accepted.acceptedAt = Instant.now();
                accepted.acceptedUserId = userId;
            });
        } catch (RuntimeException e) {
            tenants.inCompany(companyId, () -> memberships.discard(member.id));
            throw e;
        }
        access.invalidate();
        return QuarkusTransaction.requiringNew().call(() -> issue(User.findById(userId), companyId, null).response());
    }

    // ---- tokens

    // In a transaction of the public session; familyId null starts a new session
    private Issued issue(User user, String companyId, UUID familyId) {
        UserCompany membership = UserCompany.find(user.id, companyId)
                .filter(entry -> UserCompany.ACTIVE.equals(entry.status))
                .orElseThrow(AuthService::inactive);
        Company company = Company.findById(companyId);
        if (company == null || !Company.ACTIVE.equals(company.status)) {
            throw inactive();
        }
        CustomAccess.Access granted = access.load(companyId, membership.membershipId);
        if (!granted.active()) {
            throw inactive();
        }

        Instant now = Instant.now();
        String refreshToken = tokens.generate();
        RefreshToken refresh = new RefreshToken();
        refresh.userId = user.id;
        refresh.companyId = companyId;
        refresh.familyId = familyId == null ? UuidCreator.getTimeOrderedEpoch() : familyId;
        refresh.tokenHash = OpaqueTokens.hash(refreshToken);
        refresh.expiresAt = now.plus(Duration.ofDays(refreshTokenTtlDays));
        refresh.userAgent = userAgent();
        refresh.ip = ip();
        refresh.persist();
        user.lastTenantId = companyId;

        Instant accessExpiresAt = now.plusSeconds(accessTokenTtlSeconds);
        String accessToken = Jwt.issuer(issuer)
                .audience(audience)
                .subject(user.id.toString())
                .upn(user.email)
                .groups(Set.copyOf(granted.roles()))
                .claim("tid", companyId)
                .claim("mid", membership.membershipId.toString())
                .claim("sid", refresh.familyId.toString())
                .claim(Claims.jti.name(), UuidCreator.getTimeOrderedEpoch().toString())
                .issuedAt(now)
                .expiresAt(accessExpiresAt)
                .sign();
        return new Issued(new AuthResponse(accessToken, accessExpiresAt, refreshToken, refresh.expiresAt,
                UserView.of(user, images), CompanyView.of(company, images), granted.roles(), granted.visiblePermissions(),
                companies(user.id)), refresh.id);
    }

    private List<CompanyAccess> companies(UUID userId) {
        return UserCompany.activeWithCompany(userId).stream().map(row -> {
            UserCompany membership = (UserCompany) row[0];
            Company company = (Company) row[1];
            return new CompanyAccess(company.id, company.id, company.tradeName, Arrays.asList(membership.roles));
        }).toList();
    }

    // The asked company, else the last one used, else the first by trade name (02 §5.4)
    private static String chooseCompany(User user, String tenantId) {
        List<String> ids = UserCompany.activeWithCompany(user.id).stream()
                .map(row -> ((Company) row[1]).id).toList();
        if (ids.isEmpty()) {
            throw CustomProblem.forbidden("membership_inactive", "Este usuário não tem acesso a nenhuma empresa ativa.");
        }
        if (tenantId != null) {
            if (!ids.contains(tenantId)) {
                throw inactive();
            }
            return tenantId;
        }
        return ids.contains(user.lastTenantId) ? user.lastTenantId : ids.getFirst();
    }

    private static void registerFailedLogin(UUID userId, Instant now) {
        User user = User.findById(userId, LockModeType.PESSIMISTIC_WRITE);
        user.failedLoginCount++;
        if (user.failedLoginCount >= MAX_FAILED_LOGINS) {
            user.lockedUntil = now.plus(LOCK);
            user.failedLoginCount = 0;
        }
    }

    private void setPassword(User user, String password, String field) {
        List<String> errors = passwords.policyErrors(password, user.email);
        if (!errors.isEmpty()) {
            throw CustomProblem.validation(Map.of(field, errors));
        }
        user.passwordHash = passwords.hash(password);
        user.passwordChangedAt = Instant.now();
    }

    private String userAgent() {
        RoutingContext context = request.getCurrent();
        String userAgent = context == null ? null : context.request().getHeader("User-Agent");
        return userAgent == null || userAgent.length() <= 500 ? userAgent : userAgent.substring(0, 500);
    }

    private String ip() {
        RoutingContext context = request.getCurrent();
        return context == null || context.request().remoteAddress() == null ? null
                : context.request().remoteAddress().hostAddress();
    }

    private static CustomProblem invalidCredentials() {
        return CustomProblem.unauthorized("invalid_credentials", "E-mail ou senha inválidos.");
    }

    private static CustomProblem invalidRefreshToken() {
        return CustomProblem.unauthorized("token_invalid", "Sessão inválida. Entre de novo.");
    }

    private static CustomProblem inactive() {
        return new CustomProblem(403, "membership_inactive", "Acesso negado",
                "O acesso a esta empresa está suspenso.");
    }
}
