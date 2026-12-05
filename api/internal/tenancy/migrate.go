// Package tenancy keeps the companies in the one schema of the API: every company table
// carries tenant_id, and each statement filters it. It migrates the schema at startup and
// deletes the companies nobody uses.
package tenancy

import (
	"bufio"
	"context"
	"crypto/sha256"
	"encoding/base64"
	"errors"
	"fmt"
	"io/fs"
	"log/slog"
	"path"
	"regexp"
	"sort"
	"strings"

	"github.com/jackc/pgx/v5"
	"github.com/jackc/pgx/v5/pgconn"

	"decisao/db"
)

// The advisory lock of the migrations, so replicas starting together take turns
const migrateLock = 1_000

// The version of the migration that first made the schema, numbered 1 before Atlas: a
// database migrated then has it already
const baseline = "20261114051359"

type migration struct {
	version string
	name    string
	sql     string
	// Off by the directive -- atlas:txmode none (CREATE INDEX CONCURRENTLY and the like)
	tx bool
}

// The name of a migration of Atlas: its version (a timestamp), _, a description
var migrationName = regexp.MustCompile(`^([0-9]+)_[a-z0-9_]+\.sql$`)

// load reads the directory of Atlas, refusing it when atlas.sum is not its hash: a migration
// edited, added or removed without atlas migrate hash
func load() ([]migration, error) {
	entries, err := fs.ReadDir(db.Migrations, "migrations")
	if err != nil {
		return nil, err
	}
	var list []migration
	var files []sumFile
	for _, e := range entries {
		if e.Name() == "atlas.sum" {
			continue
		}
		m := migrationName.FindStringSubmatch(e.Name())
		if m == nil {
			return nil, fmt.Errorf("migration %s: not a name of Atlas (<version>_<name>.sql)", e.Name())
		}
		data, err := fs.ReadFile(db.Migrations, path.Join("migrations", e.Name()))
		if err != nil {
			return nil, err
		}
		list = append(list, migration{version: m[1], name: e.Name(), sql: string(data), tx: !txModeNone(string(data))})
		files = append(files, sumFile{e.Name(), data})
	}
	sort.Slice(files, func(i, j int) bool { return files[i].name < files[j].name })
	sum, err := fs.ReadFile(db.Migrations, "migrations/atlas.sum")
	if err != nil {
		return nil, err
	}
	if want := atlasSum(files); strings.TrimSpace(string(sum)) != strings.TrimSpace(want) {
		return nil, errors.New("db/migrations/atlas.sum is not the hash of the migrations: " +
			"run atlas migrate hash (and never edit a migration already applied)")
	}
	sort.Slice(list, func(i, j int) bool { return list[i].version < list[j].version })
	for i := 1; i < len(list); i++ {
		if list[i].version == list[i-1].version {
			return nil, fmt.Errorf("migrations %s and %s: the same version", list[i-1].name, list[i].name)
		}
	}
	return list, nil
}

type sumFile struct {
	name string
	data []byte
}

// atlasSum is atlas.sum of the files, sorted by name, as Atlas writes it: each file the
// sha256 of every name and content up to it, and the directory the sha256 of those
func atlasSum(files []sumFile) string {
	running := sha256.New()
	var lines []string
	total := sha256.New()
	for _, f := range files {
		running.Write([]byte(f.name))
		running.Write(f.data)
		h := base64.StdEncoding.EncodeToString(running.Sum(nil))
		lines = append(lines, f.name+" h1:"+h)
		total.Write([]byte(f.name))
		total.Write([]byte(h))
	}
	return "h1:" + base64.StdEncoding.EncodeToString(total.Sum(nil)) + "\n" + strings.Join(lines, "\n") + "\n"
}

// txModeNone is a migration whose header (the comments before its first statement) says
// -- atlas:txmode none: it runs outside a transaction
func txModeNone(sql string) bool {
	s := bufio.NewScanner(strings.NewReader(sql))
	for s.Scan() {
		line := strings.TrimSpace(s.Text())
		if line == "" {
			continue
		}
		if !strings.HasPrefix(line, "--") {
			return false
		}
		if strings.Join(strings.Fields(strings.TrimPrefix(line, "--")), " ") == "atlas:txmode none" {
			return true
		}
	}
	return false
}

// ErrSchemaPerCompany is a database of the earlier layout, one schema per company: it is
// not migrated to the shared tables, it is made again
var ErrSchemaPerCompany = errors.New("the database has the layout of one schema per company " +
	"(public.schema_migrations): make it again, empty, for the shared tables by tenant_id")

// Migrate applies the migrations of db/migrations not applied yet, in the order of their
// versions, each in a transaction of its own (unless it says atlas:txmode none). One older
// than the newest applied is refused, as Atlas refuses it: rebase it with atlas migrate
// rebase.
func Migrate(ctx context.Context, conn interface {
	Exec(context.Context, string, ...any) (pgconn.CommandTag, error)
	Query(context.Context, string, ...any) (pgx.Rows, error)
	QueryRow(context.Context, string, ...any) pgx.Row
	Begin(context.Context) (pgx.Tx, error)
}) error {
	list, err := load()
	if err != nil {
		return err
	}
	if _, err := conn.Exec(ctx, "select pg_advisory_lock($1)", migrateLock); err != nil {
		return err
	}
	defer conn.Exec(context.WithoutCancel(ctx), "select pg_advisory_unlock($1)", migrateLock)
	var old bool
	if err := conn.QueryRow(ctx, "select to_regclass('public.schema_migrations') is not null").Scan(&old); err != nil {
		return err
	}
	if old {
		return ErrSchemaPerCompany
	}
	// Atlas writes the migrations for the schema public, without naming it (its dev database
	// is scoped to it, cmd/dev): they run with it as the search path, whatever the
	// connection's, which the pool gets back as it was
	if _, err := conn.Exec(ctx, "set search_path to public"); err != nil {
		return err
	}
	defer conn.Exec(context.WithoutCancel(ctx), "reset search_path")
	// The extensions and functions first (db/prelude.sql): the migrations use them
	if _, err := conn.Exec(ctx, db.Prelude); err != nil {
		// The user of the API creates the extensions (trusted ones) only with CREATE on the
		// database, as its owner (docker/init-prod.sh). A database it does not own: a
		// superuser creates them once, and then the prelude skips them (if not exists).
		if pgErr := (*pgconn.PgError)(nil); errors.As(err, &pgErr) && pgErr.Code == "42501" &&
			strings.Contains(pgErr.Message, "extension") {
			return fmt.Errorf("db/prelude.sql: %w; the user of the API does not own the database: "+
				"create the extensions once as a superuser (create extension if not exists pg_trgm; "+
				"create extension if not exists unaccent), or make it the owner "+
				"(alter database <name> owner to <user>); docs/01 §6", err)
		}
		return fmt.Errorf("db/prelude.sql: %w", err)
	}
	if _, err := conn.Exec(ctx, `create table if not exists public.migration (
		version varchar(14) primary key, name varchar(255) not null, applied_at timestamptz not null default now())`); err != nil {
		return err
	}
	// The table of before Atlas, numbered: its one migration is the baseline
	var numbered bool
	if err := conn.QueryRow(ctx, `select data_type = 'integer' from information_schema.columns
		where table_schema = 'public' and table_name = 'migration' and column_name = 'version'`).Scan(&numbered); err != nil {
		return err
	}
	if numbered {
		if _, err := conn.Exec(ctx, `alter table public.migration alter column version type varchar(14)
			using case when version = 1 then '`+baseline+`' else version::text end`); err != nil {
			return err
		}
	}
	rows, err := conn.Query(ctx, "select version from public.migration")
	if err != nil {
		return err
	}
	versions, err := pgx.CollectRows(rows, pgx.RowTo[string])
	if err != nil {
		return err
	}
	applied := map[string]bool{}
	newest := ""
	for _, v := range versions {
		applied[v] = true
		newest = max(newest, v)
	}
	for _, m := range list {
		if applied[m.version] {
			continue
		}
		if m.version < newest {
			return fmt.Errorf("migration %s: older than %s, applied already (atlas migrate rebase %s)", m.name, newest, m.version)
		}
		record := func(q interface {
			Exec(context.Context, string, ...any) (pgconn.CommandTag, error)
		}) error {
			if _, err := q.Exec(ctx, m.sql); err != nil {
				return err
			}
			_, err := q.Exec(ctx, "insert into public.migration (version, name) values ($1, $2)", m.version, m.name)
			return err
		}
		if m.tx {
			err = pgx.BeginFunc(ctx, conn, func(tx pgx.Tx) error { return record(tx) })
		} else {
			err = record(conn)
		}
		if err != nil {
			return fmt.Errorf("migration %s: %w", m.name, err)
		}
		slog.Info("Migrated", "migration", m.name)
	}
	// The tables as they are now under the row level security (security.go)
	return rowSecurity(ctx, conn)
}
