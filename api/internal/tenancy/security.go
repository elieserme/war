package tenancy

import (
	"context"
	"fmt"
	"log/slog"

	"github.com/jackc/pgx/v5"
	"github.com/jackc/pgx/v5/pgconn"

	"decisao/db"
	"decisao/internal/core"
)

// rowSecurity puts the company tables under the row level security (db/security.sql, 02 §6.1),
// after the migrations and under their lock. The role of the companies (core.TenantRole) and
// the LEAKPROOF of the searches need a superuser (db/privileged.sql): run here when the API
// connects as one (dev); otherwise made once by a superuser, and the API refuses to start
// without the role and warns without the LEAKPROOF.
func rowSecurity(ctx context.Context, conn interface {
	Exec(context.Context, string, ...any) (pgconn.CommandTag, error)
	QueryRow(context.Context, string, ...any) pgx.Row
}) error {
	var super bool
	if err := conn.QueryRow(ctx, "select rolsuper from pg_roles where rolname = current_user").Scan(&super); err != nil {
		return err
	}
	if super {
		if _, err := conn.Exec(ctx, db.Privileged); err != nil {
			return fmt.Errorf("db/privileged.sql: %w", err)
		}
	} else {
		var member bool
		if err := conn.QueryRow(ctx, `select exists (select 1 from pg_roles where rolname = $1)
			and pg_has_role(current_user, (select oid from pg_roles where rolname = $1), 'MEMBER')`,
			core.TenantRole).Scan(&member); err != nil {
			return err
		}
		if !member {
			return fmt.Errorf("the role %s of the row level security is missing, or the user of the API is "+
				"not a member of it: run db/privileged.sql once as a superuser (psql -d <the database> "+
				"-f db/privileged.sql); docs/02 §6.1", core.TenantRole)
		}
	}
	if _, err := conn.Exec(ctx, db.Security); err != nil {
		return fmt.Errorf("db/security.sql: %w", err)
	}
	var leakproof bool
	if err := conn.QueryRow(ctx, `select count(*) = 2 and bool_and(proleakproof) from pg_proc
		where oid in (to_regprocedure('public.search_text(text)'), to_regprocedure('pg_catalog.textlike(text, text)'))`).Scan(&leakproof); err != nil {
		return err
	}
	if !leakproof {
		slog.Warn("The searches are not LEAKPROOF: under the row level security they read every row of the " +
			"company instead of their indexes. Run db/privileged.sql once as a superuser (docs/02 §6.1).")
	}
	return nil
}
