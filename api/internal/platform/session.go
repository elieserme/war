package platform

import (
	"strings"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/jackc/pgx/v5"

	"decisao/internal/core"
)

// Sign in of a platform account (10 §3.1), in two steps:
//
//  1. POST /auth/signin with e-mail and password answers a challenge (a token of 5 minutes)
//     and the step left: "totp" (the code of the app) or, while the account has no second
//     factor yet, "setup", with a new secret and its otpauth:// URL for the QR code.
//  2. POST /auth/verify with the challenge and the code answers the tokens of the session;
//     on "setup" the code proves the app holds the secret, which is then turned on.
//
// maxFailed wrong passwords or codes in a row lock the account for 15 minutes. The refresh
// tokens rotate as those of the companies: each is used once, and one used again revokes its
// whole session. Sessions last refreshTTL at most: an operator signs in again every day.

const (
	maxFailed     = 5
	challengeTTL  = 5 * time.Minute
	refreshTTL    = 12 * time.Hour
	totpIssuer    = "Decisão"
	lockedMessage = "Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos."
)

type account struct {
	ID            uuid.UUID
	Email, Name   string
	PasswordHash  string
	Role, Status  string
	PartnerID     *uuid.UUID
	TOTPSecret    *string
	TOTPEnabledAt *time.Time
	TOTPLastStep  int64
	Failed        int32
	LockedUntil   *time.Time
	LastLoginAt   *time.Time
	CreatedAt     time.Time
}

const accountColumns = `id, email, name, password_hash, role, status, partner_id, totp_secret, totp_enabled_at,
	totp_last_step, failed_login_count, locked_until, last_login_at, created_at`

func scanAccount(row pgx.Row) (*account, error) {
	var a account
	err := row.Scan(&a.ID, &a.Email, &a.Name, &a.PasswordHash, &a.Role, &a.Status, &a.PartnerID, &a.TOTPSecret,
		&a.TOTPEnabledAt, &a.TOTPLastStep, &a.Failed, &a.LockedUntil, &a.LastLoginAt, &a.CreatedAt)
	if core.IsNoRows(err) {
		return nil, nil
	}
	return &a, core.DBErr(err)
}

func accountView(a *account) *core.Object {
	return core.Obj("id", a.ID, "email", a.Email, "name", a.Name, "role", a.Role, "status", a.Status,
		"partnerId", a.PartnerID, "mfaEnabled", a.TOTPEnabledAt != nil, "lastLoginAt", core.InstantPtr(a.LastLoginAt),
		"createdAt", core.Instant(a.CreatedAt))
}

func invalidCredentials() error {
	return core.Unauthorized("invalid_credentials", "E-mail ou senha inválidos.")
}

// fail counts a wrong password or code, locking the account at maxFailed, and commits it
// before the error is answered
func fail(tx *core.Tx, a *account, err error) error {
	count, locked := a.Failed+1, a.LockedUntil
	if count >= maxFailed {
		count, locked = 0, ptr(tx.Now.Add(15*time.Minute))
		core.SecurityLog("platform_account_locked", "accountId", a.ID)
	}
	if e := tx.X("update platform_account set failed_login_count = $1, locked_until = $2 where id = $3",
		count, locked, a.ID); e != nil {
		return e
	}
	if e := tx.Commit(); e != nil {
		return e
	}
	return err
}

type signinRequest struct {
	Email    *string `json:"email"`
	Password *string `json:"password"`
}

// signin is POST /v1/platform/auth/signin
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
	tx, err := h.begin(c, nil)
	if err != nil {
		return err
	}
	defer tx.Close()
	a, err := scanAccount(tx.Row("select "+accountColumns+" from platform_account where email = $1 for update",
		core.NormalizeEmail(*request.Email)))
	if err != nil {
		return err
	}
	if a == nil {
		h.app.Passwords.MatchDummy(ctx, *request.Password)
		return invalidCredentials()
	}
	if a.LockedUntil != nil && a.LockedUntil.After(tx.Now) {
		return core.Unauthorized("account_locked", lockedMessage)
	}
	if !h.app.Passwords.Matches(ctx, *request.Password, a.PasswordHash) {
		return fail(tx, a, invalidCredentials())
	}
	if a.Status != "active" {
		return core.Forbidden("account_blocked", "Esta conta está bloqueada.")
	}
	response := core.Obj()
	step := "totp"
	if a.TOTPEnabledAt == nil {
		// A new secret at each try of the setup: the one of the challenge is the one confirmed
		step = "setup"
		secret := core.NewTOTPSecret()
		sealed, err := h.app.Sealer.Seal(secret)
		if err != nil {
			return &core.Internal{Cause: err}
		}
		if err := tx.X("update platform_account set totp_secret = $1 where id = $2", sealed, a.ID); err != nil {
			return err
		}
		response.Set("secret", secret)
		response.Set("otpauthUrl", core.TOTPURL(totpIssuer, a.Email, secret))
	}
	challenge, err := h.app.JWT.IssuePlatform(a.ID, a.Email, a.Role, core.NewID(), true, tx.Now, tx.Now.Add(challengeTTL))
	if err != nil {
		return &core.Internal{Cause: err}
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	response.Set("step", step)
	response.Set("challenge", challenge)
	response.Set("challengeExpiresAt", core.Instant(tx.Now.Add(challengeTTL)))
	return core.OK(c, response)
}

type verifyRequest struct {
	Challenge *string `json:"challenge"`
	Code      *string `json:"code"`
}

// verify is POST /v1/platform/auth/verify
func (h *handlers) verify(c fiber.Ctx) error {
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var request verifyRequest
	if err := body.Parse("request", &request); err != nil {
		return err
	}
	var e core.Errors
	core.Check(&e, "challenge", text(request.Challenge), []core.Rule{core.NotBlank})
	core.Check(&e, "code", text(request.Code), []core.Rule{core.NotBlank})
	if err := e.Check(); err != nil {
		return err
	}
	claims, code := h.app.JWT.ValidatePlatform(*request.Challenge, true)
	if claims == nil {
		return core.Unauthorized(code, "O tempo para o código acabou. Entre de novo.")
	}
	tx, err := h.begin(c, nil)
	if err != nil {
		return err
	}
	defer tx.Close()
	a, err := scanAccount(tx.Row("select "+accountColumns+" from platform_account where id = $1 for update", claims.AccountID))
	if err != nil {
		return err
	}
	if a == nil || a.TOTPSecret == nil {
		return core.Unauthorized("token_invalid", "Entre de novo.")
	}
	if a.LockedUntil != nil && a.LockedUntil.After(tx.Now) {
		return core.Unauthorized("account_locked", lockedMessage)
	}
	if a.Status != "active" {
		return core.Forbidden("account_blocked", "Esta conta está bloqueada.")
	}
	secret, err := h.app.Sealer.Open(*a.TOTPSecret)
	if err != nil {
		return &core.Internal{Cause: err}
	}
	step, ok := core.CheckTOTP(secret, strings.ReplaceAll(*request.Code, " ", ""), tx.Now, a.TOTPLastStep)
	if !ok {
		return fail(tx, a, core.Unauthorized("invalid_code", "Código inválido. Confira o horário do celular e tente o próximo."))
	}
	setup := a.TOTPEnabledAt == nil
	if err := tx.X(`update platform_account set totp_last_step = $1, totp_enabled_at = coalesce(totp_enabled_at, $2),
		failed_login_count = 0, locked_until = null, last_login_at = $2 where id = $3`, step, tx.Now, a.ID); err != nil {
		return err
	}
	a.TOTPEnabledAt, a.LastLoginAt = &tx.Now, &tx.Now
	caller := &core.PlatformCaller{AccountID: a.ID, Email: a.Email, Role: a.Role}
	caller.IP, _ = client(c)
	if setup {
		if err := core.PlatformAudit(tx, caller, "mfa.enabled", "account", a.ID.String(), nil); err != nil {
			return err
		}
	}
	if err := core.PlatformAudit(tx, caller, "signin", "account", a.ID.String(), nil); err != nil {
		return err
	}
	response, err := h.issue(c, tx, a, core.NewID())
	if err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.OK(c, response)
}

// issue starts (or continues, family) a session of the account: its refresh token row and
// the tokens
func (h *handlers) issue(c fiber.Ctx, tx *core.Tx, a *account, family uuid.UUID) (*core.Object, error) {
	refresh := core.OpaqueToken()
	refreshExpires := tx.Now.Add(refreshTTL)
	ip, agent := client(c)
	if err := tx.X(`insert into platform_session (id, account_id, family_id, token_hash, expires_at, user_agent, ip, created_at)
		values ($1, $2, $3, $4, $5, $6, $7, $8)`, core.NewID(), a.ID, family, core.OpaqueHash(refresh), refreshExpires,
		agent, ip, tx.Now); err != nil {
		return nil, err
	}
	accessExpires := tx.Now.Add(time.Duration(h.app.Settings.AccessTokenTTLSeconds) * time.Second)
	token, err := h.app.JWT.IssuePlatform(a.ID, a.Email, a.Role, family, false, tx.Now, accessExpires)
	if err != nil {
		return nil, &core.Internal{Cause: err}
	}
	return core.Obj("accessToken", token, "accessTokenExpiresAt", core.Instant(accessExpires),
		"refreshToken", refresh, "refreshTokenExpiresAt", core.Instant(refreshExpires), "account", accountView(a)), nil
}

type refreshRequest struct {
	RefreshToken *string `json:"refreshToken"`
}

func readRefresh(c fiber.Ctx) (string, error) {
	body, err := core.ReadBody(c)
	if err != nil {
		return "", err
	}
	var request refreshRequest
	if err := body.Parse("request", &request); err != nil {
		return "", err
	}
	var e core.Errors
	core.Check(&e, "refreshToken", text(request.RefreshToken), []core.Rule{core.NotBlank})
	return deref(request.RefreshToken), e.Check()
}

func deref(p *string) string {
	if p == nil {
		return ""
	}
	return *p
}

func invalidRefresh() error {
	return core.Unauthorized("token_invalid", "Sessão inválida. Entre de novo.")
}

// refresh is POST /v1/platform/auth/refresh
func (h *handlers) refresh(c fiber.Ctx) error {
	token, err := readRefresh(c)
	if err != nil {
		return err
	}
	tx, err := h.begin(c, nil)
	if err != nil {
		return err
	}
	defer tx.Close()
	var id, accountID, family uuid.UUID
	var revoked *time.Time
	var expires time.Time
	err = tx.Row(`select id, account_id, family_id, revoked_at, expires_at from platform_session where token_hash = $1
		for update`, core.OpaqueHash(token)).Scan(&id, &accountID, &family, &revoked, &expires)
	if core.IsNoRows(err) {
		return invalidRefresh()
	}
	if err != nil {
		return core.DBErr(err)
	}
	if revoked != nil {
		// Used again: someone else holds this session too; it ends for both
		core.SecurityEvent(c, "platform_refresh_token_reuse", "accountId", accountID)
		if err := tx.X("update platform_session set revoked_at = $1 where family_id = $2 and revoked_at is null",
			tx.Now, family); err != nil {
			return err
		}
		if err := tx.Commit(); err != nil {
			return err
		}
		return invalidRefresh()
	}
	if !expires.After(tx.Now) {
		return invalidRefresh()
	}
	a, err := scanAccount(tx.Row("select "+accountColumns+" from platform_account where id = $1", accountID))
	if err != nil {
		return err
	}
	if a == nil || a.Status != "active" {
		return invalidRefresh()
	}
	if err := tx.X("update platform_session set revoked_at = $1 where id = $2", tx.Now, id); err != nil {
		return err
	}
	response, err := h.issue(c, tx, a, family)
	if err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.OK(c, response)
}

// signout is POST /v1/platform/auth/signout: the session of the refresh token ends
func (h *handlers) signout(c fiber.Ctx) error {
	token, err := readRefresh(c)
	if err != nil {
		return err
	}
	tx, err := h.begin(c, nil)
	if err != nil {
		return err
	}
	defer tx.Close()
	if err := tx.X(`update platform_session set revoked_at = $1 where revoked_at is null and family_id =
		(select family_id from platform_session where token_hash = $2)`, tx.Now, core.OpaqueHash(token)); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.NoContent(c)
}

// me is GET /v1/platform/auth/me
func (h *handlers) me(c fiber.Ctx) error {
	caller, err := h.app.PlatformAuthenticate(c)
	if err != nil {
		return err
	}
	var a *account
	if err := h.read(c.Context(), func(q core.Querier) error {
		a, err = scanAccount(q.QueryRow(c.Context(), "select "+accountColumns+" from platform_account where id = $1", caller.AccountID))
		return err
	}); err != nil {
		return err
	}
	if a == nil {
		return core.Unauthorized("token_invalid", "Entre de novo.")
	}
	return core.OK(c, accountView(a))
}

type passwordRequest struct {
	CurrentPassword *string `json:"currentPassword"`
	NewPassword     *string `json:"newPassword"`
}

// changePassword is PUT /v1/platform/auth/password: the other sessions of the account end
func (h *handlers) changePassword(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.PlatformAuthenticate(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var request passwordRequest
	if err := body.Parse("request", &request); err != nil {
		return err
	}
	var e core.Errors
	core.Check(&e, "currentPassword", text(request.CurrentPassword), []core.Rule{core.NotBlank})
	core.Check(&e, "newPassword", text(request.NewPassword), []core.Rule{core.NotNull})
	if err := e.Check(); err != nil {
		return err
	}
	for _, message := range core.PolicyErrors(request.NewPassword, caller.Email) {
		e.Add("newPassword", message)
	}
	if err := e.Check(); err != nil {
		return err
	}
	tx, err := h.begin(c, caller)
	if err != nil {
		return err
	}
	defer tx.Close()
	a, err := scanAccount(tx.Row("select "+accountColumns+" from platform_account where id = $1 for update", caller.AccountID))
	if err != nil {
		return err
	}
	if a == nil || !h.app.Passwords.Matches(ctx, *request.CurrentPassword, a.PasswordHash) {
		return core.Invalid("currentPassword", "Senha atual incorreta.")
	}
	if err := tx.X("update platform_account set password_hash = $1, updated_at = $2 where id = $3",
		h.app.Passwords.Hash(ctx, *request.NewPassword), tx.Now, a.ID); err != nil {
		return err
	}
	if err := tx.X("update platform_session set revoked_at = $1 where account_id = $2 and family_id <> $3 and revoked_at is null",
		tx.Now, a.ID, caller.SessionID); err != nil {
		return err
	}
	if err := core.PlatformAudit(tx, caller, "password.changed", "account", a.ID.String(), nil); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.NoContent(c)
}
