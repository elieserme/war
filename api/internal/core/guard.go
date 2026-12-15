package core

import (
	"context"
	"regexp"
	"strings"

	"github.com/jackc/pgx/v5"
)

// companyTables are the tables of the companies: each row carries tenant_id
var companyTables = map[string]bool{}

func init() {
	for _, t := range strings.Fields(`attachment audit_record audit_revision brand brand_model cash_session color
		contract_template cost_center document_sequence financial_account financial_category financial_installment
		financial_title financial_transaction financial_transfer fiscal_document fiscal_event fiscal_settings nfce_station
		inventory_count inventory_count_item membership membership_role membership_store partner partner_address
		partner_contact payment_method payment_term product product_category product_image purchase_order
		purchase_order_item purchase_receipt purchase_receipt_item role sales_order sales_order_item
		sales_order_payment service_order service_order_answer service_order_equipment service_order_item
		service_order_payment service_order_question service_order_status_history stock_balance stock_lot
		stock_lot_balance stock_movement stock_movement_lot
		stock_transfer stock_transfer_item store sync_device unit warehouse`) {
		companyTables[t] = true
	}
}

// A table named where a statement reads or writes it: after from, join, update, into or
// using, or after a comma of a from list
var tableRef = regexp.MustCompile(`(?i)\b(?:from|join|update|into|using)\s+(?:only\s+)?(?:public\.)?([a-z_]+)|,\s*(?:public\.)?([a-z_]+)\s+(?:as\s+)?[a-z_]+\s*(?:,|where|join|left|on\b)`)

var tenantRef = regexp.MustCompile(`(?i)\btenant_id\b`)

// Unscoped answers why a statement may read or write the rows of every company: it names
// company tables more times than it names tenant_id (each reference of a company table
// needs its own filter, or join condition, by tenant_id). Empty when it is scoped. A
// heuristic for the tests, not a parser: a statement that passes it can still be wrong, but
// one that forgets the filter of a table fails it.
func Unscoped(sql string) string {
	tables := 0
	var names []string
	for _, m := range tableRef.FindAllStringSubmatch(sql, -1) {
		name := strings.ToLower(m[1] + m[2])
		if companyTables[name] {
			tables++
			names = append(names, name)
		}
	}
	if tables == 0 || len(tenantRef.FindAllStringIndex(sql, -1)) >= tables {
		return ""
	}
	return "company tables " + strings.Join(names, ", ") + " without as many tenant_id"
}

// TenantGuard, when set (by the tests), hears of every statement Unscoped refuses
var TenantGuard func(sql, why string)

// tracer sees every statement: the writes of a Tx to the synced tables (changes.go) and, in the
// tests, the guard of the companies
type tracer struct{ guard bool }

func (g tracer) TraceQueryStart(ctx context.Context, conn *pgx.Conn, data pgx.TraceQueryStartData) context.Context {
	noteWrites(conn, data.SQL)
	if g.guard {
		if why := Unscoped(data.SQL); why != "" {
			TenantGuard(data.SQL, why)
		}
	}
	return ctx
}

func (tracer) TraceQueryEnd(context.Context, *pgx.Conn, pgx.TraceQueryEndData) {}

// The statements of a batch (Tx.Send) go through the guard as well
func (tracer) TraceBatchStart(ctx context.Context, _ *pgx.Conn, _ pgx.TraceBatchStartData) context.Context {
	return ctx
}

func (g tracer) TraceBatchQuery(_ context.Context, conn *pgx.Conn, data pgx.TraceBatchQueryData) {
	noteWrites(conn, data.SQL)
	if g.guard {
		if why := Unscoped(data.SQL); why != "" {
			TenantGuard(data.SQL, why)
		}
	}
}

func (tracer) TraceBatchEnd(context.Context, *pgx.Conn, pgx.TraceBatchEndData) {}
