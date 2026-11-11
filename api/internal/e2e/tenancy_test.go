package e2e_test

// The companies share the tables, each row with its tenant_id: there is no row level
// security (db/migrations drops it), so the isolation is in the API, which filters every
// query of a company by its tenant_id (internal/core, the modules)

import (
	"errors"
	"slices"
	"strings"
	"testing"

	"github.com/jackc/pgx/v5"
	"github.com/jackc/pgx/v5/pgconn"

	"decisao/internal/core"
	"decisao/internal/testdb"
)

// Every table with tenant_id keeps it, and none of them has a row level security: the
// company is filtered by the API, not by the database
func TestEveryCompanyTableHasItsTenantAndNoPolicy(t *testing.T) {
	tables := query(t, "", `select c.relname::text as name, c.relrowsecurity as enabled, c.relforcerowsecurity as forced,
			pg_get_userbyid(c.relowner)::text as owner,
			exists (select 1 from pg_policies p where p.schemaname = 'public' and p.tablename = c.relname
				and p.policyname = 'tenant_isolation') as policy
		from pg_class c join pg_namespace n on n.oid = c.relnamespace
		where n.nspname = 'public' and c.relkind = 'r'
			and exists (select 1 from pg_attribute a where a.attrelid = c.oid and a.attname = 'tenant_id' and not a.attisdropped)`)
	truth(t, len(tables) >= 46, "only ", len(tables), " company tables")
	var names []string
	for _, row := range tables {
		names = append(names, row["name"].(string))
		truth(t, !row["enabled"].(bool) && !row["forced"].(bool) && !row["policy"].(bool), row["name"], " with row level security")
		eq(t, row["owner"].(string), testdb.Owner, row["name"])
	}
	for _, table := range []string{"product", "sales_order", "stock_balance", "role", "membership", "audit_record"} {
		truth(t, slices.Contains(names, table), table, " without tenant_id")
	}
	// The global tables have none
	for _, table := range []string{"company", "custom_user", "user_company", "refresh_token", "invitation", "email_outbox", "permission"} {
		truth(t, !slices.Contains(names, table), table, " with tenant_id")
	}
	role := query(t, "", "select rolsuper, rolbypassrls from pg_roles where rolname = $1", testdb.App)[0]
	truth(t, !role["rolsuper"].(bool) && !role["rolbypassrls"].(bool), "the role of the API is a plain role")
}

// The isolation is in the API: a row of another company, written past the API, is invisible
// through it (every query of the company filters by its tenant_id)
func TestTheAPIKeepsEachCompanyToItsRows(t *testing.T) {
	api := start(t)
	a, b := api.signup("Loja A"), api.signup("Loja B")
	api.create(a, "/v1/colors", M{"name": "Cor de A"})
	// The database keeps the rows of every company together: the query that asks for the
	// tenant_id of A finds the color of A
	count := "select count(*) from color where tenant_id = $1 and name = 'COR DE A'"
	eq(t, scalar[int64](t, "", count, a.CompanyID), int64(1))
	// A row of A written past the API: invisible through the API of B
	exec(t, "", "insert into color (tenant_id, id, name) values ($1, $2, 'INTRUSA')", a.CompanyID, core.NewID())
	eqJSON(t, api.get("/v1/colors", b).Expect(200), `[]`)
	eq(t, api.get("/v1/colors/count", b).Text(), "0")
	// The role of the API has no row level security to hide it: the filter of the API is
	// what keeps it away
	eq(t, scalar[int64](t, "", "select count(*) from color where name = 'INTRUSA'"), int64(1))
	// Nor can the role of the API turn the tables around
	ctx := t.Context()
	tx3, err := shared.admin.Begin(ctx)
	if err != nil {
		t.Fatal(err)
	}
	defer tx3.Rollback(ctx)
	asCompany(t, tx3, b.CompanyID)
	_, err = tx3.Exec(ctx, "alter table color no force row level security")
	var pgErr *pgconn.PgError
	truth(t, errors.As(err, &pgErr) && pgErr.Code == "42501", "the API altered a table: ", err)
}

func TestTheDatabaseRefusesAReferenceToAnotherCompany(t *testing.T) {
	api := start(t)
	a, b := api.signup("Loja A"), api.signup("Loja B")
	storeA := api.store(a)
	warehouseB := s(t, api.get("/v1/warehouses", b).Expect(200), "[0].id")
	// Through the API: the store is not found in B
	api.post("/v1/warehouses", M{"storeId": storeA, "code": "X1", "name": "X"}, b).Invalid("storeId")
	// Past the API too: the foreign key is by company (tenant_id, store_id)
	ctx := t.Context()
	tx, err := shared.admin.Begin(ctx)
	if err != nil {
		t.Fatal(err)
	}
	defer tx.Rollback(ctx)
	asCompany(t, tx, b.CompanyID)
	_, err = tx.Exec(ctx, "update warehouse set store_id = $1 where id = $2", storeA, warehouseB)
	var pgErr *pgconn.PgError
	truth(t, errors.As(err, &pgErr) && pgErr.Code == "23503", "a foreign key violation: ", err)
}

func TestACompanyNeverSeesTheRowsOfAnother(t *testing.T) {
	api := start(t)
	a, b := api.signup("Loja A"), api.signup("Loja B")
	id := api.create(a, "/v1/colors", M{"name": "Azul exclusivo", "rgb": "#0000ff"})
	eqJSON(t, api.get("/v1/colors", b).Expect(200), `[]`)
	eq(t, api.get("/v1/colors/count", b).Text(), "0")
	api.get("/v1/colors/"+id, b).Problem(404, "not_found")
	api.delete("/v1/colors/"+id, b).Problem(404, "not_found")
	api.get("/v1/colors/"+id+"/revisions", b).Problem(404, "not_found")
	api.send("POST", "/v1/colors/"+id+"/restore", rawJSON("null"), b.Access).Problem(404, "not_found")
	// The uniques are per company, so the same name is no conflict
	api.post("/v1/colors", M{"name": "Azul exclusivo"}, b).Expect(201)
	// A PUT is an upsert: the key is per company too, so B gets its own row and the one of A stays
	api.put("/v1/colors/"+id, M{"name": "Roubado", "rgb": "#000000"}, b).Expect(201)
	eq(t, s(t, api.get("/v1/colors/"+id, a).Expect(200), "name"), "AZUL EXCLUSIVO")
	// The seed of each company is its own: the same codes, other ids
	rolesA := all(t, api.get("/v1/roles", a).Expect(200), "id")
	rolesB := all(t, api.get("/v1/roles", b).Expect(200), "id")
	eq(t, len(rolesA), 7)
	for _, r := range rolesA {
		truth(t, !slices.Contains(rolesB, r), "a role of A in B")
	}
	// The members and invitations too
	api.invite(a, email("x"), "seller")
	eqJSON(t, api.get("/v1/users/invitations", b).Expect(200), `[]`)
	eq(t, len(arr(t, api.get("/v1/users", b).Expect(200))), 1)
	memberA := api.memberID(a, a.Email)
	api.get("/v1/users/"+memberA, b).Problem(404, "not_found")
}

// One connection alternating two companies with the same SQL: each read filters by the
// tenant_id of its company, and sees only its own rows (core.DB.Read)
func TestOneConnectionAlternatingCompaniesReadsEachOne(t *testing.T) {
	api := start(t, "DATABASE_MAX_CONNECTIONS", "1")
	a, b := api.signup("Loja A"), api.signup("Loja B")
	api.create(a, "/v1/colors", M{"name": "Cor só de A"})
	api.create(b, "/v1/colors", M{"name": "Cor só de B"})
	names := func(company string) []string {
		var out []string
		err := api.app.DB.Read(t.Context(), func(q core.Querier) error {
			rows, err := q.Query(t.Context(), "select name from color where tenant_id = $1 and name like $2 order by name",
				company, "COR SÓ%")
			if err != nil {
				return err
			}
			defer rows.Close()
			for rows.Next() {
				var name string
				if err := rows.Scan(&name); err != nil {
					return err
				}
				out = append(out, name)
			}
			return rows.Err()
		})
		if err != nil {
			t.Fatal(err)
		}
		return out
	}
	count := func(company string) int64 {
		var n int64
		err := api.app.DB.Read(t.Context(), func(q core.Querier) error {
			return q.QueryRow(t.Context(), "select count(*) from color where tenant_id = $1 and name like $2",
				company, "COR SÓ%").Scan(&n)
		})
		if err != nil {
			t.Fatal(err)
		}
		return n
	}
	for range 3 {
		eqList(t, names(a.CompanyID), "COR SÓ DE A")
		eqList(t, names(b.CompanyID), "COR SÓ DE B")
		eq(t, count(a.CompanyID), int64(1))
		eq(t, count(b.CompanyID), int64(1))
	}
	// A statement that fails does not leave the connection lost
	err := api.app.DB.Read(t.Context(), func(q core.Querier) error {
		var n int64
		return q.QueryRow(t.Context(), "select count(*) from no_such_table").Scan(&n)
	})
	truth(t, err != nil, "an error for a missing table")
	eqList(t, names(b.CompanyID), "COR SÓ DE B")
	eqList(t, names(a.CompanyID), "COR SÓ DE A")
}

// The searches (?q=) use the trigram indexes: the index of the name of the product
func TestTheSearchesUseTheirIndexes(t *testing.T) {
	api := start(t)
	a := api.signup("Loja A")
	body := product(api, a, "SM-1", "10.00")
	body["name"] = "Smartphone"
	api.create(a, "/v1/products", body)
	ctx := t.Context()
	tx, err := shared.admin.Begin(ctx)
	if err != nil {
		t.Fatal(err)
	}
	defer tx.Rollback(ctx)
	asCompany(t, tx, a.CompanyID)
	// Enough products for the planner to weigh an index; none of them a smartphone
	if _, err := tx.Exec(ctx, `insert into product (tenant_id, id, sku, name, unit_id)
		select $1, gen_random_uuid(), 'B-' || g, 'Bolsa ' || g, p.unit_id
		from product p, generate_series(1, 5000) g where p.tenant_id = $2`, a.CompanyID, a.CompanyID); err != nil {
		t.Fatal(err)
	}
	// The statistics by the superuser (only the owner analyzes), then the API again
	if _, err := tx.Exec(ctx, "reset role; analyze product"); err != nil {
		t.Fatal(err)
	}
	asCompany(t, tx, a.CompanyID)
	var plan strings.Builder
	// By the simple protocol: the plan of the statement, without the parameter
	rows, err := tx.Query(ctx, `explain (costs off) select id from product
		where public.search_text(name) like public.search_text('%smart%') escape '!'`, pgx.QueryExecModeSimpleProtocol)
	if err != nil {
		t.Fatal(err)
	}
	for rows.Next() {
		var line string
		if err := rows.Scan(&line); err != nil {
			t.Fatal(err)
		}
		plan.WriteString(line + "\n")
	}
	if rows.Close(); rows.Err() != nil {
		t.Fatal(rows.Err())
	}
	truth(t, strings.Contains(plan.String(), "ix_product_search_name"), "the search without its index:\n", plan.String())
	eq(t, len(arr(t, api.get("/v1/products?q=smart", a).Expect(200))), 1)
}
