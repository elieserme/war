// Package finance is the finance of the company (04 §10): accounts and their statement, the
// chart of accounts, cost centers, titles receivable and payable with their installments and
// settlements, entries paid on the spot, reversals and transfers between accounts. Every
// move of money goes through the service.
package finance

import (
	"context"
	"fmt"
	"net/http"
	"slices"
	"strings"
	"time"

	"github.com/danielgtaylor/huma/v2"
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
		if err := tx.Row("select exists (select 1 from financial_transaction where account_id = $1)", existing.Id()).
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
		err := tx.Row("select parent_id from financial_category where id = $1", *each).Scan(&next)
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
	Body: []core.BodyField{
		{Name: "paymentTermId", Kind: core.UUID, Doc: "Divide o total pela condição"},
		{Name: "firstDueDate", Kind: core.DateKind, Doc: "Primeiro vencimento da condição"},
	},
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
		core.F("status", "status", core.Text).In(core.ReadOnly).Or("open"),
		core.F("documentNumber", "document_number", core.Text).With(core.Max(60)),
		// manual, sales_order, purchase_receipt or service_order
		core.F("sourceType", "source_type", core.Text).In(core.ReadOnly).Or("manual"),
		core.F("sourceId", "source_id", core.UUID).In(core.ReadOnly),
		core.F("notes", "notes", core.Text).With(core.Max(5000)),
		core.F("cancelledAt", "cancelled_at", core.InstantKind).In(core.ReadOnly),
		core.F("cancelReason", "cancel_reason", core.Text).In(core.ReadOnly),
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
			core.F("status", "status", core.Text).In(core.ReadOnly).Or("open"),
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
		for _, name := range []string{"sourceId", "cancelledAt", "cancelReason"} {
			record.Set(name, nil)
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
func (titleHooks) Present(_ *core.App, _ *core.Caller, record *core.Record, view *core.Object) error {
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
	q.Push(" and exists (select 1 from financial_installment i where i.title_id = financial_title.id")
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
	for _, side := range []struct{ account, direction string }{{"fromAccountId", Debit}, {"toAccountId", Credit}} {
		t := NewTransaction(*uuidOf(record, side.account), side.direction, decimalOf(record, "amount"), "transfer", description)
		t.TransactionDate = date
		t.TransferID = record.ID
		if _, err := Post(tx, t); err != nil {
			return err
		}
	}
	return nil
}

func (transferHooks) BeforeDelete(tx *core.Tx, record *core.Record) error {
	rows, err := tx.Query(tx.Ctx(), `select id from financial_transaction where transfer_id = $1 and kind = 'transfer'
		and reversed_at is null order by id`, record.Id())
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
func (h handlers) categoryTree(ctx context.Context, _ *struct{}) (*core.Raw, error) {
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	var records []*core.Record
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		records, err = core.Records(ctx, q, &Category, func(q *core.Query) {
			q.Push(" order by code is null, code, name, id")
		})
		return err
	}); err != nil {
		return nil, err
	}
	var nodes []registers.TreeNode
	for _, r := range records {
		view, err := core.Present(h.app, caller, r)
		if err != nil {
			return nil, err
		}
		nodes = append(nodes, registers.TreeNode{ID: r.Id(), Parent: uuidOf(r, "parentId"), Data: view})
	}
	return core.Reply(registers.Tree(nodes)), nil
}

type cancelInput struct {
	core.ID
	Body struct {
		Reason string `json:"reason" maxLength:"1000" doc:"O motivo do cancelamento"`
	}
}

// Reason is the reason of a cancellation, not blank
func Reason(text string) (string, error) {
	var errs core.Errors
	core.Check(&errs, "reason", text, []core.Rule{core.NotBlank})
	return strings.TrimSpace(text), errs.Check()
}

// cancelTitle cancels a manual title, only without settlements (reverse them first)
func (h handlers) cancelTitle(ctx context.Context, in *cancelInput) (*core.Raw, error) {
	reason, err := Reason(in.Body.Reason)
	if err != nil {
		return nil, err
	}
	a, err := core.Act(ctx, h.app, &Title, in.ID.ID)
	if err != nil {
		return nil, err
	}
	defer a.Tx.Close()
	if status := a.Status(); status == "cancelled" {
		return nil, core.InvalidStatus(status, "cancelar")
	}
	if source, _ := a.Record.Text("sourceType"); source != "manual" {
		return nil, fromDocument(a.Record)
	}
	if err := Cancel(a.Record, &reason, a.Tx.Now); err != nil {
		return nil, err
	}
	return a.Done(ctx, h.app)
}

// InstallmentView is an installment in the agenda of receivables and payables
type InstallmentView struct {
	ID                uuid.UUID  `json:"id"`
	TitleID           uuid.UUID  `json:"titleId"`
	TitleCode         string     `json:"titleCode"`
	Kind              string     `json:"kind" enum:"receivable,payable"`
	Description       string     `json:"description"`
	PartnerID         *uuid.UUID `json:"partnerId" nullable:"true"`
	PartnerName       *string    `json:"partnerName" nullable:"true"`
	CategoryID        uuid.UUID  `json:"categoryId"`
	InstallmentNumber int16      `json:"installmentNumber"`
	InstallmentsCount int16      `json:"installmentsCount"`
	DueDate           string     `json:"dueDate" format:"date"`
	Amount            string     `json:"amount" doc:"Com 2 casas"`
	PaidAmount        string     `json:"paidAmount" doc:"O principal baixado, com 2 casas"`
	Remaining         string     `json:"remaining" doc:"O que falta do principal, com 2 casas"`
	Status            string     `json:"status" enum:"open,partial,paid,cancelled"`
	Overdue           bool       `json:"overdue" doc:"Vencida e em aberto"`
	PaidAt            *string    `json:"paidAt" format:"date" nullable:"true"`
	PaymentMethodID   *uuid.UUID `json:"paymentMethodId" nullable:"true"`
	SourceType        string     `json:"sourceType" enum:"manual,sales_order,purchase_receipt,service_order"`
	SourceID          *uuid.UUID `json:"sourceId" nullable:"true"`
}

// The installments as an agenda of receivables and payables
const installmentsFrom = ` from financial_installment i join financial_title t on t.id = i.title_id
	left join partner p on p.id = t.partner_id where true`

const installmentColumns = `select i.id, t.id, t.code, t.kind, t.description, t.partner_id, p.name, t.category_id,
	i.installment_number, i.installments_count, i.due_date, i.amount, i.paid_amount, i.status, i.paid_at,
	i.payment_method_id, t.source_type, t.source_id`

func installmentViews(ctx context.Context, q core.Querier, query *core.Query) ([]InstallmentView, error) {
	rows, err := q.Query(ctx, query.SQL(), query.Args...)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	list := []InstallmentView{}
	for rows.Next() {
		var i InstallmentView
		var due time.Time
		var paidAt *time.Time
		var amount, paid decimal.Decimal
		if err := rows.Scan(&i.ID, &i.TitleID, &i.TitleCode, &i.Kind, &i.Description, &i.PartnerID, &i.PartnerName,
			&i.CategoryID, &i.InstallmentNumber, &i.InstallmentsCount, &due, &amount, &paid, &i.Status, &paidAt,
			&i.PaymentMethodID, &i.SourceType, &i.SourceID); err != nil {
			return nil, core.DBErr(err)
		}
		if paidAt != nil {
			at := core.FormatDate(*paidAt)
			i.PaidAt = &at
		}
		open := i.Status == "open" || i.Status == "partial"
		i.DueDate, i.Overdue = core.FormatDate(due), open && due.Before(core.Today())
		i.Amount, i.PaidAmount = core.Scaled(amount, 2), core.Scaled(paid, 2)
		i.Remaining = core.Scaled(amount.Sub(paid), 2)
		list = append(list, i)
	}
	return list, core.DBErr(rows.Err())
}

func (h handlers) installmentView(ctx context.Context, tenant string, id uuid.UUID) (InstallmentView, error) {
	var list []InstallmentView
	err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		var err error
		list, err = installmentViews(ctx, q, core.NewQuery(installmentColumns+installmentsFrom+" and i.id = ").Bind(id))
		return err
	})
	if err != nil {
		return InstallmentView{}, err
	}
	if len(list) == 0 {
		return InstallmentView{}, core.NotFound()
	}
	return list[0], nil
}

type installmentsInput struct {
	core.PageParams
	Kind       string `query:"kind" enum:"receivable,payable"`
	Status     string `query:"status" enum:"open,partial,paid,cancelled"`
	SourceType string `query:"sourceType" enum:"manual,sales_order,purchase_receipt,service_order"`
	PartnerID  string `query:"partnerId" format:"uuid"`
	CategoryID string `query:"categoryId" format:"uuid"`
	DueFrom    string `query:"dueFrom" format:"date" doc:"Vencimento a partir do dia"`
	DueTo      string `query:"dueTo" format:"date" doc:"Vencimento até o dia"`
	Q          string `query:"q" doc:"Busca no código e na descrição do título e no nome do parceiro"`
	Overdue    bool   `query:"overdue" doc:"Só as vencidas em aberto"`
}

// listInstallments is the installments by due date
func (h handlers) listInstallments(ctx context.Context, in *installmentsInput) (*core.PageOf[InstallmentView], error) {
	tenant, err := core.CallerOf(ctx).Company()
	if err != nil {
		return nil, err
	}
	partner, category := core.QueryUUID(in.PartnerID), core.QueryUUID(in.CategoryID)
	from, to := core.QueryDate(in.DueFrom), core.QueryDate(in.DueTo)
	filter := func(q *core.Query) {
		for _, f := range []struct{ column, value string }{{"t.kind", in.Kind}, {"i.status", in.Status}, {"t.source_type", in.SourceType}} {
			if f.value != "" {
				q.Push(" and " + f.column + " = ").Bind(f.value)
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
		if text := strings.TrimSpace(in.Q); text != "" {
			q.Push(" and ")
			core.PushSearch(q, core.SearchPattern(text), "t.code", "t.description", "p.name")
		}
		if in.Overdue {
			q.Push(" and i.due_date < ").Bind(core.Today()).Push(" and i.status in ('open', 'partial')")
		}
	}
	count := core.NewQuery("select count(*)" + installmentsFrom)
	filter(count)
	sel := core.NewQuery(installmentColumns + installmentsFrom)
	filter(sel)
	sel.Push(" order by i.due_date, t.number, i.installment_number")
	in.Window(sel)
	var total int64
	var items []InstallmentView
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		if err := q.QueryRow(ctx, count.SQL(), count.Args...).Scan(&total); err != nil {
			return core.DBErr(err)
		}
		var err error
		items, err = installmentViews(ctx, q, sel)
		return err
	}); err != nil {
		return nil, err
	}
	return core.NewPage(ctx, in.PageParams, items, total), nil
}

func (h handlers) oneInstallment(ctx context.Context, in *core.ID) (*core.Out[InstallmentView], error) {
	tenant, err := core.CallerOf(ctx).Company()
	if err != nil {
		return nil, err
	}
	view, err := h.installmentView(ctx, tenant, in.ID)
	if err != nil {
		return nil, err
	}
	return core.Typed(view), nil
}

// Amounts are what a settlement pays of an installment
type Amounts struct {
	Amount   *decimal.Decimal `json:"amount,omitempty" doc:"O principal baixado; o que falta quando não dado" nullable:"true"`
	Interest *decimal.Decimal `json:"interest,omitempty" doc:"Juros" nullable:"true"`
	Fine     *decimal.Decimal `json:"fine,omitempty" doc:"Multa" nullable:"true"`
	Discount *decimal.Decimal `json:"discount,omitempty" doc:"Desconto, que quita o principal sem entrar na conta" nullable:"true"`
}

func (a Amounts) check(errs *core.Errors, prefix string) {
	core.Check(errs, prefix+"amount", orNil(a.Amount), []core.Rule{core.DecimalMin("0", false), core.DigitsRule(13, 2)})
	for _, other := range []struct {
		name  string
		value *decimal.Decimal
	}{{"interest", a.Interest}, {"fine", a.Fine}, {"discount", a.Discount}} {
		core.Check(errs, prefix+other.name, orNil(other.value), []core.Rule{core.DecimalMin("0", true), core.DigitsRule(13, 2)})
	}
}

// Payment is where and when a settlement is paid
type Payment struct {
	AccountID       uuid.UUID  `json:"accountId" doc:"A conta financeira que recebe ou paga"`
	PaymentMethodID *uuid.UUID `json:"paymentMethodId,omitempty" nullable:"true"`
	PaidAt          *core.Day  `json:"paidAt,omitempty" nullable:"true" doc:"O dia do pagamento; hoje quando não dado"`
}

func (p Payment) settlement(a Amounts) Settlement {
	var at *time.Time
	if p.PaidAt != nil {
		at = &p.PaidAt.Time
	}
	return Settlement{Account: &p.AccountID, PaymentMethod: p.PaymentMethodID, PaidAt: at, Amount: a.Amount,
		Interest: a.Interest, Fine: a.Fine, Discount: a.Discount}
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

type settleInput struct {
	core.ID
	Body struct {
		Payment
		Amounts
	}
}

func (h handlers) settleOne(ctx context.Context, in *settleInput) (*core.Out[InstallmentView], error) {
	var errs core.Errors
	in.Body.Amounts.check(&errs, "")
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
	if err := settleInstallment(tx, in.ID.ID, in.Body.settlement(in.Body.Amounts), ""); err != nil {
		return nil, err
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	view, err := h.installmentView(ctx, tenant, in.ID.ID)
	if err != nil {
		return nil, err
	}
	return core.Typed(view), nil
}

type batchItem struct {
	InstallmentID uuid.UUID `json:"installmentId"`
	Amounts
}

// Every item in the same account, method and date; all or none
type batchInput struct {
	Body struct {
		Payment
		Items []batchItem `json:"items" minItems:"1" maxItems:"200" nullable:"false"`
	}
}

func (h handlers) settleBatch(ctx context.Context, in *batchInput) (*core.Out[[]InstallmentView], error) {
	items := in.Body.Items
	var errs core.Errors
	for i, item := range items {
		item.check(&errs, fmt.Sprintf("items[%d].", i))
	}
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
		if err := settleInstallment(tx, item.InstallmentID, in.Body.settlement(item.Amounts), fmt.Sprintf("items[%d].", i)); err != nil {
			return nil, err
		}
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	views := []InstallmentView{}
	for _, item := range items {
		view, err := h.installmentView(ctx, tenant, item.InstallmentID)
		if err != nil {
			return nil, err
		}
		views = append(views, view)
	}
	return core.Typed(views), nil
}

func (h handlers) transaction(ctx context.Context, tenant string, id uuid.UUID) (TransactionView, error) {
	var found []Transaction
	err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		rows, err := q.Query(ctx, "select "+TransactionColumns+" from financial_transaction where id = $1", id)
		if err != nil {
			return core.DBErr(err)
		}
		found, err = ScanTransactions(rows)
		return err
	})
	if err != nil {
		return TransactionView{}, err
	}
	if len(found) == 0 {
		return TransactionView{}, core.NotFound()
	}
	return found[0].View(), nil
}

type transactionsInput struct {
	core.PageParams
	AccountID     string `query:"accountId" format:"uuid"`
	CategoryID    string `query:"categoryId" format:"uuid"`
	CashSessionID string `query:"cashSessionId" format:"uuid"`
	Direction     string `query:"direction" enum:"credit,debit"`
	Kind          string `query:"kind" doc:"O tipo do lançamento (manual, settlement, transfer, ...)"`
	DateFrom      string `query:"dateFrom" format:"date"`
	DateTo        string `query:"dateTo" format:"date"`
}

// listTransactions is the entries, newest first
func (h handlers) listTransactions(ctx context.Context, in *transactionsInput) (*core.PageOf[TransactionView], error) {
	tenant, err := core.CallerOf(ctx).Company()
	if err != nil {
		return nil, err
	}
	params := []*uuid.UUID{core.QueryUUID(in.AccountID), core.QueryUUID(in.CategoryID), core.QueryUUID(in.CashSessionID)}
	from, to := core.QueryDate(in.DateFrom), core.QueryDate(in.DateTo)
	filter := func(q *core.Query) {
		q.Push(" from financial_transaction where true")
		for i, column := range []string{"account_id", "category_id", "cash_session_id"} {
			if params[i] != nil {
				q.Push(" and " + column + " = ").Bind(*params[i])
			}
		}
		for _, f := range []struct{ column, value string }{{"direction", in.Direction}, {"kind", in.Kind}} {
			if f.value != "" {
				q.Push(" and " + f.column + " = ").Bind(f.value)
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
	sel.Push(" order by transaction_date desc, id desc")
	in.Window(sel)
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
		return nil, err
	}
	return core.NewPage(ctx, in.PageParams, Views(list), total), nil
}

func (h handlers) oneTransaction(ctx context.Context, in *core.ID) (*core.Out[TransactionView], error) {
	tenant, err := core.CallerOf(ctx).Company()
	if err != nil {
		return nil, err
	}
	t, err := h.transaction(ctx, tenant, in.ID)
	if err != nil {
		return nil, err
	}
	return core.Typed(t), nil
}

type entryInput struct {
	Body struct {
		AccountID       uuid.UUID       `json:"accountId"`
		Direction       string          `json:"direction" enum:"credit,debit" doc:"credit é uma receita, debit uma despesa"`
		Amount          decimal.Decimal `json:"amount"`
		TransactionDate *core.Day       `json:"transactionDate,omitempty" nullable:"true" doc:"Hoje quando não dado; não pode ser futuro"`
		Description     string          `json:"description" maxLength:"255"`
		CategoryID      uuid.UUID       `json:"categoryId" doc:"Uma categoria de receita (credit) ou de despesa (debit)"`
		CostCenterID    *uuid.UUID      `json:"costCenterId,omitempty" nullable:"true"`
		PartnerID       *uuid.UUID      `json:"partnerId,omitempty" nullable:"true"`
	}
}

// createTransaction is an income or expense paid on the spot
func (h handlers) createTransaction(ctx context.Context, in *entryInput) (*core.CreatedOf[TransactionView], error) {
	e := in.Body
	var errs core.Errors
	core.Check(&errs, "amount", e.Amount, moneyRules)
	core.Check(&errs, "description", e.Description, []core.Rule{core.NotBlank})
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
	if err := RequireAccount(tx, &e.AccountID, "accountId"); err != nil {
		return nil, err
	}
	kind, direction := "expense", Debit
	if e.Direction == Credit {
		kind, direction = "income", Credit
	}
	if err := RequireCategory(tx, &e.CategoryID, kind, "categoryId"); err != nil {
		return nil, err
	}
	if err := require(tx, &CostCenter, e.CostCenterID, "costCenterId", "Centro de custo não encontrado."); err != nil {
		return nil, err
	}
	if err := require(tx, &registers.Partner, e.PartnerID, "partnerId", "Parceiro não encontrado."); err != nil {
		return nil, err
	}
	if e.TransactionDate != nil && e.TransactionDate.After(core.Today()) {
		return nil, core.Invalid("transactionDate", "A data não pode ser futura.")
	}
	t := NewTransaction(e.AccountID, direction, e.Amount, "manual", strings.TrimSpace(e.Description))
	if e.TransactionDate != nil {
		t.TransactionDate = e.TransactionDate.Time
	}
	category := e.CategoryID
	t.CategoryID, t.CostCenterID, t.PartnerID = &category, e.CostCenterID, e.PartnerID
	posted, err := Post(tx, t)
	if err != nil {
		return nil, err
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	found, err := h.transaction(ctx, tenant, posted.ID)
	if err != nil {
		return nil, err
	}
	return core.NewCreated(ctx, found, posted.ID), nil
}

type reverseInput struct {
	core.ID
	Body *struct {
		Description *string `json:"description,omitempty" nullable:"true" maxLength:"255" doc:"A descrição do estorno"`
	} `required:"false"`
}

var cashKinds = []string{"transfer", "cash_opening", "cash_withdrawal", "cash_supply", "cash_closing_adjustment"}

// reverseTransaction: transfers are reversed by deleting them, and the cash session by its
// own actions
func (h handlers) reverseTransaction(ctx context.Context, in *reverseInput) (*core.Out[TransactionView], error) {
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
	original, err := LockTransaction(tx, in.ID.ID)
	if err != nil {
		return nil, err
	}
	if original == nil {
		return nil, core.NotFound()
	}
	if slices.Contains(cashKinds, original.Kind) {
		message := "Lançamentos do caixa não são estornados aqui."
		if original.Kind == "transfer" {
			message = "Exclua a transferência para estorná-la."
		}
		return nil, core.Conflict("not_reversible", message)
	}
	description := ""
	if in.Body != nil && in.Body.Description != nil {
		description = strings.TrimSpace(*in.Body.Description)
	}
	reversal, err := Reverse(tx, original, description)
	if err != nil {
		return nil, err
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	found, err := h.transaction(ctx, tenant, reversal.ID)
	if err != nil {
		return nil, err
	}
	return core.Typed(found), nil
}

// Statement is the statement of an account in the days
type Statement struct {
	AccountID      uuid.UUID         `json:"accountId"`
	Name           string            `json:"name"`
	DateFrom       string            `json:"dateFrom" format:"date"`
	DateTo         string            `json:"dateTo" format:"date"`
	OpeningBalance string            `json:"openingBalance" doc:"O saldo antes do primeiro dia, com 2 casas"`
	Credits        string            `json:"credits"`
	Debits         string            `json:"debits"`
	ClosingBalance string            `json:"closingBalance" doc:"O saldo ao fim do último dia, com 2 casas"`
	Transactions   []TransactionView `json:"transactions"`
}

type statementInput struct {
	core.ID
	DateFrom string `query:"dateFrom" format:"date" doc:"O primeiro dia; 29 dias antes do último quando não dado"`
	DateTo   string `query:"dateTo" format:"date" doc:"O último dia; hoje quando não dado"`
}

// statement is the statement of the days (the last 30 by default): the balance before them,
// the entries by date and the balance at the end
func (h handlers) statement(ctx context.Context, in *statementInput) (*core.Out[Statement], error) {
	tenant, err := core.CallerOf(ctx).Company()
	if err != nil {
		return nil, err
	}
	id := in.ID.ID
	to := core.Today()
	if d := core.QueryDate(in.DateTo); d != nil {
		to = *d
	}
	from := to.AddDate(0, 0, -29)
	if d := core.QueryDate(in.DateFrom); d != nil {
		from = *d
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
			return core.Invalid("query.dateFrom", "A data inicial deve ser até a final.")
		}
		if err := q.QueryRow(ctx, `select sum(case when direction = 'credit' then amount else -amount end)
			from financial_transaction where account_id = $1 and transaction_date < $2`, id, from).Scan(&before); err != nil {
			return core.DBErr(err)
		}
		rows, err := q.Query(ctx, "select "+TransactionColumns+` from financial_transaction where account_id = $1
			and transaction_date >= $2 and transaction_date <= $3 order by transaction_date, id`, id, from, to)
		if err != nil {
			return core.DBErr(err)
		}
		list, err = ScanTransactions(rows)
		return err
	})
	if err != nil {
		return nil, err
	}
	credits, debits := decimal.Zero, decimal.Zero
	for i := range list {
		if list[i].Direction == Credit {
			credits = credits.Add(list[i].Amount)
		} else {
			debits = debits.Add(list[i].Amount)
		}
	}
	opening := scale(decimalOf(account, "openingBalance").Add(before.Decimal), 2)
	name, _ := account.Text("name")
	return core.Typed(Statement{AccountID: id, Name: name, DateFrom: core.FormatDate(from), DateTo: core.FormatDate(to),
		OpeningBalance: core.Scaled(opening, 2), Credits: core.Scaled(credits, 2), Debits: core.Scaled(debits, 2),
		ClosingBalance: core.Scaled(opening.Add(credits).Sub(debits), 2), Transactions: Views(list)}), nil
}

func Routes(app *core.App, api huma.API) {
	h := handlers{app: app}
	core.Routes(app, api, "/v1/cost-centers", &CostCenter)
	core.Routes(app, api, "/v1/financial-accounts", &Account)
	huma.Register(api, core.Op(http.MethodGet, "/v1/financial-accounts/{id}/statement", "statement-financial-accounts",
		"FinancialAccounts", "Extrato da conta nos dias", core.Auth("financial_transactions.read"),
		core.Answers(http.StatusNotFound)), h.statement)
	core.Routes(app, api, "/v1/financial-categories", &Category)
	huma.Register(api, core.Op(http.MethodGet, "/v1/financial-categories/tree", "tree-financial-categories",
		"FinancialCategories", "As categorias em árvore, por código e nome", core.Auth(Category.Action("read")),
		core.Responds(http.StatusOK, core.ListOf(registers.TreeSchema(api, core.Ref(api, &Category))))), h.categoryTree)
	core.Routes(app, api, "/v1/financial-titles", &Title)
	huma.Register(api, core.Op(http.MethodPost, "/v1/financial-titles/{id}/cancel", "cancel-financial-titles",
		"FinancialTitles", "Cancela um título manual sem baixas", core.Auth("financial_titles.cancel"),
		core.Answers(http.StatusNotFound, http.StatusConflict), core.Responds(http.StatusOK, core.Ref(api, &Title))),
		h.cancelTitle)
	tag := "FinancialInstallments"
	huma.Register(api, core.Op(http.MethodGet, "/v1/financial-installments", "list-financial-installments", tag,
		"A agenda de parcelas a receber e a pagar, por vencimento", core.Auth("financial_titles.read")), h.listInstallments)
	huma.Register(api, core.Op(http.MethodPost, "/v1/financial-installments/settle-batch", "settle-batch-financial-installments",
		tag, "Baixa várias parcelas na mesma conta e dia: todas ou nenhuma", core.Auth("financial_titles.settle"),
		core.Answers(http.StatusConflict)), h.settleBatch)
	huma.Register(api, core.Op(http.MethodGet, "/v1/financial-installments/{id}", "get-financial-installments", tag,
		"Uma parcela", core.Auth("financial_titles.read"), core.Answers(http.StatusNotFound)), h.oneInstallment)
	huma.Register(api, core.Op(http.MethodPost, "/v1/financial-installments/{id}/settle", "settle-financial-installments", tag,
		"Baixa a parcela, inteira ou em parte", core.Auth("financial_titles.settle"),
		core.Answers(http.StatusNotFound, http.StatusConflict)), h.settleOne)
	tag = "FinancialTransactions"
	huma.Register(api, core.Op(http.MethodGet, "/v1/financial-transactions", "list-financial-transactions", tag,
		"Os lançamentos, dos mais novos", core.Auth("financial_transactions.read")), h.listTransactions)
	huma.Register(api, core.Op(http.MethodPost, "/v1/financial-transactions", "create-financial-transactions", tag,
		"Lança uma receita ou despesa paga na hora", core.Auth("financial_transactions.create"),
		func(op *huma.Operation) { op.DefaultStatus = http.StatusCreated }), h.createTransaction)
	huma.Register(api, core.Op(http.MethodGet, "/v1/financial-transactions/{id}", "get-financial-transactions", tag,
		"Um lançamento", core.Auth("financial_transactions.read"), core.Answers(http.StatusNotFound)), h.oneTransaction)
	huma.Register(api, core.Op(http.MethodPost, "/v1/financial-transactions/{id}/reverse", "reverse-financial-transactions", tag,
		"Estorna o lançamento com um lançamento oposto", core.Auth("financial_transactions.reverse"),
		core.Answers(http.StatusNotFound, http.StatusConflict)), h.reverseTransaction)
	core.Routes(app, api, "/v1/financial-transfers", &Transfer)
}
