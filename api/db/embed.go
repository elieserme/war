// Package db holds the SQL of the API: the migrations (one directory, managed by Atlas:
// atlas.hcl) and the queries sqlc generates from.
package db

import (
	"context"
	"embed"
	"fmt"
	"io/fs"
	"sort"
	"strings"

	"github.com/jackc/pgx/v5"
)

// Privileged is what a superuser applies after the migrations (privileged.sql)
//
//go:embed privileged.sql
var Privileged string

// Migrations are migrations/*.sql, in the order of their names (a version, then the name)
//
//go:embed migrations/*.sql
var Migrations embed.FS

// Apply runs every migration on an empty database, each in its own transaction, as its
// owner. It is for the tests, which make a database per run: a real database is migrated
// by Atlas (atlas migrate apply), which records what it applied in atlas_schema_revisions.
func Apply(ctx context.Context, conn *pgx.Conn) error {
	entries, err := fs.ReadDir(Migrations, "migrations")
	if err != nil {
		return err
	}
	var names []string
	for _, e := range entries {
		if strings.HasSuffix(e.Name(), ".sql") {
			names = append(names, e.Name())
		}
	}
	sort.Strings(names)
	for _, name := range names {
		sql, err := fs.ReadFile(Migrations, "migrations/"+name)
		if err != nil {
			return err
		}
		if err := pgx.BeginFunc(ctx, conn, func(tx pgx.Tx) error {
			_, err := tx.Exec(ctx, string(sql))
			return err
		}); err != nil {
			return fmt.Errorf("migration %s: %w", name, err)
		}
	}
	return nil
}
