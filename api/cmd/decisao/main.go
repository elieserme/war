// The decisao.net API in Go on fiber; the companies share the tables of PostgreSQL under row
// level security
package main

import (
	"context"
	"crypto/tls"
	"fmt"
	"log/slog"
	"net"
	"os"
	"os/signal"
	"strings"
	"syscall"
	"time"

	"github.com/gofiber/fiber/v3"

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
	e := server.App(app)
	listener, err := net.Listen("tcp", fmt.Sprintf(":%d", settings.Port))
	if err != nil {
		return fmt.Errorf("listen: %w", err)
	}
	defer listener.Close()
	var tlsConfig *tls.Config
	if settings.TLSCertFile != "" {
		if tlsConfig, err = server.TLSConfig(settings); err != nil {
			return err
		}
		listener = tls.NewListener(listener, tlsConfig)
	}
	slog.Info("Listening", "port", settings.Port, "tls", tlsConfig != nil)
	// Ctrl+C, or the SIGTERM of docker stop: the requests in flight finish first
	return e.Listener(listener, fiber.ListenConfig{
		GracefulContext:       ctx,
		ShutdownTimeout:       30 * time.Second,
		DisableStartupMessage: true,
	})
}
