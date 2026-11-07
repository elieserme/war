package e2e_test

// Each company in its own schema (t_<cnpj>): the company tables have no tenant_id, and a
// company never reads or writes the rows of another one

import (
	"errors"
	"slices"
	"testing"

	"github.com/jackc/pgx/v5/pgconn"

	"decisao/internal/core"
	"decisao/internal/tenancy"
)

func tablesOf(t *testing.T, schemaName string) []string {
	t.Helper()
	var out []string
	for _, row := range query(t, "", "select table_name::text as name from information_schema.tables where table_schema = $1", schemaName) {
		out = append(out, row["name"].(string))
	}
	return out
}

// The signup makes the schema of the company at the last migration; public keeps only the
// global tables
func TestEachCompanyHasItsOwnSchema(t *testing.T) {
	api := start(t)
	a := api.signup("Loja A")
	eq(t, int(scalar[int32](t, "", "select schema_version from public.company where id = $1", a.CompanyID)), tenancy.Version())
	tables := tablesOf(t, schema(a.CompanyID))
	truth(t, len(tables) >= 30, "only ", len(tables), " tables")
	eq(t, scalar[int64](t, "", "select count(*) from information_schema.columns where table_schema = 'public' and column_name = 'tenant_id'"), int64(0))
	public := tablesOf(t, "public")
	for _, table := range []string{"product", "sales_order", "stock_balance", "role"} {
		truth(t, !slices.Contains(public, table), table, " in public")
	}
}

func TestTheDatabaseRefusesAReferenceToAnotherCompany(t *testing.T) {
	api := start(t)
	a, b := api.signup("Loja A"), api.signup("Loja B")
	storeA := api.store(a)
	warehouseB := s(t, api.get("/v1/warehouses", b).Expect(200), "[0].id")
	// Through the API: the store is not found in B
	api.post("/v1/warehouses", M{"storeId": storeA, "code": "X1", "name": "X"}, b).Invalid("storeId")
	// Past the API too: the schema of B has no store of A
	ctx := t.Context()
	tx, err := shared.admin.Begin(ctx)
	if err != nil {
		t.Fatal(err)
	}
	defer tx.Rollback(ctx)
	tx.Exec(ctx, "set local search_path to "+schema(b.CompanyID))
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

// One connection alternating two companies with the same SQL: from the second read on, the
// SET of the path goes in one pipeline with a statement prepared for the other company, and
// each read still sees only its own company (core.DB.Read)
func TestOneConnectionAlternatingCompaniesReadsEachOne(t *testing.T) {
	api := start(t, "DATABASE_MAX_CONNECTIONS", "1")
	a, b := api.signup("Loja A"), api.signup("Loja B")
	api.create(a, "/v1/colors", M{"name": "Cor só de A"})
	api.create(b, "/v1/colors", M{"name": "Cor só de B"})
	names := func(company string) []string {
		var out []string
		err := api.app.DB.Read(t.Context(), company, func(q core.Querier) error {
			rows, err := q.Query(t.Context(), "select name from color where name like $1 order by name", "COR SÓ%")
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
		err := api.app.DB.Read(t.Context(), company, func(q core.Querier) error {
			return q.QueryRow(t.Context(), "select count(*) from color where name like $1", "COR SÓ%").Scan(&n)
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
	// A statement that fails after the SET does not leave the connection lost
	err := api.app.DB.Read(t.Context(), a.CompanyID, func(q core.Querier) error {
		var n int64
		return q.QueryRow(t.Context(), "select count(*) from no_such_table").Scan(&n)
	})
	truth(t, err != nil, "an error for a missing table")
	eqList(t, names(b.CompanyID), "COR SÓ DE B")
	eqList(t, names(a.CompanyID), "COR SÓ DE A")
}
