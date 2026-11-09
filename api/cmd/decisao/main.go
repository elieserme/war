// The decisao.net API in Go on echo; the companies share the tables of PostgreSQL under row
// level security
package main

import (
	"context"
	"errors"
	"fmt"
	"log/slog"
	"net"
	"net/http"
	"os"
	"os/signal"
	"strings"
	"syscall"
	"time"

	"decisao/internal/core"
	"decisao/internal/server"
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
	if len(os.Args) > 1 && os.Args[1] == "privileged" {
		if err := privileged(); err != nil {
			fmt.Fprintln(os.Stderr, "privileged:", err)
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
	if err := server.Sync(ctx, app); err != nil {
		return err
	}
	if settings.JobsEnabled {
		server.Jobs(ctx, app)
	}
	e := server.Echo(app)
	httpServer, err := server.HTTPServer(settings, e)
	if err != nil {
		return err
	}
	listener, err := net.Listen("tcp", httpServer.Addr)
	if err != nil {
		return fmt.Errorf("listen: %w", err)
	}
	failed := make(chan error, 1)
	go func() {
		slog.Info("Listening", "port", settings.Port, "tls", httpServer.TLSConfig != nil)
		if err := server.Serve(httpServer, listener); err != nil && !errors.Is(err, http.ErrServerClosed) {
			failed <- err
		}
	}()
	select {
	case err := <-failed:
		return fmt.Errorf("listen: %w", err)
	case <-ctx.Done():
	}
	// Ctrl+C, or the SIGTERM of docker stop: the requests in flight finish first
	slog.Info("Stopping")
	shutdown, cancel := context.WithTimeout(context.Background(), 30*time.Second)
	defer cancel()
	return httpServer.Shutdown(shutdown)
}
