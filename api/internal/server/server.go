// Package server builds the API: the services of App, the routes of every module on echo,
// the middleware of the contract (request id, problems, CORS, compression, body limit) and
// the background jobs.
package server

import (
	"compress/gzip"
	"context"
	"fmt"
	"log/slog"
	"net/http"
	"strings"
	"time"

	"github.com/danielgtaylor/huma/v2"
	"github.com/labstack/echo/v5"
	"github.com/labstack/echo/v5/middleware"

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

// Echo is the HTTP API
func Echo(app *core.App) *echo.Echo {
	s := app.Settings
	e := echo.NewWithConfig(echo.Config{Logger: slog.Default(), HTTPErrorHandler: core.ErrorHandler})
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
		e.Use(middleware.CORSWithConfig(middleware.CORSConfig{AllowOrigins: origins,
			AllowMethods: []string{http.MethodGet, http.MethodPost, http.MethodPut, http.MethodPatch,
				http.MethodDelete, http.MethodOptions},
			AllowCredentials: true, ExposeHeaders: exposed}))
	}
	// A PDF is compressed already (02 §17.3): the reports asked as PDF go as they are. Level 1
	// (BestSpeed): the default 6 cost up to a quarter of the CPU of a read and ~1 MB per writer.
	// From 1 KiB: below it the Huffman tables of each response cost more than the bytes saved
	e.Use(middleware.GzipWithConfig(middleware.GzipConfig{Level: gzip.BestSpeed, MinLength: 1024, Skipper: func(c *echo.Context) bool {
		r := c.Request()
		return strings.HasPrefix(r.URL.Path, "/v1/reports/") &&
			(r.URL.Query().Get("format") == "pdf" || strings.Contains(r.Header.Get("Accept"), "application/pdf"))
	}}))
	e.Use(middleware.BodyLimit(s.MaxBodyBytes))
	// Every operation is huma's (02 §15); echo serves the document, the 404 and the middlewares
	api := core.NewAPI(e)
	v1 := core.Group(app, api)
	auth.Routes(app, v1)
	users.Routes(app, v1)
	registers.Routes(app, v1)
	stock.Routes(app, v1)
	finance.Routes(app, v1)
	purchases.Routes(app, v1)
	sales.Routes(app, v1)
	serviceorders.Routes(app, v1)
	reports.Routes(app, v1)
	dashboard.Routes(app, v1)
	util.Routes(util.NewLookups(s), v1)
	health(app, v1)
	core.Seal(api)
	docs.Register(e, api)
	return e
}

// recovered answers a panic as 500, with its request id
func recovered(next echo.HandlerFunc) echo.HandlerFunc {
	return func(c *echo.Context) (err error) {
		defer func() {
			if r := recover(); r != nil {
				err = core.Internalf("panic: %v", r)
			}
		}()
		return next(c)
	}
}

// requests logs each request with its status and time
func requests(next echo.HandlerFunc) echo.HandlerFunc {
	return func(c *echo.Context) error {
		start := time.Now()
		err := next(c)
		if err != nil {
			core.ErrorHandler(c, err)
		}
		r := c.Request()
		status := 0
		if response, unwrapErr := echo.UnwrapResponse(c.Response()); unwrapErr == nil {
			status = response.Status
		}
		slog.Debug("request", "method", r.Method, "path", r.URL.Path, "status", status,
			"ms", time.Since(start).Milliseconds(), "requestId", c.Response().Header().Get("X-Request-Id"))
		return nil
	}
}

// Check is a check of the health of the API
type Check struct {
	Name   string `json:"name" example:"Database connections health check"`
	Status string `json:"status" enum:"UP,DOWN"`
}

// Health is the answer of the health checks
type Health struct {
	Status string  `json:"status" enum:"UP,DOWN"`
	Checks []Check `json:"checks"`
}

type healthOutput struct {
	Status int
	Body   Health
}

// health: live always answers UP; ready (and the whole /health) also asks the database
func health(app *core.App, api huma.API) {
	ready := func(ctx context.Context, _ *struct{}) (*healthOutput, error) {
		ctx, cancel := context.WithTimeout(ctx, 5*time.Second)
		defer cancel()
		status, code := "UP", http.StatusOK
		if _, err := app.DB.Pool.Exec(ctx, "select 1"); err != nil {
			status, code = "DOWN", http.StatusServiceUnavailable
		}
		return &healthOutput{Status: code, Body: Health{Status: status,
			Checks: []Check{{Name: "Database connections health check", Status: status}}}}, nil
	}
	doc := func(id, summary string) func(*huma.Operation) {
		return func(o *huma.Operation) {
			o.OperationID, o.Summary, o.Tags = id, summary, []string{"Saúde"}
			o.Responses = map[string]*huma.Response{"503": {Description: "O banco não respondeu"}}
		}
	}
	huma.Get(api, "/health", ready, doc("health", "Saúde da API e do banco"))
	huma.Get(api, "/health/ready", ready, doc("health-ready", "Pronta: a API e o banco respondem"))
	huma.Get(api, "/health/live", func(context.Context, *struct{}) (*healthOutput, error) {
		return &healthOutput{Status: http.StatusOK, Body: Health{Status: "UP", Checks: []Check{}}}, nil
	}, func(o *huma.Operation) {
		o.OperationID, o.Summary, o.Tags = "health-live", "Viva: o processo responde", []string{"Saúde"}
	})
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
