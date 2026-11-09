// Package auth is the authentication and the account (02 §5.4, 04 §3). Access tokens are JWTs
// of 15 min with the company (tid), the membership (mid) and the session (sid); refresh
// tokens are opaque and rotate. The company rows (the seed and the owner membership at
// signup, the new member when accepting) are written as that company (app.tenant_id, so
// they take its tenant_id), in the same transaction as the global rows.
//
// Every time tokens are issued the company is marked as in use (company.last_access_at),
// which resets the countdown of its deletion for inactivity (tenancy/retention.go).
//
// Writes that must survive a failure answered right after them (a lockout, the revocation
// of a reused refresh family) commit before the problem is answered.
package auth

import (
	"context"
	"net"
	"net/http"
	"slices"
	"strconv"
	"strings"
	"time"
	"unicode/utf8"

	"github.com/danielgtaylor/huma/v2"
	"github.com/google/uuid"
	"github.com/labstack/echo/v5"

	"decisao/internal/core"
	"decisao/internal/dbq"
	"decisao/internal/users"
)

const (
	maxFailedLogins = 5
	// Version of the terms of use and privacy policy accepted at signup (01 §7)
	termsVersion = "1"
)

var taxRegimes = []string{"mei", "simples_nacional", "simples_excesso", "lucro_presumido", "lucro_real"}

type handlers struct{ app *core.App }

func Routes(app *core.App, api huma.API) {
	h := &handlers{app: app}
	const base, tag = "/v1/auth", "Auth"
	op := core.Op
	public := func(o *huma.Operation) { o.Errors = append(o.Errors, http.StatusUnauthorized) }
	signed := core.Auth("")
	status := func(code int) func(*huma.Operation) { return func(o *huma.Operation) { o.DefaultStatus = code } }
	huma.Register(api, op(http.MethodPost, base+"/signup", "signup", tag,
		"Cria a empresa com o proprietário e entra", core.Answers(http.StatusConflict), status(http.StatusCreated)), h.signup)
	huma.Register(api, op(http.MethodPost, base+"/signin", "signin", tag,
		"Entra com e-mail e senha (5 erros bloqueiam por 15 minutos)", public, core.Answers(http.StatusForbidden)), h.signin)
	huma.Register(api, op(http.MethodPost, base+"/refresh", "refresh", tag,
		"Troca o refreshToken por tokens novos; o usado não vale mais", public, core.Answers(http.StatusForbidden)), h.refresh)
	core.RegisterOptional(api, op(http.MethodPost, base+"/signout", "signout", tag,
		"Sai: desta sessão, da do refreshToken, ou de todas (allDevices)", signed, status(http.StatusNoContent),
		core.Accepts(core.SchemaOf(api, SignOutRequest{}), false)), h.signout)
	huma.Register(api, op(http.MethodPost, base+"/recover-password", "recover-password", tag,
		"Envia o link de troca de senha; aceito sempre, exista a conta ou não", status(http.StatusAccepted)), h.recoverPassword)
	huma.Register(api, op(http.MethodPost, base+"/reset-password", "reset-password", tag,
		"Troca a senha pelo link e encerra todas as sessões", status(http.StatusNoContent)), h.resetPassword)
	huma.Register(api, op(http.MethodPost, base+"/change-password", "change-password", tag,
		"Troca a senha e encerra as outras sessões", signed, status(http.StatusNoContent)), h.changePassword)
	huma.Register(api, op(http.MethodGet, base+"/me", "get-me", tag,
		"O usuário, a empresa, os perfis, as permissões e as lojas da sessão", signed), h.me)
	huma.Register(api, op(http.MethodPut, base+"/me", "put-me", tag, "Altera o nome, o telefone e o idioma", signed), h.updateMe)
	core.RegisterUpload(api, op(http.MethodPut, base+"/me/avatar", "put-avatar", tag, "Troca a foto do usuário", signed),
		h.putAvatar)
	huma.Register(api, op(http.MethodDelete, base+"/me/avatar", "delete-avatar", tag, "Remove a foto do usuário", signed,
		status(http.StatusNoContent)), h.deleteAvatar)
	huma.Register(api, op(http.MethodPost, base+"/switch-tenant", "switch-tenant", tag,
		"Troca de empresa: tokens novos na empresa dada", signed, core.Answers(http.StatusForbidden)), h.switchTenant)
	huma.Register(api, op(http.MethodGet, base+"/sessions", "list-sessions", tag, "As sessões abertas do usuário", signed),
		h.sessions)
	huma.Register(api, op(http.MethodDelete, base+"/sessions/{familyId}", "delete-sessions", tag, "Encerra uma sessão",
		signed, core.Answers(http.StatusNotFound), status(http.StatusNoContent)), h.endSession)
	huma.Register(api, op(http.MethodGet, base+"/invitations/{token}", "get-invitations", tag,
		"O convite do link: a empresa, o e-mail e se ele já tem conta", core.Answers(http.StatusNotFound)), h.invitation)
	core.RegisterOptional(api, op(http.MethodPost, base+"/invitations/{token}/accept", "accept-invitations", tag,
		"Aceita o convite: sem conta, name e password a criam; com conta, a sessão do usuário ou a sua senha",
		public, core.Answers(http.StatusNotFound, http.StatusConflict), core.Accepts(core.SchemaOf(api, AcceptInvitationRequest{}), false),
		func(o *huma.Operation) {
			o.Security = []map[string][]string{{}, {core.Bearer: {}}}
		}), h.accept)
	huma.Register(api, op(http.MethodPut, "/v1/companies/current/logo", "put-logo-companies", "Companies",
		"Troca o logo da empresa", core.Auth("company.update"), core.Answers(http.StatusNotFound)), h.putLogo)
	huma.Register(api, op(http.MethodDelete, "/v1/companies/current/logo", "delete-logo-companies", "Companies",
		"Remove o logo da empresa", core.Auth("company.update"), status(http.StatusNoContent)), h.deleteLogo)
}

// client is where a request comes from, kept with its session
type client struct{ ip, userAgent *string }

func clientOf(c *echo.Context) client {
	var cl client
	r := c.Request()
	ip := ""
	if forwarded := r.Header.Get("X-Forwarded-For"); forwarded != "" {
		ip = strings.TrimSpace(strings.Split(forwarded, ",")[0])
	}
	if ip == "" {
		if host, _, err := net.SplitHostPort(r.RemoteAddr); err == nil {
			ip = host
		}
	}
	if ip != "" {
		ip = truncate(ip, 45)
		cl.ip = &ip
	}
	if agent := r.Header.Get("User-Agent"); agent != "" {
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

func urlOf(v any) *string {
	if text, ok := v.(string); ok {
		return &text
	}
	return nil
}

// UserView is the user of a session
type UserView struct {
	ID             uuid.UUID `json:"id"`
	Name           string    `json:"name"`
	Email          string    `json:"email"`
	Phone          *string   `json:"phone"`
	Locale         string    `json:"locale"`
	AvatarURL      *string   `json:"avatarUrl"`
	AvatarThumbURL *string   `json:"avatarThumbUrl"`
}

func (h *handlers) userView(u *user) UserView {
	images := h.app.Images
	return UserView{ID: u.ID, Name: u.Name, Email: u.Email, Phone: u.Phone, Locale: u.Locale,
		AvatarURL: urlOf(images.URL(u.AvatarPath)), AvatarThumbURL: urlOf(images.ThumbnailURL(u.AvatarPath))}
}

// CompanyView is the company of a session
type CompanyView struct {
	ID           string  `json:"id" doc:"O CNPJ, só os dígitos"`
	CNPJ         string  `json:"cnpj"`
	LegalName    string  `json:"legalName"`
	TradeName    string  `json:"tradeName"`
	LogoURL      *string `json:"logoUrl"`
	LogoThumbURL *string `json:"logoThumbUrl"`
}

func (h *handlers) companyView(c *dbq.CompanyByIDRow) CompanyView {
	images := h.app.Images
	return CompanyView{ID: c.ID, CNPJ: c.ID, LegalName: c.LegalName, TradeName: c.TradeName,
		LogoURL: urlOf(images.URL(c.LogoPath)), LogoThumbURL: urlOf(images.ThumbnailURL(c.LogoPath))}
}

// CompanyOption is a company the user can switch to
type CompanyOption struct {
	TenantID  string   `json:"tenantId"`
	CNPJ      string   `json:"cnpj"`
	TradeName string   `json:"tradeName"`
	Roles     []string `json:"roles"`
}

func companiesView(list []dbq.ActiveCompaniesRow) []CompanyOption {
	out := []CompanyOption{}
	for _, c := range list {
		roles := c.Roles
		if roles == nil {
			roles = []string{}
		}
		out = append(out, CompanyOption{TenantID: c.ID, CNPJ: c.ID, TradeName: c.TradeName, Roles: roles})
	}
	return out
}

func inactive() error {
	return core.Forbidden(core.Inactive, "O acesso a esta empresa está suspenso.")
}

func invalidCredentials() error {
	return core.Unauthorized("invalid_credentials", "E-mail ou senha inválidos.")
}

func invalidRefresh() error {
	return core.Unauthorized("token_invalid", "Sessão inválida. Entre de novo.")
}

// global is a transaction of the global tables
func (h *handlers) global(ctx context.Context, actor uuid.UUID) (*core.Tx, error) {
	return core.Begin(ctx, h.app, "", actor)
}

// AuthResponse is the tokens of a session and what it may do
type AuthResponse struct {
	AccessToken           string          `json:"accessToken" doc:"JWT de 15 minutos, no Authorization: Bearer"`
	AccessTokenExpiresAt  string          `json:"accessTokenExpiresAt" format:"date-time"`
	RefreshToken          string          `json:"refreshToken" doc:"Opaco; troca-se em /v1/auth/refresh, uma vez"`
	RefreshTokenExpiresAt string          `json:"refreshTokenExpiresAt" format:"date-time"`
	User                  UserView        `json:"user"`
	Company               CompanyView     `json:"company"`
	Roles                 []string        `json:"roles"`
	Permissions           []string        `json:"permissions"`
	Companies             []CompanyOption `json:"companies"`
}

// issue makes the tokens of the user in the company, in tx; family nil starts a new
// session. Answers the AuthResponse and the id of the refresh token row.
func (h *handlers) issue(tx *core.Tx, u *user, company string, family *uuid.UUID, cl client) (*AuthResponse, uuid.UUID, error) {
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
	if core.IsNoRows(err) || err == nil && row.Status != "active" {
		return nil, uuid.Nil, inactive()
	}
	if err != nil {
		return nil, uuid.Nil, core.DBErr(err)
	}
	// The rows of the company, for its access (row level security); the global tables stay
	// visible with it
	if err := core.CheckTenant(company); err != nil {
		return nil, uuid.Nil, err
	}
	if err := tx.X("select set_config('app.tenant_id', $1, true)", company); err != nil {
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
	response := &AuthResponse{AccessToken: token, AccessTokenExpiresAt: core.Instant(accessExpires),
		RefreshToken: refresh, RefreshTokenExpiresAt: core.Instant(refreshExpires), User: h.userView(u),
		Company: h.companyView(&row), Roles: orEmpty(access.Roles), Permissions: orEmpty(access.VisiblePermissions()),
		Companies: companiesView(list)}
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

func orEmpty(list []string) []string {
	if list == nil {
		return []string{}
	}
	return list
}

func deref(p *string) string {
	if p == nil {
		return ""
	}
	return *p
}

// ---- signup and signin

type SignUpUser struct {
	Name        *string `json:"name"`
	Email       *string `json:"email"`
	Password    *string `json:"password"`
	Phone       *string `json:"phone,omitempty"`
	AcceptTerms *bool   `json:"acceptTerms,omitempty" doc:"Os termos de uso e a política de privacidade; obrigatório true"`
}

type SignUpAddress struct {
	ZipCode      *string `json:"zipCode,omitempty"`
	Street       *string `json:"street,omitempty"`
	Number       *string `json:"number,omitempty"`
	Complement   *string `json:"complement,omitempty"`
	District     *string `json:"district,omitempty"`
	City         *string `json:"city,omitempty"`
	CityIbgeCode *string `json:"cityIbgeCode,omitempty"`
	State        *string `json:"state,omitempty"`
}

type SignUpCompany struct {
	CNPJ              *string        `json:"cnpj"`
	LegalName         *string        `json:"legalName"`
	TradeName         *string        `json:"tradeName"`
	TaxRegime         *string        `json:"taxRegime,omitempty"`
	StateRegistration *string        `json:"stateRegistration,omitempty"`
	Email             *string        `json:"email,omitempty"`
	Phone             *string        `json:"phone,omitempty"`
	Address           *SignUpAddress `json:"address,omitempty"`
}

type SignUpRequest struct {
	User    *SignUpUser    `json:"user"`
	Company *SignUpCompany `json:"company"`
}

var (
	notBlank255 = []core.Rule{core.NotBlank, core.Max(255)}
	max255      = []core.Rule{core.Max(255)}
	max30       = []core.Rule{core.Max(30)}
)

func (r *SignUpRequest) check() error {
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

type signupInput struct {
	core.Request
	Body SignUpRequest
}

func (h *handlers) signup(ctx context.Context, in *signupInput) (*core.Out[*AuthResponse], error) {
	request := in.Body
	if err := request.check(); err != nil {
		return nil, err
	}
	u, company := request.User, request.Company
	address := company.Address
	if address == nil {
		address = &SignUpAddress{}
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
		return nil, err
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
		return nil, err
	}
	userID := core.NewID()
	hash := h.app.Passwords.Hash(ctx, deref(u.Password))
	tx, err := core.Begin(ctx, h.app, cnpj, uuid.Nil)
	if err != nil {
		return nil, err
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
		return nil, core.DBErr(err)
	}
	if err := q.InsertUser(ctx, dbq.InsertUserParams{ID: userID, Now: &tx.Now, Name: deref(u.Name), Email: email,
		PasswordHash: hash, Phone: u.Phone, TermsAcceptedAt: &tx.Now}); err != nil {
		return nil, core.DBErr(err)
	}
	// The transaction is of the new company (app.tenant_id): its rows take its id
	tx.Auditing = false
	owner, err := Seed(tx, cnpj)
	if err != nil {
		return nil, err
	}
	tx.Auditing = true
	if _, err := users.Create(tx, userID, []users.RoleRef{owner}, nil, true); err != nil {
		return nil, err
	}
	if err := core.Enqueue(tx, cnpj, email, "welcome", map[string]string{"name": deref(u.Name),
		"company": deref(company.TradeName), "link": h.app.Settings.WebURL}); err != nil {
		return nil, err
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	response, err := h.issueFor(ctx, in.Echo(), userID, cnpj, nil)
	if err != nil {
		return nil, err
	}
	return core.Typed(response), nil
}

// issueFor issues the tokens of the user in a new global transaction
func (h *handlers) issueFor(ctx context.Context, c *echo.Context, userID uuid.UUID, company string, family *uuid.UUID) (*AuthResponse, error) {
	tx, err := h.global(ctx, userID)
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

type SignInRequest struct {
	Email    *string `json:"email"`
	Password *string `json:"password"`
	TenantID *string `json:"tenantId,omitempty" doc:"A empresa (CNPJ); sem ela, a última usada, ou a primeira pelo nome"`
}

type signinInput struct {
	core.Request
	Body SignInRequest
}

func (h *handlers) signin(ctx context.Context, in *signinInput) (*core.Out[*AuthResponse], error) {
	request := in.Body
	var err error
	var e core.Errors
	core.Check(&e, "email", text(request.Email), []core.Rule{core.NotBlank})
	core.Check(&e, "password", text(request.Password), []core.Rule{core.NotBlank})
	if err := e.Check(); err != nil {
		return nil, err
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
		return nil, err
	}
	if missing {
		h.app.Passwords.MatchDummy(ctx, password)
		return nil, invalidCredentials()
	}
	if found.LockedUntil != nil && found.LockedUntil.After(now) {
		return nil, core.Unauthorized("account_locked",
			"Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos.")
	}
	matches := h.app.Passwords.Matches(ctx, password, found.PasswordHash)
	tx, err := h.global(ctx, found.ID)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	u, err := userByID(tx, tx, found.ID, true)
	if err != nil {
		return nil, err
	}
	q := dbq.New(tx)
	if !matches {
		count, locked := u.FailedLoginCount+1, u.LockedUntil
		if count >= maxFailedLogins {
			count, locked = 0, ptr(now.Add(15*time.Minute))
		}
		if err := q.RecordFailedLogin(ctx, dbq.RecordFailedLoginParams{FailedLoginCount: count, LockedUntil: locked,
			ID: u.ID}); err != nil {
			return nil, core.DBErr(err)
		}
		if err := tx.Commit(); err != nil {
			return nil, err
		}
		return nil, invalidCredentials()
	}
	if core.NeedsRehash(u.PasswordHash) {
		u.PasswordHash = h.app.Passwords.Hash(ctx, password)
	}
	if err := q.RecordLogin(ctx, dbq.RecordLoginParams{PasswordHash: u.PasswordHash, LastLoginAt: &now, ID: u.ID}); err != nil {
		return nil, core.DBErr(err)
	}
	company, err := chooseCompany(tx, &u, request.TenantID)
	if err != nil {
		return nil, err
	}
	response, _, err := h.issue(tx, &u, company, nil, clientOf(in.Echo()))
	if err != nil {
		return nil, err
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	return core.Typed(response), nil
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

type RefreshRequest struct {
	RefreshToken *string `json:"refreshToken"`
}

type refreshInput struct {
	core.Request
	Body RefreshRequest
}

func (h *handlers) refresh(ctx context.Context, in *refreshInput) (*core.Out[*AuthResponse], error) {
	request := in.Body
	var e core.Errors
	core.Check(&e, "refreshToken", text(request.RefreshToken), []core.Rule{core.NotBlank})
	if err := e.Check(); err != nil {
		return nil, err
	}
	tx, err := h.global(ctx, uuid.Nil)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	q := dbq.New(tx)
	token, err := q.RefreshByHash(ctx, core.OpaqueHash(*request.RefreshToken))
	if core.IsNoRows(err) {
		return nil, invalidRefresh()
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	if token.RevokedAt != nil {
		// Reuse of a rotated token: it may have been stolen, so the session ends
		if err := q.RevokeFamily(ctx, token.FamilyID); err != nil {
			return nil, core.DBErr(err)
		}
		if err := tx.Commit(); err != nil {
			return nil, err
		}
		return nil, invalidRefresh()
	}
	if !token.ExpiresAt.After(core.Now()) {
		return nil, core.Unauthorized("token_expired", "Sessão expirada. Entre de novo.")
	}
	if err := q.RevokeRefreshToken(ctx, token.ID); err != nil {
		return nil, core.DBErr(err)
	}
	u, err := userByID(tx, tx, token.UserID, false)
	if err != nil {
		return nil, err
	}
	response, next, err := h.issue(tx, &u, token.CompanyID, &token.FamilyID, clientOf(in.Echo()))
	if err != nil {
		return nil, err
	}
	if err := q.SetReplacedBy(ctx, dbq.SetReplacedByParams{ReplacedBy: &next, ID: token.ID}); err != nil {
		return nil, core.DBErr(err)
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	return core.Typed(response), nil
}

type SignOutRequest struct {
	RefreshToken *string `json:"refreshToken,omitempty" doc:"Encerra a sessão deste token em vez da do accessToken"`
	AllDevices   *bool   `json:"allDevices,omitempty" doc:"Encerra todas as sessões do usuário"`
}

type signoutInput struct {
	core.RecordBody
}

func (h *handlers) signout(ctx context.Context, in *signoutInput) (*struct{}, error) {
	caller := core.CallerOf(ctx)
	var request SignOutRequest
	body, err := in.Value()
	if err != nil {
		return nil, err
	}
	if err := body.ParseOptional(&request); err != nil {
		return nil, err
	}
	tx, err := h.global(ctx, caller.UserID)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	q := dbq.New(tx)
	if request.AllDevices != nil && *request.AllDevices {
		if err := revokeUser(tx, caller.UserID, nil); err != nil {
			return nil, err
		}
	} else {
		family := caller.SessionID
		if request.RefreshToken != nil {
			found, err := q.RefreshOwner(ctx, core.OpaqueHash(*request.RefreshToken))
			if err != nil && !core.IsNoRows(err) {
				return nil, core.DBErr(err)
			}
			if err == nil && found.UserID == caller.UserID {
				family = &found.FamilyID
			}
		}
		if family != nil {
			if err := q.RevokeFamily(ctx, *family); err != nil {
				return nil, core.DBErr(err)
			}
		}
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	return nil, nil
}

// Session is an open session of the user
type Session struct {
	FamilyID    uuid.UUID `json:"familyId"`
	CompanyID   string    `json:"companyId"`
	CompanyName *string   `json:"companyName"`
	StartedAt   string    `json:"startedAt" format:"date-time"`
	LastUsedAt  string    `json:"lastUsedAt" format:"date-time"`
	ExpiresAt   string    `json:"expiresAt" format:"date-time"`
	UserAgent   *string   `json:"userAgent"`
	IP          *string   `json:"ip"`
	Current     bool      `json:"current" doc:"A sessão desta requisição"`
}

func (h *handlers) sessions(ctx context.Context, _ *struct{}) (*core.Out[[]Session], error) {
	caller := core.CallerOf(ctx)
	var rows []dbq.SessionsRow
	if err := h.app.DB.Global(ctx, func(db core.Querier) error {
		var err error
		rows, err = dbq.New(db).Sessions(ctx, caller.UserID)
		return core.DBErr(err)
	}); err != nil {
		return nil, err
	}
	list := []Session{}
	for _, r := range rows {
		current := caller.SessionID != nil && *caller.SessionID == r.FamilyID
		list = append(list, Session{FamilyID: r.FamilyID, CompanyID: r.CompanyID, CompanyName: r.TradeName,
			StartedAt: core.Instant(r.StartedAt), LastUsedAt: core.Instant(r.CreatedAt), ExpiresAt: core.Instant(r.ExpiresAt),
			UserAgent: r.UserAgent, IP: r.Ip, Current: current})
	}
	return core.Typed(list), nil
}

type familyInput struct {
	FamilyID uuid.UUID `path:"familyId" doc:"O familyId da sessão"`
}

func (h *handlers) endSession(ctx context.Context, in *familyInput) (*struct{}, error) {
	caller := core.CallerOf(ctx)
	family := in.FamilyID
	tx, err := h.global(ctx, caller.UserID)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	q := dbq.New(tx)
	live, err := q.LiveSession(ctx, dbq.LiveSessionParams{UserID: caller.UserID, FamilyID: family})
	if err != nil {
		return nil, core.DBErr(err)
	}
	if !live {
		return nil, core.NotFound()
	}
	if err := q.RevokeFamily(ctx, family); err != nil {
		return nil, core.DBErr(err)
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	return nil, nil
}

type SwitchTenantRequest struct {
	TenantID *string `json:"tenantId" doc:"O CNPJ da empresa"`
}

type switchInput struct {
	core.Request
	Body SwitchTenantRequest
}

func (h *handlers) switchTenant(ctx context.Context, in *switchInput) (*core.Out[*AuthResponse], error) {
	caller := core.CallerOf(ctx)
	request := in.Body
	var e core.Errors
	core.Check(&e, "tenantId", text(request.TenantID), []core.Rule{core.NotBlank})
	if err := e.Check(); err != nil {
		return nil, err
	}
	tx, err := h.global(ctx, caller.UserID)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	u, err := userByID(tx, tx, caller.UserID, false)
	if err != nil {
		return nil, err
	}
	tenant := *request.TenantID
	// Not the shape of a CNPJ: no such company
	if err := core.CheckTenant(tenant); err != nil {
		return nil, inactive()
	}
	response, _, err := h.issue(tx, &u, tenant, nil, clientOf(in.Echo()))
	if err != nil {
		return nil, err
	}
	if caller.SessionID != nil {
		if err := dbq.New(tx).RevokeFamily(tx.Ctx(), *caller.SessionID); err != nil {
			return nil, core.DBErr(err)
		}
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	return core.Typed(response), nil
}

// ---- passwords

func checkPolicy(field, password, email string) error {
	if errs := core.PolicyErrors(&password, email); len(errs) > 0 {
		return core.Validation(map[string][]string{field: errs})
	}
	return nil
}

type ChangePasswordRequest struct {
	CurrentPassword *string `json:"currentPassword"`
	NewPassword     *string `json:"newPassword"`
}

type changePasswordInput struct {
	Body ChangePasswordRequest
}

func (h *handlers) changePassword(ctx context.Context, in *changePasswordInput) (*struct{}, error) {
	caller := core.CallerOf(ctx)
	request := in.Body
	var e core.Errors
	core.Check(&e, "currentPassword", text(request.CurrentPassword), []core.Rule{core.NotNull})
	core.Check(&e, "newPassword", text(request.NewPassword), []core.Rule{core.NotNull})
	if err := e.Check(); err != nil {
		return nil, err
	}
	tx, err := h.global(ctx, caller.UserID)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	u, err := userByID(tx, tx, caller.UserID, true)
	if err != nil {
		return nil, err
	}
	if !h.app.Passwords.Matches(ctx, *request.CurrentPassword, u.PasswordHash) {
		return nil, core.Invalid("currentPassword", "Senha atual incorreta.")
	}
	if err := checkPolicy("newPassword", *request.NewPassword, u.Email); err != nil {
		return nil, err
	}
	if err := dbq.New(tx).ChangePassword(ctx, dbq.ChangePasswordParams{
		PasswordHash: h.app.Passwords.Hash(ctx, *request.NewPassword), ID: u.ID}); err != nil {
		return nil, core.DBErr(err)
	}
	if err := revokeUser(tx, u.ID, caller.SessionID); err != nil {
		return nil, err
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	return nil, nil
}

type RecoverPasswordRequest struct {
	Email *string `json:"email"`
}

// recoverPassword is always accepted, so the answer does not tell whether the e-mail has an
// account
type recoverInput struct {
	core.Request
	Body RecoverPasswordRequest
}

func (h *handlers) recoverPassword(ctx context.Context, in *recoverInput) (*struct{}, error) {
	request := in.Body
	var e core.Errors
	core.Check(&e, "email", text(request.Email), []core.Rule{core.NotBlank, core.Email})
	if err := e.Check(); err != nil {
		return nil, err
	}
	email := core.NormalizeEmail(*request.Email)
	tx, err := h.global(ctx, uuid.Nil)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	q := dbq.New(tx)
	u, err := q.UserByEmail(ctx, email)
	if err != nil && !core.IsNoRows(err) {
		return nil, core.DBErr(err)
	}
	if err == nil {
		token := core.OpaqueToken()
		minutes := h.app.Settings.PasswordResetTTLMinutes
		if err := q.InsertPasswordReset(ctx, dbq.InsertPasswordResetParams{ID: core.NewID(), UserID: u.ID,
			TokenHash: core.OpaqueHash(token), ExpiresAt: tx.Now.Add(time.Duration(minutes) * time.Minute),
			Ip: clientOf(in.Echo()).ip, CreatedAt: tx.Now}); err != nil {
			return nil, core.DBErr(err)
		}
		if err := core.Enqueue(tx, "", u.Email, "reset_password", map[string]string{"name": u.Name,
			"link":    h.app.Settings.WebURL + "/auth/change-password?token=" + token,
			"minutes": strconv.FormatInt(minutes, 10)}); err != nil {
			return nil, err
		}
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	return nil, nil
}

type ResetPasswordRequest struct {
	Token       *string `json:"token"`
	NewPassword *string `json:"newPassword"`
}

// resetPassword ends every session: whoever had the old password is signed out
type resetPasswordInput struct {
	Body ResetPasswordRequest
}

func (h *handlers) resetPassword(ctx context.Context, in *resetPasswordInput) (*struct{}, error) {
	request := in.Body
	var e core.Errors
	core.Check(&e, "token", text(request.Token), []core.Rule{core.NotBlank})
	core.Check(&e, "newPassword", text(request.NewPassword), []core.Rule{core.NotNull})
	if err := e.Check(); err != nil {
		return nil, err
	}
	tx, err := h.global(ctx, uuid.Nil)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	q := dbq.New(tx)
	reset, err := q.PasswordResetByHash(ctx, core.OpaqueHash(*request.Token))
	if core.IsNoRows(err) {
		return nil, core.Invalid("token", "Link inválido ou expirado.")
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	u, err := userByID(tx, tx, reset.UserID, true)
	if err != nil {
		return nil, err
	}
	if err := checkPolicy("newPassword", *request.NewPassword, u.Email); err != nil {
		return nil, err
	}
	if err := q.ResetPassword(ctx, dbq.ResetPasswordParams{PasswordHash: h.app.Passwords.Hash(ctx, *request.NewPassword),
		ID: u.ID}); err != nil {
		return nil, core.DBErr(err)
	}
	if err := q.UsePasswordReset(ctx, reset.ID); err != nil {
		return nil, core.DBErr(err)
	}
	if err := revokeUser(tx, u.ID, nil); err != nil {
		return nil, err
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	return nil, nil
}

// ---- profile

// Me is the session: the user, the company, the roles, the permissions and the stores
type Me struct {
	User        UserView        `json:"user"`
	Company     CompanyView     `json:"company"`
	Roles       []string        `json:"roles"`
	Permissions []string        `json:"permissions"`
	Stores      []uuid.UUID     `json:"stores" doc:"Vazio: todas as lojas"`
	Companies   []CompanyOption `json:"companies"`
}

func (h *handlers) meResponse(ctx context.Context, caller *core.Caller) (*core.Out[Me], error) {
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
	var response Me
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
		stores := access.StoreIDs
		if stores == nil {
			stores = []uuid.UUID{}
		}
		response = Me{User: h.userView(&u), Company: h.companyView(&row), Roles: orEmpty(access.Roles),
			Permissions: orEmpty(access.VisiblePermissions()), Stores: stores, Companies: companiesView(list)}
		return nil
	})
	if err != nil {
		return nil, err
	}
	return core.Typed(response), nil
}

func (h *handlers) me(ctx context.Context, _ *struct{}) (*core.Out[Me], error) {
	return h.meResponse(ctx, core.CallerOf(ctx))
}

type UpdateMeRequest struct {
	Name   *string `json:"name"`
	Phone  *string `json:"phone,omitempty"`
	Locale *string `json:"locale,omitempty"`
}

type updateMeInput struct {
	Body UpdateMeRequest
}

func (h *handlers) updateMe(ctx context.Context, in *updateMeInput) (*core.Out[Me], error) {
	caller := core.CallerOf(ctx)
	request := in.Body
	var e core.Errors
	core.Check(&e, "name", text(request.Name), notBlank255)
	core.Check(&e, "phone", text(request.Phone), max30)
	core.Check(&e, "locale", text(request.Locale), []core.Rule{core.Max(10)})
	if err := e.Check(); err != nil {
		return nil, err
	}
	if err := h.app.DB.Global(ctx, func(db core.Querier) error {
		return core.DBErr(dbq.New(db).UpdateMe(ctx, dbq.UpdateMeParams{Name: *request.Name, Phone: request.Phone,
			Locale: request.Locale, ID: caller.UserID}))
	}); err != nil {
		return nil, err
	}
	return h.meResponse(ctx, caller)
}

// replaceAvatar keeps the avatar in users/{userId}/avatar: the user is global, so the key
// has no company prefix
func (h *handlers) replaceAvatar(ctx context.Context, userID uuid.UUID, data []byte) error {
	return h.app.Images.Replace(ctx, "users/"+userID.String()+"/avatar", data, func(key *string) (*string, error) {
		tx, err := h.global(ctx, userID)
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

func (h *handlers) putAvatar(ctx context.Context, in *core.Uploaded) (*core.Out[Me], error) {
	caller := core.CallerOf(ctx)
	data, _, err := in.File()
	if err != nil {
		return nil, err
	}
	if err := h.app.Images.CheckSize(len(data)); err != nil {
		return nil, err
	}
	if err := h.replaceAvatar(ctx, caller.UserID, data); err != nil {
		return nil, err
	}
	return h.meResponse(ctx, caller)
}

func (h *handlers) deleteAvatar(ctx context.Context, _ *struct{}) (*struct{}, error) {
	return nil, h.replaceAvatar(ctx, core.CallerOf(ctx).UserID, nil)
}

// replaceLogo keeps the logo in {companyId}/company/logo; the company lives in the global
// tables
func (h *handlers) replaceLogo(ctx context.Context, company string, data []byte) error {
	return h.app.Images.Replace(ctx, company+"/company/logo", data, func(key *string) (*string, error) {
		tx, err := h.global(ctx, uuid.Nil)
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

func (h *handlers) putLogo(ctx context.Context, in *core.Uploaded) (*core.Out[CompanyView], error) {
	caller := core.CallerOf(ctx)
	data, _, err := in.File()
	if err != nil {
		return nil, err
	}
	if err := h.app.Images.CheckSize(len(data)); err != nil {
		return nil, err
	}
	company, err := caller.Company()
	if err != nil {
		return nil, err
	}
	if err := h.replaceLogo(ctx, company, data); err != nil {
		return nil, err
	}
	var row dbq.CompanyByIDRow
	if err := h.app.DB.Global(ctx, func(db core.Querier) error {
		row, err = dbq.New(db).CompanyByID(ctx, company)
		if core.IsNoRows(err) {
			return core.NotFound()
		}
		return core.DBErr(err)
	}); err != nil {
		return nil, err
	}
	return core.Typed(h.companyView(&row)), nil
}

func (h *handlers) deleteLogo(ctx context.Context, _ *struct{}) (*struct{}, error) {
	company, err := core.CallerOf(ctx).Company()
	if err != nil {
		return nil, err
	}
	return nil, h.replaceLogo(ctx, company, nil)
}

// ---- invitations (the public side; /v1/users/invitations creates them)

// InviteToken is the token of the link of an invitation
type InviteToken struct {
	Token string `path:"token" doc:"O token do link do convite"`
}

func (h *handlers) pending(ctx context.Context, token string, db core.Querier) (*dbq.PendingInvitationRow, error) {
	row, err := dbq.New(db).PendingInvitation(ctx, core.OpaqueHash(token))
	if core.IsNoRows(err) {
		return nil, core.NotFound()
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	return &row, nil
}

// InvitationInfo is what the link of an invitation shows
type InvitationInfo struct {
	CompanyName string `json:"companyName"`
	Email       string `json:"email"`
	HasAccount  bool   `json:"hasAccount" doc:"Com conta, aceita com a sessão ou a senha; sem, com name e password"`
	ExpiresAt   string `json:"expiresAt" format:"date-time"`
}

func (h *handlers) invitation(ctx context.Context, in *InviteToken) (*core.Out[InvitationInfo], error) {
	var response InvitationInfo
	err := h.app.DB.Global(ctx, func(db core.Querier) error {
		inv, err := h.pending(ctx, in.Token, db)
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
		response = InvitationInfo{CompanyName: company.TradeName, Email: inv.Email, HasAccount: hasAccount,
			ExpiresAt: core.Instant(inv.ExpiresAt)}
		return nil
	})
	if err != nil {
		return nil, err
	}
	return core.Typed(response), nil
}

type AcceptInvitationRequest struct {
	Name     *string `json:"name,omitempty" doc:"Sem conta: o nome"`
	Password *string `json:"password,omitempty" doc:"Sem conta: a senha nova; com conta e sem sessão: a senha"`
}

type acceptInput struct {
	InviteToken
	core.Request
	core.RecordBody
}

// accept: without an account, name and password create one. With an account, the caller
// must be signed in as that user or give its password.
func (h *handlers) accept(ctx context.Context, in *acceptInput) (*core.Out[*AuthResponse], error) {
	caller, err := h.app.MaybeAuthenticate(in.Echo())
	if err != nil {
		return nil, err
	}
	body, err := in.Value()
	if err != nil {
		return nil, err
	}
	var request AcceptInvitationRequest
	if err := body.ParseOptional(&request); err != nil {
		return nil, err
	}
	var inv *dbq.PendingInvitationRow
	var existing *dbq.UserByEmailRow
	if err := h.app.DB.Global(ctx, func(db core.Querier) error {
		if inv, err = h.pending(ctx, in.Token, db); err != nil {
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
		return nil, err
	}
	var signedIn *uuid.UUID
	if caller != nil {
		signedIn = &caller.UserID
	}
	var userID uuid.UUID
	var newHash string
	if existing == nil {
		var errs core.Errors
		if request.Name == nil || strings.TrimSpace(*request.Name) == "" {
			errs.Add("name", "Informe o nome.")
		}
		for _, message := range core.PolicyErrors(request.Password, inv.Email) {
			errs.Add("password", message)
		}
		if err := errs.Check(); err != nil {
			return nil, err
		}
		userID = core.NewID()
		newHash = h.app.Passwords.Hash(ctx, *request.Password)
	} else {
		if signedIn == nil || *signedIn != existing.ID {
			if request.Password == nil || !h.app.Passwords.Matches(ctx, *request.Password, existing.PasswordHash) {
				return nil, invalidCredentials()
			}
		}
		member := false
		if err := h.app.DB.Global(ctx, func(db core.Querier) error {
			member, err = dbq.New(db).UserInCompany(ctx, dbq.UserInCompanyParams{UserID: existing.ID, CompanyID: inv.CompanyID})
			return core.DBErr(err)
		}); err != nil {
			return nil, err
		}
		if member {
			return nil, core.Conflict("duplicate", "Você já faz parte desta empresa.")
		}
		userID = existing.ID
	}
	actor := uuid.Nil
	if signedIn != nil {
		actor = *signedIn
	}
	tx, err := core.Begin(ctx, h.app, inv.CompanyID, actor)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	q := dbq.New(tx)
	if newHash != "" {
		if err := q.InsertUser(ctx, dbq.InsertUserParams{ID: userID, Now: &tx.Now, Name: strings.TrimSpace(*request.Name),
			Email: inv.Email, PasswordHash: newHash}); err != nil {
			return nil, core.DBErr(err)
		}
	}
	status, err := q.InvitationStatusForUpdate(ctx, inv.ID)
	if err != nil {
		return nil, core.DBErr(err)
	}
	if status != "pending" {
		return nil, core.NotFound()
	}
	if err := q.AcceptInvitation(ctx, dbq.AcceptInvitationParams{AcceptedAt: &tx.Now, AcceptedUserID: &userID,
		ID: inv.ID}); err != nil {
		return nil, core.DBErr(err)
	}
	roles, err := users.ExistingRoles(ctx, tx, inv.RoleIds)
	if err != nil {
		return nil, err
	}
	stores, err := users.ExistingStores(ctx, tx, inv.StoreIds)
	if err != nil {
		return nil, err
	}
	if _, err := users.Create(tx, userID, roles, stores, false); err != nil {
		return nil, err
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	h.app.Accesses.Invalidate()
	response, err := h.issueFor(ctx, in.Echo(), userID, inv.CompanyID, nil)
	if err != nil {
		return nil, err
	}
	return core.Typed(response), nil
}
