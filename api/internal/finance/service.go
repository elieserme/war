package finance

import (
	"encoding/json"
	"fmt"
	"slices"
	"time"

	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
)

// The only way money moves (04 §11.6): every transaction locks its account until the commit
// of the caller's transaction, keeps its current balance and records the balance after it.
// Titles, installments and their settlements and reversals are kept here too, through the
// record of the title, so its history has every change.
//
// The model, from what is owed to what moved:
//
//	financial_title        what is owed: receivable (a customer owes the company) or payable
//	                       (the company owes a supplier), with its total; made by hand or by a
//	                       document (a sale on credit, a purchase receipt: sourceType/sourceId)
//	financial_installment  the parts of a title, each with its due date and amount (Split,
//	                       SplitMonthly); paidAmount grows with each settlement
//	financial_transaction  money in (credit) or out (debit) of a financial_account: a
//	                       settlement of an installment, a transfer, a cash movement, a card
//	                       fee, a manual entry, or the reversal of one of them (kind)
//	financial_account      a bank account, a cash drawer...: current_balance is the sum of its
//	                       transactions, kept by Post
//
// A transaction is never edited or deleted, only marked reversed: a mistake is undone by its
// reversal (Reverse), the same amount the other way, which also takes a settlement back from
// its installment. The status of an installment and of its title follows what is paid: open,
// partial, paid (or cancelled, only without settlements).

// Codes of the seeded chart of accounts (02 §11)
const (
	SalesCategory     = "1.01"
	ServicesCategory  = "1.02"
	PurchasesCategory = "2.01"
	CardFeesCategory  = "2.11"
)

const (
	Credit = "credit"
	Debit  = "debit"
)

func scale(d decimal.Decimal, places int32) decimal.Decimal { return d.Round(places) }

var zero2 = decimal.New(0, -2)

// Due is an installment to be: its due date and amount
type Due struct {
	DueDate time.Time
	Amount  decimal.Decimal
}

// Settlement is a settlement of an installment: Amount is the principal (nil = what is left)
type Settlement struct {
	Account, PaymentMethod, CashSession *uuid.UUID
	PaidAt                              *time.Time
	Amount, Interest, Fine, Discount    *decimal.Decimal
}

// Transaction is an entry of the statement of an account, as stored and answered
type Transaction struct {
	ID              uuid.UUID
	CreatedAt       time.Time
	CreatedBy       *uuid.UUID
	AccountID       uuid.UUID
	Direction       string
	Amount          decimal.Decimal
	TransactionDate time.Time
	Description     string
	CategoryID      *uuid.UUID
	CostCenterID    *uuid.UUID
	PartnerID       *uuid.UUID
	InstallmentID   *uuid.UUID
	Principal       *decimal.Decimal
	Interest        *decimal.Decimal
	Fine            *decimal.Decimal
	Discount        *decimal.Decimal
	TransferID      *uuid.UUID
	CashSessionID   *uuid.UUID
	Kind            string
	ReversalOf      *uuid.UUID
	ReversedAt      *time.Time
	Reconciled      bool
	BalanceAfter    decimal.Decimal
}

const TransactionColumns = `id, created_at, created_by, account_id, direction, amount, transaction_date, description,
	category_id, cost_center_id, partner_id, installment_id, principal_amount, interest_amount, fine_amount,
	discount_amount, transfer_id, cash_session_id, kind, reversal_of, reversed_at, reconciled, balance_after`

func (t *Transaction) targets() []any {
	return []any{&t.ID, &t.CreatedAt, &t.CreatedBy, &t.AccountID, &t.Direction, &t.Amount, &t.TransactionDate,
		&t.Description, &t.CategoryID, &t.CostCenterID, &t.PartnerID, &t.InstallmentID, &t.Principal, &t.Interest,
		&t.Fine, &t.Discount, &t.TransferID, &t.CashSessionID, &t.Kind, &t.ReversalOf, &t.ReversedAt, &t.Reconciled,
		&t.BalanceAfter}
}

// ScanTransactions reads rows of TransactionColumns
func ScanTransactions(rows interface {
	Next() bool
	Scan(...any) error
	Err() error
	Close()
}) ([]Transaction, error) {
	defer rows.Close()
	list := []Transaction{}
	for rows.Next() {
		var t Transaction
		if err := rows.Scan(t.targets()...); err != nil {
			return nil, core.DBErr(err)
		}
		list = append(list, t)
	}
	return list, core.DBErr(rows.Err())
}

// NewTransaction is a new entry of the account; Post fills the balance and the stamps
func NewTransaction(account uuid.UUID, direction string, amount decimal.Decimal, kind, description string) Transaction {
	return Transaction{AccountID: account, Direction: direction, Amount: amount, Kind: kind, Description: description}
}

// Signed is the amount credit adds and debit takes
func (t *Transaction) Signed() decimal.Decimal {
	if t.Direction == Credit {
		return t.Amount
	}
	return t.Amount.Neg()
}

func money(d *decimal.Decimal) any {
	if d == nil {
		return nil
	}
	return core.Scaled(*d, 2)
}

func (t *Transaction) JSON() *core.Object {
	var reversed any
	if t.ReversedAt != nil {
		reversed = core.Instant(*t.ReversedAt)
	}
	return core.Obj("id", t.ID, "createdAt", core.Instant(t.CreatedAt), "createdBy", t.CreatedBy,
		"accountId", t.AccountID, "direction", t.Direction, "amount", core.Scaled(t.Amount, 2),
		"transactionDate", core.FormatDate(t.TransactionDate), "description", t.Description,
		"categoryId", t.CategoryID, "costCenterId", t.CostCenterID, "partnerId", t.PartnerID,
		"installmentId", t.InstallmentID, "principalAmount", money(t.Principal), "interestAmount", money(t.Interest),
		"fineAmount", money(t.Fine), "discountAmount", money(t.Discount), "transferId", t.TransferID,
		"cashSessionId", t.CashSessionID, "kind", t.Kind, "reversalOf", t.ReversalOf, "reversedAt", reversed,
		"reconciled", t.Reconciled, "balanceAfter", core.Scaled(t.BalanceAfter, 2))
}

// RequireAccount is 422 on field unless the account exists and is active
func RequireAccount(tx *core.Tx, id *uuid.UUID, field string) error {
	if id == nil {
		return core.Invalid(field, "Conta financeira não encontrada.")
	}
	var active bool
	err := tx.Row("select active from financial_account where tenant_id = $1 and id = $2", tx.Tenant, *id).Scan(&active)
	if core.IsNoRows(err) {
		return core.Invalid(field, "Conta financeira não encontrada.")
	}
	if err != nil {
		return core.DBErr(err)
	}
	if !active {
		return core.Invalid(field, "A conta financeira está inativa.")
	}
	return nil
}

// RequireCategory is 422 on field unless the category exists and, when kind is given, is of
// it
func RequireCategory(tx *core.Tx, id *uuid.UUID, kind, field string) error {
	var category *core.Record
	if id != nil {
		var err error
		if category, err = core.Find(tx.Ctx(), tx, &Category, *id, false); err != nil {
			return err
		}
	}
	if category == nil {
		return core.Invalid(field, "Categoria financeira não encontrada.")
	}
	if found, _ := category.Text("kind"); kind != "" && found != kind {
		if kind == "income" {
			return core.Invalid(field, "Informe uma categoria de receita.")
		}
		return core.Invalid(field, "Informe uma categoria de despesa.")
	}
	return nil
}

// CategoryByCode is a category of the seed by its code; nil when the company removed or
// recoded it
func CategoryByCode(tx *core.Tx, code string) (*uuid.UUID, error) {
	var id uuid.UUID
	err := tx.Row("select id from financial_category where tenant_id = $1 and code = $2 order by id limit 1", tx.Tenant, code).Scan(&id)
	if core.IsNoRows(err) {
		return nil, nil
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	return &id, nil
}

// Post posts the transaction on its account: locks the account, moves its current balance
// and records the balance after. The caller fills the rest.
func Post(tx *core.Tx, t Transaction) (Transaction, error) {
	if !t.Amount.IsPositive() {
		return t, core.Invalid("amount", "O valor deve ser maior que zero.")
	}
	var balance decimal.Decimal
	err := tx.Row("select current_balance from financial_account where tenant_id = $1 and id = $2 for update", tx.Tenant, t.AccountID).Scan(&balance)
	if core.IsNoRows(err) {
		return t, core.Invalid("accountId", "Conta financeira não encontrada.")
	}
	if err != nil {
		return t, core.DBErr(err)
	}
	t.Amount = scale(t.Amount, 2)
	t.BalanceAfter = scale(balance.Add(t.Signed()), 2)
	if err := tx.X("update financial_account set current_balance = $1 where tenant_id = $3 and id = $2", t.BalanceAfter, t.AccountID, tx.Tenant); err != nil {
		return t, err
	}
	t.ID = core.NewID()
	t.CreatedAt = tx.Now
	actor := tx.Actor
	t.CreatedBy = &actor
	if t.TransactionDate.IsZero() {
		t.TransactionDate = core.Today()
	}
	err = tx.X("insert into financial_transaction (tenant_id, "+TransactionColumns+`)
		values ($24, $1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $18, $19, $20, $21, $22, $23)`,
		t.ID, t.CreatedAt, t.CreatedBy, t.AccountID, t.Direction, t.Amount, t.TransactionDate, t.Description,
		t.CategoryID, t.CostCenterID, t.PartnerID, t.InstallmentID, t.Principal, t.Interest, t.Fine, t.Discount,
		t.TransferID, t.CashSessionID, t.Kind, t.ReversalOf, t.ReversedAt, t.Reconciled, t.BalanceAfter, tx.Tenant)
	return t, err
}

// LockTransaction is the transaction, locked until the commit; nil when there is none
func LockTransaction(tx *core.Tx, id uuid.UUID) (*Transaction, error) {
	var t Transaction
	err := tx.Row("select "+TransactionColumns+" from financial_transaction where tenant_id = $1 and id = $2 for update", tx.Tenant, id).Scan(t.targets()...)
	if core.IsNoRows(err) {
		return nil, nil
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	return &t, nil
}

// LockAccounts locks the given financial_account rows in deterministic id order so multi-account
// operations (transfers, cash openings) never AB-BA deadlock.
func LockAccounts(tx *core.Tx, ids ...uuid.UUID) error {
	sorted := slices.Clone(ids)
	slices.SortFunc(sorted, func(a, b uuid.UUID) int { return slices.Compare(a[:], b[:]) })
	sorted = slices.Compact(sorted)
	if len(sorted) == 0 {
		return nil
	}
	rows, err := tx.Query(tx.Ctx(), "select id from financial_account where tenant_id = $1 and id = any($2) order by id for update",
		tx.Tenant, sorted)
	if err != nil {
		return core.DBErr(err)
	}
	defer rows.Close()
	for rows.Next() {
	}
	return core.DBErr(rows.Err())
}

// Reverse posts the opposite transaction (kind reversal), once; a settlement reopens its
// installment
func Reverse(tx *core.Tx, original *Transaction, description string) (Transaction, error) {
	if original.Kind == "reversal" {
		return Transaction{}, core.Conflict("not_reversible", "Um estorno não é estornado.")
	}
	if original.ReversedAt != nil {
		return Transaction{}, core.Conflict("already_reversed", "Este lançamento já foi estornado.")
	}
	// Lock financial_title before financial_account (via Post) to match Settle's global lock order.
	var existing, title *core.Record
	var at int
	if original.InstallmentID != nil && original.Kind == "settlement" {
		var err error
		existing, title, at, err = FindTitleOf(tx, *original.InstallmentID)
		if err != nil {
			return Transaction{}, err
		}
		if existing == nil {
			return Transaction{}, core.NotFound()
		}
	}
	direction := Credit
	if original.Direction == Credit {
		direction = Debit
	}
	if description == "" {
		description = "Estorno: " + original.Description
	}
	reversal := NewTransaction(original.AccountID, direction, original.Amount, "reversal", description)
	reversal.CategoryID, reversal.CostCenterID, reversal.PartnerID = original.CategoryID, original.CostCenterID, original.PartnerID
	reversal.InstallmentID, reversal.TransferID, reversal.CashSessionID = original.InstallmentID, original.TransferID, original.CashSessionID
	id := original.ID
	reversal.ReversalOf = &id
	reversal, err := Post(tx, reversal)
	if err != nil {
		return reversal, err
	}
	if err := tx.X("update financial_transaction set reversed_at = $1 where tenant_id = $3 and id = $2", tx.Now, original.ID, tx.Tenant); err != nil {
		return reversal, err
	}
	if existing != nil {
		row := &title.Children[0][at]
		less := func(name string, by *decimal.Decimal) decimal.Decimal {
			v := Money(row, name)
			if by != nil {
				v = v.Sub(*by)
			}
			return scale(v, 2)
		}
		paid := less("paidAmount", original.Principal)
		Set(row, "interestAmount", less("interestAmount", original.Interest))
		Set(row, "fineAmount", less("fineAmount", original.Fine))
		Set(row, "discountAmount", less("discountAmount", original.Discount))
		Set(row, "paidAmount", paid)
		if Text(row, "status") != "cancelled" {
			if paid.IsZero() {
				Set(row, "status", "open")
			} else {
				Set(row, "status", "partial")
			}
		}
		if paid.IsZero() {
			Set(row, "paidAt", nil)
		}
		Refresh(title)
		if err := core.Write(tx, existing, title); err != nil {
			return reversal, err
		}
	}
	return reversal, nil
}

func installments() *core.Child { return &Title.Children[0] }

func Value(row *core.ChildRecord, name string) any   { return row.Get(installments(), name) }
func Set(row *core.ChildRecord, name string, v any)  { row.Set(installments(), name, v) }
func Text(row *core.ChildRecord, name string) string { s, _ := Value(row, name).(string); return s }

// Money is a decimal of the installment, zero when null
func Money(row *core.ChildRecord, name string) decimal.Decimal {
	d, _ := Value(row, name).(decimal.Decimal)
	return d
}

// FindTitleOf is the title of the installment, locked: as stored, a copy to change and the
// index of the installment; nil when the company has no such installment
func FindTitleOf(tx *core.Tx, installment uuid.UUID) (*core.Record, *core.Record, int, error) {
	var title uuid.UUID
	err := tx.Row("select title_id from financial_installment where tenant_id = $1 and id = $2", tx.Tenant, installment).Scan(&title)
	if core.IsNoRows(err) {
		return nil, nil, 0, nil
	}
	if err != nil {
		return nil, nil, 0, core.DBErr(err)
	}
	existing, err := core.Find(tx.Ctx(), tx, &Title, title, true)
	if err != nil || existing == nil {
		return nil, nil, 0, err
	}
	at := -1
	for i, row := range existing.Children[0] {
		if row.ID != nil && *row.ID == installment {
			at = i
			break
		}
	}
	if at < 0 {
		return nil, nil, 0, nil
	}
	return existing, existing.Clone(), at, nil
}

func or(d *decimal.Decimal, fallback decimal.Decimal) decimal.Decimal {
	if d == nil {
		return fallback
	}
	return *d
}

func uuidOf(record *core.Record, name string) *uuid.UUID {
	if id, ok := record.UUIDOf(name); ok {
		return &id
	}
	return nil
}

// Settle settles (part of) the installment at of the title: the principal, plus interest
// and fine, less the discount, enters (receivable) or leaves (payable) the account in one
// transaction. field prefixes the errors of a batch item.
//
// For an installment of 100.00 settled with amount 60.00, interest 2.00 and discount 1.00,
// 61.00 moves in the account, the installment has paidAmount 60.00 and is partial, and 40.00
// is left to settle. Only the principal counts toward what is owed; interest, fine and
// discount are kept apart (on the transaction and summed on the installment) for the reports.
// The caller writes the title (core.Write) after; Settle only changes the copy.
func Settle(tx *core.Tx, title *core.Record, at int, s Settlement, field string) (Transaction, error) {
	code, _ := title.Text("code")
	row := &title.Children[0][at]
	if status, _ := title.Text("status"); status == "cancelled" || Text(row, "status") == "cancelled" {
		return Transaction{}, core.Conflict("invalid_status", fmt.Sprintf("O título %s está cancelado.", code))
	}
	if Text(row, "status") == "paid" {
		return Transaction{}, core.Conflict("invalid_status", "A parcela já está paga.")
	}
	if err := RequireAccount(tx, s.Account, field+"accountId"); err != nil {
		return Transaction{}, err
	}
	remaining := Money(row, "amount").Sub(Money(row, "paidAmount"))
	principal := or(s.Amount, remaining)
	interest, fine, discount := or(s.Interest, decimal.Zero), or(s.Fine, decimal.Zero), or(s.Discount, decimal.Zero)
	if !principal.IsPositive() || principal.GreaterThan(remaining) {
		return Transaction{}, core.Invalid(field+"amount",
			fmt.Sprintf("O valor deve ser maior que zero e até %s.", remaining.String()))
	}
	paid := principal.Add(interest).Add(fine).Sub(discount)
	if !paid.IsPositive() {
		return Transaction{}, core.Invalid(field+"discount", "O desconto deve ser menor que o valor da baixa.")
	}
	today := core.Today()
	paidAt := today
	if s.PaidAt != nil {
		paidAt = *s.PaidAt
	}
	if paidAt.After(today) {
		return Transaction{}, core.Invalid(field+"paidAt", "A data da baixa não pode ser futura.")
	}
	number, _ := Value(row, "installmentNumber").(int64)
	count, _ := Value(row, "installmentsCount").(int64)
	direction := Debit
	if kind, _ := title.Text("kind"); kind == "receivable" {
		direction = Credit
	}
	description, _ := title.Text("description")
	t := NewTransaction(*s.Account, direction, paid, "settlement",
		fmt.Sprintf("%s (%d/%d)", description, number, count))
	t.TransactionDate = paidAt
	t.CategoryID, t.CostCenterID, t.PartnerID = uuidOf(title, "categoryId"), uuidOf(title, "costCenterId"), uuidOf(title, "partnerId")
	t.InstallmentID = row.ID
	p, i, f, d := scale(principal, 2), scale(interest, 2), scale(fine, 2), scale(discount, 2)
	t.Principal, t.Interest, t.Fine, t.Discount = &p, &i, &f, &d
	t.CashSessionID = s.CashSession
	t, err := Post(tx, t)
	if err != nil {
		return t, err
	}
	row = &title.Children[0][at]
	more := func(name string, by decimal.Decimal) decimal.Decimal { return scale(Money(row, name).Add(by), 2) }
	paidAmount := more("paidAmount", principal)
	Set(row, "interestAmount", more("interestAmount", interest))
	Set(row, "fineAmount", more("fineAmount", fine))
	Set(row, "discountAmount", more("discountAmount", discount))
	Set(row, "paidAmount", paidAmount)
	if paidAmount.GreaterThanOrEqual(Money(row, "amount")) {
		Set(row, "status", "paid")
	} else {
		Set(row, "status", "partial")
	}
	Set(row, "paidAt", core.Date{Time: paidAt})
	if s.PaymentMethod != nil {
		Set(row, "paymentMethodId", *s.PaymentMethod)
	}
	Refresh(title)
	return t, nil
}

// Refresh makes the status of the title follow its installments
func Refresh(title *core.Record) {
	rows := title.Children[0]
	paid := decimal.Zero
	all, any := true, false
	for i := range rows {
		paid = paid.Add(Money(&rows[i], "paidAmount"))
		all = all && Text(&rows[i], "status") == "paid"
		any = any || Money(&rows[i], "paidAmount").IsPositive()
	}
	title.Set("paidAmount", scale(paid, 2))
	if status, _ := title.Text("status"); status == "cancelled" {
		return
	}
	switch {
	case all:
		title.Set("status", "paid")
	case any:
		title.Set("status", "partial")
	default:
		title.Set("status", "open")
	}
}

// NumberInstallments gives the installments of the title their number and count, in their
// order
func NumberInstallments(title *core.Record) {
	count := int64(len(title.Children[0]))
	for i := range title.Children[0] {
		Set(&title.Children[0][i], "installmentNumber", int64(i+1))
		Set(&title.Children[0][i], "installmentsCount", count)
	}
}

// Installment is a new installment, open, of the due
func Installment(due Due, paymentMethod *uuid.UUID) core.ChildRecord {
	row := installments().Row()
	id := core.NewID()
	row.ID = &id
	Set(&row, "dueDate", core.Date{Time: due.DueDate})
	Set(&row, "amount", scale(due.Amount, 2))
	if paymentMethod != nil {
		Set(&row, "paymentMethodId", *paymentMethod)
	} else {
		Set(&row, "paymentMethodId", nil)
	}
	return row
}

// NewTitle is what a document (a sale, a purchase receipt) says of its title
type NewTitle struct {
	Kind           string
	Partner        *uuid.UUID
	Description    string
	Category       *uuid.UUID
	Store          *uuid.UUID
	SourceType     string
	SourceID       uuid.UUID
	Dues           []Due
	PaymentMethod  *uuid.UUID
	DocumentNumber *string
}

func orNil[T any](v *T) any {
	if v == nil {
		return nil
	}
	return *v
}

// CreateTitle creates the title of a document with its installments (number from the
// sequence), in the order of the dues
func CreateTitle(tx *core.Tx, n NewTitle) (*core.Record, error) {
	title := core.EmptyRecord(&Title)
	id := core.NewID()
	title.ID = &id
	total := decimal.Zero
	for _, d := range n.Dues {
		total = total.Add(d.Amount)
	}
	today := core.Date{Time: core.Today()}
	title.Set("kind", n.Kind)
	title.Set("partnerId", orNil(n.Partner))
	title.Set("description", n.Description)
	title.Set("categoryId", orNil(n.Category))
	title.Set("storeId", orNil(n.Store))
	title.Set("sourceType", n.SourceType)
	title.Set("sourceId", n.SourceID)
	title.Set("totalAmount", scale(total, 2))
	title.Set("issueDate", today)
	title.Set("competenceDate", today)
	title.Set("documentNumber", orNil(n.DocumentNumber))
	if _, err := core.Number(tx, title, "financial_title"); err != nil {
		return nil, err
	}
	for _, d := range n.Dues {
		title.Children[0] = append(title.Children[0], Installment(d, n.PaymentMethod))
	}
	NumberInstallments(title)
	return title, core.Insert(tx, title)
}

// Cancel cancels the title, only without settlements (reverse them first)
func Cancel(title *core.Record, reason *string, now time.Time) error {
	if status, _ := title.Text("status"); status == "cancelled" {
		return nil
	}
	for i := range title.Children[0] {
		if Money(&title.Children[0][i], "paidAmount").IsPositive() {
			code, _ := title.Text("code")
			return core.Conflict("title_has_settlements", fmt.Sprintf("O título %s tem baixas: estorne-as antes de cancelar.", code))
		}
	}
	title.Set("status", "cancelled")
	title.Set("cancelledAt", now)
	title.Set("cancelReason", orNil(reason))
	for i := range title.Children[0] {
		Set(&title.Children[0][i], "status", "cancelled")
	}
	return nil
}

// Split splits the total by the installments of a term ([{days, percent}], 04 §11.6): each
// is its percent of the total, due its days after start; the cents left go to the first
func Split(total decimal.Decimal, terms any, start time.Time) ([]Due, error) {
	var dues []Due
	given := decimal.Zero
	list, _ := terms.([]any)
	for _, each := range list {
		item, _ := each.(map[string]any)
		var days int64
		if n, ok := item["days"].(json.Number); ok {
			if v, err := n.Int64(); err == nil && v >= 0 {
				days = v
			}
		}
		percent, _ := core.ParseDecimal(item["percent"])
		// Down, so what is left is never negative
		amount := total.Mul(percent).Shift(-2).Truncate(2)
		dues = append(dues, Due{DueDate: start.AddDate(0, 0, int(days)), Amount: amount})
		given = given.Add(amount)
	}
	return firstTakesTheCents(dues, total.Sub(given))
}

// TermInstallments is the installments of the payment term, decoded; nil when there is none
func TermInstallments(tx *core.Tx, term uuid.UUID) (any, bool, error) {
	var data []byte
	err := tx.Row("select installments from payment_term where tenant_id = $1 and id = $2", tx.Tenant, term).Scan(&data)
	if core.IsNoRows(err) {
		return nil, false, nil
	}
	if err != nil {
		return nil, false, core.DBErr(err)
	}
	v, err := core.Decode(data)
	return v, true, err
}

// AddMonths is date plus n months, on the last day of a shorter month
func AddMonths(date time.Time, n int) time.Time {
	first := time.Date(date.Year(), date.Month()+time.Month(n), 1, 0, 0, 0, 0, time.UTC)
	last := first.AddDate(0, 1, -1).Day()
	return first.AddDate(0, 0, min(date.Day(), last)-1)
}

// SplitMonthly is count equal monthly installments from first; the cents left go to the
// first: 100.00 in 3 is 33.34, 33.33, 33.33, due on first and one and two months after
func SplitMonthly(total decimal.Decimal, count int, first time.Time) ([]Due, error) {
	each := total.Div(decimal.NewFromInt(int64(count))).Truncate(2)
	dues := make([]Due, count)
	for i := range dues {
		dues[i] = Due{DueDate: AddMonths(first, i), Amount: each}
	}
	return firstTakesTheCents(dues, total.Sub(each.Mul(decimal.NewFromInt(int64(count)))))
}

func firstTakesTheCents(dues []Due, left decimal.Decimal) ([]Due, error) {
	if !left.IsZero() && len(dues) > 0 {
		dues[0].Amount = scale(dues[0].Amount.Add(left), 2)
	}
	if slices.ContainsFunc(dues, func(d Due) bool { return !d.Amount.IsPositive() }) {
		return nil, core.Invalid("installments", "O valor é pequeno demais para tantas parcelas.")
	}
	return dues, nil
}
