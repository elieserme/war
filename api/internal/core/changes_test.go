package core

import (
	"slices"
	"strings"
	"testing"
)

func TestTheTablesAStatementWrites(t *testing.T) {
	for sql, want := range map[string][]string{
		"select id from product where tenant_id = $1":             nil,
		"select id from product where tenant_id = $1 for update":  nil,
		"update product set name = $1 where tenant_id = $2":       {"product"},
		"UPDATE public.stock_balance SET quantity = 0":            {"stock_balance"},
		"insert into sales_order (tenant_id, id) values ($1, $2)": {"sales_order"},
		"insert  into\n  brand (id) values ($1)":                  nil,
		"delete from only partner where id = $1":                  {"partner"},
		"with moved as (update stock_balance set quantity = 1 returning id) " +
			"insert into stock_movement (id) select id from moved": {"stock_balance", "stock_movement"},
		"select last_update from product": nil,
		"update_product()":                nil,
	} {
		var got []string
		writtenTables(sql, func(table string) { got = append(got, table) })
		slices.Sort(got)
		if !slices.Equal(got, want) {
			t.Errorf("%q: %v, want %v", sql, got, want)
		}
	}
}

func BenchmarkTheTablesAStatementWrites(b *testing.B) {
	sql := "insert into sales_order (tenant_id, id, number, code, channel, status, customer_id, store_id, " +
		"warehouse_id, seller_id, issue_date, subtotal, total, created_at, created_by, updated_at, updated_by) values (" +
		strings.Repeat("$1, ", 40) + "$2) returning id"
	for b.Loop() {
		writtenTables(sql, func(string) {})
	}
}
