package e2e_test

// Every company in the same tables, by tenant_id: each statement filters by it (02 §6.1), and a
// company never reads or writes the rows of another one

import (
	"errors"
	"slices"
	"testing"

	"github.com/jackc/pgx/v5/pgconn"

	"decisao/internal/core"
	"decisao/internal/registers"
)

// The company tables are in public with the global ones: each has tenant_id, a key that
// leads with it and a foreign key to the company that deletes its rows with it; there are no
// schemas of companies, and no row level security (the filter of each statement is the check)
func TestEveryCompanyTableIsKeyedByTenant(t *testing.T) {
	api := start(t)
	api.signup("Loja A")
	tables := query(t, "", `select c.relname::text as name, c.relrowsecurity as rls,
			(select a.attname::text from pg_index i join pg_attribute a on a.attrelid = i.indrelid and a.attnum = i.indkey[0]
			 where i.indrelid = c.oid and i.indisprimary) as lead,
			exists (select 1 from pg_constraint f where f.conrelid = c.oid and f.contype = 'f'
				and f.confrelid = 'public.company'::regclass and f.confdeltype = 'c') as cascades
		from pg_class c join pg_attribute t on t.attrelid = c.oid and t.attname = 'tenant_id'
		where c.relnamespace = 'public'::regnamespace and c.relkind = 'r' order by 1`)
	eq(t, len(tables), 59)
	for _, table := range tables {
		name := table["name"].(string)
		truth(t, table["lead"] == "tenant_id", name, ": the key leads with ", table["lead"])
		truth(t, table["cascades"] == true, name, ": no foreign key to company on delete cascade")
		truth(t, table["rls"] == false, name, ": row level security")
	}
	eq(t, scalar[int64](t, "", "select count(*) from pg_namespace where left(nspname, 2) = 't_'"), int64(0))
	eq(t, scalar[int64](t, "", "select count(*) from pg_policies"), int64(0))
}

func TestTheDatabaseRefusesAReferenceToAnotherCompany(t *testing.T) {
	api := start(t)
	a, b := api.signup("Loja A"), api.signup("Loja B")
	storeA := api.store(a)
	warehouseB := s(t, api.get("/v1/warehouses", b).Expect(200), "[0].id")
	// Through the API: the store is not found in B
	api.post("/v1/warehouses", M{"storeId": storeA, "code": "X1", "name": "X"}, b).Invalid("storeId")
	// Past the API too: the keys lead with tenant_id, so a row of B cannot point at a store of A
	ctx := t.Context()
	tx, err := shared.admin.Begin(ctx)
	if err != nil {
		t.Fatal(err)
	}
	defer tx.Rollback(ctx)
	_, err = tx.Exec(ctx, "update warehouse set store_id = $1 where tenant_id = $2 and id = $3", storeA, b.CompanyID, warehouseB)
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

// A statement of the company tables needs a company: the helpers refuse a connection of the
// global tables instead of reading every company
func TestTheCompanyTablesNeedACompany(t *testing.T) {
	api := start(t)
	api.signup("Loja A")
	err := api.app.DB.Global(t.Context(), func(q core.Querier) error {
		_, err := core.Records(t.Context(), q, &registers.Color, nil)
		return err
	})
	truth(t, err != nil, "the colors of every company")
}
