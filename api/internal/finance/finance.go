// Package finance is the finance of the company (04 §10): accounts and their statement, the
// chart of accounts, cost centers, titles receivable and payable with their installments and
// settlements, entries paid on the spot, reversals and transfers between accounts. Every
// move of money goes through the service.
package finance

import (
	"context"
	"fmt"
	"slices"
	"strings"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/registers"
)

var moneyRules = []core.Rule{core.NotNull, core.DecimalMin("0", false), core.DigitsRule(13, 2)}

var CostCenter = core.Spec{
	Entity:     "CostCenter",
	Table:      "cost_center",
	Permission: "cost_centers",
	Fields: []core.Field{
		core.F("code", "code", core.Text).With(core.Max(50)),
		core.F("name", "name", core.Text).With(core.NotBlank, core.Max(255)),
		core.F("active", "active", core.Bool).Value(true),
	},
	Search: []string{"code", "name"},
	Hooks:  core.NoHooks{},
}

var Account = core.Spec{
	Entity:     "FinancialAccount",
	Table:      "financial_account",
	Permission: "financial_accounts",
	Fields: []core.Field{
		core.F("name", "name", core.Text).With(core.NotBlank, core.Max(255)),
		core.F("kind", "kind", core.Text).With(core.NotNull,
			core.Pattern("cash|checking|savings|digital_wallet|card_receivables|investment")),
		// Optional store of the account (the cash of a store)
		core.F("storeId", "store_id", core.UUID),
		// COMPE code of the bank
		core.F("bankCode", "bank_code", core.Text).With(core.Pattern("[0-9]{3}")),
		core.F("bankName", "bank_name", core.Text).With(core.Max(255)),
		core.F("agency", "agency", core.Text).With(core.Max(20)),
		core.F("accountNumber", "account_number", core.Text).With(core.Max(30)),
		core.F("pixKey", "pix_key", core.Text).With(core.Max(255)),
		core.Dec("openingBalance", "opening_balance", 2).With(core.DigitsRule(13, 2)).Value("0.00"),
		core.F("openingDate", "opening_date", core.DateKind).Today(),
		// Kept by the financial transactions; the statement is its history
		core.Dec("currentBalance", "current_balance", 2).In(core.Derived).Value("0.00"),
		core.F("color", "color", core.Text).With(core.Pattern("#([0-9a-fA-F]{3}|[0-9a-fA-F]{6})")),
		core.F("active", "active", core.Bool).Value(true),
	},
	Search: []string{"name", "bankName"},
	Hooks:  accountHooks{},
}

func exists(tx *core.Tx, spec *core.Spec, id uuid.UUID) (bool, error) {
	return core.Exists(tx.Ctx(), tx, spec, id)
}

// require is 422 on field when id is given and there is no such record
func require(tx *core.Tx, spec *core.Spec, id *uuid.UUID, field, message string) error {
	if id == nil {
		return nil
	}
	found, err := exists(tx, spec, *id)
	if err != nil {
		return err
	}
	if !found {
		return core.Invalid(field, message)
	}
	return nil
}

func decimalOf(record *core.Record, name string) decimal.Decimal {
	d, _ := record.DecimalOf(name)
	return d
}

type accountHooks struct{ core.NoHooks }

// Validate: the current balance starts at the opening balance and moves with the
// transactions; the opening balance only changes while the account has none
func (accountHooks) Validate(tx *core.Tx, _ *core.Caller, record, existing *core.Record) error {
	if err := require(tx, &registers.Store, uuidOf(record, "storeId"), "storeId", "Loja não encontrada."); err != nil {
		return err
	}
	opening := scale(decimalOf(record, "openingBalance"), 2)
	record.Set("openingBalance", opening)
	if existing == nil {
		record.Set("currentBalance", opening)
		return nil
	}
	was := decimalOf(existing, "openingBalance")
	if !opening.Equal(was) {
		var used bool
		if err := tx.Row("select exists (select 1 from financial_transaction where tenant_id = $1 and account_id = $2)", tx.Tenant, existing.Id()).
			Scan(&used); err != nil {
			return core.DBErr(err)
		}
		if used {
			return core.Invalid("openingBalance", "A conta já tem lançamentos: o saldo inicial não pode mais mudar.")
		}
	}
	record.Set("currentBalance", scale(decimalOf(existing, "currentBalance").Add(opening).Sub(was), 2))
	return nil
}

var Category = core.Spec{
	Entity:     "FinancialCategory",
	Table:      "financial_category",
	Permission: "financial_categories",
	Fields: []core.Field{
		// The API checks it exists and has the same kind
		core.F("parentId", "parent_id", core.UUID),
		// '1.01'
		core.F("code", "code", core.Text).With(core.Max(50)),
		core.F("name", "name", core.Text).With(core.NotBlank, core.Max(255)),
		core.F("kind", "kind", core.Text).With(core.NotNull, core.Pattern("income|expense")),
		core.F("dreGroup", "dre_group", core.Text).With(core.Pattern(
			"gross_revenue|deductions|cogs|operating_expenses|financial_income|financial_expenses|other")),
		// The categories of the tenant seed (02 §11): they cannot be deleted
		core.F("isSystem", "is_system", core.Bool).In(core.ReadOnly).Value(false),
		core.F("active", "active", core.Bool).Value(true),
	},
	Search: []string{"code", "name"},
	Hooks:  categoryHooks{},
}

type categoryHooks struct{ core.NoHooks }

// Validate: the parent has the same kind; a category is never under itself
func (categoryHooks) Validate(tx *core.Tx, _ *core.Caller, record, existing *core.Record) error {
	record.Set("isSystem", existing != nil && existing.Bool("isSystem"))
	parent := uuidOf(record, "parentId")
	if parent == nil {
		return nil
	}
	found, err := core.Find(tx.Ctx(), tx, &Category, *parent, false)
	if err != nil {
		return err
	}
	if found == nil {
		return core.Invalid("parentId", "Categoria pai não encontrada.")
	}
	kind, _ := found.Text("kind")
	if mine, _ := record.Text("kind"); kind != mine {
		return core.Invalid("parentId", "A categoria pai deve ser do mesmo tipo.")
	}
	for each := parent; each != nil; {
		if record.ID != nil && *each == *record.ID {
			return core.Invalid("parentId", "A categoria não pode ficar abaixo dela mesma.")
		}
		var next *uuid.UUID
		err := tx.Row("select parent_id from financial_category where tenant_id = $1 and id = $2", tx.Tenant, *each).Scan(&next)
		if core.IsNoRows(err) {
			break
		}
		if err != nil {
			return core.DBErr(err)
		}
		each = next
	}
	return nil
}

func (categoryHooks) BeforeDelete(_ *core.Tx, record *core.Record) error {
	if record.Bool("isSystem") {
		return core.Conflict("system_record", "As categorias padrão não podem ser excluídas.")
	}
	return nil
}

// Title is an account receivable or payable: the status follows the installments (04
// §11.6); the titles of sales and purchase receipts are made by them (sourceType)
var Title = core.Spec{
	Entity:     "FinancialTitle",
	Table:      "financial_title",
	Permission: "financial_titles",
	Fields: []core.Field{
		core.F("number", "number", core.BigInt).In(core.ReadOnly),
		// TIT-000001
		core.F("code", "code", core.Text).In(core.ReadOnly),
		core.F("kind", "kind", core.Text).With(core.NotNull, core.Pattern("receivable|payable")),
		core.F("partnerId", "partner_id", core.UUID),
		core.F("description", "description", core.Text).With(core.NotBlank, core.Max(255)),
		core.F("categoryId", "category_id", core.UUID).With(core.NotNull),
		core.F("costCenterId", "cost_center_id", core.UUID),
		core.F("storeId", "store_id", core.UUID),
		core.F("issueDate", "issue_date", core.DateKind).Today(),
		// Accrual date (DRE); the issue date when not given
		core.F("competenceDate", "competence_date", core.DateKind),
		core.Dec("totalAmount", "total_amount", 2).With(moneyRules...),
		core.Dec("paidAmount", "paid_amount", 2).In(core.ReadOnly).Value("0.00"),
		// open, partial, paid or cancelled
		core.F("status", "status", core.Text).In(core.ReadOnly).OneOf("open", "partial", "paid", "cancelled").Or("open"),
		core.F("documentNumber", "document_number", core.Text).With(core.Max(60)),
		// manual, sales_order, purchase_receipt or service_order
		core.F("sourceType", "source_type", core.Text).In(core.ReadOnly).Or("manual"),
		core.F("sourceId", "source_id", core.UUID).In(core.ReadOnly),
		core.F("notes", "notes", core.Text).With(core.Max(5000)),
		core.F("cancelledAt", "cancelled_at", core.InstantKind).In(core.ReadOnly),
		core.F("cancelReason", "cancel_reason", core.Text).In(core.ReadOnly),
		// Of a title of a series (the body's repeat): {frequency, count, number, firstTitleId}
		core.F("recurrence", "recurrence", core.JSONKind).In(core.ReadOnly),
	},
	// Instead of the installments the body may give paymentTermId (and firstDueDate) to
	// split the total by the term
	Children: []core.Child{{
		Name: "installments", Table: "financial_installment", ParentColumn: "title_id", Order: "installment_number, id",
		Fields: []core.Field{
			core.F("installmentNumber", "installment_number", core.SmallInt).In(core.ReadOnly).Value(0),
			core.F("installmentsCount", "installments_count", core.SmallInt).In(core.ReadOnly).Value(0),
			core.F("dueDate", "due_date", core.DateKind).With(core.NotNull),
			core.Dec("amount", "amount", 2).With(moneyRules...),
			// Principal settled so far (with what the discounts waived)
			core.Dec("paidAmount", "paid_amount", 2).In(core.ReadOnly).Value("0.00"),
			core.Dec("interestAmount", "interest_amount", 2).In(core.ReadOnly).Value("0.00"),
			core.Dec("fineAmount", "fine_amount", 2).In(core.ReadOnly).Value("0.00"),
			core.Dec("discountAmount", "discount_amount", 2).In(core.ReadOnly).Value("0.00"),
			// Card fee of a sale
			core.Dec("feeAmount", "fee_amount", 2).In(core.ReadOnly).Value("0.00"),
			// open, partial, paid or cancelled; overdue is computed
			core.F("status", "status", core.Text).In(core.ReadOnly).OneOf("open", "partial", "paid", "cancelled").Or("open"),
			core.F("paymentMethodId", "payment_method_id", core.UUID),
			core.F("paidAt", "paid_at", core.DateKind).In(core.ReadOnly),
			core.F("barCode", "bar_code", core.Text).With(core.Max(100)),
			core.F("pixCopyPaste", "pix_copy_paste", core.Text).With(core.Max(1000)),
		},
		Rules: []core.Rule{core.Max(48)},
	}},
	Search: []string{"code", "description", "documentNumber"},
	Extra:  []string{"dueFrom", "dueTo", "overdue"},
	Hooks:  titleHooks{},
}

func fromDocument(title *core.Record) *core.Problem {
	code, _ := title.Text("code")
	source, _ := title.Text("sourceType")
	return core.Conflict("source_document", fmt.Sprintf("O título %s é de um documento (%s): mude o documento.", code, source))
}

func hasSettlements(title *core.Record) bool {
	for i := range title.Children[0] {
		if Money(&title.Children[0][i], "paidAmount").IsPositive() {
			return true
		}
	}
	return false
}

// bodyValue is a field of the body the record does not keep: 400 when it is not of the kind
func bodyValue(record *core.Record, name string, kind core.Kind) (any, error) {
	raw, ok := record.Body[name]
	if !ok || raw == nil {
		return nil, nil
	}
	text, _ := raw.(string)
	switch kind {
	case core.UUID:
		if id, ok := core.ParseUUID(text); ok {
			return id, nil
		}
	case core.DateKind:
		if t, ok := core.ParseDate(text); ok {
			return t, nil
		}
	}
	return nil, core.BadJSON(name, kind)
}

func dateOf(v any) (time.Time, bool) {
	d, ok := v.(core.Date)
	return d.Time, ok
}

// fresh is a new installment of the body (the API numbers it)
func fresh(due Due) core.ChildRecord {
	row := Installment(due, nil)
	row.ID = nil
	return row
}

type titleHooks struct{ core.NoHooks }

// Validate: a manual title gives its installments, or a paymentTermId (with firstDueDate) to
// split the total; it changes only while open and without settlements
func (titleHooks) Validate(tx *core.Tx, _ *core.Caller, record, existing *core.Record) error {
	if existing != nil {
		if err := core.RequireEditable(existing, "open"); err != nil {
			return err
		}
		if source, _ := existing.Text("sourceType"); source != "manual" {
			return fromDocument(existing)
		}
	} else if numbered, err := core.Number(tx, record, "financial_title"); err != nil {
		return err
	} else if numbered {
		record.Set("status", "open")
		record.Set("sourceType", "manual")
		for _, name := range []string{"sourceId", "cancelledAt", "cancelReason", "recurrence"} {
			record.Set(name, nil)
		}
		plan, err := repeatOf(record)
		if err != nil {
			return err
		}
		if plan != nil {
			if record.ID == nil {
				id := core.NewID()
				record.ID = &id
			}
			record.Set("recurrence", plan.of(1, record.Id()))
		}
	}
	record.Set("paidAmount", zero2)
	for i := range record.Children[0] {
		row := &record.Children[0][i]
		for _, name := range []string{"paidAmount", "interestAmount", "fineAmount", "discountAmount", "feeAmount"} {
			Set(row, name, zero2)
		}
		Set(row, "status", "open")
		Set(row, "paidAt", nil)
	}
	kind := "expense"
	if k, _ := record.Text("kind"); k == "receivable" {
		kind = "income"
	}
	if err := RequireCategory(tx, uuidOf(record, "categoryId"), kind, "categoryId"); err != nil {
		return err
	}
	if err := require(tx, &registers.Partner, uuidOf(record, "partnerId"), "partnerId", "Parceiro não encontrado."); err != nil {
		return err
	}
	if err := require(tx, &CostCenter, uuidOf(record, "costCenterId"), "costCenterId", "Centro de custo não encontrado."); err != nil {
		return err
	}
	if err := require(tx, &registers.Store, uuidOf(record, "storeId"), "storeId", "Loja não encontrada."); err != nil {
		return err
	}
	if existing != nil && hasSettlements(existing) {
		return core.Conflict("title_has_settlements", "O título tem baixas: estorne-as antes de alterar.")
	}
	issue, ok := dateOf(record.Get("issueDate"))
	if !ok {
		issue = core.Today()
	}
	if record.Get("competenceDate") == nil {
		record.Set("competenceDate", core.Date{Time: issue})
	}
	term, err := bodyValue(record, "paymentTermId", core.UUID)
	if err != nil {
		return err
	}
	firstValue, err := bodyValue(record, "firstDueDate", core.DateKind)
	if err != nil {
		return err
	}
	first := issue
	if firstValue != nil {
		first = firstValue.(time.Time)
	}
	total := decimalOf(record, "totalAmount")
	switch {
	case term != nil:
		terms, found, err := TermInstallments(tx, term.(uuid.UUID))
		if err != nil {
			return err
		}
		if !found {
			return core.Invalid("paymentTermId", "Condição de pagamento não encontrada.")
		}
		dues, err := Split(total, terms, first)
		if err != nil {
			return err
		}
		record.Children[0] = nil
		for _, d := range dues {
			record.Children[0] = append(record.Children[0], fresh(d))
		}
	case len(record.Children[0]) == 0:
		record.Children[0] = []core.ChildRecord{fresh(Due{DueDate: first, Amount: total})}
	default:
		sum := decimal.Zero
		for i := range record.Children[0] {
			sum = sum.Add(Money(&record.Children[0][i], "amount"))
		}
		if !sum.Equal(total) {
			return core.Invalid("installments", fmt.Sprintf("A soma das parcelas (%s) deve ser igual ao total.", sum.String()))
		}
		slices.SortStableFunc(record.Children[0], func(a, b core.ChildRecord) int {
			x, _ := dateOf(Value(&a, "dueDate"))
			y, _ := dateOf(Value(&b, "dueDate"))
			return x.Compare(y)
		})
	}
	NumberInstallments(record)
	return nil
}

// repeat is the body's repeat of a new manual title: the title and count-1 copies, each one
// frequency after the other (03, financial_title.recurrence)
type repeat struct {
	Frequency string
	Count     int
}

func (p repeat) of(number int, first uuid.UUID) core.JSON {
	return core.JSON{V: map[string]any{"frequency": p.Frequency, "count": p.Count, "number": number, "firstTitleId": first.String()}}
}

// shift is the date n periods later
func (p repeat) shift(date time.Time, n int) time.Time {
	switch p.Frequency {
	case "weekly":
		return date.AddDate(0, 0, 7*n)
	case "yearly":
		return AddMonths(date, 12*n)
	}
	return AddMonths(date, n)
}

func repeatOf(record *core.Record) (*repeat, error) {
	raw, ok := record.Body["repeat"]
	if !ok || raw == nil {
		return nil, nil
	}
	body, ok := raw.(map[string]any)
	if !ok {
		return nil, core.Invalid("repeat", "Informe a frequência e a quantidade.")
	}
	frequency, _ := body["frequency"].(string)
	if frequency != "weekly" && frequency != "monthly" && frequency != "yearly" {
		return nil, core.Invalid("repeat.frequency", "Use weekly, monthly ou yearly.")
	}
	count, ok := countOf(body["count"])
	if !ok || count < 2 || count > 60 {
		return nil, core.Invalid("repeat.count", "Informe de 2 a 60 títulos.")
	}
	return &repeat{Frequency: frequency, Count: count}, nil
}

func countOf(v any) (int, bool) {
	var d decimal.Decimal
	switch n := v.(type) {
	case float64:
		d = decimal.NewFromFloat(n)
	case int:
		d = decimal.NewFromInt(int64(n))
	case int64:
		d = decimal.NewFromInt(n)
	case decimal.Decimal:
		d = n
	case interface{ String() string }:
		parsed, err := decimal.NewFromString(n.String())
		if err != nil {
			return 0, false
		}
		d = parsed
	default:
		return 0, false
	}
	if !d.IsInteger() {
		return 0, false
	}
	return int(d.IntPart()), true
}

// AfterCreate creates the rest of the series of a repeated title: the same title, each with
// its dates one more period ahead, numbered from the sequence; each one is a manual title
// that changes, cancels and is paid on its own
func (titleHooks) AfterCreate(tx *core.Tx, record *core.Record) error {
	plan, err := repeatOf(record)
	if err != nil || plan == nil {
		return err
	}
	for n := 1; n < plan.Count; n++ {
		next := record.Clone()
		id := core.NewID()
		next.ID = &id
		next.Set("number", nil)
		next.Set("code", nil)
		for _, name := range []string{"issueDate", "competenceDate"} {
			if date, ok := dateOf(next.Get(name)); ok {
				next.Set(name, core.Date{Time: plan.shift(date, n)})
			}
		}
		for i := range next.Children[0] {
			row := &next.Children[0][i]
			row.ID = nil
			if date, ok := dateOf(Value(row, "dueDate")); ok {
				Set(row, "dueDate", core.Date{Time: plan.shift(date, n)})
			}
		}
		next.Set("recurrence", plan.of(n+1, record.Id()))
		if _, err := core.Number(tx, next, "financial_title"); err != nil {
			return err
		}
		if err := core.Insert(tx, next); err != nil {
			return err
		}
	}
	return nil
}

func (titleHooks) BeforeDelete(_ *core.Tx, record *core.Record) error {
	if source, _ := record.Text("sourceType"); source != "manual" {
		return fromDocument(record)
	}
	if err := core.RequireEditable(record, "open"); err != nil {
		return err
	}
	if hasSettlements(record) {
		return core.Conflict("title_has_settlements", "O título tem baixas: estorne-as antes de excluir.")
	}
	return nil
}

// remainingAndOverdue of an installment
func remainingAndOverdue(row *core.ChildRecord) (any, bool) {
	var remaining any
	if amount, ok := Value(row, "amount").(decimal.Decimal); ok {
		remaining = core.Scaled(amount.Sub(Money(row, "paidAmount")), 2)
	}
	status := Text(row, "status")
	due, ok := dateOf(Value(row, "dueDate"))
	return remaining, (status == "open" || status == "partial") && ok && due.Before(core.Today())
}

// Present adds remaining and overdue to each installment
func (titleHooks) Present(_ context.Context, _ *core.App, _ *core.Caller, record *core.Record, view *core.Object) error {
	items, _ := view.Get("installments")
	list, _ := items.([]any)
	for i, each := range list {
		item, ok := each.(*core.Object)
		if !ok || i >= len(record.Children[0]) {
			continue
		}
		remaining, overdue := remainingAndOverdue(&record.Children[0][i])
		item.Set("remaining", remaining)
		item.Set("overdue", overdue)
	}
	return nil
}

// Filter: titles with an installment in the dates (or overdue)
func (titleHooks) Filter(origin core.Origin, q *core.Query) error {
	from, err := origin.DateParam("dueFrom")
	if err != nil {
		return err
	}
	to, err := origin.DateParam("dueTo")
	if err != nil {
		return err
	}
	overdue := origin.Flag("overdue")
	if from == nil && to == nil && !overdue {
		return nil
	}
	q.Push(" and exists (select 1 from financial_installment i where i.tenant_id = financial_title.tenant_id and i.title_id = financial_title.id")
	if from != nil {
		q.Push(" and i.due_date >= ").Bind(*from)
	}
	if to != nil {
		q.Push(" and i.due_date <= ").Bind(*to)
	}
	if overdue {
		q.Push(" and i.due_date < ").Bind(core.Today()).Push(" and i.status in ('open', 'partial')")
	}
	q.Push(")")
	return nil
}

// Transfer is a transfer between accounts: creating one posts the debit and the credit;
// deleting it reverses both. A transfer is not changed: delete it and make another.
var Transfer = core.Spec{
	Entity:     "FinancialTransfer",
	Table:      "financial_transfer",
	Permission: "financial_transfers",
	Fields: []core.Field{
		core.F("fromAccountId", "from_account_id", core.UUID).With(core.NotNull),
		core.F("toAccountId", "to_account_id", core.UUID).With(core.NotNull),
		core.Dec("amount", "amount", 2).With(moneyRules...),
		core.F("transferDate", "transfer_date", core.DateKind).Today(),
		core.F("description", "description", core.Text).With(core.Max(255)),
	},
	Search: []string{"description"},
	Hooks:  transferHooks{},
}

type transferHooks struct{ core.NoHooks }

func (transferHooks) Validate(tx *core.Tx, _ *core.Caller, record, existing *core.Record) error {
	if existing != nil {
		return core.Conflict("immutable", "Uma transferência não é alterada: exclua-a e faça outra.")
	}
	from, to := uuidOf(record, "fromAccountId"), uuidOf(record, "toAccountId")
	if err := RequireAccount(tx, from, "fromAccountId"); err != nil {
		return err
	}
	if err := RequireAccount(tx, to, "toAccountId"); err != nil {
		return err
	}
	if *from == *to {
		return core.Invalid("toAccountId", "O destino deve ser outra conta.")
	}
	if date, ok := dateOf(record.Get("transferDate")); ok && date.After(core.Today()) {
		return core.Invalid("transferDate", "A data não pode ser futura.")
	}
	return nil
}

func (transferHooks) AfterCreate(tx *core.Tx, record *core.Record) error {
	description, _ := record.Text("description")
	if description = strings.TrimSpace(description); description == "" {
		description = "Transferência"
	}
	date, ok := dateOf(record.Get("transferDate"))
	if !ok {
		date = core.Today()
	}
	fromID, toID := *uuidOf(record, "fromAccountId"), *uuidOf(record, "toAccountId")
	if err := LockAccounts(tx, fromID, toID); err != nil {
		return err
	}
	for _, side := range []struct {
		account   uuid.UUID
		direction string
	}{{fromID, Debit}, {toID, Credit}} {
		t := NewTransaction(side.account, side.direction, decimalOf(record, "amount"), "transfer", description)
		t.TransactionDate = date
		t.TransferID = record.ID
		if _, err := Post(tx, t); err != nil {
			return err
		}
	}
	return nil
}

func (transferHooks) BeforeDelete(tx *core.Tx, record *core.Record) error {
	rows, err := tx.Query(tx.Ctx(), `select id from financial_transaction where tenant_id = $2 and transfer_id = $1 and kind = 'transfer'
		and reversed_at is null order by id`, record.Id(), tx.Tenant)
	if err != nil {
		return core.DBErr(err)
	}
	var ids []uuid.UUID
	for rows.Next() {
		var id uuid.UUID
		if err := rows.Scan(&id); err != nil {
			rows.Close()
			return core.DBErr(err)
		}
		ids = append(ids, id)
	}
	rows.Close()
	if err := rows.Err(); err != nil {
		return core.DBErr(err)
	}
	if err := LockAccounts(tx, *uuidOf(record, "fromAccountId"), *uuidOf(record, "toAccountId")); err != nil {
		return err
	}
	for _, id := range ids {
		original, err := LockTransaction(tx, id)
		if err != nil {
			return err
		}
		if original != nil {
			if _, err := Reverse(tx, original, ""); err != nil {
				return err
			}
		}
	}
	return nil
}

type handlers struct{ app *core.App }

// categoryTree is every category, as a tree ordered by code and name
func (h handlers) categoryTree(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, err := h.app.Start(c, Category.Action("read"))
	if err != nil {
		return err
	}
	var records []*core.Record
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		records, err = core.Records(ctx, q, &Category, func(q *core.Query) {
			q.Push(" order by code is null, code, name, id")
		})
		return err
	}); err != nil {
		return err
	}
	var nodes []registers.TreeNode
	for _, r := range records {
		view, err := core.Present(ctx, h.app, caller, r)
		if err != nil {
			return err
		}
		nodes = append(nodes, registers.TreeNode{ID: r.Id(), Parent: uuidOf(r, "parentId"), Data: view})
	}
	return core.OK(c, registers.Tree(nodes))
}

// cancelTitle cancels a manual title, only without settlements (reverse them first)
func (h handlers) cancelTitle(c fiber.Ctx) error {
	if _, err := h.app.Authenticate(c); err != nil {
		return err
	}
	reason, err := core.ReadReason(c, "cancel", 1000)
	if err != nil {
		return err
	}
	a, err := core.BeginAction(h.app, c, &Title, "financial_titles.cancel")
	if err != nil {
		return err
	}
	defer a.Tx.Close()
	if status := a.Status(); status == "cancelled" {
		return core.InvalidStatus(status, "cancelar")
	}
	if source, _ := a.Record.Text("sourceType"); source != "manual" {
		return fromDocument(a.Record)
	}
	if err := Cancel(a.Record, &reason, a.Tx.Now); err != nil {
		return err
	}
	return a.Finish(h.app, c)
}

// The installments as an agenda of receivables and payables
const installmentsFrom = ` from financial_installment i join financial_title t on t.tenant_id = i.tenant_id and t.id = i.title_id
	left join partner p on p.tenant_id = t.tenant_id and p.id = t.partner_id where i.tenant_id = `

const installmentColumns = `select i.id, t.id, t.code, t.kind, t.description, t.partner_id, p.name, t.category_id,
	i.installment_number, i.installments_count, i.due_date, i.amount, i.paid_amount, i.status, i.paid_at,
	i.payment_method_id, t.source_type, t.source_id`

func installmentViews(ctx context.Context, q core.Querier, query *core.Query) ([]any, error) {
	rows, err := q.Query(ctx, query.SQL(), query.Args...)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	list := []any{}
	for rows.Next() {
		var id, title, category uuid.UUID
		var code, kind, description, status, source string
		var partner, method, sourceID *uuid.UUID
		var partnerName *string
		var number, count int16
		var due time.Time
		var paidAt *time.Time
		var amount, paid decimal.Decimal
		if err := rows.Scan(&id, &title, &code, &kind, &description, &partner, &partnerName, &category, &number, &count,
			&due, &amount, &paid, &status, &paidAt, &method, &source, &sourceID); err != nil {
			return nil, core.DBErr(err)
		}
		var paidAtText any
		if paidAt != nil {
			paidAtText = core.FormatDate(*paidAt)
		}
		open := status == "open" || status == "partial"
		list = append(list, core.Obj("id", id, "titleId", title, "titleCode", code, "kind", kind,
			"description", description, "partnerId", partner, "partnerName", partnerName, "categoryId", category,
			"installmentNumber", number, "installmentsCount", count, "dueDate", core.FormatDate(due),
			"amount", core.Scaled(amount, 2), "paidAmount", core.Scaled(paid, 2),
			"remaining", core.Scaled(amount.Sub(paid), 2), "status", status,
			"overdue", open && due.Before(core.Today()), "paidAt", paidAtText, "paymentMethodId", method,
			"sourceType", source, "sourceId", sourceID))
	}
	return list, core.DBErr(rows.Err())
}

func (h handlers) installmentView(ctx context.Context, tenant string, id uuid.UUID) (any, error) {
	var list []any
	err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		var err error
		list, err = installmentViews(ctx, q, core.NewQuery(installmentColumns+installmentsFrom).Bind(tenant).Push(" and i.id = ").Bind(id))
		return err
	})
	if err != nil {
		return nil, err
	}
	if len(list) == 0 {
		return nil, core.NotFound()
	}
	return list[0], nil
}

func textParam(o core.Origin, name string) string {
	v, _ := o.Param(name)
	return v
}

// listInstallments is the installments by due date
func (h handlers) listInstallments(c fiber.Ctx) error {
	ctx := c.Context()
	_, tenant, err := h.app.Start(c, "financial_titles.read")
	if err != nil {
		return err
	}
	o := core.OriginOf(c)
	page, size, err := core.Paging(o)
	if err != nil {
		return err
	}
	partner, err := o.UUIDParam("partnerId")
	if err != nil {
		return err
	}
	category, err := o.UUIDParam("categoryId")
	if err != nil {
		return err
	}
	from, err := o.DateParam("dueFrom")
	if err != nil {
		return err
	}
	to, err := o.DateParam("dueTo")
	if err != nil {
		return err
	}
	overdue := o.Flag("overdue")
	filter := func(q *core.Query) {
		for _, f := range []struct{ column, name string }{{"t.kind", "kind"}, {"i.status", "status"}, {"t.source_type", "sourceType"}} {
			if v := textParam(o, f.name); v != "" {
				q.Push(" and " + f.column + " = ").Bind(v)
			}
		}
		if partner != nil {
			q.Push(" and t.partner_id = ").Bind(*partner)
		}
		if category != nil {
			q.Push(" and t.category_id = ").Bind(*category)
		}
		if from != nil {
			q.Push(" and i.due_date >= ").Bind(*from)
		}
		if to != nil {
			q.Push(" and i.due_date <= ").Bind(*to)
		}
		if text := strings.TrimSpace(textParam(o, "q")); text != "" {
			q.Push(" and ")
			core.PushSearch(q, core.SearchPattern(text), "t.code", "t.description", "p.name")
		}
		if overdue {
			q.Push(" and i.due_date < ").Bind(core.Today()).Push(" and i.status in ('open', 'partial')")
		}
	}
	count := core.NewQuery("select count(*)" + installmentsFrom).Bind(tenant)
	filter(count)
	sel := core.NewQuery(installmentColumns + installmentsFrom).Bind(tenant)
	filter(sel)
	sel.Push(" order by i.due_date, t.number, i.installment_number limit ").Bind(size).Push(" offset ").Bind(page * size)
	var total int64
	var items []any
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		if err := q.QueryRow(ctx, count.SQL(), count.Args...).Scan(&total); err != nil {
			return core.DBErr(err)
		}
		var err error
		items, err = installmentViews(ctx, q, sel)
		return err
	}); err != nil {
		return err
	}
	return core.Page(c, o, items, page, size, total)
}

func (h handlers) oneInstallment(c fiber.Ctx) error {
	_, tenant, id, err := h.app.StartWithID(c, "financial_titles.read", "id")
	if err != nil {
		return err
	}
	view, err := h.installmentView(c.Context(), tenant, id)
	if err != nil {
		return err
	}
	return core.OK(c, view)
}

type settleRequest struct {
	AccountID       *uuid.UUID       `json:"accountId"`
	PaymentMethodID *uuid.UUID       `json:"paymentMethodId"`
	PaidAt          *core.Day        `json:"paidAt"`
	Amount          *decimal.Decimal `json:"amount"`
	Interest        *decimal.Decimal `json:"interest"`
	Fine            *decimal.Decimal `json:"fine"`
	Discount        *decimal.Decimal `json:"discount"`
}

func checkAmounts(errs *core.Errors, prefix string, amount, interest, fine, discount *decimal.Decimal) {
	core.Check(errs, prefix+"amount", orNil(amount), []core.Rule{core.DecimalMin("0", false), core.DigitsRule(13, 2)})
	for _, other := range []struct {
		name  string
		value *decimal.Decimal
	}{{"interest", interest}, {"fine", fine}, {"discount", discount}} {
		core.Check(errs, prefix+other.name, orNil(other.value), []core.Rule{core.DecimalMin("0", true), core.DigitsRule(13, 2)})
	}
}

func dayPtr(d *core.Day) *time.Time {
	if d == nil {
		return nil
	}
	return &d.Time
}

// settleInstallment settles the installment in the transaction; field prefixes the errors of
// a batch item
func settleInstallment(tx *core.Tx, id uuid.UUID, s Settlement, field string) error {
	existing, title, at, err := FindTitleOf(tx, id)
	if err != nil {
		return err
	}
	if existing == nil {
		if field == "" {
			return core.NotFound()
		}
		return core.Invalid(field+"installmentId", "Parcela não encontrada.")
	}
	if err := require(tx, &registers.PaymentMethod, s.PaymentMethod, field+"paymentMethodId", "Forma de pagamento não encontrada."); err != nil {
		return err
	}
	if _, err := Settle(tx, title, at, s, field); err != nil {
		return err
	}
	return core.Write(tx, existing, title)
}

func (h handlers) settleOne(c fiber.Ctx) error {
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
	var r settleRequest
	if err := body.Parse("settle", &r); err != nil {
		return err
	}
	var errs core.Errors
	if r.AccountID == nil {
		errs.Add("accountId", "não deve ser nulo")
	}
	checkAmounts(&errs, "", r.Amount, r.Interest, r.Fine, r.Discount)
	if err := errs.Check(); err != nil {
		return err
	}
	tenant, err := caller.Allow("financial_titles.settle")
	if err != nil {
		return err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	s := Settlement{Account: r.AccountID, PaymentMethod: r.PaymentMethodID, PaidAt: dayPtr(r.PaidAt), Amount: r.Amount,
		Interest: r.Interest, Fine: r.Fine, Discount: r.Discount}
	if err := settleInstallment(tx, id, s, ""); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	view, err := h.installmentView(ctx, tenant, id)
	if err != nil {
		return err
	}
	return core.OK(c, view)
}

type batchItem struct {
	InstallmentID *uuid.UUID       `json:"installmentId"`
	Amount        *decimal.Decimal `json:"amount"`
	Interest      *decimal.Decimal `json:"interest"`
	Fine          *decimal.Decimal `json:"fine"`
	Discount      *decimal.Decimal `json:"discount"`
}

// Every item in the same account, method and date; all or none
type settleBatch struct {
	AccountID       *uuid.UUID    `json:"accountId"`
	PaymentMethodID *uuid.UUID    `json:"paymentMethodId"`
	PaidAt          *core.Day     `json:"paidAt"`
	Items           *[]*batchItem `json:"items"`
}

func (h handlers) settleBatch(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var b settleBatch
	if err := body.Parse("batch", &b); err != nil {
		return err
	}
	var errs core.Errors
	if b.AccountID == nil {
		errs.Add("accountId", "não deve ser nulo")
	}
	switch {
	case b.Items == nil || len(*b.Items) == 0:
		errs.Add("items", "não deve estar vazio")
	case len(*b.Items) > 200:
		errs.Add("items", "tamanho deve ser entre 0 e 200")
	}
	if b.Items != nil {
		for i, item := range *b.Items {
			path := fmt.Sprintf("items[%d]", i)
			if item == nil {
				errs.Add(path, "não deve ser nulo")
				continue
			}
			if item.InstallmentID == nil {
				errs.Add(path+".installmentId", "não deve ser nulo")
			}
			checkAmounts(&errs, path+".", item.Amount, item.Interest, item.Fine, item.Discount)
		}
	}
	if err := errs.Check(); err != nil {
		return err
	}
	tenant, err := caller.Allow("financial_titles.settle")
	if err != nil {
		return err
	}
	items := *b.Items
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	// Pre-lock all affected financial_title rows in deterministic id order before any
	// financial_account is locked inside settleInstallment (prevents title <-> account AB-BA deadlocks).
	instIDs := make([]uuid.UUID, len(items))
	for i, item := range items {
		instIDs[i] = *item.InstallmentID
	}
	lockRows, err := tx.Query(tx.Ctx(), `select id from financial_title where tenant_id = $1 and id in (
		select distinct title_id from financial_installment where tenant_id = $1 and id = any($2)
	) order by id for update`, tx.Tenant, instIDs)
	if err != nil {
		return core.DBErr(err)
	}
	for lockRows.Next() {
	}
	lockRows.Close()
	if err := lockRows.Err(); err != nil {
		return core.DBErr(err)
	}
	// Locks in id order, as the stock does
	order := make([]int, len(items))
	for i := range order {
		order[i] = i
	}
	slices.SortStableFunc(order, func(x, y int) int {
		return slices.Compare(items[x].InstallmentID[:], items[y].InstallmentID[:])
	})
	for _, i := range order {
		item := items[i]
		s := Settlement{Account: b.AccountID, PaymentMethod: b.PaymentMethodID, PaidAt: dayPtr(b.PaidAt),
			Amount: item.Amount, Interest: item.Interest, Fine: item.Fine, Discount: item.Discount}
		if err := settleInstallment(tx, *item.InstallmentID, s, fmt.Sprintf("items[%d].", i)); err != nil {
			return err
		}
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	var list []any
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		var err error
		list, err = installmentViews(ctx, q, core.NewQuery(installmentColumns+installmentsFrom).Bind(tenant).Push(" and i.id = any(").Bind(instIDs).Push(")"))
		return err
	}); err != nil {
		return err
	}
	byID := make(map[uuid.UUID]any, len(list))
	for _, each := range list {
		if o, ok := each.(*core.Object); ok {
			if raw, ok := o.Get("id"); ok {
				if uid, ok := raw.(uuid.UUID); ok {
					byID[uid] = each
				}
			}
		}
	}
	views := make([]any, 0, len(items))
	for _, item := range items {
		view, ok := byID[*item.InstallmentID]
		if !ok {
			return core.NotFound()
		}
		views = append(views, view)
	}
	return core.OK(c, views)
}

func (h handlers) transaction(ctx context.Context, tenant string, id uuid.UUID) (*Transaction, error) {
	var found []Transaction
	err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		rows, err := q.Query(ctx, "select "+TransactionColumns+" from financial_transaction where tenant_id = $1 and id = $2", tenant, id)
		if err != nil {
			return core.DBErr(err)
		}
		found, err = ScanTransactions(rows)
		return err
	})
	if err != nil {
		return nil, err
	}
	if len(found) == 0 {
		return nil, core.NotFound()
	}
	return &found[0], nil
}

// listTransactions is the entries, newest first
func (h handlers) listTransactions(c fiber.Ctx) error {
	ctx := c.Context()
	_, tenant, err := h.app.Start(c, "financial_transactions.read")
	if err != nil {
		return err
	}
	o := core.OriginOf(c)
	page, size, err := core.Paging(o)
	if err != nil {
		return err
	}
	var params [3]*uuid.UUID
	for i, name := range []string{"accountId", "categoryId", "cashSessionId"} {
		if params[i], err = o.UUIDParam(name); err != nil {
			return err
		}
	}
	from, err := o.DateParam("dateFrom")
	if err != nil {
		return err
	}
	to, err := o.DateParam("dateTo")
	if err != nil {
		return err
	}
	filter := func(q *core.Query) {
		q.Push(" from financial_transaction where tenant_id = ").Bind(tenant)
		for i, column := range []string{"account_id", "category_id", "cash_session_id"} {
			if params[i] != nil {
				q.Push(" and " + column + " = ").Bind(*params[i])
			}
		}
		for _, name := range []string{"direction", "kind"} {
			if v := textParam(o, name); v != "" {
				q.Push(" and " + name + " = ").Bind(v)
			}
		}
		if from != nil {
			q.Push(" and transaction_date >= ").Bind(*from)
		}
		if to != nil {
			q.Push(" and transaction_date <= ").Bind(*to)
		}
	}
	count := core.NewQuery("select count(*)")
	filter(count)
	sel := core.NewQuery("select " + TransactionColumns)
	filter(sel)
	sel.Push(" order by transaction_date desc, id desc limit ").Bind(size).Push(" offset ").Bind(page * size)
	var total int64
	var list []Transaction
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		if err := q.QueryRow(ctx, count.SQL(), count.Args...).Scan(&total); err != nil {
			return core.DBErr(err)
		}
		rows, err := q.Query(ctx, sel.SQL(), sel.Args...)
		if err != nil {
			return core.DBErr(err)
		}
		list, err = ScanTransactions(rows)
		return err
	}); err != nil {
		return err
	}
	items := make([]any, len(list))
	for i := range list {
		items[i] = list[i].JSON()
	}
	return core.Page(c, o, items, page, size, total)
}

func (h handlers) oneTransaction(c fiber.Ctx) error {
	_, tenant, id, err := h.app.StartWithID(c, "financial_transactions.read", "id")
	if err != nil {
		return err
	}
	t, err := h.transaction(c.Context(), tenant, id)
	if err != nil {
		return err
	}
	return core.OK(c, t.JSON())
}

type entry struct {
	AccountID       *uuid.UUID       `json:"accountId"`
	Direction       *string          `json:"direction"`
	Amount          *decimal.Decimal `json:"amount"`
	TransactionDate *core.Day        `json:"transactionDate"`
	Description     *string          `json:"description"`
	CategoryID      *uuid.UUID       `json:"categoryId"`
	CostCenterID    *uuid.UUID       `json:"costCenterId"`
	PartnerID       *uuid.UUID       `json:"partnerId"`
}

// createTransaction is an income or expense paid on the spot
func (h handlers) createTransaction(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var e entry
	if err := body.Parse("entry", &e); err != nil {
		return err
	}
	var errs core.Errors
	if e.AccountID == nil {
		errs.Add("accountId", "não deve ser nulo")
	}
	core.Check(&errs, "direction", orNil(e.Direction), []core.Rule{core.NotNull, core.Pattern("credit|debit")})
	core.Check(&errs, "amount", orNil(e.Amount), moneyRules)
	core.Check(&errs, "description", orNil(e.Description), []core.Rule{core.NotBlank, core.Max(255)})
	if e.CategoryID == nil {
		errs.Add("categoryId", "não deve ser nulo")
	}
	if err := errs.Check(); err != nil {
		return err
	}
	tenant, err := caller.Allow("financial_transactions.create")
	if err != nil {
		return err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	if err := RequireAccount(tx, e.AccountID, "accountId"); err != nil {
		return err
	}
	credit := *e.Direction == Credit
	kind, direction := "expense", Debit
	if credit {
		kind, direction = "income", Credit
	}
	if err := RequireCategory(tx, e.CategoryID, kind, "categoryId"); err != nil {
		return err
	}
	if err := require(tx, &CostCenter, e.CostCenterID, "costCenterId", "Centro de custo não encontrado."); err != nil {
		return err
	}
	if err := require(tx, &registers.Partner, e.PartnerID, "partnerId", "Parceiro não encontrado."); err != nil {
		return err
	}
	if e.TransactionDate != nil && e.TransactionDate.After(core.Today()) {
		return core.Invalid("transactionDate", "A data não pode ser futura.")
	}
	t := NewTransaction(*e.AccountID, direction, *e.Amount, "manual", strings.TrimSpace(*e.Description))
	if e.TransactionDate != nil {
		t.TransactionDate = e.TransactionDate.Time
	}
	t.CategoryID, t.CostCenterID, t.PartnerID = e.CategoryID, e.CostCenterID, e.PartnerID
	posted, err := Post(tx, t)
	if err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	found, err := h.transaction(ctx, tenant, posted.ID)
	if err != nil {
		return err
	}
	return core.Created(c, found.JSON(), strings.TrimRight(core.OriginOf(c).URL(), "/")+"/"+posted.ID.String())
}

type reverseRequest struct {
	Description *string `json:"description"`
}

var cashKinds = []string{"transfer", "cash_opening", "cash_withdrawal", "cash_supply", "cash_closing_adjustment"}

// reverseTransaction: transfers are reversed by deleting them, and the cash session by its
// own actions
func (h handlers) reverseTransaction(c fiber.Ctx) error {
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
	var r reverseRequest
	if err := body.ParseOptional(&r); err != nil {
		return err
	}
	var errs core.Errors
	core.Check(&errs, "description", orNil(r.Description), []core.Rule{core.Max(255)})
	if err := errs.Check(); err != nil {
		return err
	}
	tenant, err := caller.Allow("financial_transactions.reverse")
	if err != nil {
		return err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	original, err := LockTransaction(tx, id)
	if err != nil {
		return err
	}
	if original == nil {
		return core.NotFound()
	}
	if slices.Contains(cashKinds, original.Kind) {
		message := "Lançamentos do caixa não são estornados aqui."
		if original.Kind == "transfer" {
			message = "Exclua a transferência para estorná-la."
		}
		return core.Conflict("not_reversible", message)
	}
	description := ""
	if r.Description != nil {
		description = strings.TrimSpace(*r.Description)
	}
	reversal, err := Reverse(tx, original, description)
	if err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	found, err := h.transaction(ctx, tenant, reversal.ID)
	if err != nil {
		return err
	}
	return core.OK(c, found.JSON())
}

// statement is the statement of the days (the last 30 by default): the balance before them,
// the entries by date and the balance at the end
func (h handlers) statement(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	o := core.OriginOf(c)
	dateFrom, err := o.DateParam("dateFrom")
	if err != nil {
		return err
	}
	dateTo, err := o.DateParam("dateTo")
	if err != nil {
		return err
	}
	tenant, err := caller.Allow("financial_transactions.read")
	if err != nil {
		return err
	}
	to := core.Today()
	if dateTo != nil {
		to = *dateTo
	}
	from := to.AddDate(0, 0, -29)
	if dateFrom != nil {
		from = *dateFrom
	}
	var account *core.Record
	var before decimal.NullDecimal
	var list []Transaction
	err = h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		var err error
		if account, err = core.Find(ctx, q, &Account, id, false); err != nil {
			return err
		}
		if account == nil {
			return core.NotFound()
		}
		if from.After(to) {
			return core.Invalid("dateFrom", "A data inicial deve ser até a final.")
		}
		if err := q.QueryRow(ctx, `select sum(case when direction = 'credit' then amount else -amount end)
			from financial_transaction where tenant_id = $3 and account_id = $1 and transaction_date < $2`, id, from, tenant).Scan(&before); err != nil {
			return core.DBErr(err)
		}
		rows, err := q.Query(ctx, "select "+TransactionColumns+` from financial_transaction where tenant_id = $4 and account_id = $1
			and transaction_date >= $2 and transaction_date <= $3 order by transaction_date, id`, id, from, to, tenant)
		if err != nil {
			return core.DBErr(err)
		}
		list, err = ScanTransactions(rows)
		return err
	})
	if err != nil {
		return err
	}
	credits, debits := decimal.Zero, decimal.Zero
	items := []any{}
	for i := range list {
		if list[i].Direction == Credit {
			credits = credits.Add(list[i].Amount)
		} else {
			debits = debits.Add(list[i].Amount)
		}
		items = append(items, list[i].JSON())
	}
	opening := scale(decimalOf(account, "openingBalance").Add(before.Decimal), 2)
	name, _ := account.Text("name")
	return core.OK(c, core.Obj("accountId", id, "name", name, "dateFrom", core.FormatDate(from),
		"dateTo", core.FormatDate(to), "openingBalance", core.Scaled(opening, 2), "credits", core.Scaled(credits, 2),
		"debits", core.Scaled(debits, 2), "closingBalance", core.Scaled(opening.Add(credits).Sub(debits), 2),
		"transactions", items))
}

func Routes(app *core.App, e *core.Router) {
	h := handlers{app: app}
	core.Routes(app, e.Group("/v1/cost-centers"), &CostCenter)
	accounts := e.Group("/v1/financial-accounts")
	accounts.GET("/:id/statement", h.statement)
	core.Routes(app, accounts, &Account)
	categories := e.Group("/v1/financial-categories")
	categories.GET("/tree", h.categoryTree)
	core.Routes(app, categories, &Category)
	titles := e.Group("/v1/financial-titles")
	titles.POST("/:id/cancel", h.cancelTitle)
	core.Routes(app, titles, &Title)
	installments := e.Group("/v1/financial-installments")
	installments.GET("", h.listInstallments)
	installments.POST("/settle-batch", h.settleBatch)
	installments.GET("/:id", h.oneInstallment)
	installments.POST("/:id/settle", h.settleOne)
	transactions := e.Group("/v1/financial-transactions")
	transactions.GET("", h.listTransactions)
	transactions.POST("", h.createTransaction)
	transactions.GET("/:id", h.oneTransaction)
	transactions.POST("/:id/reverse", h.reverseTransaction)
	core.Routes(app, e.Group("/v1/financial-transfers"), &Transfer)
}
