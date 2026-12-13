// Package server builds the API: the services of App, the routes of every module on fiber,
// the middleware of the contract (request id, problems, CORS, compression, body limit) and
// the background jobs.
package server

import (
	"context"
	"fmt"
	"log/slog"
	"net/http"
	"runtime/debug"
	"strings"
	"sync"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/gofiber/fiber/v3/middleware/cors"
	"github.com/valyala/fasthttp"

	"decisao/internal/auth"
	"decisao/internal/billing"
	"decisao/internal/contact"
	"decisao/internal/contracts"
	"decisao/internal/core"
	"decisao/internal/dashboard"
	"decisao/internal/docs"
	"decisao/internal/finance"
	"decisao/internal/fiscal"
	"decisao/internal/platform"
	"decisao/internal/purchases"
	"decisao/internal/registers"
	"decisao/internal/reports"
	"decisao/internal/sales"
	"decisao/internal/serviceorders"
	"decisao/internal/stock"
	"decisao/internal/support"
	"decisao/internal/syncer"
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
	sealer, err := core.NewSealer(s)
	if err != nil {
		return nil, err
	}
	return &core.App{Settings: s, DB: db, JWT: jwt, Passwords: core.NewPasswords(s.PasswordHashMaxConcurrent),
		Accesses: core.NewAccesses(), Changes: core.NewChanges(), Images: core.NewImages(storage, s), Mailer: mailer, Sealer: sealer,
		WriteSlots: core.NewWriteSlots(s.TenantWriteMaxConcurrent, s.DatabaseAcquisitionTimeout)}, nil
}

// Migrate brings the schema to the newest migration, then the catalog of permissions in step
// with the code
func Migrate(ctx context.Context, app *core.App) error {
	// As the owner of the tables (core.DB.Acquire), whatever the session of the connection
	conn, err := app.DB.Acquire(ctx)
	if err != nil {
		return fmt.Errorf("migrations: %w", err)
	}
	err = tenancy.Migrate(ctx, conn)
	conn.Release()
	if err != nil {
		return fmt.Errorf("migrations: %w", err)
	}
	if err := auth.SyncPermissions(ctx, app); err != nil {
		return fmt.Errorf("permissions: %w", err)
	}
	return nil
}

var exposed = []string{"Link", "X-Total-Count", "X-Request-Id", "Content-Disposition", "Retry-After"}

// Fiber is the HTTP API
func Fiber(app *core.App) *fiber.App {
	s := app.Settings
	if s.TrustedProxies != nil {
		core.TrustProxies(s.TrustedProxies)
	}
	f := fiber.New(fiber.Config{
		ErrorHandler: core.ErrorHandler,
		// Above it the server answers 413 before reading the rest
		BodyLimit: int(s.MaxBodyBytes),
		// The values of a request (params, headers) are copies, not views of a buffer fasthttp
		// reuses for the next request: safe to keep past the handler
		Immutable: true,
		// As echo was: /v1/units/ is not /v1/units, and the paths keep their case
		StrictRouting: true, CaseSensitive: true,
		// The uploads are read by core.Upload from the raw body
		DisablePreParseMultipartForm: true,
		// The whole request (headers and a body up to MAX_BODY_BYTES) within a minute; a
		// connection waits for its next request up to two
		ReadTimeout: time.Minute, IdleTimeout: 2 * time.Minute,
	})
	// compressed is outermost, so it sees the body the error handler wrote
	f.Use(compressed, requests, core.RequestID, securityHeaders, recovered, core.Domain(s.APIDomains), core.AuthRateLimit(s.AuthRateLimitPerMinute))
	if s.TLSCertFile != "" {
		f.Use(hsts)
	}
	if s.CORSEnabled {
		var origins []string
		for _, raw := range []string{s.AdminURL, s.WebURL, s.WebsiteURL} {
			for _, url := range strings.Split(raw, ",") {
				if url = strings.TrimRight(strings.TrimSpace(url), "/"); url != "" {
					origins = append(origins, url)
				}
			}
		}
		// Without origins no browser is let in (fiber would take none as any origin)
		if len(origins) > 0 {
			f.Use(cors.New(cors.Config{AllowOrigins: origins,
				AllowMethods: []string{http.MethodGet, http.MethodPost, http.MethodPut, http.MethodPatch,
					http.MethodDelete, http.MethodOptions},
				AllowCredentials: true, ExposeHeaders: exposed}))
		}
	}
	r := core.NewRouter()
	auth.Routes(app, r)
	users.Routes(app, r)
	registers.Routes(app, r)
	stock.Routes(app, r)
	finance.Routes(app, r)
	purchases.Routes(app, r)
	sales.Routes(app, r)
	serviceorders.Routes(app, r)
	contracts.Routes(app, r)
	syncer.Routes(app, r)
	reports.Routes(app, r)
	platform.Routes(app, r)
	billing.Routes(app, r)
	fiscal.Routes(app, r)
	dashboard.Routes(app, r)
	support.Routes(app, r)
	contact.Routes(app, r)
	docs.Routes(r)
	util.Routes(app, util.NewLookups(s), r)
	health(app, r)
	r.Mount(f)
	// The OpenAPI document, of the routes just mounted: custom.json is embedded, so a mistake in
	// it fails every start and every test
	if err := docs.Build(r); err != nil {
		panic(err)
	}
	return f
}

// securityHeaders sets baseline HTTP hardening headers on every API response, and disables
// caching on authentication endpoints.
func securityHeaders(c fiber.Ctx) error {
	c.Set("X-Content-Type-Options", "nosniff")
	c.Set("X-Frame-Options", "DENY")
	c.Set("Referrer-Policy", "no-referrer")
	c.Set("Permissions-Policy", "camera=(), microphone=(), geolocation=()")
	path := c.Path()
	if strings.HasPrefix(path, "/v1/auth/") || strings.HasPrefix(path, "/v1/platform/auth/") {
		c.Set("Cache-Control", "no-store")
	}
	return c.Next()
}

// recovered answers a panic as 500, with its request id
func recovered(c fiber.Ctx) (err error) {
	defer func() {
		if r := recover(); r != nil {
			slog.Error("panic recovered", "panic", r, "method", c.Method(), "path", c.Path(), "stack", string(debug.Stack()))
			err = core.Internalf("panic: %v", r)
		}
	}()
	return c.Next()
}

// requests writes the failure of each request (core.ErrorHandler) and logs it with its
// status and time
func requests(c fiber.Ctx) error {
	start := time.Now()
	processMetrics.inFlight.Add(1)
	defer processMetrics.inFlight.Add(-1)
	if err := c.Next(); err != nil {
		_ = core.ErrorHandler(c, err)
	}
	processMetrics.observe(c.Method(), c.Route().Path, c.Response().StatusCode(), time.Since(start))
	slog.Debug("request", "method", c.Method(), "path", c.Path(), "status", c.Response().StatusCode(),
		"ms", time.Since(start).Milliseconds(), "requestId", c.GetRespHeader("X-Request-Id"))
	return nil
}

// compressed gzips the answers of 1 KiB and more to the clients that take gzip. A PDF is
// compressed already (02 §17.3): the reports asked as PDF go as they are. Level 1
// (BestSpeed): the default 6 cost up to a quarter of the CPU of a read and ~1 MB per writer.
// From 1 KiB: below it the Huffman tables of each response cost more than the bytes saved.
func compressed(c fiber.Ctx) error {
	if err := c.Next(); err != nil {
		return err
	}
	if strings.HasPrefix(c.Path(), "/v1/reports/") &&
		(c.Query("format") == "pdf" || strings.Contains(c.Get(fiber.HeaderAccept), "application/pdf")) {
		return nil
	}
	response := c.Response()
	// A stream (the events of the sync) goes as it is written
	if response.IsBodyStream() {
		return nil
	}
	body := response.Body()
	if len(body) < 1024 || len(response.Header.ContentEncoding()) > 0 {
		return nil
	}
	c.Vary(fiber.HeaderAcceptEncoding)
	if !core.AcceptsGzip(c.Get(fiber.HeaderAcceptEncoding)) {
		return nil
	}
	response.SetBodyRaw(fasthttp.AppendGzipBytesLevel(nil, body, fasthttp.CompressBestSpeed))
	response.Header.SetContentEncoding("gzip")
	return nil
}

// health: live always answers UP; ready also asks the database, and is DOWN while the
// replica drains before shutting down (core.App.Draining): it decides whether Caddy sends the
// replica requests. The whole /health also asks the storage (the bucket answering, checked at
// most every 30 s): a storage outage is shown there, for monitoring, without taking every
// replica out of the rotation, since most routes work without it.
func health(app *core.App, r *core.Router) {
	var storageMu sync.Mutex
	var storageAt time.Time
	var storageErr error
	storage := func(ctx context.Context) error {
		storageMu.Lock()
		defer storageMu.Unlock()
		if time.Since(storageAt) < 30*time.Second {
			return storageErr
		}
		ctx, cancel := context.WithTimeout(ctx, 3*time.Second)
		defer cancel()
		storageErr, storageAt = app.Images.Storage.Ping(ctx), time.Now()
		if storageErr != nil {
			slog.Warn("storage health check", "error", storageErr)
		}
		return storageErr
	}
	live := func(c fiber.Ctx) error {
		return core.OK(c, core.Obj("status", "UP", "checks", []any{}))
	}
	ready := func(c fiber.Ctx) error {
		if app.Draining.Load() {
			return core.JSONStatus(c, http.StatusServiceUnavailable, core.Obj("status", "DOWN",
				"checks", []any{core.Obj("name", "Shutting down", "status", "DOWN")}))
		}
		ctx, cancel := context.WithTimeout(c.Context(), 5*time.Second)
		defer cancel()
		_, err := app.DB.Pool.Exec(ctx, "select 1")
		status, code := "UP", http.StatusOK
		if err != nil {
			status, code = "DOWN", http.StatusServiceUnavailable
		}
		return core.JSONStatus(c, code, core.Obj("status", status,
			"checks", []any{core.Obj("name", "Database connections health check", "status", status)}))
	}
	full := func(c fiber.Ctx) error {
		if app.Draining.Load() {
			return ready(c)
		}
		ctx, cancel := context.WithTimeout(c.Context(), 5*time.Second)
		defer cancel()
		database, files := "UP", "UP"
		if _, err := app.DB.Pool.Exec(ctx, "select 1"); err != nil {
			database = "DOWN"
		}
		if storage(c.Context()) != nil {
			files = "DOWN"
		}
		status, code := "UP", http.StatusOK
		if database == "DOWN" || files == "DOWN" {
			status, code = "DOWN", http.StatusServiceUnavailable
		}
		return core.JSONStatus(c, code, core.Obj("status", status, "checks", []any{
			core.Obj("name", "Database connections health check", "status", database),
			core.Obj("name", "Storage health check", "status", files)}))
	}
	r.GET("/health", full)
	r.GET("/health/live", live)
	r.GET("/health/ready", ready)
	// The favicon of the website, which a browser asks for by itself (core.BrandFaviconICO)
	r.GET("/favicon.ico", func(c fiber.Ctx) error {
		c.Set(fiber.HeaderContentType, "image/x-icon")
		c.Set(fiber.HeaderCacheControl, "public, max-age=86400")
		return c.Send(core.BrandFaviconICO)
	})
}

// Jobs starts the background jobs of every replica and returns a wait function that blocks
// until every job goroutine has exited after ctx is cancelled. Advisory locks keep a job to
// one replica at a time.
func Jobs(ctx context.Context, app *core.App) func() {
	var wg sync.WaitGroup
	runSafe := func(name string, job func() error) {
		defer func() {
			if r := recover(); r != nil {
				slog.Error("job panic", "job", name, "panic", r, "stack", string(debug.Stack()))
			}
		}()
		if err := job(); err != nil {
			slog.Warn(name, "error", err)
		}
	}
	every := func(period time.Duration, name string, job func() error) {
		wg.Add(1)
		go func() {
			defer wg.Done()
			tick := time.NewTicker(period)
			defer tick.Stop()
			for {
				runSafe(name, job)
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
	// Daily, and at each start of the process: the lock keeps the replicas from running it twice
	every(24*time.Hour, "Storage cleanup", func() error {
		_, _, err := core.DeleteOrphans(ctx, app, core.Now())
		return err
	})
	every(time.Hour, "Quote expiry", func() error {
		_, err := sales.ExpireQuotes(ctx, app.DB)
		return err
	})
	every(time.Hour, "Billing", func() error {
		_, _, err := billing.Run(ctx, app, core.Now())
		return err
	})
	every(30*time.Second, "Fiscal documents", func() error {
		_, err := fiscal.Poll(ctx, app, core.Now())
		return err
	})
	every(time.Hour, "Fiscal certificates", func() error {
		_, err := fiscal.Run(ctx, app, core.Now())
		return err
	})
	if app.Settings.TenantRetentionEnable {
		every(time.Hour, "Company retention", func() error {
			_, _, err := tenancy.Retain(ctx, app, core.Now())
			return err
		})
	}
	return wg.Wait
}
