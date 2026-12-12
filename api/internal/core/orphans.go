package core

import (
	"context"
	"log/slog"
	"strings"
	"time"

	"github.com/jackc/pgx/v5"
)

// The cleanup of the storage (02 §9.5): once a day, the objects no row refers to any more are
// deleted. A failed delete after a commit (Images.Delete only logs it), an upload whose
// transaction failed after the request was cut, a removed user's avatar: they all leave files
// behind.
//
// What counts as a reference: every column that keeps a key (and the thumbnail of each), and
// every text of the snapshot of a record in the trash (a DEL revision), so restoring it finds its
// image. Only the prefixes whose owner is known are touched: a company that still exists
// ({cnpj}/...), the users' avatars (users/...) and the platform's fiscal documents
// (platform/...). The files of a company that was removed go with it (tenancy.Retain), and a
// prefix nobody knows is left alone.

const (
	// StorageLock is the advisory lock of the cleanup of the storage
	StorageLock = 1_007
	// OrphanAge: a younger object may belong to an upload whose transaction has not committed
	OrphanAge = 24 * time.Hour
	// A group whose unreferenced objects pass this share of its files (and orphanGuardMin of
	// them) is left alone and logged: a fault in the references must never empty a bucket
	orphanGuardShare = 0.5
	orphanGuardMin   = 20
)

// OrphanReport is what one run of the cleanup saw and did
type OrphanReport struct {
	// Objects listed under the known prefixes
	Listed int
	// Unreferenced objects older than OrphanAge, deleted
	Deleted int
	// Unreferenced objects of the groups the guard held back
	Held int
	// Objects under a prefix whose owner is not known (left alone)
	Unknown int
}

// globalReferencesSQL is every key of the global tables
const globalReferencesSQL = `select k from (
	select logo_path as k from company
	union all select avatar_path from custom_user
	union all select xml_path from platform_fiscal_document
	union all select pdf_path from platform_fiscal_document
	union all select storage_key from support_attachment
) refs where k is not null`

// companyReferencesSQL is every key of the company's tables, then the texts with a slash of the
// snapshots of its deleted records (the trash)
const companyReferencesSQL = `select k from (
	select path as k from attachment where tenant_id = $1
	union all select thumb_path from attachment where tenant_id = $1
	union all select xml_path from fiscal_document where tenant_id = $1
	union all select pdf_path from fiscal_document where tenant_id = $1
	union all select xml_path from fiscal_event where tenant_id = $1
	union all select pdf_path from fiscal_event where tenant_id = $1
	union all select image_path from product where tenant_id = $1
	union all select image_path from product_category where tenant_id = $1
	union all select image_path from store where tenant_id = $1
	union all select path from product_image where tenant_id = $1
	union all select customer_signature_path from service_order where tenant_id = $1
	union all select technician_signature_path from service_order where tenant_id = $1
	union all select v #>> '{}' from audit_record r, jsonb_path_query(r.data, 'strict $.**') v
		where r.tenant_id = $1 and r.rev_type = 2 and jsonb_typeof(v) = 'string' and (v #>> '{}') like '%/%'
) refs where k is not null`

// collect adds the keys of the rows (and the thumbnail of each) to the set
func collect(rows pgx.Rows, referenced map[string]bool) error {
	defer rows.Close()
	for rows.Next() {
		var key string
		if err := rows.Scan(&key); err != nil {
			return err
		}
		referenced[key] = true
		referenced[ThumbnailKey(key)] = true
	}
	return rows.Err()
}

// DeleteOrphans runs the cleanup; false when another replica holds the lock
func DeleteOrphans(ctx context.Context, app *App, now time.Time) (OrphanReport, bool, error) {
	var report OrphanReport
	conn, err := app.DB.Acquire(ctx)
	if err != nil {
		return report, false, err
	}
	defer conn.Release()
	tx, err := conn.Begin(ctx)
	if err != nil {
		return report, false, err
	}
	defer tx.Rollback(ctx)
	var locked bool
	if err := tx.QueryRow(ctx, "select pg_try_advisory_xact_lock($1)", StorageLock).Scan(&locked); err != nil || !locked {
		return report, false, err
	}
	// The objects are listed before the references are read: an object written in between is
	// younger than OrphanAge, and one referenced in between is seen as referenced
	type object struct {
		key      string
		modified time.Time
	}
	companies := map[string]bool{}
	rows, err := tx.Query(ctx, "select id from company")
	if err != nil {
		return report, true, err
	}
	for rows.Next() {
		var id string
		if err := rows.Scan(&id); err != nil {
			rows.Close()
			return report, true, err
		}
		companies[id] = true
	}
	rows.Close()
	if err := rows.Err(); err != nil {
		return report, true, err
	}
	groups := map[string][]object{}
	err = app.Images.Storage.List(ctx, "", func(key string, modified time.Time) error {
		owner, _, found := strings.Cut(key, "/")
		if !found || !(companies[owner] || owner == "users" || owner == "platform") {
			report.Unknown++
			return nil
		}
		report.Listed++
		groups[owner] = append(groups[owner], object{key, modified})
		return nil
	})
	if err != nil {
		return report, true, err
	}
	// The global tables, then each company with files, in its own context
	referenced := map[string]bool{}
	rows, err = tx.Query(ctx, globalReferencesSQL)
	if err != nil {
		return report, true, err
	}
	if err := collect(rows, referenced); err != nil {
		return report, true, err
	}
	for owner := range groups {
		if !companies[owner] {
			continue
		}
		err := app.DB.Read(ctx, owner, func(q Querier) error {
			rows, err := q.Query(ctx, companyReferencesSQL, q.TenantID())
			if err != nil {
				return err
			}
			return collect(rows, referenced)
		})
		if err != nil {
			return report, true, err
		}
	}
	cutoff := now.Add(-OrphanAge)
	for owner, objects := range groups {
		var orphans []string
		for _, o := range objects {
			if !referenced[o.key] && o.modified.Before(cutoff) {
				orphans = append(orphans, o.key)
			}
		}
		if len(orphans) >= orphanGuardMin && float64(len(orphans)) > orphanGuardShare*float64(len(objects)) {
			slog.Warn("Storage cleanup held back: too many unreferenced files", "owner", owner,
				"orphans", len(orphans), "files", len(objects))
			report.Held += len(orphans)
			continue
		}
		for _, key := range orphans {
			if err := app.Images.Storage.Delete(ctx, key); err != nil {
				return report, true, err
			}
			report.Deleted++
		}
	}
	if report.Deleted > 0 || report.Held > 0 {
		slog.Info("Storage cleanup", "listed", report.Listed, "deleted", report.Deleted, "held", report.Held, "unknown", report.Unknown)
	}
	return report, true, tx.Commit(ctx)
}
