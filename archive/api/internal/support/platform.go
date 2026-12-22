package support

import (
	"strings"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/jackc/pgx/v5"

	"decisao/internal/core"
)

// The routes of the operators (/v1/platform/support): the tickets of every company; an
// operator opens one for a user of a company, answers and closes them. Each change is audited
// (platform_audit) and the user hears of it by e-mail.

const platformTickets = "/v1/platform/support/tickets/"

func (h *handlers) operator(c fiber.Ctx) (*core.PlatformCaller, error) {
	caller, err := h.app.PlatformAuthenticate(c)
	if err != nil {
		return nil, err
	}
	return caller, caller.Operator()
}

// platformTickets is GET /v1/platform/support/tickets?status=&companyId=&category=&q=: q is
// the subject, the name or the CNPJ of the company, or the number
func (h *handlers) platformTickets(c fiber.Ctx) error {
	if _, err := h.operator(c); err != nil {
		return err
	}
	origin := core.OriginOf(c)
	status, _ := origin.Param("status")
	company, _ := origin.Param("companyId")
	category, _ := origin.Param("category")
	q, _ := origin.Param("q")
	q = strings.TrimSpace(q)
	where := strings.ReplaceAll(statusFilter, "$S", "$1") + ` and ($2 = '' or t.company_id = upper($2))
		and ($3 = '' or t.category = $3)
		and ($4 = '' or t.subject ilike $5 or c.trade_name ilike $5 or c.legal_name ilike $5 or t.company_id = upper($4)
			or t.number::text = $4)`
	return h.list(c, where, []any{status, strings.TrimSpace(company), category, q, like(q)})
}

// platformTicket is GET /v1/platform/support/tickets/{id}
func (h *handlers) platformTicket(c fiber.Ctx) error {
	if _, err := h.operator(c); err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	return h.answer(c, id, fiber.StatusOK, "")
}

func accountName(tx *core.Tx, id uuid.UUID) (string, error) {
	var name string
	return name, core.DBErr(tx.Row("select name from platform_account where id = $1", id).Scan(&name))
}

// platformOpen is POST /v1/platform/support/tickets: companyId, userId (a user of the
// company), subject, category, body and files; waits for the user, who hears of it by e-mail
func (h *handlers) platformOpen(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	m, err := readMessage(c)
	if err != nil {
		return err
	}
	if err := m.check(true); err != nil {
		return err
	}
	var e core.Errors
	if m.CompanyID == "" {
		e.Add("companyId", "não deve ser nulo")
	}
	if m.UserID == nil {
		e.Add("userId", "não deve ser nulo")
	}
	if err := e.Check(); err != nil {
		return err
	}
	if err := h.app.DB.Global(ctx, func(q core.Querier) error {
		var found bool
		if err := q.QueryRow(ctx, "select exists (select 1 from company where id = $1)", m.CompanyID).Scan(&found); err != nil {
			return core.DBErr(err)
		}
		if !found {
			return core.Invalid("companyId", "empresa não encontrada")
		}
		err := q.QueryRow(ctx, "select true from user_company where company_id = $1 and user_id = $2", m.CompanyID, *m.UserID).Scan(&found)
		if err == pgx.ErrNoRows {
			return core.Invalid("userId", "não é usuário da empresa")
		}
		return core.DBErr(err)
	}); err != nil {
		return err
	}
	id := core.NewID()
	files, remove, err := h.store(ctx, m.CompanyID, id, m.Files)
	if err != nil {
		return err
	}
	err = func() error {
		tx, err := core.Begin(ctx, h.app, "", caller.AccountID)
		if err != nil {
			return err
		}
		defer tx.Close()
		name, err := accountName(tx, caller.AccountID)
		if err != nil {
			return err
		}
		if err := tx.X(`insert into support_ticket (id, company_id, user_id, subject, category, status, opened_by,
			account_id, last_message_at, created_at) values ($1, $2, $3, $4, $5, 'waiting_user', 'operator', $6, $7, $7)`,
			id, m.CompanyID, *m.UserID, strings.TrimSpace(m.Subject), m.Category, caller.AccountID, tx.Now); err != nil {
			return err
		}
		if err := insertMessage(tx, id, "operator", nil, &caller.AccountID, name, m.Body, files); err != nil {
			return err
		}
		t, err := load(ctx, tx, id, "")
		if err != nil {
			return err
		}
		if err := h.toUser(tx, t, "support_created", m.Body); err != nil {
			return err
		}
		if err := core.PlatformAudit(tx, caller, "support.ticket_opened", "support_ticket", id.String(),
			map[string]any{"number": t.Number, "company": t.CompanyID, "subject": t.Subject}); err != nil {
			return err
		}
		return tx.Commit()
	}()
	if err != nil {
		remove()
		return err
	}
	return h.answer(c, id, fiber.StatusCreated, platformTickets)
}

// change runs fn on the ticket of the path, locked, audits action and answers the ticket
func (h *handlers) change(c fiber.Ctx, caller *core.PlatformCaller, action string, status int, files []upload,
	fn func(tx *core.Tx, t *ticket, stored []stored) error) error {
	ctx := c.Context()
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	var company string
	if err := h.app.DB.Global(ctx, func(q core.Querier) error {
		t, err := load(ctx, q, id, "")
		if t != nil {
			company = t.CompanyID
		}
		return err
	}); err != nil {
		return err
	}
	if company == "" {
		return core.NotFound()
	}
	written, remove, err := h.store(ctx, company, id, files)
	if err != nil {
		return err
	}
	err = func() error {
		tx, err := core.Begin(ctx, h.app, "", caller.AccountID)
		if err != nil {
			return err
		}
		defer tx.Close()
		t, err := lock(tx, id, "")
		if err != nil {
			return err
		}
		if err := fn(tx, t, written); err != nil {
			return err
		}
		if err := core.PlatformAudit(tx, caller, action, "support_ticket", id.String(),
			map[string]any{"number": t.Number, "company": t.CompanyID}); err != nil {
			return err
		}
		return tx.Commit()
	}()
	if err != nil {
		remove()
		return err
	}
	return h.answer(c, id, status, platformTickets)
}

// platformReply is POST /v1/platform/support/tickets/{id}/messages: body and files. The ticket
// waits for the user, reopened if it was closed, and the user hears of it by e-mail
func (h *handlers) platformReply(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	m, err := readMessage(c)
	if err != nil {
		return err
	}
	if err := m.check(false); err != nil {
		return err
	}
	return h.change(c, caller, "support.ticket_replied", fiber.StatusCreated, m.Files, func(tx *core.Tx, t *ticket, files []stored) error {
		name, err := accountName(tx, caller.AccountID)
		if err != nil {
			return err
		}
		if err := tx.X(`update support_ticket set status = 'waiting_user', closed_at = null, closed_by = null,
			last_message_at = $2, updated_at = $2 where id = $1`, t.ID, tx.Now); err != nil {
			return err
		}
		if err := insertMessage(tx, t.ID, "operator", nil, &caller.AccountID, name, m.Body, files); err != nil {
			return err
		}
		return h.toUser(tx, t, "support_reply", m.Body)
	})
}

// close is POST /v1/platform/support/tickets/{id}/close: 409 ticket_closed when it is already;
// the user hears of it by e-mail and may reopen it within 7 days by replying
func (h *handlers) close(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	return h.change(c, caller, "support.ticket_closed", fiber.StatusOK, nil, func(tx *core.Tx, t *ticket, _ []stored) error {
		if t.Status == "closed" {
			return core.Conflict("ticket_closed", "O chamado já está encerrado.")
		}
		if err := tx.X(`update support_ticket set status = 'closed', closed_at = $2, closed_by = $3, updated_at = $2
			where id = $1`, t.ID, tx.Now, caller.AccountID); err != nil {
			return err
		}
		return h.toUser(tx, t, "support_closed", "")
	})
}
