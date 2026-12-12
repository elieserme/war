package billing

import (
	"strings"

	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
)

// The commissions of the partners (10 §3.5). A paid invoice of a company linked to a partner
// earns the partner what was paid × its commission_percent, while the partner is active and
// the invoice's period starts within commission_months of the link (empty: always). A refund
// takes back the same share of what it gives back, never more than the invoice earned. The
// commissions without a payout are the partner's balance.

// commission is the partner's share of a paid invoice, in the transaction of the payment
func commission(tx *core.Tx, inv *Invoice, paid decimal.Decimal) error {
	if !paid.IsPositive() {
		return nil
	}
	var partner uuid.UUID
	var percent decimal.Decimal
	var within bool
	err := tx.Row(`select p.id, p.commission_percent,
			p.commission_months is null or $2 < s.partner_since + make_interval(months => p.commission_months)
		from public.subscription s join public.platform_partner p on p.id = s.partner_id
		where s.company_id = $1 and p.status = 'active'`, inv.CompanyID, inv.PeriodStart).Scan(&partner, &percent, &within)
	if core.IsNoRows(err) {
		return nil
	}
	if err != nil {
		return core.DBErr(err)
	}
	amount := paid.Mul(percent).Div(hundred).Round(2)
	if !within || !amount.IsPositive() {
		return nil
	}
	return tx.X(`insert into public.partner_commission (id, partner_id, company_id, company_name, invoice_id, base, percent,
		amount, created_at) values ($1, $2, $3, $4, $5, $6, $7, $8, $9) on conflict do nothing`,
		core.NewID(), partner, inv.CompanyID, inv.CompanyName, inv.ID, paid.Round(2), percent, amount, tx.Now)
}

// takeBack is the share of a refund of the invoice that the partner gives back
func takeBack(tx *core.Tx, inv *Invoice, refunded decimal.Decimal) error {
	var partner uuid.UUID
	var percent, left decimal.Decimal
	var name string
	err := tx.Row(`select c.partner_id, c.percent, c.company_name,
			(select sum(amount) from public.partner_commission where invoice_id = $1)
		from public.partner_commission c where c.invoice_id = $1 and c.amount > 0`, inv.ID).Scan(&partner, &percent, &name, &left)
	if core.IsNoRows(err) {
		return nil
	}
	if err != nil {
		return core.DBErr(err)
	}
	amount := decimal.Min(refunded.Mul(percent).Div(hundred).Round(2), left)
	if !amount.IsPositive() {
		return nil
	}
	return tx.X(`insert into public.partner_commission (id, partner_id, company_id, company_name, invoice_id, base, percent,
		amount, created_at) values ($1, $2, $3, $4, $5, $6, $7, $8, $9)`,
		core.NewID(), partner, inv.CompanyID, name, inv.ID, refunded.Neg().Round(2), percent, amount.Neg(), tx.Now)
}

// NormalizeReferral is a referral code as kept: trimmed, in capitals
func NormalizeReferral(code string) string { return strings.ToUpper(strings.TrimSpace(code)) }

// Refer links the new company to the active partner of the referral code; an unknown code is
// ignored
func Refer(tx *core.Tx, company, code string) error {
	code = NormalizeReferral(code)
	if code == "" {
		return nil
	}
	return tx.X(`update public.subscription set partner_id = p.id, partner_since = $3 from public.platform_partner p
		where subscription.company_id = $1 and p.referral_code = $2 and p.status = 'active'`, company, code, tx.Now)
}
