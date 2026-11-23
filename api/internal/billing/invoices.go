package billing

import (
	"context"
	"encoding/json"
	"fmt"
	"log/slog"
	"strings"
	"time"

	"github.com/google/uuid"
	"github.com/jackc/pgx/v5"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/fiscal"
)

// The invoices (10 §3.4). A subscription is paid through period_end (or, never paid, is in its
// trial until trial_ends_at); the invoice of the next month is made BILLING_INVOICE_DAYS_BEFORE
// days before that end, due on it. A paid invoice moves the period once its month starts. The
// status of the subscription follows from its open invoices: none due, active (or trialing);
// due, past_due; due for BILLING_GRACE_DAYS, read_only.
//
// Locks: the subscription first (Load with lock), then its invoices, everywhere.

// Invoice is a row of public.invoice, with the name of its plan
type Invoice struct {
	ID                                               uuid.UUID
	Number                                           int64
	CompanyID, CompanyName                           string
	PlanID                                           uuid.UUID
	PlanName                                         string
	PeriodStart, PeriodEnd                           time.Time
	Amount, Discount, CreditApplied, Total, Refunded decimal.Decimal
	PaidAmount                                       *decimal.Decimal
	Status                                           string
	DueAt                                            time.Time
	PaidAt                                           *time.Time
	PaymentMethod, PaymentID, PendingPaymentID, Note *string
	CreatedAt                                        time.Time
	// NFSe is the latest NFS-e of the invoice (11 §8): id, status, number, environment
	NFSe map[string]any
}

// InvoiceColumns are the columns of ScanInvoice, of the table aliased i
const InvoiceColumns = `i.id, i.number, i.company_id, i.company_name, i.plan_id,
	(select p.name from public.plan p where p.id = i.plan_id), i.period_start, i.period_end, i.amount, i.discount,
	i.credit_applied, i.total, i.refunded, i.paid_amount, i.status, i.due_at, i.paid_at, i.payment_method,
	i.mp_payment_id, i.pending_payment_id, i.note, i.created_at,
	(select json_build_object('id', d.id, 'status', d.status, 'number', d.number, 'environment', d.environment)
		from public.platform_fiscal_document d where d.invoice_id = i.id order by d.created_at desc limit 1)`

func ScanInvoice(row pgx.Row) (*Invoice, error) {
	var i Invoice
	var nfse []byte
	err := row.Scan(&i.ID, &i.Number, &i.CompanyID, &i.CompanyName, &i.PlanID, &i.PlanName, &i.PeriodStart, &i.PeriodEnd,
		&i.Amount, &i.Discount, &i.CreditApplied, &i.Total, &i.Refunded, &i.PaidAmount, &i.Status, &i.DueAt, &i.PaidAt,
		&i.PaymentMethod, &i.PaymentID, &i.PendingPaymentID, &i.Note, &i.CreatedAt, &nfse)
	if err == nil && nfse != nil {
		err = json.Unmarshal(nfse, &i.NFSe)
	}
	return &i, err
}

// Paid is what was paid: the amount received, or the total
func (i *Invoice) Paid() decimal.Decimal {
	if i.PaidAmount != nil {
		return *i.PaidAmount
	}
	return i.Total
}

// Refundable is what can still be refunded of a paid invoice
func (i *Invoice) Refundable() decimal.Decimal {
	if i.Status != "paid" {
		return decimal.Zero
	}
	return decimal.Max(i.Paid().Sub(i.Refunded), decimal.Zero)
}

func money(d decimal.Decimal) string { return core.Scaled(d, 2) }

// View is the invoice as the clients read it
func (i *Invoice) View() *core.Object {
	var paid any
	if i.PaidAmount != nil {
		paid = money(*i.PaidAmount)
	}
	return core.Obj("id", i.ID, "number", i.Number, "companyId", i.CompanyID, "companyName", i.CompanyName,
		"plan", core.Obj("id", i.PlanID, "name", i.PlanName), "periodStart", core.Instant(i.PeriodStart),
		"periodEnd", core.Instant(i.PeriodEnd), "amount", money(i.Amount), "discount", money(i.Discount),
		"creditApplied", money(i.CreditApplied), "total", money(i.Total), "refunded", money(i.Refunded),
		"refundable", money(i.Refundable()), "paidAmount", paid, "status", i.Status, "dueAt", core.Instant(i.DueAt),
		"paidAt", core.InstantPtr(i.PaidAt), "paymentMethod", i.PaymentMethod, "paymentId", i.PaymentID,
		"note", i.Note, "createdAt", core.Instant(i.CreatedAt), "nfse", nfseOf(i.NFSe))
}

// nfseOf is the summary of the NFS-e of an invoice, its keys in order
func nfseOf(m map[string]any) any {
	if m == nil {
		return nil
	}
	return core.Obj("id", m["id"], "status", m["status"], "number", m["number"], "environment", m["environment"])
}

// LoadInvoice is the invoice (of the company, when given), or nil
func LoadInvoice(ctx context.Context, q core.Querier, id uuid.UUID, company string) (*Invoice, error) {
	i, err := ScanInvoice(q.QueryRow(ctx, "select "+InvoiceColumns+" from public.invoice i where i.id = $1 and ($2 = '' or i.company_id = $2)",
		id, company))
	if core.IsNoRows(err) {
		return nil, nil
	}
	return i, core.DBErr(err)
}

// Refunds are the refunds of the invoice, the oldest first
func Refunds(ctx context.Context, q core.Querier, invoice uuid.UUID) ([]any, error) {
	rows, err := q.Query(ctx, `select r.id, r.amount, r.reason, r.mp_refund_id, a.name, r.created_at from public.invoice_refund r
		left join public.platform_account a on a.id = r.account_id where r.invoice_id = $1 order by r.created_at, r.id`, invoice)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	items := []any{}
	for rows.Next() {
		var id uuid.UUID
		var amount decimal.Decimal
		var reason string
		var refund, by *string
		var at time.Time
		if err := rows.Scan(&id, &amount, &reason, &refund, &by, &at); err != nil {
			return nil, core.DBErr(err)
		}
		items = append(items, core.Obj("id", id, "amount", money(amount), "reason", reason, "mercadoPagoRefundId", refund,
			"by", by, "createdAt", core.Instant(at)))
	}
	return items, core.DBErr(rows.Err())
}

// addMonth is the same day of the next month, or its last day (31/01 → 28/02)
func addMonth(t time.Time) time.Time {
	n := t.AddDate(0, 1, 0)
	if n.Day() != t.Day() {
		n = time.Date(n.Year(), n.Month(), 0, t.Hour(), t.Minute(), t.Second(), t.Nanosecond(), t.Location())
	}
	return n
}

var hundred = decimal.NewFromInt(100)

// Credit is the balance of the credits of the company (grants less what invoices took)
func Credit(ctx context.Context, q core.Querier, company string) (decimal.Decimal, error) {
	var balance decimal.Decimal
	err := q.QueryRow(ctx, "select coalesce(sum(amount), 0) from public.company_credit where company_id = $1", company).Scan(&balance)
	return balance, core.DBErr(err)
}

// price sets the amounts of an open invoice: the plan of the subscription from then (the
// scheduled one, if any), its discount, and the credits; a new total drops the Pix waiting for
// the old one. A total of zero is paid at once, by the credits.
func price(tx *core.Tx, s *Subscription, id uuid.UUID, start time.Time) error {
	plan := s.Plan
	if s.NextPlan != nil {
		plan = s.NextPlan
	}
	amount, discount := plan.Price, decimal.Zero
	if s.DiscountPercent != nil && (s.DiscountUntil == nil || start.Before(*s.DiscountUntil)) {
		discount = amount.Mul(*s.DiscountPercent).Div(hundred).Round(2)
	}
	if err := tx.X("delete from public.company_credit where invoice_id = $1", id); err != nil {
		return err
	}
	balance, err := Credit(tx.Ctx(), tx, s.CompanyID)
	if err != nil {
		return err
	}
	rest, credit := amount.Sub(discount), decimal.Zero
	if balance.IsPositive() {
		credit = decimal.Min(balance, rest)
		if err := tx.X(`insert into public.company_credit (id, company_id, amount, invoice_id, reason, created_at)
			values ($1, $2, $3, $4, 'Abatido na fatura', $5)`, core.NewID(), s.CompanyID, credit.Neg(), id, tx.Now); err != nil {
			return err
		}
	}
	total := rest.Sub(credit)
	if err := tx.X(`update public.invoice set plan_id = $2, amount = $3, discount = $4, credit_applied = $5, total = $6,
		pending_payment_id = case when total = $6 then pending_payment_id end,
		updated_at = $7 where id = $1`, id, plan.ID, amount, discount, credit, total, tx.Now); err != nil {
		return err
	}
	if total.IsZero() {
		inv, err := LoadInvoice(tx.Ctx(), tx, id, "")
		if err != nil {
			return err
		}
		return MarkPaid(tx, inv, "credit", decimal.Zero, nil, nil)
	}
	return nil
}

// Reprice prices again the open invoices of the subscription (locked by Load), after a
// change of its plan, discount or credits
func Reprice(tx *core.Tx, s *Subscription) error {
	rows, err := tx.Query(tx.Ctx(), "select id, period_start from public.invoice where company_id = $1 and status = 'open'", s.CompanyID)
	if err != nil {
		return core.DBErr(err)
	}
	type open struct {
		id    uuid.UUID
		start time.Time
	}
	invoices, err := pgx.CollectRows(rows, func(row pgx.CollectableRow) (open, error) {
		var o open
		return o, row.Scan(&o.id, &o.start)
	})
	if err != nil {
		return core.DBErr(err)
	}
	for _, o := range invoices {
		if err := price(tx, s, o.id, o.start); err != nil {
			return err
		}
	}
	return nil
}

// generate makes the invoice of the next month when its time has come; true when it did
func generate(tx *core.Tx, s *Subscription, daysBefore int) (bool, error) {
	end := s.PeriodEnd
	if end == nil {
		end = s.TrialEndsAt
	}
	if s.Status == "canceled" || end == nil || tx.Now.Before(end.AddDate(0, 0, -daysBefore)) {
		return false, nil
	}
	var exists bool
	if err := tx.Row(`select exists (select 1 from public.invoice where company_id = $1 and period_start = $2
		and status in ('open', 'paid'))`, s.CompanyID, *end).Scan(&exists); err != nil {
		return false, core.DBErr(err)
	}
	if exists {
		return false, nil
	}
	id := core.NewID()
	if err := tx.X(`insert into public.invoice (id, company_id, company_name, plan_id, period_start, period_end, amount, total,
		status, due_at, created_at) select $1, c.id, coalesce(nullif(c.trade_name, ''), c.legal_name), $3, $4, $5, 0, 0, 'open', $4, $6
		from public.company c where c.id = $2`, id, s.CompanyID, s.Plan.ID, *end, addMonth(*end), tx.Now); err != nil {
		return false, err
	}
	if err := price(tx, s, id, *end); err != nil {
		return false, err
	}
	inv, err := LoadInvoice(tx.Ctx(), tx, id, "")
	if err != nil {
		return false, err
	}
	if inv.Status == "open" {
		return true, notify(tx, inv, "invoice_created", 0)
	}
	return true, nil
}

// MarkPaid pays the open invoice: by Mercado Pago (its payment), by hand (manual, with a note),
// or by the credits (credit, zero). The caller settles the subscription after.
func MarkPaid(tx *core.Tx, inv *Invoice, method string, amount decimal.Decimal, payment, note *string) error {
	if err := tx.X(`update public.invoice set status = 'paid', paid_at = $2, payment_method = $3, paid_amount = $4,
		mp_payment_id = coalesce($5, mp_payment_id), note = coalesce($6, note), pending_payment_id = null, updated_at = $2
		where id = $1`, inv.ID, tx.Now, method, amount, payment, note); err != nil {
		return err
	}
	if amount.IsPositive() {
		if err := tx.X("update public.subscription set last_paid_at = $2, updated_at = $2 where company_id = $1", inv.CompanyID, tx.Now); err != nil {
			return err
		}
	}
	inv.Status, inv.PaidAmount = "paid", &amount
	if amount.IsPositive() {
		// The NFS-e of decisao.net, pending in this transaction (11 §8)
		if err := fiscal.QueueInvoiceNFSe(tx, inv.ID); err != nil {
			return err
		}
	}
	return notify(tx, inv, "invoice_paid", 0)
}

// RecordRefund adds a refund to the paid invoice (the whole paid: refunded)
func RecordRefund(tx *core.Tx, inv *Invoice, amount decimal.Decimal, reason string, refund *string, account *uuid.UUID) error {
	if err := tx.X(`insert into public.invoice_refund (id, invoice_id, amount, reason, mp_refund_id, account_id, created_at)
		values ($1, $2, $3, $4, $5, $6, $7)`, core.NewID(), inv.ID, amount, reason, refund, account, tx.Now); err != nil {
		return err
	}
	inv.Refunded = inv.Refunded.Add(amount)
	status := "paid"
	if !inv.Refunded.LessThan(inv.Paid()) {
		status = "refunded"
	}
	inv.Status = status
	return tx.X("update public.invoice set refunded = $2, status = $3, updated_at = $4 where id = $1", inv.ID, inv.Refunded, status, tx.Now)
}

// VoidOpen cancels the open invoices of the company, giving back their credits (the trial
// extended: the job makes a new one for the new end)
func VoidOpen(tx *core.Tx, company string) error {
	if err := tx.X(`delete from public.company_credit where invoice_id in (select id from public.invoice
		where company_id = $1 and status = 'open')`, company); err != nil {
		return err
	}
	return tx.X("update public.invoice set status = 'void', pending_payment_id = null, updated_at = $2 where company_id = $1 and status = 'open'",
		company, tx.Now)
}

// Settle moves the period of the subscription (locked by Load) by its paid invoices whose month
// started, and sets its status by the open ones; true when the status changed
func Settle(tx *core.Tx, s *Subscription, grace int) (bool, error) {
	if s.Status == "canceled" {
		return false, nil
	}
	rows, err := tx.Query(tx.Ctx(), `select plan_id, period_start, period_end from public.invoice where company_id = $1
		and status = 'paid' and period_start <= $2 and ($3::timestamptz is null or period_end > $3) order by period_start`,
		s.CompanyID, tx.Now, s.PeriodEnd)
	if err != nil {
		return false, core.DBErr(err)
	}
	type paid struct {
		plan       uuid.UUID
		start, end time.Time
	}
	months, err := pgx.CollectRows(rows, func(row pgx.CollectableRow) (paid, error) {
		var p paid
		return p, row.Scan(&p.plan, &p.start, &p.end)
	})
	if err != nil {
		return false, core.DBErr(err)
	}
	for _, m := range months {
		if err := tx.X(`update public.subscription set period_start = $2, period_end = $3, plan_id = $4,
			next_plan_id = case when next_plan_id = $4 then null else next_plan_id end, updated_at = $5 where company_id = $1`,
			s.CompanyID, m.start, m.end, m.plan, tx.Now); err != nil {
			return false, err
		}
		end := m.end
		s.PeriodEnd = &end
	}
	var due *time.Time
	if err := tx.Row("select min(due_at) from public.invoice where company_id = $1 and status = 'open'", s.CompanyID).Scan(&due); err != nil {
		return false, core.DBErr(err)
	}
	status := "trialing"
	switch {
	case due != nil && !tx.Now.Before(due.AddDate(0, 0, grace)):
		status = "read_only"
	case due != nil && !tx.Now.Before(*due):
		status = "past_due"
	case s.PeriodEnd != nil:
		status = "active"
	}
	if status == s.Status {
		return false, nil
	}
	s.Status = status
	return true, tx.X("update public.subscription set status = $2, updated_at = $3 where company_id = $1", s.CompanyID, status, tx.Now)
}

// reminders sends the e-mails of the open invoices: due tomorrow, overdue, read only
func reminders(tx *core.Tx, company string, grace int) error {
	rows, err := tx.Query(tx.Ctx(), "select "+InvoiceColumns+`, i.due_soon_sent_at is not null, i.overdue_sent_at is not null,
		i.read_only_sent_at is not null from public.invoice i where i.company_id = $1 and i.status = 'open'`, company)
	if err != nil {
		return core.DBErr(err)
	}
	type open struct {
		inv                   *Invoice
		soon, overdue, locked bool
	}
	invoices, err := pgx.CollectRows(rows, func(row pgx.CollectableRow) (open, error) {
		var o open
		var i Invoice
		err := row.Scan(&i.ID, &i.Number, &i.CompanyID, &i.CompanyName, &i.PlanID, &i.PlanName, &i.PeriodStart, &i.PeriodEnd,
			&i.Amount, &i.Discount, &i.CreditApplied, &i.Total, &i.Refunded, &i.PaidAmount, &i.Status, &i.DueAt, &i.PaidAt,
			&i.PaymentMethod, &i.PaymentID, &i.PendingPaymentID, &i.Note, &i.CreatedAt, new([]byte), &o.soon, &o.overdue, &o.locked)
		o.inv = &i
		return o, err
	})
	if err != nil {
		return core.DBErr(err)
	}
	for _, o := range invoices {
		due, now := o.inv.DueAt, tx.Now
		var template string
		var level int // 1 due soon, 2 overdue, 3 read only
		switch {
		case !o.locked && !now.Before(due.AddDate(0, 0, grace)):
			template, level = "subscription_read_only", 3
		case !o.overdue && !now.Before(due) && now.Before(due.AddDate(0, 0, grace)):
			template, level = "invoice_overdue", 2
		case !o.soon && !now.Before(due.Add(-24*time.Hour)) && now.Before(due):
			template, level = "invoice_due_soon", 1
		default:
			continue
		}
		// The later e-mails stand for the earlier ones not sent (a job that did not run)
		if err := tx.X(`update public.invoice set due_soon_sent_at = coalesce(due_soon_sent_at, $2),
			overdue_sent_at = case when $3 >= 2 then coalesce(overdue_sent_at, $2) else overdue_sent_at end,
			read_only_sent_at = case when $3 >= 3 then coalesce(read_only_sent_at, $2) else read_only_sent_at end
			where id = $1`, o.inv.ID, now, level); err != nil {
			return err
		}
		if err := notify(tx, o.inv, template, grace); err != nil {
			return err
		}
	}
	return nil
}

var brt = time.FixedZone("BRT", -3*3600)

func day(t time.Time) string { return t.In(brt).Format("02/01/2006") }

// BRL is a value in reais as people read it (R$ 1.234,56)
func BRL(d decimal.Decimal) string {
	text := d.StringFixed(2)
	sign := ""
	if strings.HasPrefix(text, "-") {
		sign, text = "-", text[1:]
	}
	whole, cents, _ := strings.Cut(text, ".")
	var groups []string
	for len(whole) > 3 {
		groups = append([]string{whole[len(whole)-3:]}, groups...)
		whole = whole[:len(whole)-3]
	}
	groups = append([]string{whole}, groups...)
	return sign + "R$ " + strings.Join(groups, ".") + "," + cents
}

// notify e-mails the active owners of the company about the invoice
func notify(tx *core.Tx, inv *Invoice, template string, grace int) error {
	rows, err := tx.Query(tx.Ctx(), `select u.name, u.email from public.user_company uc join public.custom_user u on u.id = uc.user_id
		where uc.company_id = $1 and uc.status = 'active' and 'owner' = any(uc.roles) and u.blocked_at is null order by u.email`,
		inv.CompanyID)
	if err != nil {
		return core.DBErr(err)
	}
	type owner struct{ name, email string }
	owners, err := pgx.CollectRows(rows, func(row pgx.CollectableRow) (owner, error) {
		var o owner
		return o, row.Scan(&o.name, &o.email)
	})
	if err != nil {
		return core.DBErr(err)
	}
	total := inv.Total
	if template == "invoice_paid" {
		total = inv.Paid()
	}
	for _, o := range owners {
		if err := core.Enqueue(tx, inv.CompanyID, o.email, template, map[string]string{
			"name": o.name, "company": inv.CompanyName, "number": fmt.Sprint(inv.Number), "total": BRL(total),
			"plan": inv.PlanName, "period": day(inv.PeriodStart) + " a " + day(inv.PeriodEnd), "dueOn": day(inv.DueAt),
			"readOnlyOn": day(inv.DueAt.AddDate(0, 0, grace)), "link": tx.App.Settings.WebURL + "/settings/billing",
		}); err != nil {
			return err
		}
	}
	return nil
}

// Run is the job of the invoices (hourly, one replica at a time by an advisory lock): for each
// subscription, the invoice of the next month when due to be made, the period moved by the
// invoices paid, the status by the open ones, and the reminders. now is the clock (the tests
// move it). The invoices made, and the companies whose status changed.
func Run(ctx context.Context, app *core.App, now time.Time) (made, changed int, err error) {
	conn, err := app.DB.Acquire(ctx)
	if err != nil {
		return 0, 0, err
	}
	defer conn.Release()
	var locked bool
	if err := conn.QueryRow(ctx, "select pg_try_advisory_lock($1)", core.BillingLock).Scan(&locked); err != nil || !locked {
		return 0, 0, err
	}
	defer conn.Exec(context.WithoutCancel(ctx), "select pg_advisory_unlock($1)", core.BillingLock)
	rows, err := conn.Query(ctx, "select company_id from public.subscription where status <> 'canceled' order by company_id")
	if err != nil {
		return 0, 0, err
	}
	companies, err := pgx.CollectRows(rows, pgx.RowTo[string])
	if err != nil {
		return 0, 0, err
	}
	for _, company := range companies {
		m, c, err := Cycle(ctx, app, company, now)
		if err != nil {
			slog.Warn("Billing", "company", company, "error", err)
			continue
		}
		if m {
			made++
		}
		if c {
			changed++
		}
	}
	return made, changed, nil
}

// Cycle is the job for one company (the tests run it with their own clock)
func Cycle(ctx context.Context, app *core.App, company string, now time.Time) (made, changed bool, err error) {
	tx, err := core.Begin(ctx, app, "", uuid.Nil)
	if err != nil {
		return false, false, err
	}
	defer tx.Close()
	tx.Now = now
	s, err := Load(ctx, tx, company, true)
	if err != nil || s == nil {
		return false, false, err
	}
	if made, err = generate(tx, s, app.Settings.BillingInvoiceDaysBefore); err != nil {
		return false, false, err
	}
	if changed, err = Settle(tx, s, app.Settings.BillingGraceDays); err != nil {
		return false, false, err
	}
	if err := reminders(tx, company, app.Settings.BillingGraceDays); err != nil {
		return false, false, err
	}
	if err := tx.Commit(); err != nil {
		return false, false, err
	}
	if changed {
		app.Accesses.Invalidate()
	}
	return made, changed, nil
}
