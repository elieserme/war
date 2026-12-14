package auth

import (
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"

	"decisao/internal/core"
	"decisao/internal/dbq"
)

// The manager's approval of a discount (04 §11.1). The seller, signed in, asks a manager to
// type their e-mail and password on the seller's screen; POST /v1/auth/verify-approval checks
// them and answers a token of 5 minutes (core.IssueApproval) that the sale sends as
// approvalToken, recording the manager in approvedDiscountBy.
//
// A refusal is 403 approval_denied, never a 401: the seller's own session is fine. Wrong
// passwords count against the manager's account like a signin (maxFailedLogins locks it), so
// the screen of a seller is no way to guess a manager's password.

type approvalRequest struct {
	Email    *string `json:"email"`
	Password *string `json:"password"`
}

func approvalDenied() error {
	return core.Forbidden("approval_denied", "E-mail ou senha do aprovador inválidos, ou ele não pode aprovar descontos nesta empresa.")
}

// verifyApproval is POST /v1/auth/verify-approval
func (h *handlers) verifyApproval(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var request approvalRequest
	if err := body.Parse("request", &request); err != nil {
		return err
	}
	tenant, err := caller.ActiveCompany()
	if err != nil {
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
		return approvalDenied()
	}
	if found.LockedUntil != nil && found.LockedUntil.After(now) {
		h.app.Passwords.MatchDummy(ctx, password)
		return approvalDenied()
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
	if !matches {
		count, locked := u.FailedLoginCount+1, u.LockedUntil
		if count >= maxFailedLogins {
			count, locked = 0, ptr(now.Add(15*time.Minute))
			core.SecurityLog("account_locked", "userId", u.ID, "by", "approval")
		}
		if err := dbq.New(tx).RecordFailedLogin(ctx, dbq.RecordFailedLoginParams{FailedLoginCount: count, LockedUntil: locked,
			ID: u.ID}); err != nil {
			return core.DBErr(err)
		}
		if err := tx.Commit(); err != nil {
			return err
		}
		return approvalDenied()
	}
	if err := checkNotBlocked(tx, u.ID); err != nil {
		return approvalDenied()
	}
	// The manager must be an active member of the company with the permission
	var membership uuid.UUID
	err = tx.Row("select id from membership where tenant_id = $1 and user_id = $2", tenant, u.ID).Scan(&membership)
	if core.IsNoRows(err) {
		return approvalDenied()
	}
	if err != nil {
		return core.DBErr(err)
	}
	access, err := h.app.Accesses.Load(ctx, h.app.DB, tenant, membership)
	if err != nil {
		return err
	}
	if !access.Active || !(access.Owner || access.Permissions["sales.discount_override"]) {
		return approvalDenied()
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	token, expires, err := h.app.JWT.IssueApproval(u.ID, caller.UserID, tenant, now)
	if err != nil {
		return &core.Internal{Cause: err}
	}
	return core.OK(c, core.Obj("approvalToken", token, "approvedBy", u.ID.String(), "approverName", u.Name,
		"expiresAt", core.Instant(expires)))
}
