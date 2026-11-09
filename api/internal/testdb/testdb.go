// Package testdb makes the database of a test run as production has it: the roles of
// docker/init.sql (decisao, the owner, which migrates; decisao_app, the API, granted the
// rows only, so the row level security always holds for it), the database, the
// migrations of db/migrations applied by the owner and db/privileged.sql by the superuser.
package testdb

import (
	"context"
	"fmt"
	"net/url"

	"github.com/jackc/pgx/v5"

	"decisao/db"
)

// The roles of the run (docker/init.sql), with the same password
const (
	Owner    = "decisao"
	App      = "decisao_app"
	password = "decisao"
)

// Grants are what the owner gives the role of the API on what it creates in public from
// then on (docker/init.sql, docker/init-prod.sh): the rows of the tables, the sequences.
// Never the DDL, the ownership or BYPASSRLS.
const Grants = `alter default privileges for role %[1]s in schema public
    grant select, insert, update, delete on tables to %[2]s;
alter default privileges for role %[1]s in schema public
    grant usage, select on sequences to %[2]s;`

// Prepare makes the database on the server of adminURL (a superuser) and answers the URLs of
// the owner and of the API to it
func Prepare(ctx context.Context, adminURL, database string) (ownerURL, appURL string, err error) {
	root, err := pgx.Connect(ctx, adminURL)
	if err != nil {
		return "", "", err
	}
	defer root.Close(ctx)
	for _, role := range []string{Owner, App} {
		var exists bool
		if err := root.QueryRow(ctx, "select exists (select 1 from pg_roles where rolname = $1)", role).Scan(&exists); err != nil {
			return "", "", err
		}
		if !exists {
			if _, err := root.Exec(ctx, fmt.Sprintf("create role %s login password '%s' nosuperuser nobypassrls", role, password)); err != nil {
				return "", "", err
			}
		}
	}
	if _, err := root.Exec(ctx, "drop database if exists "+database+" with (force)"); err != nil {
		return "", "", err
	}
	if _, err := root.Exec(ctx, "create database "+database+" owner "+Owner); err != nil {
		return "", "", err
	}
	ownerURL, appURL = withDatabase(adminURL, database, Owner), withDatabase(adminURL, database, App)
	owner, err := pgx.Connect(ctx, ownerURL)
	if err != nil {
		return "", "", err
	}
	defer owner.Close(ctx)
	if _, err := owner.Exec(ctx, fmt.Sprintf(Grants, Owner, App)); err != nil {
		return "", "", err
	}
	if err := db.Apply(ctx, owner); err != nil {
		return "", "", err
	}
	// What only a superuser does, on the new database (decisao privileged)
	privileged, err := pgx.Connect(ctx, withDatabase(adminURL, database, ""))
	if err != nil {
		return "", "", err
	}
	defer privileged.Close(ctx)
	if _, err := privileged.Exec(ctx, db.Privileged); err != nil {
		return "", "", err
	}
	return ownerURL, appURL, nil
}

// withDatabase is the URL to the database as the role, or as the user of raw when role is
// empty
func withDatabase(raw, database, role string) string {
	u, err := url.Parse(raw)
	if err != nil {
		panic(err)
	}
	u.Path = "/" + database
	if role != "" {
		u.User = url.UserPassword(role, password)
	}
	return u.String()
}
