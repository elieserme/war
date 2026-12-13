// The decisao.net API in Go on fiber, the companies in shared tables by tenant_id
package main

import (
	"context"
	"fmt"
	"log/slog"
	"os"
	"os/signal"
	"strings"
	"syscall"
	"time"

	"decisao/internal/core"
	"decisao/internal/server"
	"decisao/internal/syncer"
)

func main() {
	tuneGC()
	level := slog.LevelInfo
	if strings.EqualFold(os.Getenv("LOG_LEVEL"), "debug") {
		level = slog.LevelDebug
	}
	slog.SetDefault(slog.New(slog.NewTextHandler(os.Stderr, &slog.HandlerOptions{Level: level})))
	if len(os.Args) > 1 && os.Args[1] == "seed-demo" {
		if err := seedDemo(os.Args[2:]); err != nil {
			fmt.Fprintln(os.Stderr, "seed-demo:", err)
			os.Exit(1)
		}
		return
	}
	if len(os.Args) > 1 && os.Args[1] == "platform-operator" {
		if err := platformOperator(os.Args[2:]); err != nil {
			fmt.Fprintln(os.Stderr, "platform-operator:", err)
			os.Exit(1)
		}
		return
	}
	if err := run(); err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}

func run() error {
	settings, err := core.SettingsFromEnv()
	if err != nil {
		return err
	}
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	db, err := core.Connect(ctx, settings)
	if err != nil {
		return err
	}
	defer db.Pool.Close()
	app, err := server.Build(settings, db)
	if err != nil {
		return err
	}
	if settings.MigrateAtStart {
		if err := server.Migrate(ctx, app); err != nil {
			return err
		}
	}
	var waitJobs func()
	if settings.JobsEnabled {
		waitJobs = server.Jobs(ctx, app)
	}
	// The access cache hears the other replicas until the very end, the drain included
	listening, stopListening := context.WithCancel(context.Background())
	defer stopListening()
	app.Accesses.Listen(listening, app.DB)
	// The changes of every replica, for the event streams of the sync open here
	app.Changes.Listen(listening, app.DB)
	// The silent push to the phones of the companies whose data changed (docs/13 §3.4)
	if pusher := syncer.NewPusher(app); pusher != nil {
		pusher.Start(listening)
	}
	// /metrics on the internal listener, when METRICS_ADDR is set (02 §13)
	server.ServeMetrics(listening, settings.MetricsAddr, db.Pool)
	api := server.Fiber(app)
	listener, err := server.Listen(settings, "")
	if err != nil {
		return err
	}
	failed := make(chan error, 1)
	go func() {
		slog.Info("Listening", "port", settings.Port, "tls", settings.TLSCertFile != "")
		if err := server.Serve(api, listener); err != nil {
			failed <- err
		}
	}()
	select {
	case err := <-failed:
		return fmt.Errorf("listen: %w", err)
	case <-ctx.Done():
	}
	// Behind the proxy of the replicas (Caddy, docker-compose.prod.yml): /health/ready answers
	// 503 while this one still serves, until the proxy has taken it out of the rotation
	// The event streams end first: their clients connect again, to a replica that stays
	app.Changes.Close()
	if settings.ShutdownDelay > 0 {
		app.Draining.Store(true)
		slog.Info("Draining", "for", settings.ShutdownDelay.String())
		time.Sleep(settings.ShutdownDelay)
	}
	// Ctrl+C, or the SIGTERM of docker stop: the requests in flight finish first
	slog.Info("Stopping")
	shutdown, cancel := context.WithTimeout(context.Background(), 30*time.Second)
	defer cancel()
	err = api.ShutdownWithContext(shutdown)
	if waitJobs != nil {
		waitJobs()
	}
	return err
}
