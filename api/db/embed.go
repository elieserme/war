// Package db holds the SQL of the API: its one schema (public), with the global tables and
// the tables of the companies by tenant_id; the migrations Atlas writes from it; the
// extensions and functions it needs first (prelude.sql); and the queries sqlc generates from.
package db

import "embed"

// Schema is schema.sql, the source of truth of the tables, their constraints and indexes:
// the migrations are diffed from it by Atlas (atlas.hcl), never written by hand first. It
// runs on a database that has Prelude.
//
//go:embed schema.sql
var Schema string

// Prelude is prelude.sql: the extensions and functions of the schema, which the free Atlas
// does not diff. Idempotent, it is applied before the migrations at every start, and before
// Schema wherever Schema runs.
//
//go:embed prelude.sql
var Prelude string

// Security is security.sql: the row level security of the company tables and the grants of
// their role, applied after the migrations at every start (internal/tenancy/security.go)
//
//go:embed security.sql
var Security string

// Privileged is privileged.sql: the role of the companies and the LEAKPROOF of the searches,
// what only a superuser does (run by the API when it is one, and by the tests' setup)
//
//go:embed privileged.sql
var Privileged string

// Migrations are migrations/*.sql, in the order of their versions (the timestamp their name
// starts with), and migrations/atlas.sum, the hash of the directory Atlas keeps
//
//go:embed migrations/*.sql migrations/atlas.sum
var Migrations embed.FS
