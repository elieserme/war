package sales

import (
	"fmt"
	"time"

	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/finance"
)

// The money of a sale or a service order (04 §11.3): the payments must add up to the total
// (cash may give change); cash needs the operator's open cash session in the store. Each
// payment becomes a receivable of the document: open (store credit, bank slip) or settled at
// once in the account of its method (cash in the session's), less the fee.

// Charge is what is charged: the document (sourceType, sourceId, label as "Venda PV-000001")
type Charge struct {
	SourceType   string
	SourceID     uuid.UUID
	Label        string
	Customer     *uuid.UUID
	Store        uuid.UUID
	IssueDate    core.Date
	PaymentTerm  *uuid.UUID
	Total        decimal.Decimal
	CategoryCode string
	// When the document was made without connection (a sale of the desktop or the mobile): it
	// joins the session open at that time, even one closed since (13 §3.3)
	OfflineAt *time.Time
}

// Payment is a payment of the document
type Payment struct {
	Method       *uuid.UUID
	Amount       decimal.Decimal
	Installments int64
	Received     *decimal.Decimal
	FirstDueDate *core.Date
}

// Method is what the charges need of a payment method
type Method struct {
	ID                  uuid.UUID
	Name, Kind          string
	FinancialAccountID  *uuid.UUID
	FeePercent          decimal.Decimal
	DaysToSettle        int32
	MaxInstallments     int16
	GeneratesReceivable bool
	AllowsChange        bool
	Active              bool
}

// Session is the cash session a document joins: the open one, or for a document made offline
// the one open at that time, which may be closed by now (Closed)
type Session struct {
	ID                 uuid.UUID
	FinancialAccountID uuid.UUID
	Closed             bool
}

// Checked is the checked payments: their methods, the change and the cash session they join
type Checked struct {
	Methods []Method
	Change  decimal.Decimal
	Session *Session
}

func FindMethod(tx *core.Tx, id uuid.UUID) (*Method, error) {
	var m Method
	err := tx.Row(`select id, name, kind, financial_account_id, fee_percent, days_to_settle, max_installments,
		generates_receivable, allows_change, active from payment_method where tenant_id = $2 and id = $1`, id, tx.Tenant).
		Scan(&m.ID, &m.Name, &m.Kind, &m.FinancialAccountID, &m.FeePercent, &m.DaysToSettle, &m.MaxInstallments,
			&m.GeneratesReceivable, &m.AllowsChange, &m.Active)
	if core.IsNoRows(err) {
		return nil, nil
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	return &m, nil
}

func CheckPayments(tx *core.Tx, charge *Charge, payments []Payment) (*Checked, error) {
	var methods []Method
	paid, change := decimal.Zero, decimal.Zero
	for i, payment := range payments {
		field := fmt.Sprintf("payments[%d].", i)
		var method *Method
		if payment.Method != nil {
			var err error
			if method, err = FindMethod(tx, *payment.Method); err != nil {
				return nil, err
			}
		}
		if method == nil || !method.Active {
			return nil, core.Invalid(field+"paymentMethodId", "Forma de pagamento não encontrada ou inativa.")
		}
		if payment.Installments > int64(method.MaxInstallments) {
			return nil, core.Invalid(field+"installments", fmt.Sprintf("%s aceita até %d parcelas.", method.Name, method.MaxInstallments))
		}
		if method.GeneratesReceivable && charge.Customer == nil {
			return nil, core.Invalid("customerId", method.Name+" exige o cliente.")
		}
		if payment.Received != nil {
			if !method.AllowsChange {
				return nil, core.Invalid(field+"receivedAmount", method.Name+" não dá troco.")
			}
			if payment.Received.LessThan(payment.Amount) {
				return nil, core.Invalid(field+"receivedAmount", "O valor recebido é menor que o pagamento.")
			}
			change = change.Add(payment.Received.Sub(payment.Amount))
		}
		paid = paid.Add(payment.Amount)
		methods = append(methods, *method)
	}
	if !paid.Equal(charge.Total) {
		return nil, core.Invalid("payments", fmt.Sprintf("A soma dos pagamentos (%s) deve ser igual ao total (%s).",
			paid.String(), charge.Total.String()))
	}
	// The document joins the operator's open session; its cash goes to the session's account
	cash := false
	for _, m := range methods {
		cash = cash || m.Kind == "cash"
	}
	var session *Session
	var err error
	if charge.OfflineAt != nil {
		session, err = SessionAt(tx, charge.Store, *charge.OfflineAt)
	}
	if err == nil && session == nil {
		required := false
		if cash {
			// The company's requireCashSession (02 §11, 04 §11.3); without it, a sale with no open
			// session takes its cash to the account of the payment method
			var settings core.CompanySettings
			if settings, err = core.LoadCompanySettings(tx.Ctx(), tx, tx.Tenant); err != nil {
				return nil, err
			}
			required = settings.RequireCashSession
		}
		if required {
			session, err = OpenSession(tx, charge.Store)
		} else {
			session, err = FindSession(tx, charge.Store)
		}
	}
	if err != nil {
		return nil, err
	}
	return &Checked{Methods: methods, Change: change.Round(2), Session: session}, nil
}

// OpenSession is the open cash session of the user in the store (409 cash_session_required)
func OpenSession(tx *core.Tx, store uuid.UUID) (*Session, error) {
	session, err := FindSession(tx, store)
	if err == nil && session == nil {
		err = core.Conflict("cash_session_required", "Abra o caixa nesta loja para receber em dinheiro.")
	}
	return session, err
}

func FindSession(tx *core.Tx, store uuid.UUID) (*Session, error) {
	var s Session
	// Shared: the session is not closed while a document takes its money
	err := tx.Row(`select id, financial_account_id from cash_session where tenant_id = $3 and operator_id = $1 and store_id = $2
		and status = 'open' for share`, tx.Actor, store, tx.Tenant).Scan(&s.ID, &s.FinancialAccountID)
	if core.IsNoRows(err) {
		return nil, nil
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	return &s, nil
}

// SessionAt is the session of the user in the store that was open at the time (null: none).
// Locked for update, not shared as in FindSession: a closed one is changed when a document
// joins it late (Late), and two of them sharing it would deadlock.
func SessionAt(tx *core.Tx, store uuid.UUID, at time.Time) (*Session, error) {
	var s Session
	var status string
	err := tx.Row(`select id, financial_account_id, status from cash_session where tenant_id = $3 and operator_id = $1
		and store_id = $2 and opened_at <= $4 and (closed_at is null or closed_at >= $4)
		order by opened_at desc limit 1 for update`, tx.Actor, store, tx.Tenant, at).Scan(&s.ID, &s.FinancialAccountID, &status)
	if core.IsNoRows(err) {
		return nil, nil
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	s.Closed = status == "closed"
	return &s, nil
}

func category(tx *core.Tx, charge *Charge, field string) (*uuid.UUID, error) {
	id, err := finance.CategoryByCode(tx, charge.CategoryCode)
	if err == nil && id == nil {
		err = core.Invalid(field, fmt.Sprintf("O plano de contas não tem a categoria %s.", charge.CategoryCode))
	}
	return id, err
}

func title(charge *Charge, description string, category *uuid.UUID, dues []finance.Due, method *uuid.UUID) finance.NewTitle {
	store := charge.Store
	return finance.NewTitle{Kind: "receivable", Partner: charge.Customer, Description: description, Category: category,
		Store: &store, SourceType: charge.SourceType, SourceID: charge.SourceID, Dues: dues, PaymentMethod: method}
}

func Collect(tx *core.Tx, charge *Charge, payments []Payment, checked *Checked) error {
	for i, payment := range payments {
		if err := collectOne(tx, charge, payment, &checked.Methods[i], checked.Session, fmt.Sprintf("payments[%d].", i)); err != nil {
			return err
		}
	}
	return nil
}

// Receivable is, without payments, one receivable of the total by the term from the issue
// date
func Receivable(tx *core.Tx, charge *Charge, installments any) error {
	if charge.Customer == nil {
		return core.Invalid("customerId", "A conta a receber exige o cliente.")
	}
	category, err := category(tx, charge, "paymentTermId")
	if err != nil {
		return err
	}
	dues, err := finance.Split(charge.Total, installments, charge.IssueDate.Time)
	if err != nil {
		return err
	}
	_, err = finance.CreateTitle(tx, title(charge, charge.Label, category, dues, nil))
	return err
}

func collectOne(tx *core.Tx, charge *Charge, payment Payment, method *Method, session *Session, field string) error {
	category, err := category(tx, charge, field+"paymentMethodId")
	if err != nil {
		return err
	}
	description := fmt.Sprintf("%s (%s)", charge.Label, method.Name)
	today := core.Today()
	amount := payment.Amount
	if method.GeneratesReceivable {
		first := today.AddDate(0, 0, 30)
		if payment.FirstDueDate != nil {
			first = payment.FirstDueDate.Time
		}
		var dues []finance.Due
		var installments any
		found := false
		if charge.PaymentTerm != nil && payment.Installments == 1 {
			if installments, found, err = finance.TermInstallments(tx, *charge.PaymentTerm); err != nil {
				return err
			}
		}
		if found {
			dues, err = finance.Split(amount, installments, charge.IssueDate.Time)
		} else {
			dues, err = finance.SplitMonthly(amount, int(max(payment.Installments, 1)), first)
		}
		if err != nil {
			return err
		}
		id := method.ID
		_, err = finance.CreateTitle(tx, title(charge, description, category, dues, &id))
		return err
	}
	var inSession *Session
	if method.Kind == "cash" {
		inSession = session
	}
	var account uuid.UUID
	switch {
	case inSession != nil:
		account = inSession.FinancialAccountID
	case method.FinancialAccountID != nil:
		account = *method.FinancialAccountID
	default:
		return core.Invalid(field+"paymentMethodId",
			fmt.Sprintf("%s não tem conta financeira: informe-a na forma de pagamento.", method.Name))
	}
	due := finance.Due{DueDate: today.AddDate(0, 0, int(max(method.DaysToSettle, 0))), Amount: amount}
	methodID := method.ID
	stored, err := finance.CreateTitle(tx, title(charge, description, category, []finance.Due{due}, &methodID))
	if err != nil {
		return err
	}
	changed := stored.Clone()
	s := finance.Settlement{Account: &account, PaymentMethod: &methodID, PaidAt: &today}
	if inSession != nil {
		s.CashSession = &inSession.ID
	}
	if _, err := finance.Settle(tx, changed, 0, s, field); err != nil {
		return err
	}
	if method.FeePercent.IsPositive() {
		fee := amount.Mul(method.FeePercent).Shift(-2).Round(2)
		if fee.IsPositive() {
			fees, err := finance.CategoryByCode(tx, finance.CardFeesCategory)
			if err != nil {
				return err
			}
			t := finance.NewTransaction(account, finance.Debit, fee, "fee", fmt.Sprintf("Taxa %s — %s", method.Name, charge.Label))
			t.CategoryID = fees
			t.InstallmentID = changed.Children[0][0].ID
			if _, err := finance.Post(tx, t); err != nil {
				return err
			}
			finance.Set(&changed.Children[0][0], "feeAmount", fee)
		}
	}
	return core.Write(tx, stored, changed)
}

// Undo undoes the money of the document: the settlements and fees made at once are reversed
// and the titles cancelled. A receivable already (partly) paid stops it (409): reverse its
// settlements first.
func Undo(tx *core.Tx, sourceType string, sourceID uuid.UUID, reason string) error {
	titles, err := core.Records(tx.Ctx(), tx, &finance.Title, func(q *core.Query) {
		q.Push(" and source_type = ").Bind(sourceType).Push(" and source_id = ").Bind(sourceID).Push(" order by number")
	})
	if err != nil {
		return err
	}
	for _, t := range titles {
		code, _ := t.Text("code")
		for i := range t.Children[0] {
			row := &t.Children[0][i]
			if row.ID == nil {
				continue
			}
			var method *Method
			if id, ok := finance.Value(row, "paymentMethodId").(uuid.UUID); ok {
				if method, err = FindMethod(tx, id); err != nil {
					return err
				}
			}
			rows, err := tx.Query(tx.Ctx(), "select "+finance.TransactionColumns+` from financial_transaction
				where tenant_id = $2 and installment_id = $1 and reversed_at is null and kind in ('settlement', 'fee') order by id for update`, *row.ID, tx.Tenant)
			if err != nil {
				return core.DBErr(err)
			}
			transactions, err := finance.ScanTransactions(rows)
			if err != nil {
				return err
			}
			if (method == nil || method.GeneratesReceivable) && len(transactions) > 0 {
				return core.Conflict("title_has_settlements", fmt.Sprintf("O título %s já tem baixas: estorne-as antes de cancelar.", code))
			}
			for n := range transactions {
				if _, err := finance.Reverse(tx, &transactions[n], reason); err != nil {
					return err
				}
			}
		}
		// As the reversals left it
		stored, err := core.Find(tx.Ctx(), tx, &finance.Title, t.Id(), true)
		if err != nil {
			return err
		}
		if stored != nil {
			changed := stored.Clone()
			r := reason
			if err := finance.Cancel(changed, &r, tx.Now); err != nil {
				return err
			}
			if err := core.Write(tx, stored, changed); err != nil {
				return err
			}
		}
	}
	return nil
}
