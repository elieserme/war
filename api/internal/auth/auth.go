// Package auth is the authentication and the account (02 §5.4, 04 §3). Access tokens are JWTs
// of 15 min with the company (tid), the membership (mid) and the session (sid); refresh
// tokens are opaque and rotate. The company rows (the seed and the owner membership at
// signup, the new member when accepting) are written with the tenant_id of that company, in
// the same transaction as the global rows.
//
// Every time tokens are issued the company is marked as in use (company.last_access_at),
// which resets the countdown of its deletion for inactivity (tenancy/retention.go).
//
// Writes that must survive a failure answered right after them (a lockout, the revocation
// of a reused refresh family) commit before the problem is answered.
package auth

import (
	"context"
	"slices"
	"strconv"
	"strings"
	"time"
	"unicode/utf8"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"

	"decisao/internal/billing"
	"decisao/internal/core"
	"decisao/internal/dbq"
	"decisao/internal/users"
)

const (
	maxFailedLogins = 5
	// The least time between two e-mails of password recovery to the same account
	recoverEvery = 2 * time.Minute
	// Version of the terms of use and privacy policy accepted at signup (01 §7)
	termsVersion = "1"
)

var taxRegimes = []string{"mei", "simples_nacional", "simples_excesso", "lucro_presumido", "lucro_real"}

type handlers struct{ app *core.App }

// Routes are the routes of /v1/auth and the logo of the company. Most of them work on the
// global tables (users, refresh tokens, companies), in a transaction without a company
// (h.global); the signup and the acceptance of an invitation also write rows of a company.
func Routes(app *core.App, e *core.Router) {
	h := &handlers{app: app}
	g := e.Group("/v1/auth")
	g.POST("/signup", h.signup)
	g.POST("/signin", h.signin)
	g.POST("/refresh", h.refresh)
	g.POST("/signout", h.signout)
	g.POST("/recover-password", h.recoverPassword)
	g.POST("/reset-password", h.resetPassword)
	g.POST("/change-password", h.changePassword)
	g.POST("/verify-approval", h.verifyApproval)
	g.GET("/me", h.me)
	g.PUT("/me", h.updateMe)
	g.PUT("/me/avatar", h.putAvatar)
	g.DELETE("/me/avatar", h.deleteAvatar)
	g.POST("/switch-tenant", h.switchTenant)
	g.GET("/sessions", h.sessions)
	g.DELETE("/sessions/:familyId", h.endSession)
	g.POST("/mfa/verify", h.verify)
	g.GET("/mfa", h.mfaStatus)
	g.POST("/mfa/setup", h.mfaSetup)
	g.POST("/mfa/enable", h.mfaEnable)
	g.POST("/mfa/disable", h.mfaDisable)
	g.POST("/mfa/recovery-codes", h.mfaRecoveryCodes)
	g.POST("/social", h.socialSignin)
	g.GET("/social", h.social)
	g.POST("/social/link", h.socialLink)
	g.DELETE("/social/:provider", h.socialUnlink)
	g.GET("/invitations/:token", h.invitation)
	g.POST("/invitations/:token/accept", h.accept)
	e.GET("/v1/companies/current", h.getCompany)
	e.PUT("/v1/companies/current", h.putCompany)
	e.PUT("/v1/companies/current/logo", h.putLogo)
	e.DELETE("/v1/companies/current/logo", h.deleteLogo)
	e.GET("/v1/companies/current/settings", h.getSettings)
	e.PUT("/v1/companies/current/settings", h.putSettings)
}

// client is where a request comes from, kept with its session
type client struct{ ip, userAgent *string }

// clientOf is the IP and the user agent of the request, shown in the list of sessions and
// kept with a password reset.
//
// The IP is core.ClientIP (CF-Connecting-IP behind Cloudflare).
func clientOf(c fiber.Ctx) client {
	var cl client
	if ip := core.ClientIP(c); ip != "" {
		cl.ip = &ip
	}
	if agent := c.Get("User-Agent"); agent != "" {
		agent = truncate(agent, 500)
		cl.userAgent = &agent
	}
	return cl
}

func truncate(s string, n int) string {
	if utf8.RuneCountInString(s) <= n {
		return s
	}
	return string([]rune(s)[:n])
}

type user = dbq.UserByIDRow

func userByID(tx core.Querier, h *core.Tx, id uuid.UUID, lock bool) (user, error) {
	q := dbq.New(tx)
	if lock {
		u, err := q.UserByIDForUpdate(h.Ctx(), id)
		return user(u), core.DBErr(err)
	}
	u, err := q.UserByID(h.Ctx(), id)
	return u, core.DBErr(err)
}

func (h *handlers) userView(ctx context.Context, u *user) *core.Object {
	images := h.app.Images
	return core.Obj("id", u.ID.String(), "name", u.Name, "email", u.Email, "phone", u.Phone, "locale", u.Locale, "mfaEnabled", u.MfaEnabled,
		"avatarUrl", images.URL(ctx, u.AvatarPath), "avatarThumbUrl", images.ThumbnailURL(ctx, u.AvatarPath))
}

func (h *handlers) companyView(ctx context.Context, c *dbq.CompanyByIDRow) *core.Object {
	images := h.app.Images
	return core.Obj("id", c.ID, "cnpj", c.ID, "legalName", c.LegalName, "tradeName", c.TradeName,
		"logoUrl", images.URL(ctx, c.LogoPath), "logoThumbUrl", images.ThumbnailURL(ctx, c.LogoPath))
}

func companiesView(list []dbq.ActiveCompaniesRow) []any {
	out := []any{}
	for _, c := range list {
		roles := c.Roles
		if roles == nil {
			roles = []string{}
		}
		out = append(out, core.Obj("tenantId", c.ID, "cnpj", c.ID, "tradeName", c.TradeName, "roles", roles))
	}
	return out
}

func inactive() error {
	return core.Forbidden(core.Inactive, "O acesso a esta empresa está suspenso.")
}

// companyBlocked is the company suspended by the platform (10 §3.2)
func companyBlocked() error {
	return core.Forbidden("company_blocked", "O acesso a esta empresa está bloqueado. Fale com o suporte.")
}

// checkNotBlocked is 403 account_blocked for a user blocked by the platform
func checkNotBlocked(tx *core.Tx, user uuid.UUID) error {
	var blocked bool
	if err := tx.Row("select blocked_at is not null from public.custom_user where id = $1", user).Scan(&blocked); err != nil {
		return core.DBErr(err)
	}
	if blocked {
		return core.Forbidden("account_blocked", "Esta conta está bloqueada. Fale com o suporte.")
	}
	return nil
}

func invalidCredentials() error {
	return core.Unauthorized("invalid_credentials", "E-mail ou senha inválidos.")
}

func invalidRefresh() error {
	return core.Unauthorized("token_invalid", "Sessão inválida. Entre de novo.")
}

// global is a transaction of the global tables
func (h *handlers) global(c fiber.Ctx, actor uuid.UUID) (*core.Tx, error) {
	return core.Begin(c.Context(), h.app, "", actor)
}

// issue makes the tokens of the user in the company, in tx; family nil starts a new
// session. Answers the AuthResponse and the id of the refresh token row.
func (h *handlers) issue(tx *core.Tx, u *user, company string, family *uuid.UUID, cl client) (*core.Object, uuid.UUID, error) {
	ctx := tx.Ctx()
	q := dbq.New(tx)
	membership, err := q.ActiveMembership(ctx, dbq.ActiveMembershipParams{UserID: u.ID, CompanyID: company})
	if core.IsNoRows(err) {
		return nil, uuid.Nil, inactive()
	}
	if err != nil {
		return nil, uuid.Nil, core.DBErr(err)
	}
	row, err := q.CompanyByID(ctx, company)
	if core.IsNoRows(err) || err == nil && row.Status == "cancelled" {
		return nil, uuid.Nil, inactive()
	}
	if err != nil {
		return nil, uuid.Nil, core.DBErr(err)
	}
	if row.Status == "suspended" {
		return nil, uuid.Nil, companyBlocked()
	}
	if err := checkNotBlocked(tx, u.ID); err != nil {
		return nil, uuid.Nil, err
	}
	access, err := core.ReadAccess(ctx, tx, company, membership)
	if err != nil {
		return nil, uuid.Nil, err
	}
	if !access.Active {
		return nil, uuid.Nil, inactive()
	}
	settings := h.app.Settings
	now := core.Now()
	refresh := core.OpaqueToken()
	refreshID := core.NewID()
	session := core.NewID()
	if family != nil {
		session = *family
	}
	refreshExpires := now.Add(time.Duration(settings.RefreshTokenTTLDays) * 24 * time.Hour)
	if err := q.InsertRefreshToken(ctx, dbq.InsertRefreshTokenParams{ID: refreshID, UserID: u.ID, CompanyID: company,
		FamilyID: session, TokenHash: core.OpaqueHash(refresh), ExpiresAt: refreshExpires, UserAgent: cl.userAgent,
		Ip: cl.ip, CreatedAt: now}); err != nil {
		return nil, uuid.Nil, core.DBErr(err)
	}
	if err := q.SetLastTenant(ctx, dbq.SetLastTenantParams{LastTenantID: &company, ID: u.ID}); err != nil {
		return nil, uuid.Nil, core.DBErr(err)
	}
	if err := q.TouchCompany(ctx, dbq.TouchCompanyParams{Now: &now, ID: company}); err != nil {
		return nil, uuid.Nil, core.DBErr(err)
	}
	accessExpires := now.Add(time.Duration(settings.AccessTokenTTLSeconds) * time.Second)
	token, err := h.app.JWT.Issue(u.ID, u.Email, access.Roles, company, membership, session, now, accessExpires)
	if err != nil {
		return nil, uuid.Nil, &core.Internal{Cause: err}
	}
	list, err := q.ActiveCompanies(ctx, u.ID)
	if err != nil {
		return nil, uuid.Nil, core.DBErr(err)
	}
	response := core.Obj("accessToken", token, "accessTokenExpiresAt", core.Instant(accessExpires),
		"refreshToken", refresh, "refreshTokenExpiresAt", core.Instant(refreshExpires),
		"user", h.userView(ctx, u), "company", h.companyView(ctx, &row), "roles", access.Roles,
		"permissions", access.VisiblePermissions(), "companies", companiesView(list))
	return response, refreshID, nil
}

// Every session of the user, but the one kept
func revokeUser(tx *core.Tx, u uuid.UUID, kept *uuid.UUID) error {
	return core.DBErr(dbq.New(tx).RevokeUser(tx.Ctx(), dbq.RevokeUserParams{UserID: u, KeptFamily: kept}))
}

func text(p *string) any {
	if p == nil {
		return nil
	}
	return *p
}

func deref(p *string) string {
	if p == nil {
		return ""
	}
	return *p
}

// ---- signup and signin

type signupUser struct {
	Name        *string `json:"name"`
	Email       *string `json:"email"`
	Password    *string `json:"password"`
	Phone       *string `json:"phone"`
	AcceptTerms *bool   `json:"acceptTerms"`
}

type signupAddress struct {
	ZipCode      *string `json:"zipCode"`
	Street       *string `json:"street"`
	Number       *string `json:"number"`
	Complement   *string `json:"complement"`
	District     *string `json:"district"`
	City         *string `json:"city"`
	CityIbgeCode *string `json:"cityIbgeCode"`
	State        *string `json:"state"`
}

type signupCompany struct {
	CNPJ              *string        `json:"cnpj"`
	LegalName         *string        `json:"legalName"`
	TradeName         *string        `json:"tradeName"`
	TaxRegime         *string        `json:"taxRegime"`
	StateRegistration *string        `json:"stateRegistration"`
	Email             *string        `json:"email"`
	Phone             *string        `json:"phone"`
	Address           *signupAddress `json:"address"`
}

type signupRequest struct {
	User    *signupUser    `json:"user"`
	Company *signupCompany `json:"company"`
	// The code of the partner who referred the company (?ref= of the site, 10 §3.5); an unknown
	// or inactive one is ignored, never in the way of the signup
	ReferralCode *string `json:"referralCode"`
}

var (
	notBlank255 = []core.Rule{core.NotBlank, core.Max(255)}
	max255      = []core.Rule{core.Max(255)}
	max30       = []core.Rule{core.Max(30)}
)

func (r *signupRequest) check() error {
	var e core.Errors
	if u := r.User; u == nil {
		e.Add("user", "não deve ser nulo")
	} else {
		core.Check(&e, "user.name", text(u.Name), notBlank255)
		core.Check(&e, "user.email", text(u.Email), []core.Rule{core.NotBlank, core.Email, core.Max(255)})
		core.Check(&e, "user.password", text(u.Password), []core.Rule{core.NotNull})
		core.Check(&e, "user.phone", text(u.Phone), max30)
	}
	if c := r.Company; c == nil {
		e.Add("company", "não deve ser nulo")
	} else {
		core.Check(&e, "company.cnpj", text(c.CNPJ), []core.Rule{core.NotBlank})
		core.Check(&e, "company.legalName", text(c.LegalName), notBlank255)
		core.Check(&e, "company.tradeName", text(c.TradeName), notBlank255)
		core.Check(&e, "company.stateRegistration", text(c.StateRegistration), max255)
		core.Check(&e, "company.email", text(c.Email), []core.Rule{core.Email, core.Max(255)})
		core.Check(&e, "company.phone", text(c.Phone), max30)
		if a := c.Address; a != nil {
			for _, f := range []struct {
				name  string
				value *string
				size  int
			}{{"zipCode", a.ZipCode, 8}, {"street", a.Street, 255}, {"number", a.Number, 255},
				{"complement", a.Complement, 255}, {"district", a.District, 255}, {"city", a.City, 255},
				{"cityIbgeCode", a.CityIbgeCode, 7}, {"state", a.State, 2}} {
				core.Check(&e, "company.address."+f.name, text(f.value), []core.Rule{core.Max(f.size)})
			}
		}
	}
	return e.Check()
}

// signup is POST /v1/auth/signup: a new company and its owner, signed in (201 with the
// tokens). In one transaction: the company, the user, the seed of the company (roles, the
// first store and its warehouse, the catalogs, without history) and the owner membership,
// with the welcome e-mail sent after the commit. The CNPJ and the e-mail are checked free
// first, for a 409 with its code; a race between two signups still ends in one 409 from the
// unique keys.
func (h *handlers) signup(c fiber.Ctx) error {
	ctx := c.Context()
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var request signupRequest
	if err := body.Parse("request", &request); err != nil {
		return err
	}
	if err := request.check(); err != nil {
		return err
	}
	u, company := request.User, request.Company
	address := company.Address
	if address == nil {
		address = &signupAddress{}
	}
	cnpj := core.NormalizeCNPJ(deref(company.CNPJ))
	email := core.NormalizeEmail(deref(u.Email))
	var errs core.Errors
	if !core.IsValidCNPJ(cnpj) {
		errs.Add("company.cnpj", "CNPJ inválido.")
	}
	if u.AcceptTerms == nil || !*u.AcceptTerms {
		errs.Add("user.acceptTerms", "É preciso aceitar os termos de uso.")
	}
	for _, message := range core.PolicyErrors(u.Password, email) {
		errs.Add("user.password", message)
	}
	taxRegime := "simples_nacional"
	if company.TaxRegime != nil {
		taxRegime = *company.TaxRegime
	}
	if !slices.Contains(taxRegimes, taxRegime) {
		errs.Add("company.taxRegime", "Regime tributário inválido.")
	}
	if err := errs.Check(); err != nil {
		return err
	}
	if err := h.app.DB.Global(ctx, func(db core.Querier) error {
		q := dbq.New(db)
		if found, err := q.CompanyExists(ctx, cnpj); err != nil {
			return core.DBErr(err)
		} else if found {
			// Also a company being deleted for inactivity: its CNPJ is free once it is gone
			return core.Conflict("company_already_registered", "Empresa já cadastrada.")
		}
		if found, err := q.UserExistsByEmail(ctx, email); err != nil {
			return core.DBErr(err)
		} else if found {
			return core.Conflict("email_already_registered", "E-mail já cadastrado.")
		}
		return nil
	}); err != nil {
		return err
	}
	userID := core.NewID()
	hash := h.app.Passwords.Hash(ctx, deref(u.Password))
	tx, err := core.Begin(ctx, h.app, cnpj, uuid.Nil)
	if err != nil {
		return err
	}
	defer tx.Close()
	q := dbq.New(tx)
	var companyEmail *string
	if company.Email != nil {
		companyEmail = new(string)
		*companyEmail = core.NormalizeEmail(*company.Email)
	}
	if err := q.InsertCompany(ctx, dbq.InsertCompanyParams{ID: cnpj, Now: &tx.Now, LegalName: deref(company.LegalName),
		TradeName: deref(company.TradeName), TaxRegime: taxRegime, StateRegistration: company.StateRegistration,
		Email: companyEmail, Phone: company.Phone, ZipCode: address.ZipCode, Street: address.Street,
		Number: address.Number, Complement: address.Complement, District: address.District, City: address.City,
		CityIbgeCode: address.CityIbgeCode, State: address.State, TermsVersion: ptr(termsVersion)}); err != nil {
		return core.DBErr(err)
	}
	if err := q.InsertUser(ctx, dbq.InsertUserParams{ID: userID, Now: &tx.Now, Name: deref(u.Name), Email: email,
		PasswordHash: hash, Phone: u.Phone, TermsAcceptedAt: &tx.Now}); err != nil {
		return core.DBErr(err)
	}
	// The free trial of the default plan (10 §3.3)
	if err := billing.Start(tx, cnpj, h.app.Settings.BillingTrialDays); err != nil {
		return err
	}
	if request.ReferralCode != nil {
		if err := billing.Refer(tx, cnpj, *request.ReferralCode); err != nil {
			return err
		}
	}
	tx.Auditing = false
	owner, err := Seed(tx, cnpj)
	if err != nil {
		return err
	}
	tx.Auditing = true
	if _, err := users.Create(tx, userID, []users.RoleRef{owner}, nil, true); err != nil {
		return err
	}
	if err := core.Enqueue(tx, cnpj, email, "welcome", map[string]string{"name": deref(u.Name),
		"company": deref(company.TradeName), "link": h.app.Settings.WebURL}); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	response, err := h.issueFor(c, userID, cnpj, nil)
	if err != nil {
		return err
	}
	return core.JSONStatus(c, 201, response)
}

// issueFor issues the tokens of the user in a new global transaction
func (h *handlers) issueFor(c fiber.Ctx, userID uuid.UUID, company string, family *uuid.UUID) (*core.Object, error) {
	tx, err := h.global(c, userID)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	u, err := userByID(tx, tx, userID, false)
	if err != nil {
		return nil, err
	}
	response, _, err := h.issue(tx, &u, company, family, clientOf(c))
	if err != nil {
		return nil, err
	}
	return response, tx.Commit()
}

type signinRequest struct {
	Email    *string `json:"email"`
	Password *string `json:"password"`
	TenantID *string `json:"tenantId"`
}

// signin is POST /v1/auth/signin: the e-mail and password give the tokens of a new session,
// in the company asked (tenantId) or the one chooseCompany picks.
//
// The answer must not tell whether the e-mail has an account: an unknown e-mail still hashes
// the password (MatchDummy), so it takes as long as a wrong password, and both answer
// invalid_credentials. maxFailedLogins wrong passwords in a row lock the account for 15
// minutes; the count is committed before the 401, so it survives the failure.
func (h *handlers) signin(c fiber.Ctx) error {
	ctx := c.Context()
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var request signinRequest
	if err := body.Parse("request", &request); err != nil {
		return err
	}
	var e core.Errors
	core.Check(&e, "email", text(request.Email), []core.Rule{core.NotBlank})
	core.Check(&e, "password", text(request.Password), []core.Rule{core.NotBlank})
	if err := e.Check(); err != nil {
		return err
	}
	password := *request.Password
	email := core.NormalizeEmail(*request.Email)
	now := core.Now()
	var found dbq.UserByEmailRow
	missing := false
	if err := h.app.DB.Global(ctx, func(db core.Querier) error {
		found, err = dbq.New(db).UserByEmail(ctx, email)
		if core.IsNoRows(err) {
			missing = true
			return nil
		}
		return core.DBErr(err)
	}); err != nil {
		return err
	}
	if missing {
		h.app.Passwords.MatchDummy(ctx, password)
		return invalidCredentials()
	}
	if found.LockedUntil != nil && found.LockedUntil.After(now) {
		return core.Unauthorized("account_locked",
			"Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos.")
	}
	matches := h.app.Passwords.Matches(ctx, password, found.PasswordHash)
	tx, err := h.global(c, found.ID)
	if err != nil {
		return err
	}
	defer tx.Close()
	u, err := userByID(tx, tx, found.ID, true)
	if err != nil {
		return err
	}
	// Again, now with the row locked: a burst of parallel requests all read "not locked" above,
	// and one of them locked the account while the others waited for the hash of the password
	if u.LockedUntil != nil && u.LockedUntil.After(now) {
		return core.Unauthorized("account_locked",
			"Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos.")
	}
	q := dbq.New(tx)
	if !matches {
		count, locked := u.FailedLoginCount+1, u.LockedUntil
		if count >= maxFailedLogins {
			count, locked = 0, ptr(now.Add(15*time.Minute))
			core.SecurityEvent(c, "account_locked", "userId", u.ID)
		}
		if err := q.RecordFailedLogin(ctx, dbq.RecordFailedLoginParams{FailedLoginCount: count, LockedUntil: locked,
			ID: u.ID}); err != nil {
			return core.DBErr(err)
		}
		if err := tx.Commit(); err != nil {
			return err
		}
		return invalidCredentials()
	}
	// A hash with other Argon2 parameters than today's (phcPrefix) is made again, now that the
	// password is known to be right
	if core.NeedsRehash(u.PasswordHash) {
		u.PasswordHash = h.app.Passwords.Hash(ctx, password)
	}
	// With the second factor, the password gives a challenge (mfa.go). The count of failures is
	// kept: it counts the wrong codes too, which the right password must not clear
	if u.MfaEnabled {
		if err := tx.X("update custom_user set password_hash = $2 where id = $1", u.ID, u.PasswordHash); err != nil {
			return err
		}
		if err := checkNotBlocked(tx, u.ID); err != nil {
			return err
		}
		response, err := h.challenge(u.ID, request.TenantID)
		if err != nil {
			return err
		}
		if err := tx.Commit(); err != nil {
			return err
		}
		return core.OK(c, response)
	}
	if err := q.RecordLogin(ctx, dbq.RecordLoginParams{PasswordHash: u.PasswordHash, LastLoginAt: &now, ID: u.ID}); err != nil {
		return core.DBErr(err)
	}
	// A blocked account learns it only with the right password
	if err := checkNotBlocked(tx, u.ID); err != nil {
		return err
	}
	company, err := chooseCompany(tx, &u, request.TenantID)
	if err != nil {
		return err
	}
	response, _, err := h.issue(tx, &u, company, nil, clientOf(c))
	if err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.OK(c, response)
}

// chooseCompany is the asked company, else the last one used, else the first by trade name
// (02 §5.4)
func chooseCompany(tx *core.Tx, u *user, tenant *string) (string, error) {
	list, err := dbq.New(tx).ActiveCompanies(tx.Ctx(), u.ID)
	if err != nil {
		return "", core.DBErr(err)
	}
	ids := []string{}
	for _, c := range list {
		ids = append(ids, c.ID)
	}
	if len(ids) == 0 {
		// A member of companies blocked by the platform is told so
		var blocked bool
		if err := tx.Row(`select exists (select 1 from public.user_company uc join public.company c on c.id = uc.company_id
			where uc.user_id = $1 and uc.status = 'active' and c.status = 'suspended')`, u.ID).Scan(&blocked); err != nil {
			return "", core.DBErr(err)
		}
		if blocked {
			return "", companyBlocked()
		}
		return "", core.Forbidden(core.Inactive, "Este usuário não tem acesso a nenhuma empresa ativa.")
	}
	if tenant != nil {
		if slices.Contains(ids, *tenant) {
			return *tenant, nil
		}
		return "", inactive()
	}
	if u.LastTenantID != nil && slices.Contains(ids, *u.LastTenantID) {
		return *u.LastTenantID, nil
	}
	return ids[0], nil
}

// ---- refresh token rotation and sessions

type refreshRequest struct {
	RefreshToken *string `json:"refreshToken"`
}

// refresh is POST /v1/auth/refresh: a refresh token for new tokens of the same session.
//
// The refresh tokens rotate: each is used once, and its use revokes it and issues the next
// of its family (the session, sid in the access token). The database keeps only their
// SHA-256 (OpaqueHash). A revoked token used again means two clients hold the same
// session, one of them maybe a thief, so the whole family is revoked (committed before the
// 401) and both must sign in again.
func (h *handlers) refresh(c fiber.Ctx) error {
	ctx := c.Context()
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var request refreshRequest
	if err := body.Parse("request", &request); err != nil {
		return err
	}
	var e core.Errors
	core.Check(&e, "refreshToken", text(request.RefreshToken), []core.Rule{core.NotBlank})
	if err := e.Check(); err != nil {
		return err
	}
	tx, err := h.global(c, uuid.Nil)
	if err != nil {
		return err
	}
	defer tx.Close()
	q := dbq.New(tx)
	token, err := q.RefreshByHash(ctx, core.OpaqueHash(*request.RefreshToken))
	if core.IsNoRows(err) {
		return invalidRefresh()
	}
	if err != nil {
		return core.DBErr(err)
	}
	if token.RevokedAt != nil {
		// Reuse of a rotated token: it may have been stolen, so the session ends
		core.SecurityEvent(c, "refresh_token_reuse", "userId", token.UserID)
		if err := q.RevokeFamily(ctx, token.FamilyID); err != nil {
			return core.DBErr(err)
		}
		if err := tx.Commit(); err != nil {
			return err
		}
		return invalidRefresh()
	}
	if !token.ExpiresAt.After(core.Now()) {
		return core.Unauthorized("token_expired", "Sessão expirada. Entre de novo.")
	}
	if err := q.RevokeRefreshToken(ctx, token.ID); err != nil {
		return core.DBErr(err)
	}
	u, err := userByID(tx, tx, token.UserID, false)
	if err != nil {
		return err
	}
	response, next, err := h.issue(tx, &u, token.CompanyID, &token.FamilyID, clientOf(c))
	if err != nil {
		return err
	}
	if err := q.SetReplacedBy(ctx, dbq.SetReplacedByParams{ReplacedBy: &next, ID: token.ID}); err != nil {
		return core.DBErr(err)
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.OK(c, response)
}

type signoutRequest struct {
	RefreshToken *string `json:"refreshToken"`
	AllDevices   *bool   `json:"allDevices"`
}

// signout is POST /v1/auth/signout: ends the session of the access token, or the one of the
// refresh token given (when it is the caller's), or with allDevices every session of the
// user. The access tokens already issued stay valid until they expire (15 min): the API
// checks their signature, not the sessions.
func (h *handlers) signout(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var request signoutRequest
	if err := body.ParseOptional(&request); err != nil {
		return err
	}
	tx, err := h.global(c, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	q := dbq.New(tx)
	if request.AllDevices != nil && *request.AllDevices {
		if err := revokeUser(tx, caller.UserID, nil); err != nil {
			return err
		}
	} else {
		family := caller.SessionID
		if request.RefreshToken != nil {
			found, err := q.RefreshOwner(ctx, core.OpaqueHash(*request.RefreshToken))
			if err != nil && !core.IsNoRows(err) {
				return core.DBErr(err)
			}
			if err == nil && found.UserID == caller.UserID {
				family = &found.FamilyID
			}
		}
		if family != nil {
			if err := q.RevokeFamily(ctx, *family); err != nil {
				return core.DBErr(err)
			}
		}
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.NoContent(c)
}

// sessions is GET /v1/auth/sessions: the live sessions (refresh families) of the user, in
// every company, with current marking the one of the access token
func (h *handlers) sessions(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	var rows []dbq.SessionsRow
	if err := h.app.DB.Global(ctx, func(db core.Querier) error {
		rows, err = dbq.New(db).Sessions(ctx, caller.UserID)
		return core.DBErr(err)
	}); err != nil {
		return err
	}
	list := []any{}
	for _, r := range rows {
		current := caller.SessionID != nil && *caller.SessionID == r.FamilyID
		list = append(list, core.Obj("familyId", r.FamilyID.String(), "companyId", r.CompanyID,
			"companyName", r.TradeName, "startedAt", core.Instant(r.StartedAt), "lastUsedAt", core.Instant(r.CreatedAt),
			"expiresAt", core.Instant(r.ExpiresAt), "userAgent", r.UserAgent, "ip", r.Ip, "current", current))
	}
	return core.OK(c, list)
}

// endSession is DELETE /v1/auth/sessions/{familyId}: ends one session of the user (404 for a
// session of someone else, or one already ended)
func (h *handlers) endSession(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	family, err := core.PathID(c, "familyId")
	if err != nil {
		return err
	}
	tx, err := h.global(c, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	q := dbq.New(tx)
	live, err := q.LiveSession(ctx, dbq.LiveSessionParams{UserID: caller.UserID, FamilyID: family})
	if err != nil {
		return core.DBErr(err)
	}
	if !live {
		return core.NotFound()
	}
	if err := q.RevokeFamily(ctx, family); err != nil {
		return core.DBErr(err)
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.NoContent(c)
}

type switchRequest struct {
	TenantID *string `json:"tenantId"`
}

// switchTenant is POST /v1/auth/switch-tenant: the tokens of a new session in another company
// of the user, ending the session of the current one. An access token carries one company
// (tid), so changing company means new tokens; issue refuses a company where the user has no
// active membership.
func (h *handlers) switchTenant(c fiber.Ctx) error {
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var request switchRequest
	if err := body.Parse("request", &request); err != nil {
		return err
	}
	var e core.Errors
	core.Check(&e, "tenantId", text(request.TenantID), []core.Rule{core.NotBlank})
	if err := e.Check(); err != nil {
		return err
	}
	tx, err := h.global(c, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	if caller.SessionID == nil {
		return core.Unauthorized("token_invalid", "Sessão inválida.")
	}
	var live bool
	if err := tx.Row("select exists (select 1 from refresh_token where user_id = $1 and family_id = $2 and revoked_at is null and expires_at > $3)",
		caller.UserID, *caller.SessionID, tx.Now).Scan(&live); err != nil {
		return core.DBErr(err)
	}
	if !live {
		return core.Unauthorized("token_invalid", "Sessão encerrada.")
	}
	u, err := userByID(tx, tx, caller.UserID, false)
	if err != nil {
		return err
	}
	tenant := *request.TenantID
	// Not the shape of a CNPJ: no such company
	if err := core.CheckTenant(tenant); err != nil {
		return inactive()
	}
	response, _, err := h.issue(tx, &u, tenant, nil, clientOf(c))
	if err != nil {
		return err
	}
	if caller.SessionID != nil {
		if err := dbq.New(tx).RevokeFamily(tx.Ctx(), *caller.SessionID); err != nil {
			return core.DBErr(err)
		}
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.OK(c, response)
}

// ---- passwords

// checkPolicy is the password policy (02 §5.2: 8 to 128 characters, a letter and a number, not
// the e-mail) as a 422 on field
func checkPolicy(field, password, email string) error {
	if errs := core.PolicyErrors(&password, email); len(errs) > 0 {
		return core.Validation(map[string][]string{field: errs})
	}
	return nil
}

type changePasswordRequest struct {
	CurrentPassword *string `json:"currentPassword"`
	NewPassword     *string `json:"newPassword"`
}

// changePassword is POST /v1/auth/change-password: with the current password, a new one.
// The other sessions of the user end; the one making the change stays signed in.
func (h *handlers) changePassword(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var request changePasswordRequest
	if err := body.Parse("request", &request); err != nil {
		return err
	}
	var e core.Errors
	core.Check(&e, "currentPassword", text(request.CurrentPassword), []core.Rule{core.NotNull})
	core.Check(&e, "newPassword", text(request.NewPassword), []core.Rule{core.NotNull})
	if err := e.Check(); err != nil {
		return err
	}
	tx, err := h.global(c, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	u, err := userByID(tx, tx, caller.UserID, true)
	if err != nil {
		return err
	}
	if !h.app.Passwords.Matches(ctx, *request.CurrentPassword, u.PasswordHash) {
		return core.Invalid("currentPassword", "Senha atual incorreta.")
	}
	if err := checkPolicy("newPassword", *request.NewPassword, u.Email); err != nil {
		return err
	}
	if err := dbq.New(tx).ChangePassword(ctx, dbq.ChangePasswordParams{
		PasswordHash: h.app.Passwords.Hash(ctx, *request.NewPassword), ID: u.ID}); err != nil {
		return core.DBErr(err)
	}
	if err := revokeUser(tx, u.ID, caller.SessionID); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.NoContent(c)
}

type recoverRequest struct {
	Email *string `json:"email"`
}

// recoverPassword is always accepted, so the answer does not tell whether the e-mail has an
// account
func (h *handlers) recoverPassword(c fiber.Ctx) error {
	ctx := c.Context()
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var request recoverRequest
	if err := body.Parse("request", &request); err != nil {
		return err
	}
	var e core.Errors
	core.Check(&e, "email", text(request.Email), []core.Rule{core.NotBlank, core.Email})
	if err := e.Check(); err != nil {
		return err
	}
	email := core.NormalizeEmail(*request.Email)
	tx, err := h.global(c, uuid.Nil)
	if err != nil {
		return err
	}
	defer tx.Close()
	q := dbq.New(tx)
	u, err := q.UserByEmail(ctx, email)
	if err != nil && !core.IsNoRows(err) {
		return core.DBErr(err)
	}
	// One e-mail per account every recoverEvery: the rate limit of the CDN is by IP, and without
	// this anyone could fill the mailbox of a user (and the reputation of the domain) from many
	// addresses. The answer is the same 202
	if err == nil {
		var recent bool
		if err := tx.Row(`select exists (select 1 from password_reset_token
			where user_id = $1 and used_at is null and created_at > $2)`, u.ID, tx.Now.Add(-recoverEvery)).Scan(&recent); err != nil {
			return core.DBErr(err)
		}
		if recent {
			return core.Status(c, 202)
		}
		token := core.OpaqueToken()
		minutes := h.app.Settings.PasswordResetTTLMinutes
		if err := q.InsertPasswordReset(ctx, dbq.InsertPasswordResetParams{ID: core.NewID(), UserID: u.ID,
			TokenHash: core.OpaqueHash(token), ExpiresAt: tx.Now.Add(time.Duration(minutes) * time.Minute),
			Ip: clientOf(c).ip, CreatedAt: tx.Now}); err != nil {
			return core.DBErr(err)
		}
		if err := core.Enqueue(tx, "", u.Email, "reset_password", map[string]string{"name": u.Name,
			"link":    h.app.Settings.WebURL + "/auth/change-password?token=" + token,
			"minutes": strconv.FormatInt(minutes, 10)}); err != nil {
			return err
		}
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.Status(c, 202)
}

type resetPasswordRequest struct {
	Token       *string `json:"token"`
	NewPassword *string `json:"newPassword"`
}

// resetPassword ends every session: whoever had the old password is signed out
func (h *handlers) resetPassword(c fiber.Ctx) error {
	ctx := c.Context()
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var request resetPasswordRequest
	if err := body.Parse("request", &request); err != nil {
		return err
	}
	var e core.Errors
	core.Check(&e, "token", text(request.Token), []core.Rule{core.NotBlank})
	core.Check(&e, "newPassword", text(request.NewPassword), []core.Rule{core.NotNull})
	if err := e.Check(); err != nil {
		return err
	}
	tx, err := h.global(c, uuid.Nil)
	if err != nil {
		return err
	}
	defer tx.Close()
	q := dbq.New(tx)
	reset, err := q.PasswordResetByHash(ctx, core.OpaqueHash(*request.Token))
	if core.IsNoRows(err) {
		return core.Invalid("token", "Link inválido ou expirado.")
	}
	if err != nil {
		return core.DBErr(err)
	}
	u, err := userByID(tx, tx, reset.UserID, true)
	if err != nil {
		return err
	}
	if err := checkPolicy("newPassword", *request.NewPassword, u.Email); err != nil {
		return err
	}
	if err := q.ResetPassword(ctx, dbq.ResetPasswordParams{PasswordHash: h.app.Passwords.Hash(ctx, *request.NewPassword),
		ID: u.ID}); err != nil {
		return core.DBErr(err)
	}
	if err := q.UsePasswordReset(ctx, reset.ID); err != nil {
		return core.DBErr(err)
	}
	if err := tx.X("update password_reset_token set used_at = $1 where user_id = $2 and used_at is null",
		tx.Now, u.ID); err != nil {
		return err
	}
	if err := revokeUser(tx, u.ID, nil); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.NoContent(c)
}

// ---- profile

func (h *handlers) meResponse(c fiber.Ctx, caller *core.Caller) (*core.Object, error) {
	ctx := c.Context()
	company, err := caller.Company()
	if err != nil {
		return nil, err
	}
	if caller.MembershipID == nil {
		return nil, core.Unauthorized("token_invalid", "Token de acesso inválido ou expirado.")
	}
	access, err := h.app.Accesses.Load(ctx, h.app.DB, company, *caller.MembershipID)
	if err != nil {
		return nil, err
	}
	var response *core.Object
	err = h.app.DB.Global(ctx, func(db core.Querier) error {
		q := dbq.New(db)
		u, err := q.UserByID(ctx, caller.UserID)
		if err != nil {
			return core.DBErr(err)
		}
		row, err := q.CompanyByID(ctx, company)
		if core.IsNoRows(err) {
			return inactive()
		}
		if err != nil {
			return core.DBErr(err)
		}
		list, err := q.ActiveCompanies(ctx, caller.UserID)
		if err != nil {
			return core.DBErr(err)
		}
		stores := []any{}
		for _, s := range access.StoreIDs {
			stores = append(stores, s.String())
		}
		response = core.Obj("user", h.userView(ctx, &u), "company", h.companyView(ctx, &row), "roles", access.Roles,
			"permissions", access.VisiblePermissions(), "stores", stores, "companies", companiesView(list))
		return nil
	})
	return response, err
}

func (h *handlers) me(c fiber.Ctx) error {
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	response, err := h.meResponse(c, caller)
	if err != nil {
		return err
	}
	return core.OK(c, response)
}

type updateMeRequest struct {
	Name   *string `json:"name"`
	Phone  *string `json:"phone"`
	Locale *string `json:"locale"`
}

func (h *handlers) updateMe(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var request updateMeRequest
	if err := body.Parse("request", &request); err != nil {
		return err
	}
	var e core.Errors
	core.Check(&e, "name", text(request.Name), notBlank255)
	core.Check(&e, "phone", text(request.Phone), max30)
	core.Check(&e, "locale", text(request.Locale), []core.Rule{core.Max(10)})
	if err := e.Check(); err != nil {
		return err
	}
	if err := h.app.DB.Global(ctx, func(db core.Querier) error {
		return core.DBErr(dbq.New(db).UpdateMe(ctx, dbq.UpdateMeParams{Name: *request.Name, Phone: request.Phone,
			Locale: request.Locale, ID: caller.UserID}))
	}); err != nil {
		return err
	}
	response, err := h.meResponse(c, caller)
	if err != nil {
		return err
	}
	return core.OK(c, response)
}

// replaceAvatar keeps the avatar in users/{userId}/avatar: the user is global, so the key
// has no company prefix
func (h *handlers) replaceAvatar(c fiber.Ctx, userID uuid.UUID, data []byte) error {
	ctx := c.Context()
	return h.app.Images.Replace(ctx, "users/"+userID.String()+"/avatar", data, func(key *string) (*string, error) {
		tx, err := h.global(c, userID)
		if err != nil {
			return nil, err
		}
		defer tx.Close()
		q := dbq.New(tx)
		previous, err := q.AvatarForUpdate(ctx, userID)
		if err != nil {
			return nil, core.DBErr(err)
		}
		if err := q.SetAvatar(ctx, dbq.SetAvatarParams{AvatarPath: key, ID: userID}); err != nil {
			return nil, core.DBErr(err)
		}
		return previous, tx.Commit()
	})
}

func (h *handlers) putAvatar(c fiber.Ctx) error {
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	data, _, err := core.Upload(c)
	if err != nil {
		return err
	}
	if err := h.app.Images.CheckSize(len(data)); err != nil {
		return err
	}
	if err := h.replaceAvatar(c, caller.UserID, data); err != nil {
		return err
	}
	response, err := h.meResponse(c, caller)
	if err != nil {
		return err
	}
	return core.OK(c, response)
}

func (h *handlers) deleteAvatar(c fiber.Ctx) error {
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	if err := h.replaceAvatar(c, caller.UserID, nil); err != nil {
		return err
	}
	return core.NoContent(c)
}

// replaceLogo keeps the logo in {companyId}/company/logo; the company lives in the global
// tables
func (h *handlers) replaceLogo(c fiber.Ctx, company string, data []byte) error {
	ctx := c.Context()
	return h.app.Images.Replace(ctx, company+"/company/logo", data, func(key *string) (*string, error) {
		tx, err := h.global(c, uuid.Nil)
		if err != nil {
			return nil, err
		}
		defer tx.Close()
		q := dbq.New(tx)
		previous, err := q.LogoForUpdate(ctx, company)
		if err != nil {
			return nil, core.DBErr(err)
		}
		if err := q.SetLogo(ctx, dbq.SetLogoParams{LogoPath: key, ID: company}); err != nil {
			return nil, core.DBErr(err)
		}
		return previous, tx.Commit()
	})
}

func (h *handlers) putLogo(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	data, _, err := core.Upload(c)
	if err != nil {
		return err
	}
	if err := caller.Require("company.update"); err != nil {
		return err
	}
	if err := h.app.Images.CheckSize(len(data)); err != nil {
		return err
	}
	company, err := caller.Company()
	if err != nil {
		return err
	}
	if err := h.replaceLogo(c, company, data); err != nil {
		return err
	}
	var row dbq.CompanyByIDRow
	if err := h.app.DB.Global(ctx, func(db core.Querier) error {
		row, err = dbq.New(db).CompanyByID(ctx, company)
		if core.IsNoRows(err) {
			return core.NotFound()
		}
		return core.DBErr(err)
	}); err != nil {
		return err
	}
	return core.OK(c, h.companyView(ctx, &row))
}

func (h *handlers) deleteLogo(c fiber.Ctx) error {
	_, company, err := h.app.Start(c, "company.update")
	if err != nil {
		return err
	}
	if err := h.replaceLogo(c, company, nil); err != nil {
		return err
	}
	return core.NoContent(c)
}

// ---- invitations (the public side; /v1/users/invitations creates them)

func (h *handlers) pending(c fiber.Ctx, db core.Querier) (*dbq.PendingInvitationRow, error) {
	row, err := dbq.New(db).PendingInvitation(c.Context(), core.OpaqueHash(c.Params("token")))
	if core.IsNoRows(err) {
		return nil, core.NotFound()
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	return &row, nil
}

func (h *handlers) invitation(c fiber.Ctx) error {
	ctx := c.Context()
	var response *core.Object
	err := h.app.DB.Global(ctx, func(db core.Querier) error {
		inv, err := h.pending(c, db)
		if err != nil {
			return err
		}
		q := dbq.New(db)
		company, err := q.CompanyByID(ctx, inv.CompanyID)
		if core.IsNoRows(err) {
			return core.NotFound()
		}
		if err != nil {
			return core.DBErr(err)
		}
		hasAccount, err := q.UserExistsByEmail(ctx, inv.Email)
		if err != nil {
			return core.DBErr(err)
		}
		response = core.Obj("companyName", company.TradeName, "email", inv.Email, "hasAccount", hasAccount,
			"expiresAt", core.Instant(inv.ExpiresAt))
		return nil
	})
	if err != nil {
		return err
	}
	return core.OK(c, response)
}

type acceptRequest struct {
	Name     *string `json:"name"`
	Password *string `json:"password"`
}

// accept: without an account, name and password create one. With an account, the caller
// must be signed in as that user or give its password.
func (h *handlers) accept(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.MaybeAuthenticate(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var request acceptRequest
	if err := body.ParseOptional(&request); err != nil {
		return err
	}
	var inv *dbq.PendingInvitationRow
	var existing *dbq.UserByEmailRow
	if err := h.app.DB.Global(ctx, func(db core.Querier) error {
		if inv, err = h.pending(c, db); err != nil {
			return err
		}
		u, err := dbq.New(db).UserByEmail(ctx, inv.Email)
		if err == nil {
			existing = &u
		} else if !core.IsNoRows(err) {
			return core.DBErr(err)
		}
		return nil
	}); err != nil {
		return err
	}
	var signedIn *uuid.UUID
	if caller != nil {
		signedIn = &caller.UserID
	}
	var userID uuid.UUID
	var newHash string
	// An existing user who proves the password, not the session, passes the second factor too
	byPassword := false
	if existing == nil {
		var errs core.Errors
		if request.Name == nil || strings.TrimSpace(*request.Name) == "" {
			errs.Add("name", "Informe o nome.")
		}
		for _, message := range core.PolicyErrors(request.Password, inv.Email) {
			errs.Add("password", message)
		}
		if err := errs.Check(); err != nil {
			return err
		}
		userID = core.NewID()
		newHash = h.app.Passwords.Hash(ctx, *request.Password)
	} else {
		byPassword = signedIn == nil || *signedIn != existing.ID
		if byPassword {
			if request.Password == nil || !h.app.Passwords.Matches(ctx, *request.Password, existing.PasswordHash) {
				return invalidCredentials()
			}
		}
		member := false
		if err := h.app.DB.Global(ctx, func(db core.Querier) error {
			member, err = dbq.New(db).UserInCompany(ctx, dbq.UserInCompanyParams{UserID: existing.ID, CompanyID: inv.CompanyID})
			return core.DBErr(err)
		}); err != nil {
			return err
		}
		if member {
			return core.Conflict("duplicate", "Você já faz parte desta empresa.")
		}
		userID = existing.ID
	}
	actor := uuid.Nil
	if signedIn != nil {
		actor = *signedIn
	}
	tx, err := core.Begin(ctx, h.app, inv.CompanyID, actor)
	if err != nil {
		return err
	}
	defer tx.Close()
	q := dbq.New(tx)
	if newHash != "" {
		if err := q.InsertUser(ctx, dbq.InsertUserParams{ID: userID, Now: &tx.Now, Name: strings.TrimSpace(*request.Name),
			Email: inv.Email, PasswordHash: newHash}); err != nil {
			return core.DBErr(err)
		}
	}
	status, err := q.InvitationStatusForUpdate(ctx, inv.ID)
	if err != nil {
		return core.DBErr(err)
	}
	if status != "pending" {
		return core.NotFound()
	}
	if err := q.AcceptInvitation(ctx, dbq.AcceptInvitationParams{AcceptedAt: &tx.Now, AcceptedUserID: &userID,
		ID: inv.ID}); err != nil {
		return core.DBErr(err)
	}
	roles, err := users.ExistingRoles(ctx, tx, inv.RoleIds)
	if err != nil {
		return err
	}
	stores, err := users.ExistingStores(ctx, tx, inv.StoreIds)
	if err != nil {
		return err
	}
	if _, err := users.Create(tx, userID, roles, stores, false); err != nil {
		return err
	}
	// The invitation counted already; a plan changed since may no longer fit it
	if err := billing.CheckUsers(tx); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	h.app.Accesses.Invalidate()
	if byPassword {
		var mfa bool
		if err := h.app.DB.Global(ctx, func(db core.Querier) error {
			return core.DBErr(db.QueryRow(ctx, "select totp_enabled_at is not null from custom_user where id = $1", userID).Scan(&mfa))
		}); err != nil {
			return err
		}
		if mfa {
			response, err := h.challenge(userID, &inv.CompanyID)
			if err != nil {
				return err
			}
			return core.OK(c, response)
		}
	}
	response, err := h.issueFor(c, userID, inv.CompanyID, nil)
	if err != nil {
		return err
	}
	return core.OK(c, response)
}
