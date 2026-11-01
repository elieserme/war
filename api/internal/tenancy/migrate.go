// Package tenancy keeps one schema per company: t_<cnpj in lower case>, with the tables of
// the tenant migrations, next to the global tables in public. It creates the schema at
// signup, migrates every schema at startup, and deletes the companies nobody uses.
package tenancy

import (
	"context"
	"fmt"
	"io/fs"
	"log/slog"
	"path"
	"sort"
	"strconv"
	"strings"

	"github.com/jackc/pgx/v5"

	"decisao/db"
	"decisao/internal/core"
)

// The advisory lock of the migrations, so replicas starting together take turns
const migrateLock = 1_000

type migration struct {
	version int
	name    string
	sql     string
}

func load(dir string) ([]migration, error) {
	entries, err := fs.ReadDir(db.Migrations, dir)
	if err != nil {
		return nil, err
	}
	var list []migration
	for _, e := range entries {
		number, _, ok := strings.Cut(e.Name(), "_")
		version, err := strconv.Atoi(number)
		if !ok || err != nil {
			return nil, fmt.Errorf("migration %s: the name must start with its number", e.Name())
		}
		data, err := fs.ReadFile(db.Migrations, path.Join(dir, e.Name()))
		if err != nil {
			return nil, err
		}
		list = append(list, migration{version: version, name: e.Name(), sql: string(data)})
	}
	sort.Slice(list, func(i, j int) bool { return list[i].version < list[j].version })
	for i, m := range list {
		if m.version != i+1 {
			return nil, fmt.Errorf("migration %s: expected number %d", m.name, i+1)
		}
	}
	return list, nil
}

var tenantMigrations = func() []migration {
	list, err := load("migrations/tenant")
	if err != nil {
		panic(err)
	}
	return list
}()

// Version is the version of the newest tenant migration: a schema at it is current
func Version() int { return len(tenantMigrations) }

// Migrate brings the global tables, then the schema of every company, to the newest
// migrations
func Migrate(ctx context.Context, d *core.DB) error {
	public, err := load("migrations/public")
	if err != nil {
		return err
	}
	conn, err := d.Pool.Acquire(ctx)
	if err != nil {
		return err
	}
	defer conn.Release()
	if _, err := conn.Exec(ctx, "select pg_advisory_lock($1)", migrateLock); err != nil {
		return err
	}
	defer conn.Exec(context.WithoutCancel(ctx), "select pg_advisory_unlock($1)", migrateLock)
	if _, err := conn.Exec(ctx, `create table if not exists public.schema_migrations (
		version int primary key, name varchar(255) not null, applied_at timestamptz not null default now())`); err != nil {
		return err
	}
	applied := map[int]bool{}
	rows, err := conn.Query(ctx, "select version from public.schema_migrations")
	if err != nil {
		return err
	}
	for rows.Next() {
		var v int
		rows.Scan(&v)
		applied[v] = true
	}
	rows.Close()
	for _, m := range public {
		if applied[m.version] {
			continue
		}
		err := pgx.BeginFunc(ctx, conn, func(tx pgx.Tx) error {
			if _, err := tx.Exec(ctx, "set local search_path to public"); err != nil {
				return err
			}
			if _, err := tx.Exec(ctx, m.sql); err != nil {
				return err
			}
			_, err := tx.Exec(ctx, "insert into public.schema_migrations (version, name) values ($1, $2)", m.version, m.name)
			return err
		})
		if err != nil {
			return fmt.Errorf("migration public/%s: %w", m.name, err)
		}
		slog.Info("Migrated", "migration", "public/"+m.name)
	}
	return migrateTenants(ctx, conn)
}

// The schemas behind the newest version, one transaction each
func migrateTenants(ctx context.Context, conn interface {
	Begin(context.Context) (pgx.Tx, error)
	Query(context.Context, string, ...any) (pgx.Rows, error)
}) error {
	rows, err := conn.Query(ctx, "select id from public.company where schema_version < $1 order by id", Version())
	if err != nil {
		return err
	}
	companies, err := pgx.CollectRows(rows, pgx.RowTo[string])
	if err != nil {
		return err
	}
	for _, company := range companies {
		tx, err := conn.Begin(ctx)
		if err != nil {
			return err
		}
		var version int
		err = tx.QueryRow(ctx, "select schema_version from public.company where id = $1 for update", company).Scan(&version)
		if err == nil {
			err = Upgrade(ctx, tx, company, version)
		}
		if err == nil {
			err = tx.Commit(ctx)
		}
		tx.Rollback(ctx)
		if err != nil {
			return fmt.Errorf("migrating the schema of %s: %w", company, err)
		}
		slog.Info("Migrated the schema of a company", "company", company, "from", version, "to", Version())
	}
	return nil
}

// Upgrade applies the tenant migrations after version to the schema of the company (made
// when version is 0), in tx
func Upgrade(ctx context.Context, tx pgx.Tx, company string, version int) error {
	schema, err := core.SchemaOf(company)
	if err != nil {
		return err
	}
	if version == 0 {
		if _, err := tx.Exec(ctx, "create schema "+pgx.Identifier{schema}.Sanitize()); err != nil {
			return err
		}
	}
	if _, err := tx.Exec(ctx, "select set_config('search_path', $1, true)", schema+", public"); err != nil {
		return err
	}
	for _, m := range tenantMigrations[version:] {
		if _, err := tx.Exec(ctx, m.sql); err != nil {
			return fmt.Errorf("tenant/%s: %w", m.name, err)
		}
	}
	if _, err := tx.Exec(ctx, "update public.company set schema_name = $1, schema_version = $2 where id = $3",
		schema, Version(), company); err != nil {
		return err
	}
	// Back to the search_path of the transaction of the company
	_, err = tx.Exec(ctx, "select set_config('search_path', $1, true)", schema+", public")
	return err
}

// Create makes the schema of a new company in its signup transaction (the company row is
// already there)
func Create(tx *core.Tx) error {
	return core.DBErr(Upgrade(tx.Ctx(), tx.Tx, tx.Tenant, 0))
}
