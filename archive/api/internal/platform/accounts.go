package platform

import (
	"strings"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"

	"decisao/internal/core"
)

// The platform accounts, for the operators (10 §3.1): an operator creates another with a
// first password, which it signs in with and turns its second factor on. An account is
// blocked, never deleted (its audit stays); there is always an active operator; reset-mfa
// takes the second factor off (a lost phone), so the next signin sets it up again.

// accounts is GET /v1/platform/accounts
func (h *handlers) accounts(c fiber.Ctx) error {
	ctx := c.Context()
	if _, err := h.operator(c); err != nil {
		return err
	}
	items := []any{}
	if err := h.read(ctx, func(db core.Querier) error {
		rows, err := db.Query(ctx, "select "+accountColumns+" from platform_account order by status, name")
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			a, err := scanAccount(rows)
			if err != nil {
				return err
			}
			items = append(items, accountView(a))
		}
		return core.DBErr(rows.Err())
	}); err != nil {
		return err
	}
	return core.OK(c, items)
}

type accountRequest struct {
	Email    *string `json:"email"`
	Name     *string `json:"name"`
	Password *string `json:"password"`
	// operator (default) or partner, with the partner it is of (10 §3.5)
	Role      *string `json:"role"`
	PartnerID *string `json:"partnerId"`
}

// CreateAccount writes a platform account (the CLI makes the first operator with it)
func CreateAccount(tx *core.Tx, caller *core.PlatformCaller, passwords *core.Passwords, email, name, password, role string, partner ...uuid.UUID) (uuid.UUID, error) {
	var taken bool
	if err := tx.Row("select exists (select 1 from platform_account where email = $1)", email).Scan(&taken); err != nil {
		return uuid.Nil, core.DBErr(err)
	}
	if taken {
		return uuid.Nil, core.Conflict("email_already_registered", "E-mail já cadastrado.")
	}
	id := core.NewID()
	var creator *uuid.UUID
	if caller != nil {
		creator = &caller.AccountID
	}
	var partnerID *uuid.UUID
	if len(partner) > 0 {
		partnerID = &partner[0]
	}
	if err := tx.X(`insert into platform_account (id, email, name, password_hash, role, partner_id, created_at, created_by)
		values ($1, $2, $3, $4, $5, $6, $7, $8)`, id, email, name, passwords.Hash(tx.Ctx(), password), role, partnerID, tx.Now, creator); err != nil {
		return uuid.Nil, err
	}
	return id, core.PlatformAudit(tx, caller, "account.created", "account", id.String(),
		map[string]any{"email": email, "role": role, "partnerId": partnerID})
}

// createAccount is POST /v1/platform/accounts: an operator
func (h *handlers) createAccount(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var request accountRequest
	if err := body.Parse("request", &request); err != nil {
		return err
	}
	var e core.Errors
	core.Check(&e, "email", text(request.Email), []core.Rule{core.NotBlank, core.Email, core.Max(255)})
	core.Check(&e, "name", text(request.Name), []core.Rule{core.NotBlank, core.Max(255)})
	core.Check(&e, "password", text(request.Password), []core.Rule{core.NotNull})
	role := core.PlatformOperator
	var partner []uuid.UUID
	if request.Role != nil && *request.Role == core.PlatformPartner {
		role = core.PlatformPartner
		id, ok := uuid.UUID{}, false
		if request.PartnerID != nil {
			id, ok = core.ParseUUID(*request.PartnerID)
		}
		if !ok {
			e.Add("partnerId", "Informe o parceiro da conta.")
		} else {
			partner = []uuid.UUID{id}
		}
	} else if request.Role != nil && *request.Role != core.PlatformOperator {
		e.Add("role", "operator ou partner")
	}
	if err := e.Check(); err != nil {
		return err
	}
	email := core.NormalizeEmail(*request.Email)
	for _, message := range core.PolicyErrors(request.Password, email) {
		e.Add("password", message)
	}
	if err := e.Check(); err != nil {
		return err
	}
	tx, err := h.begin(c, caller)
	if err != nil {
		return err
	}
	defer tx.Close()
	if len(partner) > 0 {
		var found bool
		if err := tx.Row("select exists (select 1 from platform_partner where id = $1)", partner[0]).Scan(&found); err != nil {
			return core.DBErr(err)
		}
		if !found {
			return core.Invalid("partnerId", "Parceiro não encontrado.")
		}
	}
	id, err := CreateAccount(tx, caller, h.app.Passwords, email, strings.TrimSpace(*request.Name), *request.Password, role, partner...)
	if err != nil {
		return err
	}
	a, err := scanAccount(tx.Row("select "+accountColumns+" from platform_account where id = $1", id))
	if err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.Created(c, accountView(a), "/v1/platform/accounts/"+id.String())
}

// updateAccount is PUT /v1/platform/accounts/{id}: the name
func (h *handlers) updateAccount(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var request accountRequest
	if err := body.Parse("request", &request); err != nil {
		return err
	}
	var e core.Errors
	core.Check(&e, "name", text(request.Name), []core.Rule{core.NotBlank, core.Max(255)})
	if err := e.Check(); err != nil {
		return err
	}
	return h.changeAccount(c, caller, "account.updated", func(tx *core.Tx, a *account) error {
		return tx.X("update platform_account set name = $1, updated_at = $2 where id = $3", strings.TrimSpace(*request.Name), tx.Now, a.ID)
	})
}

// blockAccount is POST /v1/platform/accounts/{id}/block: its sessions end
func (h *handlers) blockAccount(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	return h.changeAccount(c, caller, "account.blocked", func(tx *core.Tx, a *account) error {
		if a.ID == caller.AccountID {
			return core.Conflict("self", "Você não pode bloquear a própria conta.")
		}
		if a.Role == core.PlatformOperator && a.Status == "active" {
			var others int64
			if err := tx.Row(`select count(*) from platform_account where role = 'operator' and status = 'active' and id <> $1`,
				a.ID).Scan(&others); err != nil {
				return core.DBErr(err)
			}
			if others == 0 {
				return core.Conflict("last_operator", "A plataforma precisa de ao menos um operador ativo.")
			}
		}
		return endSessions(tx, a.ID, "update platform_account set status = 'blocked', updated_at = $1 where id = $2")
	})
}

// unblockAccount is POST /v1/platform/accounts/{id}/unblock
func (h *handlers) unblockAccount(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	return h.changeAccount(c, caller, "account.unblocked", func(tx *core.Tx, a *account) error {
		return tx.X("update platform_account set status = 'active', failed_login_count = 0, locked_until = null, updated_at = $1 where id = $2",
			tx.Now, a.ID)
	})
}

// resetMFA is POST /v1/platform/accounts/{id}/reset-mfa: its sessions end too
func (h *handlers) resetMFA(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	return h.changeAccount(c, caller, "mfa.reset", func(tx *core.Tx, a *account) error {
		return endSessions(tx, a.ID, `update platform_account set totp_secret = null, totp_enabled_at = null, totp_last_step = 0,
			updated_at = $1 where id = $2`)
	})
}

// endSessions runs the update (with $1 now, $2 the account) and revokes the sessions
func endSessions(tx *core.Tx, id uuid.UUID, update string) error {
	if err := tx.X(update, tx.Now, id); err != nil {
		return err
	}
	return tx.X("update platform_session set revoked_at = $1 where account_id = $2 and revoked_at is null", tx.Now, id)
}

func (h *handlers) changeAccount(c fiber.Ctx, caller *core.PlatformCaller, action string, change func(*core.Tx, *account) error) error {
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	tx, err := h.begin(c, caller)
	if err != nil {
		return err
	}
	defer tx.Close()
	a, err := scanAccount(tx.Row("select "+accountColumns+" from platform_account where id = $1 for update", id))
	if err != nil {
		return err
	}
	if a == nil {
		return core.NotFound()
	}
	if err := change(tx, a); err != nil {
		return err
	}
	if err := core.PlatformAudit(tx, caller, action, "account", id.String(), nil); err != nil {
		return err
	}
	if a, err = scanAccount(tx.Row("select "+accountColumns+" from platform_account where id = $1", id)); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.OK(c, accountView(a))
}

// audit is GET /v1/platform/audit?accountId=&targetType=&targetId=: the newest first
func (h *handlers) audit(c fiber.Ctx) error {
	ctx := c.Context()
	if _, err := h.operator(c); err != nil {
		return err
	}
	origin := core.OriginOf(c)
	page, size, err := core.Paging(origin)
	if err != nil {
		return err
	}
	accountID, err := origin.UUIDParam("accountId")
	if err != nil {
		return err
	}
	targetType, _ := origin.Param("targetType")
	targetID, _ := origin.Param("targetId")
	where := "($1::uuid is null or l.account_id = $1) and ($2 = '' or l.target_type = $2) and ($3 = '' or l.target_id = $3)"
	args := []any{accountID, targetType, targetID}
	items := []any{}
	var total int64
	if err := h.read(ctx, func(db core.Querier) error {
		if err := db.QueryRow(ctx, "select count(*) from platform_audit l where "+where, args...).Scan(&total); err != nil {
			return core.DBErr(err)
		}
		rows, err := db.Query(ctx, `select l.id, l.account_id, a.name, a.email, l.action, l.target_type, l.target_id, l.data, l.ip,
			l.created_at from platform_audit l left join platform_account a on a.id = l.account_id where `+where+
			" order by l.created_at desc, l.id desc limit $4 offset $5", append(args, size, page*size)...)
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			var id uuid.UUID
			var account *uuid.UUID
			var name, email, kind, target, ip *string
			var action string
			var data map[string]any
			var at time.Time
			if err := rows.Scan(&id, &account, &name, &email, &action, &kind, &target, &data, &ip, &at); err != nil {
				return core.DBErr(err)
			}
			items = append(items, core.Obj("id", id, "accountId", account, "accountName", name, "accountEmail", email,
				"action", action, "targetType", kind, "targetId", target, "data", data, "ip", ip, "createdAt", core.Instant(at)))
		}
		return core.DBErr(rows.Err())
	}); err != nil {
		return err
	}
	return core.Page(c, origin, items, page, size, total)
}
