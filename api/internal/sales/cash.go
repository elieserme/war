package sales

import (
	"context"
	"net/http"
	"strings"

	"github.com/danielgtaylor/huma/v2"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/finance"
	"decisao/internal/registers"
)

// Cash sessions (04 §8, §11.6): an operator opens one per store in a cash account; the cash
// sales, withdrawals and supplies move it; closing compares the amount counted with the
// expected one and posts the difference. Without cash_sessions.read_all an operator only sees
// their own sessions.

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
		core.F("status", "status", core.Text).Value("open"),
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

func (h cash) presentAll(caller *core.Caller, records []*core.Record) ([]any, error) {
	items := []any{}
	for _, r := range records {
		view, err := core.Present(h.app, caller, r)
		if err != nil {
			return nil, err
		}
		items = append(items, view)
	}
	return items, nil
}

type sessionsInput struct {
	core.PageParams
	StoreID    string `query:"storeId" format:"uuid"`
	Status     string `query:"status" enum:"open,closed"`
	OperatorID string `query:"operatorId" format:"uuid" doc:"Com cash_sessions.read_all; sem ela, só os do usuário"`
}

// list is the sessions, newest first
func (h cash) list(ctx context.Context, in *sessionsInput) (*core.RecordPage, error) {
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	store := core.QueryUUID(in.StoreID)
	operator := &caller.UserID
	if caller.Can(ReadAll) {
		operator = core.QueryUUID(in.OperatorID)
	}
	count := core.NewQuery("select count(*) from cash_session where true")
	conditions(count, store, in.Status, operator)
	var total int64
	var records []*core.Record
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		if err := q.QueryRow(ctx, count.SQL(), count.Args...).Scan(&total); err != nil {
			return core.DBErr(err)
		}
		var err error
		records, err = core.Records(ctx, q, &CashSession, func(q *core.Query) {
			conditions(q, store, in.Status, operator)
			q.Push(" order by opened_at desc, id desc")
			in.Window(q)
		})
		return err
	}); err != nil {
		return nil, err
	}
	items, err := h.presentAll(caller, records)
	if err != nil {
		return nil, err
	}
	return core.NewRecordPage(ctx, in.PageParams, items, total), nil
}

type currentInput struct {
	StoreID string `query:"storeId" required:"true" format:"uuid" doc:"A loja"`
}

// current is the open session of the user in the store
func (h cash) current(ctx context.Context, in *currentInput) (*core.Raw, error) {
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	store := core.QueryUUID(in.StoreID)
	var found []*core.Record
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		var err error
		found, err = core.Records(ctx, q, &CashSession, func(q *core.Query) { conditions(q, store, "open", &caller.UserID) })
		return err
	}); err != nil {
		return nil, err
	}
	if len(found) == 0 {
		return nil, core.NotFound()
	}
	view, err := core.Present(h.app, caller, found[0])
	if err != nil {
		return nil, err
	}
	return core.Reply(view), nil
}

// session is the session, 404 when it is another operator's and the caller cannot see them
// all
func (h cash) session(ctx context.Context, caller *core.Caller, id uuid.UUID) (*core.Record, error) {
	tenant, err := caller.Company()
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
	if operator, _ := found.UUIDOf("operatorId"); operator != caller.UserID && !caller.Can(ReadAll) {
		return nil, core.NotFound()
	}
	return found, nil
}

func (h cash) view(ctx context.Context, caller *core.Caller, id uuid.UUID) (*core.Object, error) {
	session, err := h.session(ctx, caller, id)
	if err != nil {
		return nil, err
	}
	return core.Present(h.app, caller, session)
}

func (h cash) one(ctx context.Context, in *core.ID) (*core.Raw, error) {
	view, err := h.view(ctx, core.CallerOf(ctx), in.ID)
	if err != nil {
		return nil, err
	}
	return core.Reply(view), nil
}

type openInput struct {
	Body struct {
		StoreID            uuid.UUID        `json:"storeId"`
		FinancialAccountID uuid.UUID        `json:"financialAccountId" doc:"Uma conta do tipo caixa"`
		OpeningAmount      *decimal.Decimal `json:"openingAmount,omitempty" nullable:"true" doc:"O troco inicial; 0 quando não dado"`
		FromAccountID      *uuid.UUID       `json:"fromAccountId,omitempty" nullable:"true" doc:"A conta de onde vem o troco inicial (uma transferência)"`
	}
}

func decimalOrNil(d *decimal.Decimal) any {
	if d == nil {
		return nil
	}
	return *d
}

func (h cash) open(ctx context.Context, in *openInput) (*core.CreatedJSON, error) {
	r := in.Body
	var errs core.Errors
	core.Check(&errs, "openingAmount", decimalOrNil(r.OpeningAmount), []core.Rule{core.DecimalMin("0", true), core.DigitsRule(13, 2)})
	if err := errs.Check(); err != nil {
		return nil, err
	}
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	store := r.StoreID
	found, err := core.Exists(ctx, tx, &registers.Store, store)
	if err != nil {
		return nil, err
	}
	if !found {
		return nil, core.Invalid("storeId", "Loja não encontrada.")
	}
	account := r.FinancialAccountID
	if err := finance.RequireAccount(tx, &account, "financialAccountId"); err != nil {
		return nil, err
	}
	var kind string
	if err := tx.Row("select kind from financial_account where id = $1", account).Scan(&kind); err != nil {
		return nil, core.DBErr(err)
	}
	if kind != "cash" {
		return nil, core.Invalid("financialAccountId", "Informe uma conta do tipo caixa.")
	}
	var already bool
	if err := tx.Row("select exists (select 1 from cash_session where operator_id = $1 and store_id = $2 and status = 'open')",
		caller.UserID, store).Scan(&already); err != nil {
		return nil, core.DBErr(err)
	}
	if already {
		return nil, core.Conflict("cash_session_open", "Você já tem um caixa aberto nesta loja.")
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
		return nil, err
	}
	if r.FromAccountID != nil && opening.IsPositive() {
		from := *r.FromAccountID
		if err := finance.RequireAccount(tx, &from, "fromAccountId"); err != nil {
			return nil, err
		}
		if from == account {
			return nil, core.Invalid("fromAccountId", "A origem deve ser outra conta.")
		}
		for _, side := range []struct {
			account   uuid.UUID
			direction string
		}{{from, finance.Debit}, {account, finance.Credit}} {
			t := finance.NewTransaction(side.account, side.direction, opening, "cash_opening", "Abertura de caixa")
			t.CashSessionID = session.ID
			if _, err := finance.Post(tx, t); err != nil {
				return nil, err
			}
		}
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	view, err := h.view(ctx, caller, session.Id())
	if err != nil {
		return nil, err
	}
	return core.NewCreatedJSON(view, core.OriginFrom(ctx).Base()+"/v1/cash-sessions/"+session.Id().String()), nil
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

type moveInput struct {
	core.ID
	Body struct {
		Amount      decimal.Decimal `json:"amount" doc:"Maior que 0"`
		Description *string         `json:"description,omitempty" nullable:"true" maxLength:"255"`
	}
}

func (h cash) move(direction, kind, label string) func(context.Context, *moveInput) (*core.Out[finance.TransactionView], error) {
	return func(ctx context.Context, in *moveInput) (*core.Out[finance.TransactionView], error) {
		r := in.Body
		var errs core.Errors
		core.Check(&errs, "amount", r.Amount, []core.Rule{core.DecimalMin("0", false), core.DigitsRule(13, 2)})
		if err := errs.Check(); err != nil {
			return nil, err
		}
		caller := core.CallerOf(ctx)
		tenant, err := caller.Company()
		if err != nil {
			return nil, err
		}
		tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
		if err != nil {
			return nil, err
		}
		defer tx.Close()
		session, err := h.lockOwnOpen(caller, tx, in.ID.ID)
		if err != nil {
			return nil, err
		}
		description := label
		if r.Description != nil {
			if text := strings.TrimSpace(*r.Description); text != "" {
				description = label + ": " + text
			}
		}
		account, _ := session.UUIDOf("financialAccountId")
		t := finance.NewTransaction(account, direction, r.Amount, kind, description)
		t.CashSessionID = session.ID
		posted, err := finance.Post(tx, t)
		if err != nil {
			return nil, err
		}
		if err := tx.Commit(); err != nil {
			return nil, err
		}
		return core.Typed(posted.View()), nil
	}
}

// MethodTotal is what the completed sales of a session took by a payment method
type MethodTotal struct {
	PaymentMethodID uuid.UUID `json:"paymentMethodId"`
	Name            string    `json:"name"`
	Kind            string    `json:"kind"`
	Amount          string    `json:"amount" doc:"Com 2 casas"`
}

// CashSummary is the totals of a session: by payment method, and the cash expected
type CashSummary struct {
	ID            uuid.UUID     `json:"id"`
	Status        string        `json:"status" enum:"open,closed"`
	OpeningAmount string        `json:"openingAmount"`
	CashSales     string        `json:"cashSales" doc:"As vendas em dinheiro, líquidas do troco e dos estornos"`
	Supplies      string        `json:"supplies"`
	Withdrawals   string        `json:"withdrawals"`
	Expected      string        `json:"expected" doc:"Abertura + vendas em dinheiro + suprimentos - sangrias"`
	Methods       []MethodTotal `json:"methods"`
}

// SummaryOf: expected = opening + cash sales + supplies − withdrawals (04 §11.6): the cash
// sales are posted net of the change, and their reversals count against them
func SummaryOf(ctx context.Context, q core.Querier, session *core.Record) (CashSummary, decimal.Decimal, error) {
	var summary CashSummary
	rows, err := q.Query(ctx, `select kind, direction, amount from financial_transaction where cash_session_id = $1
		and account_id = $2 and kind <> 'cash_opening'`, session.Id(), session.Get("financialAccountId"))
	if err != nil {
		return summary, decimal.Zero, core.DBErr(err)
	}
	sales, supplies, withdrawals := decimal.Zero, decimal.Zero, decimal.Zero
	for rows.Next() {
		var kind, direction string
		var amount decimal.Decimal
		if err := rows.Scan(&kind, &direction, &amount); err != nil {
			rows.Close()
			return summary, decimal.Zero, core.DBErr(err)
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
		return summary, decimal.Zero, core.DBErr(err)
	}
	methodRows, err := q.Query(ctx, `select m.id, m.name, m.kind, sum(p.amount) from sales_order o
		join sales_order_payment p on p.sales_order_id = o.id
		join payment_method m on m.id = p.payment_method_id
		where o.cash_session_id = $1 and o.status = 'completed'
		group by m.id, m.name, m.kind, m.sort_order order by m.sort_order, m.name`, session.Id())
	if err != nil {
		return summary, decimal.Zero, core.DBErr(err)
	}
	summary.Methods = []MethodTotal{}
	for methodRows.Next() {
		var m MethodTotal
		var amount decimal.Decimal
		if err := methodRows.Scan(&m.PaymentMethodID, &m.Name, &m.Kind, &amount); err != nil {
			methodRows.Close()
			return summary, decimal.Zero, core.DBErr(err)
		}
		m.Amount = core.Scaled(amount.Round(2), 2)
		summary.Methods = append(summary.Methods, m)
	}
	methodRows.Close()
	if err := methodRows.Err(); err != nil {
		return summary, decimal.Zero, core.DBErr(err)
	}
	opening, _ := session.DecimalOf("openingAmount")
	expected := opening.Add(sales).Add(supplies).Sub(withdrawals).Round(2)
	summary.ID = session.Id()
	summary.Status, _ = session.Text("status")
	summary.OpeningAmount, summary.CashSales = core.Scaled(opening, 2), core.Scaled(sales.Round(2), 2)
	summary.Supplies, summary.Withdrawals = core.Scaled(supplies.Round(2), 2), core.Scaled(withdrawals.Round(2), 2)
	summary.Expected = core.Scaled(expected, 2)
	return summary, expected, nil
}

// summary is the totals by payment method and the cash expected
func (h cash) summary(ctx context.Context, in *core.ID) (*core.Out[CashSummary], error) {
	caller := core.CallerOf(ctx)
	session, err := h.session(ctx, caller, in.ID)
	if err != nil {
		return nil, err
	}
	var summary CashSummary
	if err := h.app.DB.Read(ctx, caller.CompanyID, func(q core.Querier) error {
		var err error
		summary, _, err = SummaryOf(ctx, q, session)
		return err
	}); err != nil {
		return nil, err
	}
	return core.Typed(summary), nil
}

type closeInput struct {
	core.ID
	Body struct {
		ClosingAmountDeclared decimal.Decimal `json:"closingAmountDeclared" doc:"O dinheiro contado na gaveta"`
		Notes                 *string         `json:"notes,omitempty" nullable:"true" maxLength:"5000"`
	}
}

func (h cash) close(ctx context.Context, in *closeInput) (*core.Raw, error) {
	r := in.Body
	var errs core.Errors
	core.Check(&errs, "closingAmountDeclared", r.ClosingAmountDeclared,
		[]core.Rule{core.DecimalMin("0", true), core.DigitsRule(13, 2)})
	if err := errs.Check(); err != nil {
		return nil, err
	}
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	stored, err := h.lockOwnOpen(caller, tx, in.ID.ID)
	if err != nil {
		return nil, err
	}
	summary, expected, err := SummaryOf(ctx, tx, stored)
	if err != nil {
		return nil, err
	}
	declared := r.ClosingAmountDeclared.Round(2)
	difference := declared.Sub(expected).Round(2)
	session := stored.Clone()
	session.Set("closingAmountExpected", expected)
	session.Set("closingAmountDeclared", declared)
	session.Set("difference", difference)
	session.Set("closingSummary", core.JSON{V: summary.Methods})
	if r.Notes != nil {
		session.Set("notes", *r.Notes)
	} else {
		session.Set("notes", nil)
	}
	if !difference.IsZero() {
		account, _ := session.UUIDOf("financialAccountId")
		direction, label := finance.Debit, "Falta de caixa"
		if difference.IsPositive() {
			direction, label = finance.Credit, "Sobra de caixa"
		}
		t := finance.NewTransaction(account, direction, difference.Abs(), "cash_closing_adjustment", label)
		t.CashSessionID = session.ID
		if _, err := finance.Post(tx, t); err != nil {
			return nil, err
		}
	}
	session.Set("status", "closed")
	session.Set("closedAt", tx.Now)
	if err := core.Write(tx, stored, session); err != nil {
		return nil, err
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	view, err := h.view(ctx, caller, in.ID.ID)
	if err != nil {
		return nil, err
	}
	return core.Reply(view), nil
}

func cashRoutes(app *core.App, api huma.API) {
	h := cash{app: app}
	const base, tag = "/v1/cash-sessions", "CashSessions"
	session := core.Ref(api, &CashSession)
	signed, open := core.Auth(""), core.Auth("cash_sessions.open")
	huma.Register(api, core.Op(http.MethodGet, base, "list-cash-sessions", tag,
		"Os caixas, dos mais novos; sem cash_sessions.read_all, só os do usuário", signed,
		core.Responds(http.StatusOK, core.ListOf(session))), h.list)
	huma.Register(api, core.Op(http.MethodGet, base+"/current", "current-cash-sessions", tag,
		"O caixa aberto do usuário na loja", signed, core.Answers(http.StatusNotFound),
		core.Responds(http.StatusOK, session)), h.current)
	huma.Register(api, core.Op(http.MethodPost, base+"/open", "open-cash-sessions", tag,
		"Abre um caixa do usuário na loja", open, core.Answers(http.StatusConflict),
		core.Responds(http.StatusCreated, session)), h.open)
	huma.Register(api, core.Op(http.MethodGet, base+"/{id}", "get-cash-sessions", tag, "Um caixa", signed,
		core.Answers(http.StatusNotFound), core.Responds(http.StatusOK, session)), h.one)
	huma.Register(api, core.Op(http.MethodPost, base+"/{id}/withdrawal", "withdrawal-cash-sessions", tag,
		"Sangria: tira dinheiro do caixa aberto", open, core.Answers(http.StatusNotFound, http.StatusConflict)),
		h.move(finance.Debit, "cash_withdrawal", "Sangria"))
	huma.Register(api, core.Op(http.MethodPost, base+"/{id}/supply", "supply-cash-sessions", tag,
		"Suprimento: põe dinheiro no caixa aberto", open, core.Answers(http.StatusNotFound, http.StatusConflict)),
		h.move(finance.Credit, "cash_supply", "Suprimento"))
	huma.Register(api, core.Op(http.MethodGet, base+"/{id}/summary", "summary-cash-sessions", tag,
		"Os totais por forma de pagamento e o dinheiro esperado", open, core.Answers(http.StatusNotFound)), h.summary)
	huma.Register(api, core.Op(http.MethodPost, base+"/{id}/close", "close-cash-sessions", tag,
		"Fecha: compara o contado com o esperado e lança a diferença", core.Auth("cash_sessions.close"),
		core.Answers(http.StatusNotFound, http.StatusConflict), core.Responds(http.StatusOK, session)), h.close)
}
