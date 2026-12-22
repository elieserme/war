package support

import (
	"strings"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"

	"decisao/internal/core"
)

// The routes of the company (/v1/support): any active member opens a ticket and sees its own;
// support.manage sees and answers every ticket of the company. They write even when the
// company is read only (core.Authenticate): an unpaid company may still ask for help.

const companyTickets = "/v1/support/tickets/"

// member is the caller with an active membership
func (h *handlers) member(c fiber.Ctx) (*core.Caller, string, error) {
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return nil, "", err
	}
	company, err := caller.Company()
	if err != nil {
		return nil, "", err
	}
	if !caller.Access().Active {
		return nil, "", core.Forbidden(core.Inactive, "O acesso a esta empresa está suspenso.")
	}
	return caller, company, nil
}

// visible is whether the caller sees the ticket: its own, or any with support.manage
func visible(caller *core.Caller, t *ticket) bool {
	return caller.Can(Manage) || (t.UserID != nil && *t.UserID == caller.UserID)
}

// tickets is GET /v1/support/tickets?status=&q=&mine=true: status is one, or open (any but
// closed); q is the subject or the number; mine keeps the caller's own for support.manage
func (h *handlers) tickets(c fiber.Ctx) error {
	caller, company, err := h.member(c)
	if err != nil {
		return err
	}
	origin := core.OriginOf(c)
	status, _ := origin.Param("status")
	q, _ := origin.Param("q")
	q = strings.TrimSpace(q)
	all := caller.Can(Manage) && !origin.Flag("mine")
	where := "t.company_id = $1 and ($2 or t.user_id = $3) and " + strings.ReplaceAll(statusFilter, "$S", "$4") +
		" and ($5 = '' or t.subject ilike $6 or t.number::text = $5)"
	return h.list(c, where, []any{company, all, caller.UserID, status, q, like(q)})
}

// ticket is GET /v1/support/tickets/{id}: with its messages; 404 for one the caller does not see
func (h *handlers) ticket(c fiber.Ctx) error {
	ctx := c.Context()
	caller, company, err := h.member(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	var view *core.Object
	if err := h.app.DB.Global(ctx, func(q core.Querier) error {
		t, err := load(ctx, q, id, company)
		if err != nil || t == nil || !visible(caller, t) {
			return err
		}
		view, err = h.detail(ctx, q, t)
		return err
	}); err != nil {
		return err
	}
	if view == nil {
		return core.NotFound()
	}
	return core.OK(c, view)
}

// userName is the name of the user, kept with the message
func userName(tx *core.Tx, id uuid.UUID) (string, error) {
	var name string
	return name, core.DBErr(tx.Row("select name from custom_user where id = $1", id).Scan(&name))
}

// open is POST /v1/support/tickets: subject, category, body and files; waits for the support,
// who hears of it by e-mail
func (h *handlers) open(c fiber.Ctx) error {
	ctx := c.Context()
	caller, company, err := h.member(c)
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
	id := core.NewID()
	files, remove, err := h.store(ctx, company, id, m.Files)
	if err != nil {
		return err
	}
	err = func() error {
		tx, err := core.Begin(ctx, h.app, "", caller.UserID)
		if err != nil {
			return err
		}
		defer tx.Close()
		name, err := userName(tx, caller.UserID)
		if err != nil {
			return err
		}
		if err := tx.X(`insert into support_ticket (id, company_id, user_id, subject, category, status, opened_by,
			last_message_at, created_at) values ($1, $2, $3, $4, $5, 'waiting_support', 'user', $6, $6)`,
			id, company, caller.UserID, strings.TrimSpace(m.Subject), m.Category, tx.Now); err != nil {
			return err
		}
		if err := insertMessage(tx, id, "user", &caller.UserID, nil, name, m.Body, files); err != nil {
			return err
		}
		t, err := load(ctx, tx, id, company)
		if err != nil {
			return err
		}
		if err := h.toTeam(tx, t, "support_opened", name, m.Body); err != nil {
			return err
		}
		return tx.Commit()
	}()
	if err != nil {
		remove()
		return err
	}
	return h.answer(c, id, fiber.StatusCreated, companyTickets)
}

// reply is POST /v1/support/tickets/{id}/messages: body and files. The ticket waits for the
// support again; a closed one reopens within 7 days of its close, and after that is 409
// ticket_closed (a new ticket)
func (h *handlers) reply(c fiber.Ctx) error {
	ctx := c.Context()
	caller, company, err := h.member(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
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
	files, remove, err := h.store(ctx, company, id, m.Files)
	if err != nil {
		return err
	}
	err = func() error {
		tx, err := core.Begin(ctx, h.app, "", caller.UserID)
		if err != nil {
			return err
		}
		defer tx.Close()
		t, err := lock(tx, id, company)
		if err != nil {
			return err
		}
		if !visible(caller, t) {
			return core.NotFound()
		}
		if t.Status == "closed" && tx.Now.After(*t.reopenUntil()) {
			return core.Conflict("ticket_closed", "O chamado foi encerrado há mais de 7 dias. Abra um novo chamado.")
		}
		name, err := userName(tx, caller.UserID)
		if err != nil {
			return err
		}
		if err := tx.X(`update support_ticket set status = 'waiting_support', closed_at = null, closed_by = null,
			last_message_at = $2, updated_at = $2 where id = $1`, id, tx.Now); err != nil {
			return err
		}
		if err := insertMessage(tx, id, "user", &caller.UserID, nil, name, m.Body, files); err != nil {
			return err
		}
		if err := h.toTeam(tx, t, "support_user_reply", name, m.Body); err != nil {
			return err
		}
		return tx.Commit()
	}()
	if err != nil {
		remove()
		return err
	}
	return h.answer(c, id, fiber.StatusCreated, companyTickets)
}
