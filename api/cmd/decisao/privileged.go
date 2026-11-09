package main

import (
	"context"
	"errors"
	"log/slog"
	"os"
	"time"

	"github.com/jackc/pgx/v5"

	"decisao/db"
)

// privileged is the privileged command: db/privileged.sql applied as the superuser of
// DATABASE_ADMIN_URL, after the migrations (the migrate service of the compose files)
func privileged() error {
	url := os.Getenv("DATABASE_ADMIN_URL")
	if url == "" {
		return errors.New("set DATABASE_ADMIN_URL to a superuser of the database of the API")
	}
	ctx, cancel := context.WithTimeout(context.Background(), time.Minute)
	defer cancel()
	conn, err := pgx.Connect(ctx, url)
	if err != nil {
		return err
	}
	defer conn.Close(ctx)
	if err := pgx.BeginFunc(ctx, conn, func(tx pgx.Tx) error {
		_, err := tx.Exec(ctx, db.Privileged)
		return err
	}); err != nil {
		return err
	}
	slog.Info("Privileged statements applied")
	return nil
}
