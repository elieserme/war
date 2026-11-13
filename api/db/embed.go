// Package db holds the SQL of the API: the migrations of the global tables (public), the
// migrations of the schema of each company (tenant), and the queries sqlc generates from.
package db

import "embed"

// Migrations are migrations/public/*.sql and migrations/tenant/*.sql, applied in the order
// of their names
//
//go:embed migrations/public/*.sql migrations/tenant/*.sql
var Migrations embed.FS
