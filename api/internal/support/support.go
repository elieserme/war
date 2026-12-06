// Package support is the support tickets (04 §15): a user of a company opens one, and the
// support team (the operators of the platform) answers it in the admin. A ticket belongs to
// its company and to a user of it, who sees it with the users of support.manage (admin and
// owner); its messages are the company's side or the support's, with up to 5 files each (images
// or PDF) in S3.
//
//	waiting_support ──(the support replies)──▶ waiting_user ──(the company replies)──▶ waiting_support
//	        any ──(an operator closes)──▶ closed ──(a reply within 7 days, or the support's)──▶ reopened
//
// The tickets are global tables, like the invoices (no tenant_id): every query of the company
// filters by company_id. The support team hears of a ticket opened or answered by e-mail
// (SUPPORT_EMAIL), and the user of an answer, of a ticket opened for them and of its close.
package support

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
	// Manage sees and answers every ticket of the company
	Manage = "support.manage"
	// ReopenDays is how long a reply of the company reopens a closed ticket
	ReopenDays  = 7
	maxSubject  = 200
	maxBody     = 10_000
	excerptSize = 600
)

// Categories of a ticket and their labels (the e-mails)
var Categories = map[string]string{"question": "Dúvida", "problem": "Problema", "billing": "Cobrança", "suggestion": "Sugestão"}

type handlers struct{ app *core.App }

// Routes adds /v1/support (the company) and /v1/platform/support (the operators)
func Routes(app *core.App, r *core.Router) {
	h := &handlers{app: app}
	g := r.Group("/v1/support")
	g.GET("/tickets", h.tickets)
	g.POST("/tickets", h.open)
	g.GET("/tickets/:id", h.ticket)
	g.POST("/tickets/:id/messages", h.reply)
	p := r.Group("/v1/platform/support")
	p.GET("/tickets", h.platformTickets)
	p.POST("/tickets", h.platformOpen)
	p.GET("/tickets/:id", h.platformTicket)
	p.POST("/tickets/:id/messages", h.platformReply)
	p.POST("/tickets/:id/close", h.close)
}

type ticket struct {
	ID                  uuid.UUID
	Number              int64
	CompanyID, Company  string
	UserID              *uuid.UUID
	UserName, UserEmail *string
	Subject, Category   string
	Status, OpenedBy    string
	LastMessageAt       time.Time
	CreatedAt           time.Time
	ClosedAt            *time.Time
	Messages            int64
	LastAuthor          *string
}

const ticketColumns = `t.id, t.number, t.company_id, c.trade_name, t.user_id, u.name, u.email, t.subject, t.category,
	t.status, t.opened_by, t.last_message_at, t.created_at, t.closed_at,
	(select count(*) from support_message m where m.ticket_id = t.id),
	(select m.author from support_message m where m.ticket_id = t.id order by m.created_at desc, m.id desc limit 1)`

const ticketFrom = ` from support_ticket t join company c on c.id = t.company_id left join custom_user u on u.id = t.user_id`

func scanTicket(row pgx.Row) (*ticket, error) {
	var t ticket
	err := row.Scan(&t.ID, &t.Number, &t.CompanyID, &t.Company, &t.UserID, &t.UserName, &t.UserEmail, &t.Subject,
		&t.Category, &t.Status, &t.OpenedBy, &t.LastMessageAt, &t.CreatedAt, &t.ClosedAt, &t.Messages, &t.LastAuthor)
	return &t, err
}

// reopenUntil is until when a reply of the company reopens the closed ticket
func (t *ticket) reopenUntil() *time.Time {
	if t.ClosedAt == nil {
		return nil
	}
	until := t.ClosedAt.AddDate(0, 0, ReopenDays)
	return &until
}

func (t *ticket) view() *core.Object {
	var user any
	if t.UserID != nil {
		user = core.Obj("id", *t.UserID, "name", t.UserName, "email", t.UserEmail)
	}
	return core.Obj("id", t.ID, "number", t.Number, "companyId", t.CompanyID, "companyName", t.Company, "user", user,
		"subject", t.Subject, "category", t.Category, "status", t.Status, "openedBy", t.OpenedBy,
		"lastMessageAt", core.Instant(t.LastMessageAt), "lastAuthor", t.LastAuthor, "messageCount", t.Messages,
		"createdAt", core.Instant(t.CreatedAt), "closedAt", core.InstantPtr(t.ClosedAt), "reopenUntil", core.InstantPtr(t.reopenUntil()))
}

// load reads a ticket, of the company when given; nil when there is none
func load(ctx context.Context, q core.Querier, id uuid.UUID, company string) (*ticket, error) {
	sql := "select " + ticketColumns + ticketFrom + " where t.id = $1 and ($2 = '' or t.company_id = $2)"
	t, err := scanTicket(q.QueryRow(ctx, sql, id, company))
	if err == pgx.ErrNoRows {
		return nil, nil
	}
	return t, core.DBErr(err)
}

// lock holds the ticket for a change, in the transaction
func lock(tx *core.Tx, id uuid.UUID, company string) (*ticket, error) {
	var found uuid.UUID
	err := tx.QueryRow(tx.Ctx(), "select id from support_ticket where id = $1 and ($2 = '' or company_id = $2) for update", id, company).Scan(&found)
	if err == pgx.ErrNoRows {
		return nil, core.NotFound()
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	return load(tx.Ctx(), tx, id, company)
}

// detail is the ticket with its messages, the oldest first, and their files
func (h *handlers) detail(ctx context.Context, q core.Querier, t *ticket) (*core.Object, error) {
	rows, err := q.Query(ctx, `select m.id, m.author, m.author_name, m.body, m.created_at
		from support_message m where m.ticket_id = $1 order by m.created_at, m.id`, t.ID)
	if err != nil {
		return nil, core.DBErr(err)
	}
	type message struct {
		view  *core.Object
		files []any
	}
	var order []uuid.UUID
	messages := map[uuid.UUID]*message{}
	for rows.Next() {
		var id uuid.UUID
		var author, name, body string
		var at time.Time
		if err := rows.Scan(&id, &author, &name, &body, &at); err != nil {
			rows.Close()
			return nil, core.DBErr(err)
		}
		order = append(order, id)
		messages[id] = &message{view: core.Obj("id", id, "author", author, "authorName", name, "body", body, "createdAt", core.Instant(at))}
	}
	rows.Close()
	if err := rows.Err(); err != nil {
		return nil, core.DBErr(err)
	}
	files, err := q.Query(ctx, `select a.message_id, a.id, a.file_name, a.content_type, a.size_bytes, a.storage_key
		from support_attachment a join support_message m on m.id = a.message_id where m.ticket_id = $1
		order by a.created_at, a.id`, t.ID)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer files.Close()
	for files.Next() {
		var message, id uuid.UUID
		var name, kind, key string
		var size int64
		if err := files.Scan(&message, &id, &name, &kind, &size, &key); err != nil {
			return nil, core.DBErr(err)
		}
		if m := messages[message]; m != nil {
			m.files = append(m.files, core.Obj("id", id, "fileName", name, "contentType", kind, "size", size,
				"url", h.app.Images.Presigned(ctx, key)))
		}
	}
	if err := files.Err(); err != nil {
		return nil, core.DBErr(err)
	}
	list := make([]any, len(order))
	for i, id := range order {
		m := messages[id]
		if m.files == nil {
			m.files = []any{}
		}
		list[i] = m.view.Set("attachments", m.files)
	}
	return t.view().Set("messages", list), nil
}

// answer is the ticket as stored now, read again after its transaction
func (h *handlers) answer(c fiber.Ctx, id uuid.UUID, status int, location string) error {
	ctx := c.Context()
	var view *core.Object
	if err := h.app.DB.Global(ctx, func(q core.Querier) error {
		t, err := load(ctx, q, id, "")
		if err != nil || t == nil {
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
	if status == fiber.StatusCreated {
		return core.Created(c, view, location+id.String())
	}
	return core.OK(c, view)
}

// message is what opens a ticket or answers it: the subject and the category open it (and, by
// an operator, the company and its user), the body and the files answer
type message struct {
	CompanyID string
	UserID    *uuid.UUID
	Subject   string
	Category  string
	Body      string
	Files     []upload
}

// check validates the message; opening, the subject and the category too
func (m *message) check(opening bool) error {
	var e core.Errors
	if opening {
		core.Check(&e, "subject", m.Subject, []core.Rule{core.NotBlank, core.Max(maxSubject)})
		if _, ok := Categories[m.Category]; !ok {
			e.Add("category", "deve ser question, problem, billing ou suggestion")
		}
	}
	core.Check(&e, "body", m.Body, []core.Rule{core.NotBlank, core.Max(maxBody)})
	if len(m.Files) > maxFiles {
		e.Add("files", fmt.Sprintf("envie no máximo %d arquivos", maxFiles))
	}
	return e.Check()
}

// insertMessage writes the message and its files (already stored) and moves the ticket on
func insertMessage(tx *core.Tx, ticketID uuid.UUID, author string, userID, accountID *uuid.UUID, authorName, body string, files []stored) error {
	id := core.NewID()
	if err := tx.X(`insert into support_message (id, ticket_id, author, user_id, account_id, author_name, body, created_at)
		values ($1, $2, $3, $4, $5, $6, $7, $8)`, id, ticketID, author, userID, accountID, authorName, strings.TrimSpace(body), tx.Now); err != nil {
		return err
	}
	for _, f := range files {
		if err := tx.X(`insert into support_attachment (id, message_id, file_name, content_type, size_bytes, storage_key, created_at)
			values ($1, $2, $3, $4, $5, $6, $7)`, f.ID, id, f.Name, f.ContentType, f.Size, f.Key, tx.Now); err != nil {
			return err
		}
	}
	return nil
}

// payload of the e-mails of a ticket
func payload(t *ticket, body, link string) map[string]string {
	excerpt := strings.TrimSpace(body)
	if utf8.RuneCountInString(excerpt) > excerptSize {
		excerpt = string([]rune(excerpt)[:excerptSize]) + "…"
	}
	return map[string]string{"number": strconv.FormatInt(t.Number, 10), "company": t.Company, "subject": t.Subject,
		"category": Categories[t.Category], "excerpt": excerpt, "link": link}
}

// toUser e-mails the user of the ticket, when it still has one
func (h *handlers) toUser(tx *core.Tx, t *ticket, template, body string) error {
	if t.UserEmail == nil {
		return nil
	}
	p := payload(t, body, h.app.Settings.WebURL+"/support/"+t.ID.String())
	p["name"] = *t.UserName
	return core.Enqueue(tx, t.CompanyID, *t.UserEmail, template, p)
}

// toTeam e-mails the support team (SUPPORT_EMAIL), when there is one
func (h *handlers) toTeam(tx *core.Tx, t *ticket, template, author, body string) error {
	if h.app.Settings.SupportEmail == "" {
		return nil
	}
	p := payload(t, body, h.app.Settings.AdminURL+"/support/"+t.ID.String())
	p["author"] = author
	return core.Enqueue(tx, t.CompanyID, h.app.Settings.SupportEmail, template, p)
}

// statusFilter is the where of ?status=: one status, or open (any but closed)
const statusFilter = `($S = '' or t.status = $S or ($S = 'open' and t.status <> 'closed'))`

// like is the pattern of a search: the text with its % and _ escaped, between %
func like(text string) string {
	text = strings.NewReplacer(`\`, `\\`, `%`, `\%`, `_`, `\_`).Replace(strings.TrimSpace(text))
	return "%" + text + "%"
}

// list answers a page of tickets: where filters them with args, the latest activity first
func (h *handlers) list(c fiber.Ctx, where string, args []any) error {
	ctx := c.Context()
	origin := core.OriginOf(c)
	page, size, err := core.Paging(origin)
	if err != nil {
		return err
	}
	items := []any{}
	var total int64
	n := len(args)
	if err := h.app.DB.Global(ctx, func(db core.Querier) error {
		if err := db.QueryRow(ctx, "select count(*)"+ticketFrom+" where "+where, args...).Scan(&total); err != nil {
			return core.DBErr(err)
		}
		rows, err := db.Query(ctx, "select "+ticketColumns+ticketFrom+" where "+where+
			fmt.Sprintf(" order by t.last_message_at desc, t.number desc limit $%d offset $%d", n+1, n+2),
			append(args, size, page*size)...)
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			t, err := scanTicket(rows)
			if err != nil {
				return core.DBErr(err)
			}
			items = append(items, t.view())
		}
		return core.DBErr(rows.Err())
	}); err != nil {
		return err
	}
	return core.Page(c, origin, items, page, size, total)
}
