package tenancy_test

import (
	"context"
	"slices"
	"strings"
	"testing"

	"github.com/jackc/pgx/v5"

	"decisao/db"
	"decisao/internal/tenancy"
)

// The catalog of a database: its extensions, functions, columns, constraints and indexes,
// each as one line, sorted
func catalog(t *testing.T, conn *pgx.Conn) []string {
	t.Helper()
	rows, err := conn.Query(context.Background(), `
		select 'extension ' || extname || ' ' || extversion from pg_extension where extname <> 'plpgsql'
		union all
		select 'function ' || pg_get_functiondef(p.oid) from pg_proc p
		where p.pronamespace = 'public'::regnamespace
		and not exists (select 1 from pg_depend d where d.objid = p.oid and d.deptype = 'e')
		union all
		select 'column ' || c.relname || '.' || a.attname || ' ' || format_type(a.atttypid, a.atttypmod) ||
		    case when a.attnotnull then ' not null' else '' end ||
		    coalesce(' default ' || pg_get_expr(d.adbin, d.adrelid), '') ||
		    case a.attidentity when 'a' then ' identity always' when 'd' then ' identity by default' else '' end
		from pg_attribute a join pg_class c on c.oid = a.attrelid
		left join pg_attrdef d on d.adrelid = a.attrelid and d.adnum = a.attnum
		where c.relnamespace = 'public'::regnamespace and c.relkind = 'r' and a.attnum > 0 and not a.attisdropped
		and c.relname <> 'migration'
		union all
		select 'constraint ' || conrelid::regclass || ' ' || conname || ' ' || pg_get_constraintdef(oid)
		from pg_constraint where connamespace = 'public'::regnamespace and conrelid <> 0
		and conrelid::regclass::text <> 'migration'
		union all
		select 'index ' || indexdef from pg_indexes where schemaname = 'public' and tablename <> 'migration'`)
	if err != nil {
		t.Fatal(err)
	}
	lines, err := pgx.CollectRows(rows, pgx.RowTo[string])
	if err != nil {
		t.Fatal(err)
	}
	slices.Sort(lines)
	return lines
}

// db/schema.sql (on db/prelude.sql) is the source of truth and the migrations are diffed
// from it (mise run migration): the database they make is the one the schema makes. A change
// to one without the other fails here, also where Atlas is not installed.
func TestTheMigrationsMakeTheSchema(t *testing.T) {
	ctx := context.Background()
	exec(t, "drop database if exists from_schema")
	exec(t, "create database from_schema")
	t.Cleanup(func() { exec(t, "drop database if exists from_schema with (force)") })
	config := app.DB.Pool.Config().ConnConfig.Copy()
	migrated, err := pgx.ConnectConfig(ctx, config)
	if err != nil {
		t.Fatal(err)
	}
	defer migrated.Close(ctx)
	config.Database = "from_schema"
	schema, err := pgx.ConnectConfig(ctx, config)
	if err != nil {
		t.Fatal(err)
	}
	defer schema.Close(ctx)
	if _, err := schema.Exec(ctx, db.Prelude+db.Schema); err != nil {
		t.Fatalf("db/schema.sql: %v", err)
	}
	// And what the API applies after the migrations (security.go): the row level security, and
	// the LEAKPROOF of search_text, which shows in its definition
	if _, err := schema.Exec(ctx, db.Privileged+db.Security); err != nil {
		t.Fatalf("db/privileged.sql, db/security.sql: %v", err)
	}
	want, got := catalog(t, schema), catalog(t, migrated)
	for _, line := range want {
		if _, found := slices.BinarySearch(got, line); !found {
			t.Errorf("in db/schema.sql, not made by the migrations: %s", line)
		}
	}
	for _, line := range got {
		if _, found := slices.BinarySearch(want, line); !found {
			t.Errorf("made by the migrations, not in db/schema.sql: %s", line)
		}
	}
}

// A database migrated before Atlas (public.migration numbered, its one row the baseline) is
// not migrated again: its baseline is the version of Atlas's, and the migrations after it run
func TestADatabaseOfTheNumberedMigrationsKeepsItsBaseline(t *testing.T) {
	ctx := context.Background()
	exec(t, "drop database if exists numbered")
	exec(t, "create database numbered")
	t.Cleanup(func() { exec(t, "drop database if exists numbered with (force)") })
	config := app.DB.Pool.Config().ConnConfig.Copy()
	config.Database = "numbered"
	conn, err := pgx.ConnectConfig(ctx, config)
	if err != nil {
		t.Fatal(err)
	}
	defer conn.Close(ctx)
	// The schema as the numbered migrations left it: the one of the baseline
	baseline, err := db.Migrations.ReadFile("migrations/20261114051359_baseline.sql")
	if err != nil {
		t.Fatal(err)
	}
	if _, err := conn.Exec(ctx, db.Prelude+string(baseline)); err != nil {
		t.Fatal(err)
	}
	if _, err := conn.Exec(ctx, `create table public.migration (version int primary key,
		name varchar(255) not null, applied_at timestamptz not null default now());
		insert into public.migration (version, name) values (1, '0001_baseline.sql')`); err != nil {
		t.Fatal(err)
	}
	if err := tenancy.Migrate(ctx, conn); err != nil {
		t.Fatal(err)
	}
	var versions []string
	rows, _ := conn.Query(ctx, "select version from public.migration order by version")
	if versions, err = pgx.CollectRows(rows, pgx.RowTo[string]); err != nil {
		t.Fatal(err)
	}
	// Every migration of db/migrations, the baseline first
	entries, err := db.Migrations.ReadDir("migrations")
	if err != nil {
		t.Fatal(err)
	}
	var want []string
	for _, e := range entries {
		if name, ok := strings.CutSuffix(e.Name(), ".sql"); ok {
			want = append(want, strings.SplitN(name, "_", 2)[0])
		}
	}
	slices.Sort(want)
	if len(versions) == 0 || versions[0] != "20261114051359" || !slices.Equal(versions, want) {
		t.Fatalf("versions %v, want %v", versions, want)
	}
}
