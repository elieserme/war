// Package db holds the SQL of the API: the migrations of its one schema (public), the
// global tables and the tables of the companies by tenant_id, and the queries sqlc generates
// from.
package db

import "embed"

// Migrations are migrations/*.sql, applied in the order of their numbers
//
//go:embed migrations/*.sql
var Migrations embed.FS
