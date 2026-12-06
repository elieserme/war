package sales

import (
	"context"
	"strings"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/finance"
	"decisao/internal/registers"
)

// Cash sessions (04 §8, §11.6): an operator opens one per store in a cash account; the cash
// sales, withdrawals and supplies move it; closing compares the amount counted with the
// expected one and posts the difference. Without cash_sessions.read_all an operator only sees
// their own sessions. A sale made offline while a session was open joins it even when it
// arrives after the closing (Late, 13 §3.3).

const ReadAll = "cash_sessions.read_all"

// CashSession is kept by the endpoints below, never by a body
var CashSession = core.Spec{
	Entity:     "CashSession",
	Table:      "cash_session",
	Permission: "cash_sessions",
	Fields: []core.Field{
		core.F("storeId", "store_id", core.UUID),
		// The cash account the money is in
		core.F("financialAccountId", "financial_account_id", core.UUID),
		core.F("operatorId", "operator_id", core.UUID),
		// open or closed
		core.F("status", "status", core.Text).Value("open").OneOf("open", "closed"),
		core.F("openedAt", "opened_at", core.InstantKind),
		core.Dec("openingAmount", "opening_amount", 2).Value("0.00"),
		core.F("closedAt", "closed_at", core.InstantKind),
		core.Dec("closingAmountDeclared", "closing_amount_declared", 2),
		core.Dec("closingAmountExpected", "closing_amount_expected", 2),
		// declared - expected
		core.Dec("difference", "difference", 2),
		// Totals of the sales by payment method
		core.F("closingSummary", "closing_summary", core.JSONKind),
		core.F("notes", "notes", core.Text),
		// The cash of the sales made offline that arrived after the closing (Late)
		core.Dec("lateCash", "late_cash", 2).Value("0.00"),
	},
	Hooks: core.NoHooks{},
}

type cash struct{ app *core.App }

func conditions(q *core.Query, store *uuid.UUID, status string, operator *uuid.UUID) {
	if store != nil {
		q.Push(" and store_id = ").Bind(*store)
	}
	if status != "" {
		q.Push(" and status = ").Bind(status)
	}
	if operator != nil {
		q.Push(" and operator_id = ").Bind(*operator)
	}
}

func (h cash) presentAll(ctx context.Context, caller *core.Caller, records []*core.Record) ([]any, error) {
	items := []any{}
	for _, r := range records {
		view, err := core.Present(ctx, h.app, caller, r)
		if err != nil {
			return nil, err
		}
		items = append(items, view)
	}
	return items, nil
}

// list is the sessions, newest first
func (h cash) list(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	tenant, err := caller.ActiveCompany()
	if err != nil {
		return err
	}
	o := core.OriginOf(c)
	page, size, err := core.Paging(o)
	if err != nil {
		return err
	}
	store, err := o.UUIDParam("storeId")
	if err != nil {
		return err
	}
	status, _ := o.Param("status")
	operator := &caller.UserID
	if caller.Can(ReadAll) {
		if operator, err = o.UUIDParam("operatorId"); err != nil {
			return err
		}
	}
	count := core.NewQuery("select count(*) from cash_session where tenant_id = ").Bind(tenant)
	conditions(count, store, status, operator)
	if scope := caller.StoreScope(); len(scope) > 0 {
		count.Push(" and store_id = any(").Bind(scope).Push(")")
	}
	var total int64
	var records []*core.Record
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		if err := q.QueryRow(ctx, count.SQL(), count.Args...).Scan(&total); err != nil {
			return core.DBErr(err)
		}
		var err error
		records, err = core.Records(ctx, q, &CashSession, func(q *core.Query) {
			conditions(q, store, status, operator)
			if scope := caller.StoreScope(); len(scope) > 0 {
				q.Push(" and store_id = any(").Bind(scope).Push(")")
			}
			q.Push(" order by opened_at desc, id desc limit ").Bind(size).Push(" offset ").Bind(page * size)
		})
		return err
	}); err != nil {
		return err
	}
	items, err := h.presentAll(ctx, caller, records)
	if err != nil {
		return err
	}
	return core.Page(c, o, items, page, size, total)
}

// current is the open session of the user in the store
func (h cash) current(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	tenant, err := caller.ActiveCompany()
	if err != nil {
		return err
	}
	store, err := core.OriginOf(c).UUIDParam("storeId")
	if err != nil {
		return err
	}
	if store == nil {
		return core.Invalid("storeId", "Informe a loja.")
	}
	if !caller.AllowedStore(*store) {
		return core.Forbidden("store_forbidden", "Você não tem acesso a esta loja.")
	}
	var found []*core.Record
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		var err error
		found, err = core.Records(ctx, q, &CashSession, func(q *core.Query) { conditions(q, store, "open", &caller.UserID) })
		return err
	}); err != nil {
		return err
	}
	if len(found) == 0 {
		return core.NotFound()
	}
	view, err := core.Present(ctx, h.app, caller, found[0])
	if err != nil {
		return err
	}
	return core.OK(c, view)
}

// session is the session, 404 when it is another operator's and the caller cannot see them
// all
func (h cash) session(ctx context.Context, caller *core.Caller, id uuid.UUID) (*core.Record, error) {
	tenant, err := caller.ActiveCompany()
	if err != nil {
		return nil, err
	}
	var found *core.Record
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		var err error
		found, err = core.Find(ctx, q, &CashSession, id, false)
		return err
	}); err != nil {
		return nil, err
	}
	if found == nil {
		return nil, core.NotFound()
	}
	if storeID, ok := found.UUIDOf("storeId"); ok && !caller.AllowedStore(storeID) {
		return nil, core.NotFound()
	}
	if operator, _ := found.UUIDOf("operatorId"); operator != caller.UserID && !caller.Can(ReadAll) {
		return nil, core.NotFound()
	}
	return found, nil
}

func (h cash) answer(c fiber.Ctx, caller *core.Caller, id uuid.UUID, created bool) error {
	session, err := h.session(c.Context(), caller, id)
	if err != nil {
		return err
	}
	view, err := core.Present(c.Context(), h.app, caller, session)
	if err != nil {
		return err
	}
	if created {
		return core.Created(c, view, core.OriginOf(c).Base()+"/v1/cash-sessions/"+id.String())
	}
	return core.OK(c, view)
}

func (h cash) one(c fiber.Ctx) error {
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	return h.answer(c, caller, id, false)
}

type openRequest struct {
	StoreID            *uuid.UUID       `json:"storeId"`
	FinancialAccountID *uuid.UUID       `json:"financialAccountId"`
	OpeningAmount      *decimal.Decimal `json:"openingAmount"`
	// The opening amount comes from this account (a transfer into the cash)
	FromAccountID *uuid.UUID `json:"fromAccountId"`
}

func decimalOrNil(d *decimal.Decimal) any {
	if d == nil {
		return nil
	}
	return *d
}

func (h cash) open(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var r openRequest
	if err := body.Parse("open", &r); err != nil {
		return err
	}
	var errs core.Errors
	if r.StoreID == nil {
		errs.Add("storeId", "não deve ser nulo")
	}
	if r.FinancialAccountID == nil {
		errs.Add("financialAccountId", "não deve ser nulo")
	}
	core.Check(&errs, "openingAmount", decimalOrNil(r.OpeningAmount), []core.Rule{core.DecimalMin("0", true), core.DigitsRule(13, 2)})
	if err := errs.Check(); err != nil {
		return err
	}
	tenant, err := caller.Allow("cash_sessions.open")
	if err != nil {
		return err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	store := *r.StoreID
	if !caller.AllowedStore(store) {
		return core.Forbidden("store_forbidden", "Você não tem acesso a esta loja.")
	}
	found, err := core.Exists(ctx, tx, &registers.Store, store)
	if err != nil {
		return err
	}
	if !found {
		return core.Invalid("storeId", "Loja não encontrada.")
	}
	if err := finance.RequireAccount(tx, r.FinancialAccountID, "financialAccountId"); err != nil {
		return err
	}
	account := *r.FinancialAccountID
	var kind string
	if err := tx.Row("select kind from financial_account where tenant_id = $1 and id = $2", tx.Tenant, account).Scan(&kind); err != nil {
		return core.DBErr(err)
	}
	if kind != "cash" {
		return core.Invalid("financialAccountId", "Informe uma conta do tipo caixa.")
	}
	var already bool
	if err := tx.Row("select exists (select 1 from cash_session where tenant_id = $3 and operator_id = $1 and store_id = $2 and status = 'open')",
		caller.UserID, store, tx.Tenant).Scan(&already); err != nil {
		return core.DBErr(err)
	}
	if already {
		return core.Conflict("cash_session_open", "Você já tem um caixa aberto nesta loja.")
	}
	opening := decimal.Zero
	if r.OpeningAmount != nil {
		opening = *r.OpeningAmount
	}
	opening = opening.Round(2)
	session := core.EmptyRecord(&CashSession)
	session.Set("storeId", store)
	session.Set("financialAccountId", account)
	session.Set("operatorId", caller.UserID)
	session.Set("openedAt", tx.Now)
	session.Set("openingAmount", opening)
	if err := core.Insert(tx, session); err != nil {
		return err
	}
	if r.FromAccountID != nil && opening.IsPositive() {
		from := *r.FromAccountID
		if err := finance.RequireAccount(tx, &from, "fromAccountId"); err != nil {
			return err
		}
		if from == account {
			return core.Invalid("fromAccountId", "A origem deve ser outra conta.")
		}
		if err := finance.LockAccounts(tx, from, account); err != nil {
			return err
		}
		for _, side := range []struct {
			account   uuid.UUID
			direction string
		}{{from, finance.Debit}, {account, finance.Credit}} {
			t := finance.NewTransaction(side.account, side.direction, opening, "cash_opening", "Abertura de caixa")
			t.CashSessionID = session.ID
			if _, err := finance.Post(tx, t); err != nil {
				return err
			}
		}
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return h.answer(c, caller, session.Id(), true)
}

// lockOwnOpen is the user's own open session, locked (the operator closes their cash;
// read_all may close any)
func (h cash) lockOwnOpen(caller *core.Caller, tx *core.Tx, id uuid.UUID) (*core.Record, error) {
	session, err := core.Find(tx.Ctx(), tx, &CashSession, id, true)
	if err != nil {
		return nil, err
	}
	if session == nil {
		return nil, core.NotFound()
	}
	if operator, _ := session.UUIDOf("operatorId"); operator != caller.UserID && !caller.Can(ReadAll) {
		return nil, core.NotFound()
	}
	if s, _ := session.Text("status"); s != "open" {
		return nil, core.Conflict("invalid_status", "O caixa já está fechado.")
	}
	return session, nil
}

type moveRequest struct {
	Amount      *decimal.Decimal `json:"amount"`
	Description *string          `json:"description"`
}

func (h cash) move(direction, kind, label string) fiber.Handler {
	return func(c fiber.Ctx) error {
		ctx := c.Context()
		caller, err := h.app.Authenticate(c)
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
		var r moveRequest
		if err := body.Parse("move", &r); err != nil {
			return err
		}
		var errs core.Errors
		core.Check(&errs, "amount", decimalOrNil(r.Amount), []core.Rule{core.NotNull, core.DecimalMin("0", false), core.DigitsRule(13, 2)})
		core.Check(&errs, "description", orNil(r.Description), []core.Rule{core.Max(255)})
		if err := errs.Check(); err != nil {
			return err
		}
		tenant, err := caller.Allow("cash_sessions.open")
		if err != nil {
			return err
		}
		tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
		if err != nil {
			return err
		}
		defer tx.Close()
		session, err := h.lockOwnOpen(caller, tx, id)
		if err != nil {
			return err
		}
		description := label
		if r.Description != nil {
			if text := strings.TrimSpace(*r.Description); text != "" {
				description = label + ": " + text
			}
		}
		account, _ := session.UUIDOf("financialAccountId")
		t := finance.NewTransaction(account, direction, *r.Amount, kind, description)
		t.CashSessionID = session.ID
		posted, err := finance.Post(tx, t)
		if err != nil {
			return err
		}
		if err := tx.Commit(); err != nil {
			return err
		}
		return core.OK(c, posted.JSON())
	}
}

// SummaryOf: expected = opening + cash sales + supplies − withdrawals (04 §11.6): the cash
// sales are posted net of the change, and their reversals count against them
func SummaryOf(ctx context.Context, q core.Querier, session *core.Record) (*core.Object, decimal.Decimal, []any, error) {
	rows, err := q.Query(ctx, `select kind, direction, amount from financial_transaction where tenant_id = $3 and cash_session_id = $1
		and account_id = $2 and kind <> 'cash_opening'`, session.Id(), session.Get("financialAccountId"), q.TenantID())
	if err != nil {
		return nil, decimal.Zero, nil, core.DBErr(err)
	}
	sales, supplies, withdrawals := decimal.Zero, decimal.Zero, decimal.Zero
	for rows.Next() {
		var kind, direction string
		var amount decimal.Decimal
		if err := rows.Scan(&kind, &direction, &amount); err != nil {
			rows.Close()
			return nil, decimal.Zero, nil, core.DBErr(err)
		}
		switch kind {
		case "cash_supply":
			supplies = supplies.Add(amount)
		case "cash_withdrawal":
			withdrawals = withdrawals.Add(amount)
		case "settlement", "reversal":
			if direction == finance.Credit {
				sales = sales.Add(amount)
			} else {
				sales = sales.Sub(amount)
			}
		}
	}
	rows.Close()
	if err := rows.Err(); err != nil {
		return nil, decimal.Zero, nil, core.DBErr(err)
	}
	methodRows, err := q.Query(ctx, `select m.id, m.name, m.kind, sum(p.amount) from sales_order o
		join sales_order_payment p on p.tenant_id = o.tenant_id and p.sales_order_id = o.id
		join payment_method m on m.tenant_id = p.tenant_id and m.id = p.payment_method_id
		where o.tenant_id = $2 and o.cash_session_id = $1 and o.status = 'completed'
		group by m.id, m.name, m.kind, m.sort_order order by m.sort_order, m.name`, session.Id(), q.TenantID())
	if err != nil {
		return nil, decimal.Zero, nil, core.DBErr(err)
	}
	methods := []any{}
	for methodRows.Next() {
		var id uuid.UUID
		var name, kind string
		var amount decimal.Decimal
		if err := methodRows.Scan(&id, &name, &kind, &amount); err != nil {
			methodRows.Close()
			return nil, decimal.Zero, nil, core.DBErr(err)
		}
		methods = append(methods, core.Obj("paymentMethodId", id, "name", name, "kind", kind,
			"amount", core.Scaled(amount.Round(2), 2)))
	}
	methodRows.Close()
	if err := methodRows.Err(); err != nil {
		return nil, decimal.Zero, nil, core.DBErr(err)
	}
	opening, _ := session.DecimalOf("openingAmount")
	expected := opening.Add(sales).Add(supplies).Sub(withdrawals).Round(2)
	status, _ := session.Text("status")
	return core.Obj("id", session.Id(), "status", status, "openingAmount", core.Scaled(opening, 2),
		"cashSales", core.Scaled(sales.Round(2), 2), "supplies", core.Scaled(supplies.Round(2), 2),
		"withdrawals", core.Scaled(withdrawals.Round(2), 2), "expected", core.Scaled(expected, 2),
		"methods", methods), expected, methods, nil
}

// Late joins a document made offline to a session closed before it arrived (13 §3.3): the
// money was in the cash when it was counted, so the expected amount grows by its cash and the
// difference of the closing shrinks by it (a surplus is explained, or a shortage shows). The
// adjustment of the closing is corrected by the same amount, so the account keeps the amount
// counted. Called after the document's money was collected, with the session locked.
func Late(tx *core.Tx, id uuid.UUID) error {
	stored, err := core.Find(tx.Ctx(), tx, &CashSession, id, true)
	if err != nil {
		return err
	}
	if stored == nil {
		return core.Internalf("no cash session %s", id)
	}
	// The totals by method of the closing stay as they were (the sale is not written yet); the
	// summary of the session (GET .../summary) has it
	_, expected, _, err := SummaryOf(tx.Ctx(), tx, stored)
	if err != nil {
		return err
	}
	before, _ := stored.DecimalOf("closingAmountExpected")
	declared, _ := stored.DecimalOf("closingAmountDeclared")
	late, _ := stored.DecimalOf("lateCash")
	delta := expected.Sub(before).Round(2)
	if delta.IsZero() {
		return nil
	}
	session := stored.Clone()
	account, _ := session.UUIDOf("financialAccountId")
	// More cash expected: the surplus posted at the closing was this money, taken back
	direction := finance.Debit
	if delta.IsNegative() {
		direction = finance.Credit
	}
	t := finance.NewTransaction(account, direction, delta.Abs(), "cash_closing_adjustment", "Venda offline depois do fechamento")
	t.CashSessionID = session.ID
	if _, err := finance.Post(tx, t); err != nil {
		return err
	}
	session.Set("closingAmountExpected", expected)
	session.Set("difference", declared.Sub(expected).Round(2))
	session.Set("lateCash", late.Add(delta).Round(2))
	return core.Write(tx, stored, session)
}

// summary is the totals by payment method and the cash expected
func (h cash) summary(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	if err := caller.Require("cash_sessions.open"); err != nil {
		return err
	}
	session, err := h.session(ctx, caller, id)
	if err != nil {
		return err
	}
	var summary *core.Object
	if err := h.app.DB.Read(ctx, caller.CompanyID, func(q core.Querier) error {
		var err error
		if summary, _, _, err = SummaryOf(ctx, q, session); err != nil {
			return err
		}
		devices, err := pendingDevices(ctx, q, session)
		summary.Set("pendingDevices", devices)
		return err
	}); err != nil {
		return err
	}
	return core.OK(c, summary)
}

// pendingDevices: the devices of the operator with sales still in their queue (13 §3.3), for
// the closing to warn about them; it does not stop the closing (a phone may be lost)
func pendingDevices(ctx context.Context, q core.Querier, session *core.Record) ([]any, error) {
	operator, _ := session.UUIDOf("operatorId")
	rows, err := q.Query(ctx, `select id, number, name, platform, pending, last_seen_at from sync_device
		where tenant_id = $1 and user_id = $2 and pending > 0 and revoked_at is null order by number`, q.TenantID(), operator)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	out := []any{}
	for rows.Next() {
		var id uuid.UUID
		var number, pending int32
		var name *string
		var platform string
		var seen time.Time
		if err := rows.Scan(&id, &number, &name, &platform, &pending, &seen); err != nil {
			return nil, core.DBErr(err)
		}
		out = append(out, core.Obj("id", id, "number", number, "name", name, "platform", platform, "pending", pending,
			"lastSeenAt", core.Instant(seen)))
	}
	return out, core.DBErr(rows.Err())
}

type closeRequest struct {
	ClosingAmountDeclared *decimal.Decimal `json:"closingAmountDeclared"`
	Notes                 *string          `json:"notes"`
}

func (h cash) close(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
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
	var r closeRequest
	if err := body.Parse("close", &r); err != nil {
		return err
	}
	var errs core.Errors
	core.Check(&errs, "closingAmountDeclared", decimalOrNil(r.ClosingAmountDeclared),
		[]core.Rule{core.NotNull, core.DecimalMin("0", true), core.DigitsRule(13, 2)})
	core.Check(&errs, "notes", orNil(r.Notes), []core.Rule{core.Max(5000)})
	if err := errs.Check(); err != nil {
		return err
	}
	tenant, err := caller.Allow("cash_sessions.close")
	if err != nil {
		return err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	stored, err := h.lockOwnOpen(caller, tx, id)
	if err != nil {
		return err
	}
	_, expected, methods, err := SummaryOf(ctx, tx, stored)
	if err != nil {
		return err
	}
	declared := r.ClosingAmountDeclared.Round(2)
	difference := declared.Sub(expected).Round(2)
	session := stored.Clone()
	session.Set("closingAmountExpected", expected)
	session.Set("closingAmountDeclared", declared)
	session.Set("difference", difference)
	session.Set("closingSummary", core.JSON{V: methods})
	session.Set("notes", orNil(r.Notes))
	if !difference.IsZero() {
		account, _ := session.UUIDOf("financialAccountId")
		direction, label := finance.Debit, "Falta de caixa"
		if difference.IsPositive() {
			direction, label = finance.Credit, "Sobra de caixa"
		}
		t := finance.NewTransaction(account, direction, difference.Abs(), "cash_closing_adjustment", label)
		t.CashSessionID = session.ID
		if _, err := finance.Post(tx, t); err != nil {
			return err
		}
	}
	session.Set("status", "closed")
	session.Set("closedAt", tx.Now)
	if err := core.Write(tx, stored, session); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return h.answer(c, caller, id, false)
}

func cashRoutes(app *core.App, g *core.Router) {
	h := cash{app: app}
	g.GET("", h.list)
	g.GET("/current", h.current)
	g.POST("/open", h.open)
	g.GET("/:id", h.one)
	g.POST("/:id/withdrawal", h.move(finance.Debit, "cash_withdrawal", "Sangria"))
	g.POST("/:id/supply", h.move(finance.Credit, "cash_supply", "Suprimento"))
	g.GET("/:id/summary", h.summary)
	g.POST("/:id/close", h.close)
}
