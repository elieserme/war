package core

import (
	"context"
	"errors"
	"log/slog"
	"strings"
	"time"

	"github.com/jackc/pgx/v5"
)

// The replicas of the API (docker-compose.prod.yml: api and api-2 behind Caddy) share the
// invalidations of the access cache through Postgres. Invalidate sends NOTIFY decisao_access
// with the id of its instance, after the commit of the change, so whoever reads again finds
// the new rows; Listen, on a connection of its own (not one of the pool), clears the cache when
// another instance sends one. A lost connection clears it as well (a notification may have
// been missed meanwhile) and is opened again a second later.

const accessChannel = "decisao_access"

func (a *Accesses) publish(tenant string) {
	db := a.db.Load()
	if db == nil {
		return
	}
	payload := a.instance
	if tenant != "" {
		payload = a.instance + "|" + tenant
	}
	ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second)
	defer cancel()
	if _, err := db.Pool.Exec(ctx, "select pg_notify($1, $2)", accessChannel, payload); err != nil {
		// The other replicas catch up when their entries expire (60 s)
		slog.Warn("Access cache: the other replicas were not told", "error", err)
	}
}

// Listen takes the invalidations of the other replicas until ctx ends, and sends this
// instance's to them
func (a *Accesses) Listen(ctx context.Context, db *DB) {
	a.db.Store(db)
	go func() {
		for {
			err := a.listen(ctx, db)
			a.clear()
			if ctx.Err() != nil {
				return
			}
			slog.Warn("Access cache: listening to the other replicas again", "error", err)
			select {
			case <-ctx.Done():
				return
			case <-time.After(time.Second):
			}
		}
	}()
}

func (a *Accesses) listen(ctx context.Context, db *DB) error {
	conn, err := pgx.ConnectConfig(ctx, db.Pool.Config().ConnConfig.Copy())
	if err != nil {
		return err
	}
	defer conn.Close(context.WithoutCancel(ctx))
	if _, err := conn.Exec(ctx, "listen "+accessChannel); err != nil {
		return err
	}
	// What changed while nobody here listened
	a.clear()
	for {
		notification, err := conn.WaitForNotification(ctx)
		if err != nil {
			if ctx.Err() != nil {
				return nil
			}
			return errors.Join(errors.New("the connection was lost"), err)
		}
		sender, tenant, hasTenant := strings.Cut(notification.Payload, "|")
		if sender != a.instance {
			if hasTenant && tenant != "" {
				a.clearTenant(tenant)
			} else {
				a.clear()
			}
		}
	}
}
