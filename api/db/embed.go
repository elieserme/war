// Package db holds the SQL of the API: its one schema (public), with the global tables and
// the tables of the companies by tenant_id; the migrations Atlas writes from it; and the
// queries sqlc generates from.
package db

import "embed"

// Schema is schema.sql, the source of truth of the schema: the migrations are diffed from it
// by Atlas (atlas.hcl), never written by hand first
//
//go:embed schema.sql
var Schema string

// Migrations are migrations/*.sql, in the order of their versions (the timestamp their name
// starts with), and migrations/atlas.sum, the hash of the directory Atlas keeps
//
//go:embed migrations/*.sql migrations/atlas.sum
var Migrations embed.FS
