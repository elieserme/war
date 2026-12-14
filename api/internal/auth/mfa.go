package auth

import (
	"strconv"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"

	"decisao/internal/core"
	"decisao/internal/dbq"
)

// The second factor of a user (02 §5.6), optional: the TOTP of an authenticator app and 10
// recovery codes, each taken once. With it on, the password answers a challenge (mfaRequired)
// and POST /mfa/verify with the challenge and a code answers the tokens. The user turns it on
// (setup, then enable with a code of the app) and off (with a code); an owner of a company of
// the user, or the support, turns it off when the phone and the codes are lost.
//
// Wrong codes count as wrong passwords: maxFailedLogins in a row lock the account for 15 minutes.

const totpIssuer = "Decisão"

type mfaState struct {
	Secret    *string
	EnabledAt *time.Time
	LastStep  int64
	Codes     []string
}

func loadMFA(tx *core.Tx, id uuid.UUID) (*mfaState, error) {
	var m mfaState
	err := tx.Row(`select totp_secret, totp_enabled_at, totp_last_step, totp_recovery_codes from custom_user
		where id = $1 for update`, id).Scan(&m.Secret, &m.EnabledAt, &m.LastStep, &m.Codes)
	if core.IsNoRows(err) {
		return nil, core.NotFound()
	}
	return &m, core.DBErr(err)
}

// check takes the code (of the app, or a recovery code) and records its use; whether it was
// right and whether it was a recovery code
func (h *handlers) check(tx *core.Tx, id uuid.UUID, m *mfaState, code string) (ok, recovery bool, err error) {
	if core.IsRecoveryCode(code) {
		left, found := core.TakeRecoveryCode(m.Codes, code)
		if !found {
			return false, true, nil
		}
		m.Codes = left
		return true, true, tx.X("update custom_user set totp_recovery_codes = $2 where id = $1", id, left)
	}
	if m.Secret == nil {
		return false, false, nil
	}
	secret, err := h.app.Sealer.Open(*m.Secret)
	if err != nil {
		return false, false, &core.Internal{Cause: err}
	}
	step, valid := core.CheckTOTP(secret, code, tx.Now, m.LastStep)
	if !valid {
		return false, false, nil
	}
	m.LastStep = step
	return true, false, tx.X("update custom_user set totp_last_step = $2 where id = $1", id, step)
}

// failCode counts a wrong code as a wrong password, commits it and answers err
func failCode(tx *core.Tx, u *user, err error) error {
	count, locked := u.FailedLoginCount+1, u.LockedUntil
	if count >= maxFailedLogins {
		count, locked = 0, ptr(tx.Now.Add(15*time.Minute))
		core.SecurityLog("account_locked", "userId", u.ID, "by", "mfa_code")
	}
	if e := dbq.New(tx).RecordFailedLogin(tx.Ctx(), dbq.RecordFailedLoginParams{FailedLoginCount: count,
		LockedUntil: locked, ID: u.ID}); e != nil {
		return core.DBErr(e)
	}
	if e := tx.Commit(); e != nil {
		return e
	}
	return err
}

func invalidCode() error {
	return core.Invalid("code", "Código inválido ou já usado.")
}

// challenge is the answer of a password right for a user with the second factor
func (h *handlers) challenge(userID uuid.UUID, tenant *string) (*core.Object, error) {
	asked := ""
	if tenant != nil {
		asked = *tenant
	}
	token, expires, err := h.app.JWT.IssueMFA(userID, asked, core.Now())
	if err != nil {
		return nil, &core.Internal{Cause: err}
	}
	return core.Obj("mfaRequired", true, "challenge", token, "challengeExpiresAt", core.Instant(expires)), nil
}

// notify e-mails the user about their second factor (in the company of the session, if any)
func notify(tx *core.Tx, company string, u *user, template string, payload map[string]string) error {
	payload["name"] = u.Name
	return core.Enqueue(tx, company, u.Email, template, payload)
}

type verifyRequest struct {
	Challenge *string `json:"challenge"`
	Code      *string `json:"code"`
}

// verify is POST /v1/auth/mfa/verify: the challenge of the signin and a code of the app or a
// recovery code give the tokens of the session. A wrong code → 401 invalid_code (and counts
// towards the lock); a challenge expired → 401 token_expired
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
	claims, code := h.app.JWT.ValidateMFA(*request.Challenge)
	if claims == nil {
		return core.Unauthorized(code, "O desafio expirou. Entre de novo com a senha.")
	}
	tx, err := h.global(c, claims.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	u, err := userByID(tx, tx, claims.UserID, true)
	if err != nil {
		return err
	}
	if u.LockedUntil != nil && u.LockedUntil.After(tx.Now) {
		return core.Unauthorized("account_locked",
			"Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos.")
	}
	m, err := loadMFA(tx, u.ID)
	if err != nil {
		return err
	}
	if m.EnabledAt == nil {
		// Turned off since the password: the challenge is no longer of a second factor
		return core.Unauthorized("token_invalid", "O desafio não vale mais. Entre de novo com a senha.")
	}
	ok, recovery, err := h.check(tx, u.ID, m, *request.Code)
	if err != nil {
		return err
	}
	if !ok {
		return failCode(tx, &u, core.Unauthorized("invalid_code", "Código inválido ou já usado."))
	}
	if err := dbq.New(tx).RecordLogin(tx.Ctx(), dbq.RecordLoginParams{PasswordHash: u.PasswordHash,
		LastLoginAt: &tx.Now, ID: u.ID}); err != nil {
		return core.DBErr(err)
	}
	var tenant *string
	if claims.Tenant != "" {
		tenant = &claims.Tenant
	}
	company, err := chooseCompany(tx, &u, tenant)
	if err != nil {
		return err
	}
	response, _, err := h.issue(tx, &u, company, nil, clientOf(c))
	if err != nil {
		return err
	}
	if recovery {
		if err := notify(tx, company, &u, "mfa_recovery_used", map[string]string{
			"left": strconv.Itoa(len(m.Codes)), "link": h.app.Settings.WebURL + "/account/security"}); err != nil {
			return err
		}
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.OK(c, response)
}

// status is GET /v1/auth/mfa: whether the second factor is on, since when and the recovery codes
// left
func (h *handlers) mfaStatus(c fiber.Ctx) error {
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	var enabledAt *time.Time
	var left int
	if err := h.app.DB.Global(c.Context(), func(q core.Querier) error {
		return core.DBErr(q.QueryRow(c.Context(), `select totp_enabled_at, cardinality(totp_recovery_codes)
			from custom_user where id = $1`, caller.UserID).Scan(&enabledAt, &left))
	}); err != nil {
		return err
	}
	if enabledAt == nil {
		left = 0
	}
	return core.OK(c, core.Obj("enabled", enabledAt != nil, "enabledAt", core.InstantPtr(enabledAt),
		"recoveryCodesLeft", left))
}

// setup is POST /v1/auth/mfa/setup: a new secret and its otpauth:// URL for the QR code, kept
// until enable confirms it; 409 mfa_enabled when it is on already
func (h *handlers) mfaSetup(c fiber.Ctx) error {
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	tx, err := h.global(c, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	m, err := loadMFA(tx, caller.UserID)
	if err != nil {
		return err
	}
	if m.EnabledAt != nil {
		return core.Conflict("mfa_enabled", "O segundo fator já está ativo.")
	}
	secret := core.NewTOTPSecret()
	sealed, err := h.app.Sealer.Seal(secret)
	if err != nil {
		return &core.Internal{Cause: err}
	}
	if err := tx.X("update custom_user set totp_secret = $2, totp_last_step = 0 where id = $1", caller.UserID, sealed); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.OK(c, core.Obj("secret", secret, "otpauthUrl", core.TOTPURL(totpIssuer, caller.Email, secret)))
}

type codeRequest struct {
	Code *string `json:"code"`
}

func readCode(c fiber.Ctx) (string, error) {
	body, err := core.ReadBody(c)
	if err != nil {
		return "", err
	}
	var request codeRequest
	if err := body.Parse("request", &request); err != nil {
		return "", err
	}
	var e core.Errors
	core.Check(&e, "code", text(request.Code), []core.Rule{core.NotBlank})
	if err := e.Check(); err != nil {
		return "", err
	}
	return *request.Code, nil
}

// mfaChange checks the state (pre: a 409), then the code (the code of the app only, with app;
// or a recovery code too), then runs apply on the user of the token, locked
func (h *handlers) mfaChange(c fiber.Ctx, app bool, pre func(m *mfaState) error,
	apply func(tx *core.Tx, u *user, caller *core.Caller) (any, error)) error {
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	code, err := readCode(c)
	if err != nil {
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
	if u.LockedUntil != nil && u.LockedUntil.After(tx.Now) {
		return core.Unauthorized("account_locked",
			"Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos.")
	}
	m, err := loadMFA(tx, u.ID)
	if err != nil {
		return err
	}
	if err := pre(m); err != nil {
		return err
	}
	if app && core.IsRecoveryCode(code) {
		return invalidCode()
	}
	ok, _, err := h.check(tx, u.ID, m, code)
	if err != nil {
		return err
	}
	if !ok {
		return failCode(tx, &u, invalidCode())
	}
	result, err := apply(tx, &u, caller)
	if err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	if result == nil {
		return core.NoContent(c)
	}
	return core.OK(c, result)
}

func enabled(m *mfaState) error {
	if m.EnabledAt == nil {
		return core.Conflict("mfa_disabled", "O segundo fator não está ativo.")
	}
	return nil
}

// enable is POST /v1/auth/mfa/enable: a code of the app from the secret of the setup turns the
// second factor on; answers the recovery codes (shown once) and ends the other sessions
func (h *handlers) mfaEnable(c fiber.Ctx) error {
	pre := func(m *mfaState) error {
		if m.EnabledAt != nil {
			return core.Conflict("mfa_enabled", "O segundo fator já está ativo.")
		}
		if m.Secret == nil {
			return core.Conflict("mfa_setup_required", "Comece pela leitura do QR code (setup).")
		}
		return nil
	}
	return h.mfaChange(c, true, pre, func(tx *core.Tx, u *user, caller *core.Caller) (any, error) {
		codes, hashes := core.NewRecoveryCodes()
		if err := tx.X("update custom_user set totp_enabled_at = $2, totp_recovery_codes = $3, updated_at = $2 where id = $1",
			u.ID, tx.Now, hashes); err != nil {
			return nil, err
		}
		if err := revokeUser(tx, u.ID, caller.SessionID); err != nil {
			return nil, err
		}
		if err := notify(tx, caller.CompanyID, u, "mfa_enabled", map[string]string{
			"link": h.app.Settings.WebURL + "/account/security"}); err != nil {
			return nil, err
		}
		return core.Obj("recoveryCodes", codes), nil
	})
}

// disable is POST /v1/auth/mfa/disable: a code of the app or a recovery code turns it off
func (h *handlers) mfaDisable(c fiber.Ctx) error {
	return h.mfaChange(c, false, enabled, func(tx *core.Tx, u *user, caller *core.Caller) (any, error) {
		if err := tx.X(`update custom_user set totp_secret = null, totp_enabled_at = null, totp_last_step = 0,
			totp_recovery_codes = '{}', updated_at = $2 where id = $1`, u.ID, tx.Now); err != nil {
			return nil, err
		}
		return nil, notify(tx, caller.CompanyID, u, "mfa_disabled", map[string]string{"by": "você mesmo",
			"link": h.app.Settings.WebURL + "/account/security"})
	})
}

// recoveryCodes is POST /v1/auth/mfa/recovery-codes: a code of the app gives 10 new recovery
// codes, and the old ones stop working
func (h *handlers) mfaRecoveryCodes(c fiber.Ctx) error {
	return h.mfaChange(c, true, enabled, func(tx *core.Tx, u *user, _ *core.Caller) (any, error) {
		codes, hashes := core.NewRecoveryCodes()
		if err := tx.X("update custom_user set totp_recovery_codes = $2 where id = $1", u.ID, hashes); err != nil {
			return nil, err
		}
		return core.Obj("recoveryCodes", codes), nil
	})
}
