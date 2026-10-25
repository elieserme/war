using Decisao.Api.Core;
using Decisao.Api.Mail;
using Decisao.Api.Users;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Auth;

// Responses of /v1/auth (04 §3)
public sealed record UserView(Guid Id, string Name, string Email, string? Phone, string Locale, string? AvatarUrl, string? AvatarThumbUrl)
{
    public static UserView Of(User user) => new(user.Id, user.Name, user.Email, user.Phone, user.Locale,
        Images.UrlOf(user.AvatarPath), Images.ThumbnailUrlOf(user.AvatarPath));
}

public sealed record CompanyView(string Id, string Cnpj, string LegalName, string TradeName, string? LogoUrl, string? LogoThumbUrl)
{
    public static CompanyView Of(Company company) => new(company.Id, company.Id, company.LegalName, company.TradeName,
        Images.UrlOf(company.LogoPath), Images.ThumbnailUrlOf(company.LogoPath));
}

// A company the user can switch to; tenantId is the company id
public sealed record CompanyAccess(string TenantId, string Cnpj, string TradeName, List<string> Roles);

public sealed record AuthResponse(string AccessToken, DateTimeOffset AccessTokenExpiresAt, string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt, UserView User, CompanyView Company, List<string> Roles, List<string> Permissions,
    List<CompanyAccess> Companies);

public sealed record MeResponse(UserView User, CompanyView Company, List<string> Roles, List<string> Permissions, List<Guid> Stores,
    List<CompanyAccess> Companies);

// A session is a refresh token family; current is the one of this access token
public sealed record SessionView(Guid FamilyId, string CompanyId, string? CompanyName, DateTimeOffset? StartedAt,
    DateTimeOffset LastUsedAt, DateTimeOffset ExpiresAt, string? UserAgent, string? Ip, bool Current);

public sealed record InvitationPreview(string CompanyName, string Email, bool HasAccount, DateTimeOffset ExpiresAt);

/// <summary>
/// The flows of /v1/auth (02 §5.4, 04 §3). The global tables have no tenant_id; the company rows
/// (the seed and the owner membership at signup, the new member when accepting) are
/// written as that company with Tenancy.InCompany, in the same transaction.
///
/// Writes that must survive a failure answered right after them (a lockout, the revocation
/// of a reused refresh family) commit before the problem is thrown.
/// </summary>
public sealed class AuthService(AppDb db, Settings settings, Passwords passwords, Jwt jwt, Accesses accesses, Images images,
    HttpContext http)
{
    private const int MaxFailedLogins = 5;
    private static readonly TimeSpan Lock = TimeSpan.FromMinutes(15);

    // Version of the terms of use and privacy policy accepted at signup (01 §7)
    public const string TermsVersion = "1";

    private static readonly HashSet<string> TaxRegimes = ["mei", "simples_nacional", "simples_excesso", "lucro_presumido", "lucro_real"];

    public sealed record SignupData(string Name, string Email, string? Password, string? Phone, bool? AcceptTerms, string Cnpj,
        string LegalName, string TradeName, string? TaxRegime, string? StateRegistration, string? CompanyEmail, string? CompanyPhone,
        string? ZipCode, string? Street, string? Number, string? Complement, string? District, string? City, string? CityIbgeCode,
        string? State);

    // Tokens and the refresh token row, so a rotation can point at its successor
    private sealed record Issued(AuthResponse Response, Guid RefreshTokenId);

    private MembershipService Memberships => new(db, accesses);

    // ---- signup and signin

    public async Task<AuthResponse> Signup(SignupData data)
    {
        var cnpj = Documents.NormalizeCnpj(data.Cnpj)!;
        var email = Documents.NormalizeEmail(data.Email)!;
        var errors = new Dictionary<string, List<string>>();
        if (!Documents.IsValidCnpj(cnpj))
        {
            errors["company.cnpj"] = ["CNPJ inválido."];
        }
        if (data.AcceptTerms != true)
        {
            errors["user.acceptTerms"] = ["É preciso aceitar os termos de uso."];
        }
        var passwordErrors = passwords.PolicyErrors(data.Password, email);
        if (passwordErrors.Count > 0)
        {
            errors["user.password"] = passwordErrors;
        }
        var taxRegime = data.TaxRegime ?? "simples_nacional";
        if (!TaxRegimes.Contains(taxRegime))
        {
            errors["company.taxRegime"] = ["Regime tributário inválido."];
        }
        if (errors.Count > 0)
        {
            throw Problem.Validation(errors);
        }
        if (await db.Set<Company>().AnyAsync(c => c.Id == cnpj))
        {
            throw Problem.Conflict("company_already_registered", "Empresa já cadastrada.");
        }
        if (await db.Set<User>().AnyAsync(u => u.Email == email))
        {
            throw Problem.Conflict("email_already_registered", "E-mail já cadastrado.");
        }
        var userId = Ids.New();
        await InTransaction(async () =>
        {
            db.Add(new Company
            {
                Id = cnpj,
                LegalName = data.LegalName,
                TradeName = data.TradeName,
                TaxRegime = taxRegime,
                StateRegistration = data.StateRegistration,
                Email = Documents.NormalizeEmail(data.CompanyEmail),
                Phone = data.CompanyPhone,
                ZipCode = data.ZipCode,
                Street = data.Street,
                Number = data.Number,
                Complement = data.Complement,
                District = data.District,
                City = data.City,
                CityIbgeCode = data.CityIbgeCode,
                State = data.State,
                TermsVersion = TermsVersion,
            });
            var user = new User
            {
                Id = userId,
                Name = data.Name,
                Email = email,
                Phone = data.Phone,
                PasswordHash = passwords.Hash(data.Password!),
                TermsAcceptedAt = Clock.Now(),
            };
            db.Add(user);
            // The company must exist before its rows
            await db.SaveChangesAsync();
            await Tenancy.InCompany(db, cnpj, async () =>
            {
                db.Auditing = false;
                var owner = Seeder.Seed(db, cnpj);
                await db.SaveChangesAsync();
                db.Auditing = true;
                var membership = Memberships.Create(userId, [owner], [], true);
                await Memberships.Index(membership, cnpj);
                await db.SaveChangesAsync();
            });
            EmailOutbox.Enqueue(db, cnpj, email, "welcome", new Dictionary<string, string>
            {
                ["name"] = user.Name,
                ["company"] = data.TradeName,
                ["link"] = settings.WebUrl,
            });
        });
        return await InTransaction(async () =>
            (await Issue(await db.Set<User>().FirstAsync(u => u.Id == userId), cnpj, null)).Response);
    }

    public async Task<AuthResponse> Signin(string email, string password, string? tenantId)
    {
        var now = Clock.Now();
        var normalized = Documents.NormalizeEmail(email);
        var found = await db.Set<User>().AsNoTracking().FirstOrDefaultAsync(u => u.Email == normalized);
        if (found is null)
        {
            passwords.MatchDummy(password);
            throw InvalidCredentials();
        }
        if (found.IsLocked(now))
        {
            throw Problem.Unauthorized("account_locked", "Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos.");
        }
        if (!passwords.Matches(password, found.PasswordHash))
        {
            await InTransaction(() => RegisterFailedLogin(found.Id, now));
            throw InvalidCredentials();
        }
        return await InTransaction(async () =>
        {
            var user = await db.Set<User>().FirstAsync(u => u.Id == found.Id);
            if (passwords.NeedsRehash(user.PasswordHash))
            {
                user.PasswordHash = passwords.Hash(password);
            }
            user.FailedLoginCount = 0;
            user.LockedUntil = null;
            user.LastLoginAt = now;
            return (await Issue(user, await ChooseCompany(user, tenantId), null)).Response;
        });
    }

    // ---- refresh token rotation and sessions

    public async Task<AuthResponse> Refresh(string refreshToken)
    {
        var now = Clock.Now();
        Problem? problem = null;
        var response = await InTransaction(async () =>
        {
            var hash = OpaqueTokens.Hash(refreshToken);
            var token = await db.Set<RefreshToken>().FromSqlInterpolated($"select * from refresh_token where token_hash = {hash} for update")
                .FirstOrDefaultAsync();
            if (token is null)
            {
                problem = InvalidRefreshToken();
                return null;
            }
            if (token.RevokedAt is not null)
            {
                // Reuse of a rotated token: it may have been stolen, so the session ends
                await RevokeFamily(token.FamilyId);
                problem = InvalidRefreshToken();
                return null;
            }
            if (token.ExpiresAt <= now)
            {
                problem = Problem.Unauthorized("token_expired", "Sessão expirada. Entre de novo.");
                return null;
            }
            token.RevokedAt = now;
            var issued = await Issue(await db.Set<User>().FirstAsync(u => u.Id == token.UserId), token.CompanyId, token.FamilyId);
            token.ReplacedBy = issued.RefreshTokenId;
            return issued.Response;
        });
        return problem is not null ? throw problem : response!;
    }

    public Task Signout(Guid userId, Guid? currentFamily, string? refreshToken, bool allDevices) => InTransaction(async () =>
    {
        if (allDevices)
        {
            await RevokeUser(userId, null);
            return;
        }
        var family = currentFamily;
        if (refreshToken is not null)
        {
            var hash = OpaqueTokens.Hash(refreshToken);
            var token = await db.Set<RefreshToken>().AsNoTracking().FirstOrDefaultAsync(t => t.TokenHash == hash);
            if (token is not null && token.UserId == userId)
            {
                family = token.FamilyId;
            }
        }
        if (family is { } id)
        {
            await RevokeFamily(id);
        }
    });

    public async Task<List<SessionView>> Sessions(Guid userId, Guid? currentFamily)
    {
        var now = Clock.Now();
        var startedAt = await db.Set<RefreshToken>().Where(t => t.UserId == userId).GroupBy(t => t.FamilyId)
            .Select(g => new { g.Key, Started = g.Min(t => t.CreatedAt) }).ToDictionaryAsync(g => g.Key, g => g.Started);
        // The live token of each family is the latest one, the only one not revoked
        var live = await db.Set<RefreshToken>().AsNoTracking().Where(t => t.UserId == userId && t.RevokedAt == null && t.ExpiresAt > now)
            .OrderByDescending(t => t.CreatedAt).ToListAsync();
        var companyIds = live.Select(t => t.CompanyId).Distinct().ToList();
        var companies = await db.Set<Company>().AsNoTracking().Where(c => companyIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id);
        return live.Select(token => new SessionView(token.FamilyId, token.CompanyId, companies.GetValueOrDefault(token.CompanyId)?.TradeName,
            startedAt.TryGetValue(token.FamilyId, out var started) ? started : null, token.CreatedAt, token.ExpiresAt, token.UserAgent,
            token.Ip, token.FamilyId == currentFamily)).ToList();
    }

    public Task EndSession(Guid userId, Guid familyId) => InTransaction(async () =>
    {
        if (!await db.Set<RefreshToken>().AnyAsync(t => t.UserId == userId && t.FamilyId == familyId && t.RevokedAt == null))
        {
            throw Problem.NotFound();
        }
        await RevokeFamily(familyId);
    });

    public Task<AuthResponse> SwitchTenant(Guid userId, Guid? currentFamily, string tenantId) => InTransaction(async () =>
    {
        var response = (await Issue(await db.Set<User>().FirstAsync(u => u.Id == userId), tenantId, null)).Response;
        if (currentFamily is { } family)
        {
            await RevokeFamily(family);
        }
        return response;
    });

    // ---- passwords

    public Task ChangePassword(Guid userId, Guid? currentFamily, string currentPassword, string newPassword) => InTransaction(async () =>
    {
        var user = await LockUser(userId);
        if (!passwords.Matches(currentPassword, user.PasswordHash))
        {
            throw Problem.Validation("currentPassword", "Senha atual incorreta.");
        }
        SetPassword(user, newPassword, "newPassword");
        await RevokeUser(userId, currentFamily);
    });

    // Always accepted, so the answer does not tell whether the e-mail has an account
    public Task RecoverPassword(string email) => InTransaction(async () =>
    {
        var normalized = Documents.NormalizeEmail(email);
        var user = await db.Set<User>().AsNoTracking().FirstOrDefaultAsync(u => u.Email == normalized);
        if (user is null)
        {
            return;
        }
        var token = OpaqueTokens.Generate();
        db.Add(new PasswordResetToken
        {
            UserId = user.Id,
            TokenHash = OpaqueTokens.Hash(token),
            ExpiresAt = Clock.Now().AddMinutes(settings.PasswordResetTtlMinutes),
            Ip = Ip(),
        });
        EmailOutbox.Enqueue(db, null, user.Email, "reset_password", new Dictionary<string, string>
        {
            ["name"] = user.Name,
            ["link"] = settings.WebUrl + "/auth/change-password?token=" + token,
            ["minutes"] = settings.PasswordResetTtlMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture),
        });
    });

    // Ends every session: whoever had the old password is signed out
    public Task ResetPassword(string token, string newPassword) => InTransaction(async () =>
    {
        var hash = OpaqueTokens.Hash(token);
        var now = Clock.Now();
        var reset = await db.Set<PasswordResetToken>()
            .FromSqlInterpolated($"select * from password_reset_token where token_hash = {hash} and used_at is null and expires_at > {now} for update")
            .FirstOrDefaultAsync() ?? throw Problem.Validation("token", "Link inválido ou expirado.");
        var user = await LockUser(reset.UserId);
        SetPassword(user, newPassword, "newPassword");
        user.FailedLoginCount = 0;
        user.LockedUntil = null;
        reset.UsedAt = Clock.Now();
        await RevokeUser(user.Id, null);
    });

    // ---- profile

    public async Task<MeResponse> Me(Guid userId, string companyId, Guid membershipId)
    {
        var user = await db.Set<User>().AsNoTracking().FirstAsync(u => u.Id == userId);
        var granted = await accesses.Load(companyId, membershipId);
        var company = await db.Set<Company>().AsNoTracking().FirstAsync(c => c.Id == companyId);
        return new MeResponse(UserView.Of(user), CompanyView.Of(company), granted.Roles, granted.VisiblePermissions, granted.StoreIds,
            await Companies(userId));
    }

    public Task UpdateMe(Guid userId, string name, string? phone, string? locale) => InTransaction(async () =>
    {
        var user = await db.Set<User>().FirstAsync(u => u.Id == userId);
        user.Name = name;
        user.Phone = phone;
        user.Locale = locale ?? user.Locale;
    });

    // In users/{userId}/avatar: the user is global, so the key has no company prefix
    public Task UpdateAvatar(Guid userId, byte[]? bytes) => images.Replace($"users/{userId}/avatar", bytes, key => InTransaction(async () =>
    {
        var user = await db.Set<User>().FirstAsync(u => u.Id == userId);
        var previous = user.AvatarPath;
        user.AvatarPath = key;
        return previous;
    }));

    // ---- invitations (the public side; /v1/users/invitations creates them)

    public async Task<InvitationPreview> Invitation(string token)
    {
        var invitation = await FindPending(token) ?? throw Problem.NotFound();
        var company = await db.Set<Company>().AsNoTracking().FirstAsync(c => c.Id == invitation.CompanyId);
        return new InvitationPreview(company.TradeName, invitation.Email, await db.Set<User>().AnyAsync(u => u.Email == invitation.Email),
            invitation.ExpiresAt);
    }

    /// <summary>
    /// Without an account, name and password create one. With an account, the caller must
    /// be signed in as that user (authenticatedUserId) or give its password.
    /// </summary>
    public async Task<AuthResponse> AcceptInvitation(string token, string? name, string? password, Guid? authenticatedUserId)
    {
        var invitation = await FindPending(token) ?? throw Problem.NotFound();
        var companyId = invitation.CompanyId;
        var existing = await db.Set<User>().AsNoTracking().FirstOrDefaultAsync(u => u.Email == invitation.Email);
        Guid userId;
        if (existing is null)
        {
            var errors = new Dictionary<string, List<string>>();
            if (string.IsNullOrWhiteSpace(name))
            {
                errors["name"] = ["Informe o nome."];
            }
            var passwordErrors = passwords.PolicyErrors(password, invitation.Email);
            if (passwordErrors.Count > 0)
            {
                errors["password"] = passwordErrors;
            }
            if (errors.Count > 0)
            {
                throw Problem.Validation(errors);
            }
            userId = Ids.New();
        }
        else
        {
            if (existing.Id != authenticatedUserId && !passwords.Matches(password, existing.PasswordHash))
            {
                throw InvalidCredentials();
            }
            if (await db.Set<UserCompany>().AnyAsync(c => c.UserId == existing.Id && c.CompanyId == companyId))
            {
                throw Problem.Conflict("duplicate", "Você já faz parte desta empresa.");
            }
            userId = existing.Id;
        }
        await InTransaction(async () =>
        {
            if (existing is null)
            {
                db.Add(new User { Id = userId, Name = name!.Trim(), Email = invitation.Email, PasswordHash = passwords.Hash(password!) });
            }
            var accepted = await db.Set<Invitation>().FromSqlInterpolated($"select * from invitation where id = {invitation.Id} for update")
                .FirstAsync();
            if (accepted.Status != Auth.Invitation.Pending)
            {
                throw Problem.NotFound();
            }
            accepted.Status = Auth.Invitation.Accepted;
            accepted.AcceptedAt = Clock.Now();
            accepted.AcceptedUserId = userId;
            await db.SaveChangesAsync();
            await Tenancy.InCompany(db, companyId, async () =>
            {
                var memberships = Memberships;
                var member = memberships.Create(userId, await memberships.ExistingRoles(invitation.RoleIds),
                    await memberships.ExistingStores(invitation.StoreIds), false);
                await memberships.Index(member, companyId);
                await db.SaveChangesAsync();
            });
        });
        accesses.Invalidate();
        return await InTransaction(async () => (await Issue(await db.Set<User>().FirstAsync(u => u.Id == userId), companyId, null)).Response);
    }

    // ---- tokens

    // In a transaction; familyId null starts a new session
    private async Task<Issued> Issue(User user, string companyId, Guid? familyId)
    {
        var membership = await db.Set<UserCompany>().AsNoTracking()
            .FirstOrDefaultAsync(c => c.UserId == user.Id && c.CompanyId == companyId && c.Status == UserCompany.ActiveStatus)
            ?? throw Inactive();
        var company = await db.Set<Company>().AsNoTracking().FirstOrDefaultAsync(c => c.Id == companyId);
        if (company is null || company.Status != Company.ActiveStatus)
        {
            throw Inactive();
        }
        var granted = await accesses.Load(companyId, membership.MembershipId);
        if (!granted.Active)
        {
            throw Inactive();
        }
        var now = Clock.Now();
        var refreshToken = OpaqueTokens.Generate();
        var refresh = new RefreshToken
        {
            UserId = user.Id,
            CompanyId = companyId,
            FamilyId = familyId ?? Ids.New(),
            TokenHash = OpaqueTokens.Hash(refreshToken),
            ExpiresAt = now.AddDays(settings.RefreshTokenTtlDays),
            UserAgent = UserAgent(),
            Ip = Ip(),
        };
        db.Add(refresh);
        user.LastTenantId = companyId;
        var accessExpiresAt = now.AddSeconds(settings.AccessTokenTtlSeconds);
        var accessToken = jwt.Issue(user.Id, user.Email, granted.Roles, companyId, membership.MembershipId, refresh.FamilyId, now,
            accessExpiresAt);
        return new Issued(new AuthResponse(accessToken, accessExpiresAt, refreshToken, refresh.ExpiresAt, UserView.Of(user),
            CompanyView.Of(company), granted.Roles, granted.VisiblePermissions, await Companies(user.Id)), refresh.Id);
    }

    // Active memberships of active companies, by trade name
    private Task<List<CompanyAccess>> Companies(Guid userId) => (
            from uc in db.Set<UserCompany>()
            join c in db.Set<Company>() on uc.CompanyId equals c.Id
            where uc.UserId == userId && uc.Status == "active" && c.Status == "active"
            orderby c.TradeName
            select new CompanyAccess(c.Id, c.Id, c.TradeName, uc.Roles))
        .ToListAsync();

    // The asked company, else the last one used, else the first by trade name (02 §5.4)
    private async Task<string> ChooseCompany(User user, string? tenantId)
    {
        var ids = (await Companies(user.Id)).Select(c => c.TenantId).ToList();
        if (ids.Count == 0)
        {
            throw Problem.Forbidden("membership_inactive", "Este usuário não tem acesso a nenhuma empresa ativa.");
        }
        if (tenantId is not null)
        {
            return ids.Contains(tenantId) ? tenantId : throw Inactive();
        }
        return user.LastTenantId is { } last && ids.Contains(last) ? last : ids[0];
    }

    private async Task RegisterFailedLogin(Guid userId, DateTimeOffset now)
    {
        var user = await LockUser(userId);
        user.FailedLoginCount++;
        if (user.FailedLoginCount >= MaxFailedLogins)
        {
            user.LockedUntil = now + Lock;
            user.FailedLoginCount = 0;
        }
    }

    private Task<User> LockUser(Guid userId) =>
        db.Set<User>().FromSqlInterpolated($"select * from custom_user where id = {userId} for update").FirstAsync();

    private Task<Invitation?> FindPending(string token)
    {
        var hash = OpaqueTokens.Hash(token);
        var now = Clock.Now();
        return db.Set<Invitation>().AsNoTracking()
            .FirstOrDefaultAsync(i => i.TokenHash == hash && i.Status == Auth.Invitation.Pending && i.ExpiresAt > now);
    }

    private void SetPassword(User user, string password, string field)
    {
        var errors = passwords.PolicyErrors(password, user.Email);
        if (errors.Count > 0)
        {
            throw Problem.Validation(new Dictionary<string, List<string>> { [field] = errors });
        }
        user.PasswordHash = passwords.Hash(password);
        user.PasswordChangedAt = Clock.Now();
    }

    private Task RevokeFamily(Guid familyId)
    {
        var now = Clock.Now();
        return db.Set<RefreshToken>().Where(t => t.FamilyId == familyId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now));
    }

    // Every session of the user, but the one kept
    private Task RevokeUser(Guid userId, Guid? except)
    {
        var now = Clock.Now();
        return db.Set<RefreshToken>().Where(t => t.UserId == userId && t.RevokedAt == null && t.FamilyId != except)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now));
    }

    private async Task<T> InTransaction<T>(Func<Task<T>> work)
    {
        if (db.Database.CurrentTransaction is not null)
        {
            return await work();
        }
        await using var transaction = await db.Database.BeginTransactionAsync();
        var result = await work();
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        db.ChangeTracker.Clear();
        return result;
    }

    private Task InTransaction(Func<Task> work) => InTransaction(async () =>
    {
        await work();
        return true;
    });

    private string? UserAgent()
    {
        var agent = http.Request.Headers.UserAgent.ToString();
        return agent.Length == 0 ? null : agent.Length <= 500 ? agent : agent[..500];
    }

    private string? Ip() => http.Connection.RemoteIpAddress?.ToString();

    private static Problem InvalidCredentials() => Problem.Unauthorized("invalid_credentials", "E-mail ou senha inválidos.");

    private static Problem InvalidRefreshToken() => Problem.Unauthorized("token_invalid", "Sessão inválida. Entre de novo.");

    private static Problem Inactive() => new(403, "membership_inactive", "Acesso negado", "O acesso a esta empresa está suspenso.");
}

/// <summary>
/// Authentication and account (04 §3). Access tokens are JWTs of 15 min with the company
/// (tid), the membership (mid) and the session (sid); refresh tokens are opaque and rotate.
/// </summary>
public sealed class AuthEndpoints : ApiEndpoint
{
    public sealed class SignUpUser
    {
        [NotBlank, Size(max: 255)]
        public string? Name { get; set; }

        [NotBlank, Email, Size(max: 255)]
        public string? Email { get; set; }

        [NotNull]
        public string? Password { get; set; }

        [Size(max: 30)]
        public string? Phone { get; set; }

        public bool? AcceptTerms { get; set; }
    }

    public sealed class SignUpAddress
    {
        [Size(max: 8)]
        public string? ZipCode { get; set; }

        [Size(max: 255)]
        public string? Street { get; set; }

        [Size(max: 255)]
        public string? Number { get; set; }

        [Size(max: 255)]
        public string? Complement { get; set; }

        [Size(max: 255)]
        public string? District { get; set; }

        [Size(max: 255)]
        public string? City { get; set; }

        [Size(max: 7)]
        public string? CityIbgeCode { get; set; }

        [Size(max: 2)]
        public string? State { get; set; }
    }

    public sealed class SignUpCompany
    {
        [NotBlank]
        public string? Cnpj { get; set; }

        [NotBlank, Size(max: 255)]
        public string? LegalName { get; set; }

        [NotBlank, Size(max: 255)]
        public string? TradeName { get; set; }

        public string? TaxRegime { get; set; }

        [Size(max: 255)]
        public string? StateRegistration { get; set; }

        [Email, Size(max: 255)]
        public string? Email { get; set; }

        [Size(max: 30)]
        public string? Phone { get; set; }

        [Valid]
        public SignUpAddress? Address { get; set; }
    }

    public sealed class SignUpRequest
    {
        [NotNull, Valid]
        public SignUpUser? User { get; set; }

        [NotNull, Valid]
        public SignUpCompany? Company { get; set; }
    }

    public sealed class SignInRequest
    {
        [NotBlank]
        public string? Email { get; set; }

        [NotBlank]
        public string? Password { get; set; }

        [System.ComponentModel.Description("Opcional. Id da empresa (CNPJ, só dígitos) em que entrar, para usuários com mais de uma. "
            + "Sem ele, entra na última empresa usada, se ainda ativa, ou na primeira; a resposta lista as empresas em companies[]. "
            + "Empresa sem vínculo ativo: 403 membership_inactive.")]
        public string? TenantId { get; set; }
    }

    public sealed class RefreshRequest
    {
        [NotBlank]
        public string? RefreshToken { get; set; }
    }

    public sealed class SignOutRequest
    {
        public string? RefreshToken { get; set; }
        public bool? AllDevices { get; set; }
    }

    public sealed class RecoverPasswordRequest
    {
        [NotBlank, Email]
        public string? Email { get; set; }
    }

    public sealed class ResetPasswordRequest
    {
        [NotBlank]
        public string? Token { get; set; }

        [NotNull]
        public string? NewPassword { get; set; }
    }

    public sealed class ChangePasswordRequest
    {
        [NotNull]
        public string? CurrentPassword { get; set; }

        [NotNull]
        public string? NewPassword { get; set; }
    }

    public sealed class UpdateMeRequest
    {
        [NotBlank, Size(max: 255)]
        public string? Name { get; set; }

        [Size(max: 30)]
        public string? Phone { get; set; }

        [Size(max: 10)]
        public string? Locale { get; set; }
    }

    public sealed class SwitchTenantRequest
    {
        [NotBlank]
        public string? TenantId { get; set; }
    }

    public sealed class AcceptInvitationRequest
    {
        public string? Name { get; set; }
        public string? Password { get; set; }
    }

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/v1/auth").WithTags("Auth");
        group.On<AuthEndpoints>("POST", "/signup", e => e.Signup(), anonymous: true)
            .AcceptsJson<SignUpRequest>().Produces<AuthResponse>(StatusCodes.Status201Created).ProducesConflict();
        group.On<AuthEndpoints>("POST", "/signin", e => e.Signin(), anonymous: true)
            .AcceptsJson<SignInRequest>().Produces<AuthResponse>()
            .Produces<ProblemMiddleware.ProblemBody>(StatusCodes.Status401Unauthorized, "application/problem+json")
            .Produces<ProblemMiddleware.ProblemBody>(StatusCodes.Status403Forbidden, "application/problem+json");
        group.On<AuthEndpoints>("POST", "/refresh", e => e.Refresh(), anonymous: true)
            .AcceptsJson<RefreshRequest>().Produces<AuthResponse>()
            .Produces<ProblemMiddleware.ProblemBody>(StatusCodes.Status401Unauthorized, "application/problem+json");
        group.On<AuthEndpoints>("POST", "/signout", e => e.Signout())
            .AcceptsJson<SignOutRequest>().Produces(StatusCodes.Status204NoContent);
        group.On<AuthEndpoints>("POST", "/recover-password", e => e.RecoverPassword(), anonymous: true)
            .AcceptsJson<RecoverPasswordRequest>().Produces(StatusCodes.Status202Accepted);
        group.On<AuthEndpoints>("POST", "/reset-password", e => e.ResetPassword(), anonymous: true)
            .AcceptsJson<ResetPasswordRequest>().Produces(StatusCodes.Status204NoContent);
        group.On<AuthEndpoints>("POST", "/change-password", e => e.ChangePassword())
            .AcceptsJson<ChangePasswordRequest>().Produces(StatusCodes.Status204NoContent);
        group.On<AuthEndpoints>("GET", "/me", e => e.Me()).Produces<MeResponse>();
        group.On<AuthEndpoints>("PUT", "/me", e => e.UpdateMe()).AcceptsJson<UpdateMeRequest>().Produces<MeResponse>();
        group.On<AuthEndpoints>("PUT", "/me/avatar", e => e.UpdateAvatar()).AcceptsFile().Produces<MeResponse>();
        group.On<AuthEndpoints>("DELETE", "/me/avatar", e => e.RemoveAvatar()).Produces(StatusCodes.Status204NoContent);
        group.On<AuthEndpoints>("POST", "/switch-tenant", e => e.SwitchTenant())
            .AcceptsJson<SwitchTenantRequest>().Produces<AuthResponse>();
        group.On<AuthEndpoints>("GET", "/sessions", e => e.Sessions()).Produces<List<SessionView>>();
        group.On<AuthEndpoints>("DELETE", "/sessions/{familyId}", e => e.EndSession())
            .Produces(StatusCodes.Status204NoContent).ProducesNotFound();
        group.On<AuthEndpoints>("GET", "/invitations/{token}", e => e.Invitation(), anonymous: true)
            .Produces<InvitationPreview>().ProducesNotFound();
        group.On<AuthEndpoints>("POST", "/invitations/{token}/accept", e => e.AcceptInvitation(), anonymous: true)
            .AcceptsJson<AcceptInvitationRequest>().Produces<AuthResponse>().ProducesNotFound()
            .Produces<ProblemMiddleware.ProblemBody>(StatusCodes.Status401Unauthorized, "application/problem+json");

        var company = app.MapGroup("/v1/companies/current").WithTags("Companies");
        company.On<AuthEndpoints>("PUT", "/logo", e => e.UpdateLogo()).AcceptsFile().Produces<CompanyView>();
        company.On<AuthEndpoints>("DELETE", "/logo", e => e.RemoveLogo()).Produces(StatusCodes.Status204NoContent);
    }

    private AuthService Auth => new(Db, Settings, Service<Passwords>(), Service<Jwt>(), Service<Accesses>(), Service<Images>(), Http);

    private async Task<IResult> Signup()
    {
        var request = await Required<SignUpRequest>();
        var user = request.User!;
        var company = request.Company!;
        var address = company.Address ?? new SignUpAddress();
        var response = await Auth.Signup(new AuthService.SignupData(user.Name!, user.Email!, user.Password, user.Phone, user.AcceptTerms,
            company.Cnpj!, company.LegalName!, company.TradeName!, company.TaxRegime, company.StateRegistration, company.Email,
            company.Phone, address.ZipCode, address.Street, address.Number, address.Complement, address.District, address.City,
            address.CityIbgeCode, address.State));
        return Core.Http.Json(response, 201);
    }

    private async Task<IResult> Signin()
    {
        var request = await Required<SignInRequest>();
        return Core.Http.Json(await Auth.Signin(request.Email!, request.Password!, request.TenantId));
    }

    private async Task<IResult> Refresh()
    {
        var request = await Required<RefreshRequest>();
        return Core.Http.Json(await Auth.Refresh(request.RefreshToken!));
    }

    private async Task<IResult> Signout()
    {
        Current.RequireAuthenticated();
        var request = await Body<SignOutRequest>(false);
        await Auth.Signout(UserId, Current.SessionId, request?.RefreshToken, request?.AllDevices == true);
        return Core.Http.NoContent();
    }

    private async Task<IResult> RecoverPassword()
    {
        var request = await Required<RecoverPasswordRequest>();
        await Auth.RecoverPassword(request.Email!);
        return Results.StatusCode(202);
    }

    private async Task<IResult> ResetPassword()
    {
        var request = await Required<ResetPasswordRequest>();
        await Auth.ResetPassword(request.Token!, request.NewPassword!);
        return Core.Http.NoContent();
    }

    private async Task<IResult> ChangePassword()
    {
        Current.RequireAuthenticated();
        var request = await Required<ChangePasswordRequest>();
        await Auth.ChangePassword(UserId, Current.SessionId, request.CurrentPassword!, request.NewPassword!);
        return Core.Http.NoContent();
    }

    private async Task<IResult> Me()
    {
        Current.RequireAuthenticated();
        return Core.Http.Json(await Auth.Me(UserId, CompanyId, Current.MembershipId!.Value));
    }

    private async Task<IResult> UpdateMe()
    {
        Current.RequireAuthenticated();
        var request = await Required<UpdateMeRequest>();
        await Auth.UpdateMe(UserId, request.Name!, request.Phone, request.Locale);
        return await Me();
    }

    private async Task<IResult> UpdateAvatar()
    {
        Current.RequireAuthenticated();
        var file = await FileField();
        await Auth.UpdateAvatar(UserId, await Service<Images>().ReadFile(file));
        return await Me();
    }

    private async Task<IResult> RemoveAvatar()
    {
        Current.RequireAuthenticated();
        await Auth.UpdateAvatar(UserId, null);
        return Core.Http.NoContent();
    }

    private async Task<IResult> SwitchTenant()
    {
        Current.RequireAuthenticated();
        var request = await Required<SwitchTenantRequest>();
        return Core.Http.Json(await Auth.SwitchTenant(UserId, Current.SessionId, request.TenantId!));
    }

    private async Task<IResult> Sessions()
    {
        Current.RequireAuthenticated();
        return Core.Http.Json(await Auth.Sessions(UserId, Current.SessionId));
    }

    private async Task<IResult> EndSession()
    {
        Current.RequireAuthenticated();
        await Auth.EndSession(UserId, PathId("familyId"));
        return Core.Http.NoContent();
    }

    private async Task<IResult> Invitation() =>
        Core.Http.Json(await Auth.Invitation(Http.GetRouteValue("token")!.ToString()!));

    private async Task<IResult> AcceptInvitation()
    {
        var request = await Body<AcceptInvitationRequest>(false);
        Guid? signedIn = Current.Authenticated ? UserId : null;
        return Core.Http.Json(await Auth.AcceptInvitation(Http.GetRouteValue("token")!.ToString()!, request?.Name, request?.Password,
            signedIn));
    }

    // The company lives in the global tables: its logo is in {companyId}/company/logo
    private async Task<IResult> UpdateLogo()
    {
        await Require("company.update");
        var file = await FileField();
        await ReplaceLogo(await Service<Images>().ReadFile(file));
        return Core.Http.Json(CompanyView.Of(await Db.Set<Company>().AsNoTracking().FirstAsync(c => c.Id == CompanyId)));
    }

    private async Task<IResult> RemoveLogo()
    {
        await Require("company.update");
        await ReplaceLogo(null);
        return Core.Http.NoContent();
    }

    private Task ReplaceLogo(byte[]? bytes)
    {
        var companyId = CompanyId;
        return Service<Images>().Replace(companyId + "/company/logo", bytes, key => InTransaction(async () =>
        {
            var company = await Db.Set<Company>().FirstAsync(c => c.Id == companyId);
            var previous = company.LogoPath;
            company.LogoPath = key;
            return previous;
        }));
    }
}
