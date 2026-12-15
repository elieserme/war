package auth

import (
	"slices"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"

	"decisao/internal/core"
	"decisao/internal/dbq"
)

// The sign in with Google and with Apple (02 §5.7), optional: the e-mail and password always
// work. The client signs the person in at the provider and sends its ID token
// (core.SocialVerifier checks it). The account of the provider is linked to a user of ours
// (user_identity) the first time, by the e-mail the provider checked, or by the user signed in
// (Minha conta, needed for the e-mails hidden by Apple); a person without an account creates it
// with the e-mail and the password. The second factor is still asked.
//
// An owner of a company of the user, or the support at the user's request, turns it off for the
// user (social_login_disabled_at): the accounts linked are unlinked, the sessions end and only
// the password signs in, until an owner or the support turns it on again (an owner cannot turn
// on what the support turned off).

// providerNames are the names of the providers in the messages
var providerNames = map[string]string{"google": "Google", "apple": "Apple"}

type socialRequest struct {
	Provider *string `json:"provider"`
	IDToken  *string `json:"idToken"`
	Nonce    *string `json:"nonce"`
	TenantID *string `json:"tenantId"`
}

func socialDisabled() error {
	return core.Forbidden("social_login_disabled",
		"O login com Google e Apple está desativado nesta conta. Entre com o e-mail e a senha.")
}

// identity reads the request and checks its ID token: 422 without the provider or the token,
// 503 social_login_unavailable for a provider not configured, 401 invalid_social_token for a
// token that does not check
func (h *handlers) identity(c fiber.Ctx) (*socialRequest, *core.SocialIdentity, error) {
	body, err := core.ReadBody(c)
	if err != nil {
		return nil, nil, err
	}
	var request socialRequest
	if err := body.Parse("request", &request); err != nil {
		return nil, nil, err
	}
	var e core.Errors
	core.Check(&e, "provider", text(request.Provider), []core.Rule{core.NotBlank})
	core.Check(&e, "idToken", text(request.IDToken), []core.Rule{core.NotBlank, core.Max(8192)})
	core.Check(&e, "nonce", text(request.Nonce), []core.Rule{core.Max(255)})
	if err := e.Check(); err != nil {
		return nil, nil, err
	}
	provider := *request.Provider
	if !slices.Contains(core.SocialProviders, provider) {
		return nil, nil, core.Invalid("provider", "Use google ou apple.")
	}
	if !h.app.Social.Configured(provider) {
		return nil, nil, core.NewProblem(503, "social_login_unavailable", "Indisponível",
			"O login com "+providerNames[provider]+" não está disponível.")
	}
	id, err := h.app.Social.Verify(c.Context(), provider, *request.IDToken, deref(request.Nonce))
	if err != nil {
		core.SecurityEvent(c, "social_token_invalid", "provider", provider, "error", err.Error())
		return nil, nil, core.Unauthorized("invalid_social_token",
			"Não foi possível confirmar a sua conta "+providerNames[provider]+". Tente de novo.")
	}
	return &request, id, nil
}

// socialOff is whether the sign in with the providers is off for the user, locking the row
func socialOff(tx *core.Tx, user uuid.UUID) (bool, error) {
	var off bool
	err := tx.Row("select social_login_disabled_at is not null from custom_user where id = $1 for update", user).Scan(&off)
	if core.IsNoRows(err) {
		return false, core.NotFound()
	}
	return off, core.DBErr(err)
}

// link links the account of the provider to the user and tells them by e-mail
func link(tx *core.Tx, company string, u *user, id *core.SocialIdentity) error {
	var email *string
	if id.Email != "" {
		email = &id.Email
	}
	if err := tx.X(`insert into user_identity (id, user_id, provider, subject, email, created_at, last_used_at)
		values ($1, $2, $3, $4, $5, $6, $6)`, core.NewID(), u.ID, id.Provider, id.Subject, email, tx.Now); err != nil {
		return err
	}
	return notify(tx, company, u, "social_login_linked", map[string]string{"provider": providerNames[id.Provider],
		"link": tx.App.Settings.WebURL + "/account/security"})
}

// socialSignin is POST /v1/auth/social: the ID token of Google or Apple gives the tokens of a new
// session (or the challenge of the second factor), as the password does in signin. The account
// of the provider already linked names the user; else the e-mail the provider checked, which
// links it. 401 social_account_not_found when neither finds a user: the person signs up with
// the e-mail and the password, or links the account in Minha conta (an e-mail hidden by Apple).
func (h *handlers) socialSignin(c fiber.Ctx) error {
	ctx := c.Context()
	request, id, err := h.identity(c)
	if err != nil {
		return err
	}
	var userID uuid.UUID
	var linked bool
	if err := h.app.DB.Global(ctx, func(db core.Querier) error {
		err := db.QueryRow(ctx, "select user_id from user_identity where provider = $1 and subject = $2",
			id.Provider, id.Subject).Scan(&userID)
		if err == nil {
			linked = true
			return nil
		}
		if !core.IsNoRows(err) {
			return core.DBErr(err)
		}
		if id.Email == "" || !id.EmailVerified {
			return nil
		}
		found, err := dbq.New(db).UserByEmail(ctx, id.Email)
		if err == nil {
			userID = found.ID
		} else if !core.IsNoRows(err) {
			return core.DBErr(err)
		}
		return nil
	}); err != nil {
		return err
	}
	if userID == uuid.Nil {
		return core.Unauthorized("social_account_not_found",
			"Não há conta com este e-mail "+providerNames[id.Provider]+". Entre com o e-mail e a senha, ou crie a sua conta.")
	}
	tx, err := h.global(c, userID)
	if err != nil {
		return err
	}
	defer tx.Close()
	u, err := userByID(tx, tx, userID, true)
	if err != nil {
		return err
	}
	if u.LockedUntil != nil && u.LockedUntil.After(tx.Now) {
		return core.Unauthorized("account_locked",
			"Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos.")
	}
	off, err := socialOff(tx, u.ID)
	if err != nil {
		return err
	}
	if off {
		return socialDisabled()
	}
	if err := checkNotBlocked(tx, u.ID); err != nil {
		return err
	}
	if linked {
		if err := tx.X("update user_identity set last_used_at = $3 where provider = $1 and subject = $2",
			id.Provider, id.Subject, tx.Now); err != nil {
			return err
		}
	} else {
		var other bool
		if err := tx.Row("select exists (select 1 from user_identity where user_id = $1 and provider = $2)",
			u.ID, id.Provider).Scan(&other); err != nil {
			return core.DBErr(err)
		}
		if other {
			// Another account of the provider is linked to the user: this one is not taken over
			return core.Unauthorized("social_account_not_found", "Esta conta "+providerNames[id.Provider]+
				" não está conectada à sua conta. Entre com o e-mail e a senha, ou com a conta "+providerNames[id.Provider]+" conectada.")
		}
		company, _ := chooseCompany(tx, &u, nil)
		if err := link(tx, company, &u, id); err != nil {
			return err
		}
		core.SecurityEvent(c, "social_linked", "userId", u.ID, "provider", id.Provider)
	}
	// With the second factor, the provider gives a challenge, as the password does
	if u.MfaEnabled {
		response, err := h.challenge(u.ID, request.TenantID)
		if err != nil {
			return err
		}
		if err := tx.Commit(); err != nil {
			return err
		}
		return core.OK(c, response)
	}
	if err := dbq.New(tx).RecordLogin(ctx, dbq.RecordLoginParams{PasswordHash: u.PasswordHash, LastLoginAt: &tx.Now,
		ID: u.ID}); err != nil {
		return core.DBErr(err)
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

// socialStatus answers the sign in with the providers of the user: whether it is on, who turned
// it off, the providers configured and the accounts linked
func (h *handlers) socialStatus(c fiber.Ctx, db core.Querier, user uuid.UUID) (*core.Object, error) {
	ctx := c.Context()
	var disabledAt *time.Time
	var disabledBy *string
	err := db.QueryRow(ctx, "select social_login_disabled_at, social_login_disabled_by from custom_user where id = $1",
		user).Scan(&disabledAt, &disabledBy)
	if core.IsNoRows(err) {
		return nil, core.NotFound()
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	rows, err := db.Query(ctx, `select provider, email, created_at, last_used_at from user_identity where user_id = $1
		order by array_position(array['google', 'apple']::text[], provider::text)`, user)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	identities := []any{}
	for rows.Next() {
		var provider string
		var email *string
		var created time.Time
		var used *time.Time
		if err := rows.Scan(&provider, &email, &created, &used); err != nil {
			return nil, core.DBErr(err)
		}
		identities = append(identities, core.Obj("provider", provider, "email", email, "createdAt", core.Instant(created),
			"lastUsedAt", core.InstantPtr(used)))
	}
	if err := rows.Err(); err != nil {
		return nil, core.DBErr(err)
	}
	return core.Obj("enabled", disabledAt == nil, "disabledAt", core.InstantPtr(disabledAt), "disabledBy", disabledBy,
		"providers", h.app.Social.Enabled(), "identities", identities), nil
}

// social is GET /v1/auth/social: the sign in with Google and Apple of the user signed in
func (h *handlers) social(c fiber.Ctx) error {
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	var view *core.Object
	if err := h.app.DB.Global(c.Context(), func(db core.Querier) error {
		view, err = h.socialStatus(c, db, caller.UserID)
		return err
	}); err != nil {
		return err
	}
	return core.OK(c, view)
}

// socialLink is POST /v1/auth/social/link: the user signed in links an account of the provider
// (the ID token of the provider). 409 social_identity_taken when the account is linked to
// another user, social_identity_exists when the user has another account of the provider
// linked; 403 social_login_disabled when it is off for the user.
func (h *handlers) socialLink(c fiber.Ctx) error {
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	_, id, err := h.identity(c)
	if err != nil {
		return err
	}
	tx, err := h.global(c, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	off, err := socialOff(tx, caller.UserID)
	if err != nil {
		return err
	}
	if off {
		return socialDisabled()
	}
	var owner uuid.UUID
	err = tx.Row("select user_id from user_identity where provider = $1 and subject = $2", id.Provider, id.Subject).Scan(&owner)
	if err == nil {
		if owner == caller.UserID {
			return h.answerSocial(c, tx, caller.UserID)
		}
		return core.Conflict("social_identity_taken", "Esta conta "+providerNames[id.Provider]+" já está conectada a outro usuário.")
	}
	if !core.IsNoRows(err) {
		return core.DBErr(err)
	}
	var other bool
	if err := tx.Row("select exists (select 1 from user_identity where user_id = $1 and provider = $2)",
		caller.UserID, id.Provider).Scan(&other); err != nil {
		return core.DBErr(err)
	}
	if other {
		return core.Conflict("social_identity_exists", "Já há uma conta "+providerNames[id.Provider]+
			" conectada. Desconecte-a antes de conectar outra.")
	}
	u, err := userByID(tx, tx, caller.UserID, false)
	if err != nil {
		return err
	}
	if err := link(tx, caller.CompanyID, &u, id); err != nil {
		return err
	}
	core.SecurityEvent(c, "social_linked", "userId", u.ID, "provider", id.Provider)
	return h.answerSocial(c, tx, caller.UserID)
}

// answerSocial commits tx and answers the status of the user
func (h *handlers) answerSocial(c fiber.Ctx, tx *core.Tx, user uuid.UUID) error {
	view, err := h.socialStatus(c, tx, user)
	if err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.OK(c, view)
}

// socialUnlink is DELETE /v1/auth/social/{provider}: the user unlinks the account of the
// provider (404 when none is linked)
func (h *handlers) socialUnlink(c fiber.Ctx) error {
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	provider := c.Params("provider")
	if !slices.Contains(core.SocialProviders, provider) {
		return core.NotFound()
	}
	tx, err := h.global(c, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	tag, err := tx.Tx.Exec(tx.Ctx(), "delete from user_identity where user_id = $1 and provider = $2", caller.UserID, provider)
	if err != nil {
		return core.DBErr(err)
	}
	if tag.RowsAffected() == 0 {
		return core.NotFound()
	}
	return h.answerSocial(c, tx, caller.UserID)
}
