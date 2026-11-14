package core

import "testing"

func TestUnscopedFindsTheCompanyTablesWithoutTheirTenant(t *testing.T) {
	for sql, scoped := range map[string]bool{
		"select 1": true,
		"select id from public.custom_user where id = $1":             true,
		"select id from product where id = $1":                        false,
		"select id from product where tenant_id = $1 and id = $2":     true,
		"update stock_balance set quantity = 0 where id = $1":         false,
		"insert into color (tenant_id, id, name) values ($1, $2, $3)": true,
		"delete from membership_role where membership_id = $1":        false,
		// A join needs its own tenant_id
		"select 1 from product p join unit u on u.id = p.unit_id where p.tenant_id = $1":                               false,
		"select 1 from product p join unit u on u.tenant_id = p.tenant_id and u.id = p.unit_id where p.tenant_id = $1": true,
		// So does a subquery
		"select 1 from product p where p.tenant_id = $1 and exists (select 1 from stock_balance b where b.product_id = p.id)": false,
		// A list of the from clause too
		"select 1 from membership m, role r where m.tenant_id = $1 and r.id = m.id": false,
	} {
		if got := Unscoped(sql) == ""; got != scoped {
			t.Errorf("%s: scoped %v, want %v (%s)", sql, got, scoped, Unscoped(sql))
		}
	}
}
