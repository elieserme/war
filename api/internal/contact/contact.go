// Package contact handles public contact form entries from the marketing website and their
// management by platform operators in the admin console.
//
//	open ──(an operator replies by e-mail)──▶ replied ──(an operator closes)──▶ closed
//	closed ──(an operator replies or reopens)──▶ replied / open
//
// contact_message and contact_reply are global, platform-internal tables (no tenant_id and
// never granted to decisao_tenant). New submissions notify SUPPORT_EMAIL when configured; each
// operator reply sends an e-mail to the sender and is recorded in platform_audit.
package contact

import (
	"context"
	"fmt"
	"strconv"
	"strings"
	"time"
	"unicode/utf8"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/jackc/pgx/v5"

	"decisao/internal/core"
)

const (
	platformContacts = "/v1/platform/contacts/"
	maxName          = 255
	maxEmail         = 255
	maxPhone         = 40
	maxSubject       = 200
	maxBody          = 10_000
	excerptSize      = 600
	defaultReplyMail = "info@decisao.net"
)

var validLocales = map[string]bool{"pt-br": true, "en": true, "es": true}

type handlers struct{ app *core.App }

// Routes adds POST /v1/contact (public) and /v1/platform/contacts (operators).
func Routes(app *core.App, r *core.Router) {
	h := &handlers{app: app}
	r.POST("/v1/contact", h.submit)
	p := r.Group("/v1/platform/contacts")
	p.GET("", h.list)
	p.GET("/:id", h.get)
	p.POST("/:id/replies", h.reply)
	p.POST("/:id/close", h.close)
	p.POST("/:id/reopen", h.reopen)
}

type submitRequest struct {
	Name    *string `json:"name"`
	Email   *string `json:"email"`
	Phone   *string `json:"phone"`
	Subject *string `json:"subject"`
	Message *string `json:"message"`
	Locale  *string `json:"locale"`
	// Honeypot field: hidden on the form; bots that fill it get a silent 201 without storing.
	Website *string `json:"website"`
}

type replyRequest struct {
	Body *string `json:"body"`
}

func text(p *string) any {
	if p == nil {
		return nil
	}
	return *p
}

func trimPtr(p *string) *string {
	if p == nil {
		return nil
	}
	s := strings.TrimSpace(*p)
	if s == "" {
		return nil
	}
	return &s
}

func excerpt(body string) string {
	s := strings.TrimSpace(body)
	if utf8.RuneCountInString(s) > excerptSize {
		return string([]rune(s)[:excerptSize]) + "…"
	}
	return s
}

func like(q string) string {
	q = strings.NewReplacer(`\`, `\\`, `%`, `\%`, `_`, `\_`).Replace(strings.TrimSpace(q))
	return "%" + q + "%"
}

type entry struct {
	ID             uuid.UUID
	Number         int64
	Name           string
	Email          string
	Phone          *string
	Subject        string
	Message        string
	Locale         string
	Status         string
	IP             *string
	LastActivityAt time.Time
	RepliedAt      *time.Time
	ClosedAt       *time.Time
	CreatedAt      time.Time
	Replies        int64
}

const entryColumns = `c.id, c.number, c.name, c.email, c.phone, c.subject, c.message, c.locale,
	c.status, c.ip, c.last_activity_at, c.replied_at, c.closed_at, c.created_at,
	(select count(*) from contact_reply r where r.contact_id = c.id)`

func scanEntry(row pgx.Row) (*entry, error) {
	var m entry
	err := row.Scan(&m.ID, &m.Number, &m.Name, &m.Email, &m.Phone, &m.Subject, &m.Message, &m.Locale,
		&m.Status, &m.IP, &m.LastActivityAt, &m.RepliedAt, &m.ClosedAt, &m.CreatedAt, &m.Replies)
	return &m, err
}

func (m *entry) summary() *core.Object {
	return core.Obj("id", m.ID, "number", m.Number, "name", m.Name, "email", m.Email, "phone", m.Phone,
		"subject", m.Subject, "locale", m.Locale, "status", m.Status, "replyCount", m.Replies,
		"lastActivityAt", core.Instant(m.LastActivityAt), "repliedAt", core.InstantPtr(m.RepliedAt),
		"closedAt", core.InstantPtr(m.ClosedAt), "createdAt", core.Instant(m.CreatedAt))
}

func (h *handlers) operator(c fiber.Ctx) (*core.PlatformCaller, error) {
	caller, err := h.app.PlatformAuthenticate(c)
	if err != nil {
		return nil, err
	}
	return caller, caller.Operator()
}

func accountName(tx *core.Tx, id uuid.UUID) (string, error) {
	var name string
	return name, core.DBErr(tx.Row("select name from platform_account where id = $1", id).Scan(&name))
}

func load(ctx context.Context, q core.Querier, id uuid.UUID) (*entry, error) {
	m, err := scanEntry(q.QueryRow(ctx, "select "+entryColumns+" from contact_message c where c.id = $1", id))
	if err == pgx.ErrNoRows {
		return nil, nil
	}
	return m, core.DBErr(err)
}

func lock(tx *core.Tx, id uuid.UUID) (*entry, error) {
	var found uuid.UUID
	err := tx.QueryRow(tx.Ctx(), "select id from contact_message where id = $1 for update", id).Scan(&found)
	if err == pgx.ErrNoRows {
		return nil, core.NotFound()
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	return load(tx.Ctx(), tx, id)
}

func (h *handlers) detail(ctx context.Context, q core.Querier, m *entry) (*core.Object, error) {
	rows, err := q.Query(ctx, `select id, author_name, body, created_at
		from contact_reply where contact_id = $1 order by created_at, id`, m.ID)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	replies := []any{}
	for rows.Next() {
		var id uuid.UUID
		var authorName, body string
		var createdAt time.Time
		if err := rows.Scan(&id, &authorName, &body, &createdAt); err != nil {
			return nil, core.DBErr(err)
		}
		replies = append(replies, core.Obj("id", id, "authorName", authorName, "body", body, "createdAt", core.Instant(createdAt)))
	}
	if err := rows.Err(); err != nil {
		return nil, core.DBErr(err)
	}
	return m.summary().Set("message", m.Message).Set("ip", m.IP).Set("replies", replies), nil
}

func (h *handlers) answer(c fiber.Ctx, id uuid.UUID, status int, location string) error {
	ctx := c.Context()
	var view *core.Object
	if err := h.app.DB.Global(ctx, func(q core.Querier) error {
		m, err := load(ctx, q, id)
		if err != nil || m == nil {
			return err
		}
		view, err = h.detail(ctx, q, m)
		return err
	}); err != nil {
		return err
	}
	if view == nil {
		return core.NotFound()
	}
	if status == fiber.StatusCreated {
		return core.Created(c, view, location+id.String())
	}
	return core.OK(c, view)
}

// submit is POST /v1/contact (public): stores a website contact form entry and notifies
// SUPPORT_EMAIL when configured.
func (h *handlers) submit(c fiber.Ctx) error {
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var req submitRequest
	if err := body.Parse("request", &req); err != nil {
		return err
	}
	if req.Website != nil && strings.TrimSpace(*req.Website) != "" {
		return core.JSONStatus(c, fiber.StatusCreated, core.Obj("id", core.NewID(), "number", int64(0)))
	}
	var e core.Errors
	core.Check(&e, "name", text(req.Name), []core.Rule{core.NotBlank, core.Max(maxName)})
	core.Check(&e, "email", text(req.Email), []core.Rule{core.NotBlank, core.Email, core.Max(maxEmail)})
	if req.Phone != nil {
		core.Check(&e, "phone", *req.Phone, []core.Rule{core.Max(maxPhone)})
	}
	core.Check(&e, "subject", text(req.Subject), []core.Rule{core.NotBlank, core.Max(maxSubject)})
	core.Check(&e, "message", text(req.Message), []core.Rule{core.NotBlank, core.Max(maxBody)})
	locale := "pt-br"
	if req.Locale != nil && strings.TrimSpace(*req.Locale) != "" {
		locale = strings.ToLower(strings.TrimSpace(*req.Locale))
		if !validLocales[locale] {
			e.Add("locale", "deve ser pt-br, en ou es")
		}
	}
	if err := e.Check(); err != nil {
		return err
	}
	name := strings.TrimSpace(*req.Name)
	email := core.NormalizeEmail(*req.Email)
	phone := trimPtr(req.Phone)
	subject := strings.TrimSpace(*req.Subject)
	msg := strings.TrimSpace(*req.Message)
	var ip *string
	if addr := core.ClientIP(c); addr != "" {
		ip = &addr
	}

	id := core.NewID()
	var number int64
	tx, err := core.Begin(c.Context(), h.app, "", uuid.Nil)
	if err != nil {
		return err
	}
	defer tx.Close()
	if err := tx.Row(`insert into contact_message (id, name, email, phone, subject, message, locale, status, ip, last_activity_at, created_at)
		values ($1, $2, $3, $4, $5, $6, $7, 'open', $8, $9, $9) returning number`,
		id, name, email, phone, subject, msg, locale, ip, tx.Now).Scan(&number); err != nil {
		return core.DBErr(err)
	}
	if h.app.Settings.SupportEmail != "" {
		phoneText := ""
		if phone != nil {
			phoneText = *phone
		}
		payload := map[string]string{
			"number":  strconv.FormatInt(number, 10),
			"sender":  name,
			"email":   email,
			"phone":   phoneText,
			"subject": subject,
			"excerpt": excerpt(msg),
			"link":    strings.TrimRight(h.app.Settings.AdminURL, "/") + "/contacts/" + id.String(),
		}
		if err := core.Enqueue(tx, "", h.app.Settings.SupportEmail, "contact_received", payload); err != nil {
			return err
		}
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.JSONStatus(c, fiber.StatusCreated, core.Obj("id", id, "number", number))
}

// list is GET /v1/platform/contacts?status=&q=: status is open, replied, closed, active (not
// closed) or empty (all); q searches name, email, phone, subject, message or number.
func (h *handlers) list(c fiber.Ctx) error {
	if _, err := h.operator(c); err != nil {
		return err
	}
	ctx := c.Context()
	origin := core.OriginOf(c)
	page, size, err := core.Paging(origin)
	if err != nil {
		return err
	}
	status, _ := origin.Param("status")
	status = strings.TrimSpace(status)
	q, _ := origin.Param("q")
	q = strings.TrimSpace(q)
	where := `($1 = '' or c.status = $1 or ($1 = 'active' and c.status <> 'closed'))
		and ($2 = '' or c.name ilike $3 or c.email ilike $3 or coalesce(c.phone, '') ilike $3
			or c.subject ilike $3 or c.message ilike $3 or c.number::text = $2)`
	args := []any{status, q, like(q)}
	items := []any{}
	var total int64
	if err := h.app.DB.Global(ctx, func(db core.Querier) error {
		if err := db.QueryRow(ctx, "select count(*) from contact_message c where "+where, args...).Scan(&total); err != nil {
			return core.DBErr(err)
		}
		rows, err := db.Query(ctx, "select "+entryColumns+" from contact_message c where "+where+
			fmt.Sprintf(" order by c.last_activity_at desc, c.number desc limit $%d offset $%d", len(args)+1, len(args)+2),
			append(args, size, page*size)...)
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			m, err := scanEntry(rows)
			if err != nil {
				return core.DBErr(err)
			}
			items = append(items, m.summary())
		}
		return core.DBErr(rows.Err())
	}); err != nil {
		return err
	}
	return core.Page(c, origin, items, page, size, total)
}

// get is GET /v1/platform/contacts/{id}
func (h *handlers) get(c fiber.Ctx) error {
	if _, err := h.operator(c); err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	return h.answer(c, id, fiber.StatusOK, "")
}

// reply is POST /v1/platform/contacts/{id}/replies: records the operator's answer, sends it to
// the sender by e-mail, marks the entry as replied (reopening if closed) and writes platform_audit.
func (h *handlers) reply(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var req replyRequest
	if err := body.Parse("request", &req); err != nil {
		return err
	}
	var e core.Errors
	core.Check(&e, "body", text(req.Body), []core.Rule{core.NotBlank, core.Max(maxBody)})
	if err := e.Check(); err != nil {
		return err
	}
	replyBody := strings.TrimSpace(*req.Body)

	tx, err := core.Begin(c.Context(), h.app, "", caller.AccountID)
	if err != nil {
		return err
	}
	defer tx.Close()
	m, err := lock(tx, id)
	if err != nil {
		return err
	}
	name, err := accountName(tx, caller.AccountID)
	if err != nil {
		return err
	}
	if err := tx.X(`insert into contact_reply (id, contact_id, account_id, author_name, body, created_at)
		values ($1, $2, $3, $4, $5, $6)`, core.NewID(), m.ID, caller.AccountID, name, replyBody, tx.Now); err != nil {
		return err
	}
	if err := tx.X(`update contact_message set status = 'replied', replied_at = $2, last_activity_at = $2,
		closed_at = null, closed_by = null, updated_at = $2 where id = $1`, m.ID, tx.Now); err != nil {
		return err
	}
	replyEmail := strings.TrimSpace(h.app.Settings.SupportEmail)
	if replyEmail == "" {
		replyEmail = defaultReplyMail
	}
	payload := map[string]string{
		"number":     strconv.FormatInt(m.Number, 10),
		"name":       m.Name,
		"subject":    m.Subject,
		"author":     name,
		"reply":      replyBody,
		"replyEmail": replyEmail,
	}
	if err := core.Enqueue(tx, "", m.Email, "contact_reply", payload); err != nil {
		return err
	}
	if err := core.PlatformAudit(tx, caller, "contact.replied", "contact_message", m.ID.String(),
		map[string]any{"number": m.Number, "email": m.Email}); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return h.answer(c, m.ID, fiber.StatusCreated, platformContacts)
}

// close is POST /v1/platform/contacts/{id}/close: 409 contact_closed if already closed.
func (h *handlers) close(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	tx, err := core.Begin(c.Context(), h.app, "", caller.AccountID)
	if err != nil {
		return err
	}
	defer tx.Close()
	m, err := lock(tx, id)
	if err != nil {
		return err
	}
	if m.Status == "closed" {
		return core.Conflict("contact_closed", "O contato já está encerrado.")
	}
	if err := tx.X(`update contact_message set status = 'closed', closed_at = $2, closed_by = $3, updated_at = $2
		where id = $1`, m.ID, tx.Now, caller.AccountID); err != nil {
		return err
	}
	if err := core.PlatformAudit(tx, caller, "contact.closed", "contact_message", m.ID.String(),
		map[string]any{"number": m.Number, "email": m.Email}); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return h.answer(c, m.ID, fiber.StatusOK, "")
}

// reopen is POST /v1/platform/contacts/{id}/reopen: 409 contact_not_closed if not closed.
func (h *handlers) reopen(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	tx, err := core.Begin(c.Context(), h.app, "", caller.AccountID)
	if err != nil {
		return err
	}
	defer tx.Close()
	m, err := lock(tx, id)
	if err != nil {
		return err
	}
	if m.Status != "closed" {
		return core.Conflict("contact_not_closed", "O contato não está encerrado.")
	}
	nextStatus := "open"
	if m.RepliedAt != nil {
		nextStatus = "replied"
	}
	if err := tx.X(`update contact_message set status = $2, closed_at = null, closed_by = null, updated_at = $3
		where id = $1`, m.ID, nextStatus, tx.Now); err != nil {
		return err
	}
	if err := core.PlatformAudit(tx, caller, "contact.reopened", "contact_message", m.ID.String(),
		map[string]any{"number": m.Number, "email": m.Email}); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return h.answer(c, m.ID, fiber.StatusOK, "")
}
