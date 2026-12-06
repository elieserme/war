package tenancy

import (
	"context"
	"fmt"
	"log/slog"
	"strconv"
	"time"

	"github.com/jackc/pgx/v5"

	"decisao/internal/core"
)

// The retention of companies: a company nobody got tokens for (signin, refresh,
// switch-tenant, accepting an invitation) for TENANT_INACTIVE_DAYS (90) is deleted with its
// records, its sessions, memberships, invitations and files. Its active owners are warned by
// e-mail 14 and 7 days before (days 76 and 83); any access cancels the countdown. Each step
// waits 7 days after the previous warning, so a job that was down never deletes a company
// whose owners were not warned in time. The users stay, also those left without a company.

// A company to warn or delete
type inactive struct {
	id, tradeName string
	lastAccess    time.Time
	warnings      int16
}

// Retain runs one pass of the retention at now: answers the companies warned and deleted.
// False locked when another replica runs it.
func Retain(ctx context.Context, app *core.App, now time.Time) (warned, deleted int, err error) {
	days := app.Settings.TenantInactiveDays
	day := 24 * time.Hour
	conn, err := app.DB.Acquire(ctx)
	if err != nil {
		return 0, 0, err
	}
	defer conn.Release()
	var locked bool
	if err := conn.QueryRow(ctx, "select pg_try_advisory_lock($1)", core.RetentionLock).Scan(&locked); err != nil || !locked {
		return 0, 0, err
	}
	defer conn.Exec(context.WithoutCancel(ctx), "select pg_advisory_unlock($1)", core.RetentionLock)
	// The first warning at days - 14; the second 7 days later; the deletion 7 days after that,
	// and never before days. A company that paid in the last 90 days is never deleted (10 §3.3).
	rows, err := conn.Query(ctx, `select id, trade_name, last_access_at, inactivity_warnings from public.company c
		where last_access_at < $1 and (inactivity_warnings = 0 or inactivity_warned_at <= $2) and not `+paid(3)+`
		order by last_access_at`, now.Add(-time.Duration(days-14)*day), now.Add(-7*day), now.Add(-90*day))
	if err != nil {
		return 0, 0, err
	}
	list, err := pgx.CollectRows(rows, func(row pgx.CollectableRow) (inactive, error) {
		var c inactive
		err := row.Scan(&c.id, &c.tradeName, &c.lastAccess, &c.warnings)
		return c, err
	})
	if err != nil {
		return 0, 0, err
	}
	for _, c := range list {
		idle := now.Sub(c.lastAccess)
		switch {
		case c.warnings >= 2 && idle >= time.Duration(days)*day:
			if err := DeleteCompany(ctx, app, c.id, now); err != nil {
				return warned, deleted, fmt.Errorf("deleting %s: %w", c.id, err)
			}
			deleted++
		case c.warnings < 2:
			if err := warn(ctx, app, c, now); err != nil {
				return warned, deleted, fmt.Errorf("warning %s: %w", c.id, err)
			}
			warned++
		}
	}
	return warned, deleted, nil
}

// warn e-mails the active owners of the company, unless it was used meanwhile
func warn(ctx context.Context, app *core.App, c inactive, now time.Time) error {
	tx, err := core.Begin(ctx, app, "", [16]byte{})
	if err != nil {
		return err
	}
	defer tx.Close()
	var last time.Time
	var warnings int16
	if err := tx.Row("select last_access_at, inactivity_warnings from public.company where id = $1 for update", c.id).
		Scan(&last, &warnings); err != nil {
		return core.DBErr(err)
	}
	if !last.Equal(c.lastAccess) || warnings != c.warnings {
		return nil
	}
	days := app.Settings.TenantInactiveDays
	// The deletion: days after the last access, and at least 7 days after this warning
	deleteAt := last.Add(time.Duration(days) * 24 * time.Hour)
	if warnings == 1 {
		if after := now.Add(7 * 24 * time.Hour); after.After(deleteAt) {
			deleteAt = after
		}
	} else if after := now.Add(14 * 24 * time.Hour); after.After(deleteAt) {
		deleteAt = after
	}
	left := int(deleteAt.Sub(now).Hours()/24 + 0.5)
	rows, err := tx.Query(tx.Ctx(), `select u.name, u.email from public.user_company uc join public.custom_user u on u.id = uc.user_id
		where uc.company_id = $1 and uc.status = 'active' and 'owner' = any(uc.roles) order by u.email`, c.id)
	if err != nil {
		return core.DBErr(err)
	}
	type owner struct{ name, email string }
	owners, err := pgx.CollectRows(rows, func(row pgx.CollectableRow) (owner, error) {
		var o owner
		return o, row.Scan(&o.name, &o.email)
	})
	if err != nil {
		return core.DBErr(err)
	}
	for _, o := range owners {
		if err := core.Enqueue(tx, c.id, o.email, "company_inactive", map[string]string{
			"name": o.name, "company": c.tradeName, "days": strconv.Itoa(left),
			"inactiveDays": strconv.Itoa(int(now.Sub(last).Hours() / 24)),
			"deleteOn":     deleteAt.In(time.FixedZone("BRT", -3*3600)).Format("02/01/2006"),
			"link":         app.Settings.WebURL,
		}); err != nil {
			return err
		}
	}
	if err := tx.X("update public.company set inactivity_warnings = $1, inactivity_warned_at = $2 where id = $3",
		warnings+1, now, c.id); err != nil {
		return err
	}
	slog.Info("Warned the owners of an inactive company", "company", c.id, "warning", warnings+1,
		"owners", len(owners), "deleteOn", deleteAt.Format(time.DateOnly))
	return tx.Commit()
}

// DeleteCompany removes the company, unless it was used meanwhile: every record (the
// cascades of tenant_id), its sessions, memberships, invitations and pending e-mails, then its files. Its
// users stay. It cannot be undone.
// paid is the condition of a company c that paid after the parameter $n
func paid(n int) string {
	return fmt.Sprintf("exists (select 1 from public.subscription s where s.company_id = c.id and s.last_paid_at > $%d)", n)
}

func DeleteCompany(ctx context.Context, app *core.App, company string, now time.Time) error {
	if err := core.CheckTenant(company); err != nil {
		return err
	}
	tx, err := core.Begin(ctx, app, "", [16]byte{})
	if err != nil {
		return err
	}
	defer tx.Close()
	var tradeName string
	var last *time.Time
	var warnings int16
	err = tx.Row("select trade_name, last_access_at, inactivity_warnings from public.company where id = $1 for update", company).
		Scan(&tradeName, &last, &warnings)
	if core.IsNoRows(err) {
		return nil
	}
	if err != nil {
		return core.DBErr(err)
	}
	days := time.Duration(app.Settings.TenantInactiveDays) * 24 * time.Hour
	if last != nil && now.Sub(*last) < days || warnings < 2 {
		return nil
	}
	var spared bool
	if err := tx.Row("select exists (select 1 from public.company c where c.id = $1 and "+paid(2)+")", company, now.Add(-90*24*time.Hour)).
		Scan(&spared); err != nil {
		return core.DBErr(err)
	}
	if spared {
		return nil
	}
	var usersLeft int
	if err := tx.Row(`select count(*) from public.user_company uc where uc.company_id = $1
		and not exists (select 1 from public.user_company o where o.user_id = uc.user_id and o.company_id <> $1)`, company).
		Scan(&usersLeft); err != nil {
		return core.DBErr(err)
	}
	for _, sql := range []string{
		"delete from public.refresh_token where company_id = $1",
		"delete from public.user_company where company_id = $1",
		"delete from public.invitation where company_id = $1",
		"delete from public.email_outbox where company_id = $1 and status = 'pending'",
		"update public.custom_user set last_tenant_id = null where last_tenant_id = $1",
	} {
		if err := tx.X(sql, company); err != nil {
			return err
		}
	}
	// Its rows in every company table go with it: tenant_id references company on delete cascade
	if err := tx.X("delete from public.company where id = $1", company); err != nil {
		return err
	}
	if err := tx.X(`insert into public.company_deletion (company_id, trade_name, last_access_at, deleted_at, users_left, files_deleted)
		values ($1, $2, $3, $4, $5, 0)`, company, tradeName, last, now, usersLeft); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	app.Accesses.Invalidate()
	// The files go after the commit: a failure leaves orphans behind, never the company
	files, err := app.Images.Storage.DeletePrefix(ctx, company+"/")
	if err != nil {
		slog.Warn("Could not delete all the files of a deleted company", "company", company, "error", err)
	}
	_ = app.DB.Global(ctx, func(q core.Querier) error {
		_, err := q.Exec(ctx, "update public.company_deletion set files_deleted = $1 where company_id = $2 and deleted_at = $3",
			files, company, now)
		return err
	})
	slog.Info("Deleted an inactive company", "company", company, "lastAccess", last, "usersLeft", usersLeft, "files", files)
	return nil
}
