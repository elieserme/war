// Package server builds the API: the services of App, the routes of every module on fiber,
// the middleware of the contract (request id, problems, CORS, compression, body limit) and
// the background jobs.
package server

import (
	"context"
	"fmt"
	"log/slog"
	"strings"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/gofiber/fiber/v3/middleware/compress"
	"github.com/gofiber/fiber/v3/middleware/cors"

	"decisao/internal/auth"
	"decisao/internal/core"
	"decisao/internal/dashboard"
	"decisao/internal/docs"
	"decisao/internal/finance"
	"decisao/internal/purchases"
	"decisao/internal/registers"
	"decisao/internal/reports"
	"decisao/internal/sales"
	"decisao/internal/serviceorders"
	"decisao/internal/stock"
	"decisao/internal/tenancy"
	"decisao/internal/users"
	"decisao/internal/util"
)

// Build makes the services of the API on an open pool
func Build(s *core.Settings, db *core.DB) (*core.App, error) {
	var storage core.Storage
	if s.StorageBackend == "memory" {
		storage = core.NewMemoryStorage()
	} else {
		s3, err := core.NewS3Storage(s)
		if err != nil {
			return nil, err
		}
		storage = s3
	}
	var mailer core.Mailer
	if s.MailMock {
		mailer = &core.MockMailer{}
	} else {
		smtp, err := core.NewSMTPMailer(s)
		if err != nil {
			return nil, err
		}
		mailer = smtp
	}
	jwt, err := core.NewJWT(s)
	if err != nil {
		return nil, err
	}
	return &core.App{Settings: s, DB: db, JWT: jwt, Passwords: core.NewPasswords(s.PasswordHashMaxConcurrent),
		Accesses: core.NewAccesses(), Images: core.NewImages(storage, s), Mailer: mailer,
		WriteSlots: core.NewWriteSlots(s.TenantWriteMaxConcurrent, s.DatabaseAcquisitionTimeout)}, nil
}

// Sync brings the catalog of permissions in step with the code, at every start. The schema
// is not the API's to change: Atlas migrates it (db/migrations, atlas.hcl) before the API
// starts, as the owner of the database.
func Sync(ctx context.Context, app *core.App) error {
	if err := auth.SyncPermissions(ctx, app); err != nil {
		return fmt.Errorf("permissions: %w", err)
	}
	return nil
}

var exposed = []string{"Link", "X-Total-Count", "X-Request-Id", "Content-Disposition", "Retry-After"}

// App is the HTTP API
func App(app *core.App) *fiber.App {
	s := app.Settings
	e := fiber.New(fiber.Config{
		AppName:      "decisao",
		ErrorHandler: core.ErrorHandler,
		BodyLimit:    int(s.MaxBodyBytes),
		// Streamed bodies: the limit is enforced in the handlers (core.ReadBody), not by
		// the server. fasthttp with a server limit stops reading at the first byte past it
		// and answers at once, and a client still sending its upload loses the connection
		// (reset) without ever reading the 413; reading up to the limit as echo did gives
		// the client the time to finish writing and keeps the 413 it expects (02 §8.2)
		StreamRequestBody: true,
	})
	e.Use(requests, core.RequestID, recovered, core.Domain(s.APIDomains))
	if s.TLSCertFile != "" {
		e.Use(hsts)
	}
	if s.CORSEnabled {
		var origins []string
		for _, url := range []string{s.AdminURL, s.WebURL} {
			if url = strings.TrimRight(url, "/"); url != "" {
				origins = append(origins, url)
			}
		}
		e.Use(cors.New(cors.Config{AllowOrigins: origins,
			AllowMethods:     []string{"GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS"},
			AllowCredentials: true, ExposeHeaders: exposed}))
	}
	// A PDF is compressed already (02 §17.3): the reports asked as PDF go as they are. Level 1
	// (BestSpeed): the default 6 cost up to a quarter of the CPU of a read and ~1 MB per writer.
	// From 1 KiB: below it the Huffman tables of each response cost more than the bytes saved
	e.Use(compress.New(compress.Config{Level: compress.LevelBestSpeed, Next: skipCompressed}))
	auth.Routes(app, e)
	users.Routes(app, e)
	registers.Routes(app, e)
	stock.Routes(app, e)
	finance.Routes(app, e)
	purchases.Routes(app, e)
	sales.Routes(app, e)
	serviceorders.Routes(app, e)
	reports.Routes(app, e)
	dashboard.Routes(app, e)
	docs.Routes(e)
	util.Routes(app, util.NewLookups(s), e)
	health(app, e)
	return e
}

// skipCompressed is the gzip skipper: a report asked as PDF travels as it is
func skipCompressed(c fiber.Ctx) bool {
	return strings.HasPrefix(c.Path(), "/v1/reports/") &&
		(c.Query("format") == "pdf" || strings.Contains(c.Get("Accept"), "application/pdf"))
}

// recovered answers a panic as 500, with its request id
func recovered(c fiber.Ctx) (err error) {
	defer func() {
		if r := recover(); r != nil {
			err = core.Internalf("panic: %v", r)
		}
	}()
	return c.Next()
}

// requests logs each request with its status and time
func requests(c fiber.Ctx) error {
	start := time.Now()
	err := c.Next()
	status := c.Response().StatusCode()
	slog.Debug("request", "method", c.Method(), "path", c.Path(), "status", status,
		"ms", time.Since(start).Milliseconds(), "requestId", c.GetRespHeader("X-Request-Id"))
	return err
}

// health: live always answers UP; ready (and the whole /health) also asks the database
func health(app *core.App, e *fiber.App) {
	live := func(c fiber.Ctx) error {
		return core.OK(c, core.Obj("status", "UP", "checks", []any{}))
	}
	ready := func(c fiber.Ctx) error {
		ctx, cancel := context.WithTimeout(c.Context(), 5*time.Second)
		defer cancel()
		_, err := app.DB.Pool.Exec(ctx, "select 1")
		status, code := "UP", 200
		if err != nil {
			status, code = "DOWN", 503
		}
		return core.JSONStatus(c, code, core.Obj("status", status,
			"checks", []any{core.Obj("name", "Database connections health check", "status", status)}))
	}
	e.Get("/health", ready)
	e.Get("/health/live", live)
	e.Get("/health/ready", ready)
}

// Jobs are the background jobs of every replica: the e-mail outbox every 10 s, the cleanup
// of expired tokens and the retention of inactive companies every hour. Advisory locks keep
// a job to one replica at a time.
func Jobs(ctx context.Context, app *core.App) {
	every := func(period time.Duration, name string, job func() error) {
		go func() {
			tick := time.NewTicker(period)
			defer tick.Stop()
			for {
				if err := job(); err != nil {
					slog.Warn(name, "error", err)
				}
				select {
				case <-ctx.Done():
					return
				case <-tick.C:
				}
			}
		}()
	}
	every(10*time.Second, "E-mail outbox", func() error {
		_, err := core.SendPending(ctx, app.DB, app.Mailer)
		return err
	})
	every(time.Hour, "Cleanup", func() error {
		_, err := core.Cleanup(ctx, app.DB)
		return err
	})
	every(time.Hour, "Quote expiry", func() error {
		_, err := sales.ExpireQuotes(ctx, app.DB)
		return err
	})
	if app.Settings.TenantRetentionEnable {
		every(time.Hour, "Company retention", func() error {
			_, _, err := tenancy.Retain(ctx, app, core.Now())
			return err
		})
	}
}
