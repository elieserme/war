// Package core is what every module of the API is built on: the HTTP contract, the access of
// the caller, the database of the companies, and a generic CRUD that most records use as is.
// The modules (registers, stock, sales, finance...) only describe their records and add the
// rules a generic CRUD cannot know.
//
// # The files
//
//	access.go      App (the services of a request), Caller, Authenticate, permissions
//	security.go    the JWT of the access tokens
//	db.go          the pool, Querier and the company of a connection, Query (SQL built with binds)
//	audit.go       Tx (a write transaction, with its history) and the write slots of a company
//	guard.go       TenantGuard: in the tests, a statement without its tenant_id filter fails
//	model.go       Spec, Field, Kind, Mode, Record: a record described by its fields
//	resource.go    Routes: the generic CRUD of a Spec, and its Hooks
//	document.go    the numbered documents (codes like TRF-000001) of a resource
//	filters.go     the filters, search (?q=) and sort of the lists
//	validation.go  the rules of the bodies (messages in pt-BR) and Errors (422)
//	problem.go     Problem: every failure, answered as application/problem+json
//	http.go        request ids, bodies, paging, the answers (OK, Created, Page...)
//	json.go        Object (a JSON object that keeps its key order) and the JSON conventions
//	openapi.go     the OpenAPI document, built from the routes and the Specs
//	router.go      Router: the routes of the modules, mounted on fiber
//	images.go      image uploads (resize, WebP) and storage.go (memory or S3)
//	mail.go        the e-mail outbox, sent after the commit
//	settings.go    the environment variables
//
// # A request
//
// A handler follows the same steps, in this order:
//
//  1. caller, err := app.Authenticate(c): the user of the token (401 without one), with the
//     company and the access of its membership (cached for 60 s, Accesses)
//  2. read and check the body (ReadBody, ReadRecord): 400 when it does not parse, 422 when a
//     rule fails. The body is checked before the permission, as the Java API did.
//  3. caller.Require("sales.create"): 403 without the permission (the owner role has all)
//  4. tenant, err := caller.Company(): the company of the token, its CNPJ
//  5. read with app.DB.Read(ctx, tenant, ...), or write with tx := Begin(ctx, app, tenant,
//     caller.UserID); defer tx.Close(); ...; tx.Commit()
//  6. answer with OK, Created, NoContent or Page; return a *Problem (NotFound(), Invalid(...),
//     Conflict(code, detail)...) for a failure, and ErrorHandler (http.go) writes it; any
//     other error is a 500, logged with its cause
//
// # Companies (tenancy)
//
// The companies share the tables of the schema public, by the column tenant_id (the CNPJ).
// Every statement on a company table filters it by tenant_id, and a join carries tenant_id
// too; the row level security of PostgreSQL checks the same below it (session.go). The
// company comes from tx.Tenant or q.TenantID(), and Query.BindTenant() binds it. Forgetting
// the filter finds nothing of other companies (the policy), and TenantGuard makes the tests
// fail when a statement does.
//
// # Writes
//
// Begin takes one of the write slots of the company (TENANT_WRITE_MAX_CONCURRENT, so one busy
// company cannot take the whole pool), then a connection, then the transaction. Insert,
// Write and Delete record the change in the history (audit_revision and audit_record, one
// revision per transaction): the revisions of a record and the trash come from there, and a
// restore inserts the snapshot of the delete again. A constraint violation becomes 409
// (DBErr).
//
// # A new CRUD record
//
//  1. its table in db/schema.sql (with tenant_id leading its keys, 02 §18.1), and
//     `mise run migration -- <name>`
//  2. a Spec in its module: Entity, Table, Permission and the Fields, with F(json, column,
//     kind) and its builders (.With rules, .As a transform, .In a mode, .Or a default)
//  3. core.Routes(app, router.Group("/v1/<path>"), &Spec) in the Routes of the module
//  4. its permissions (<p>.read, .create, .update, .delete, .trash, .audit) in
//     internal/auth/catalog
//  5. rules the fields cannot say go in its Hooks (embed NoHooks, override what it needs):
//     Validate for the rules that read the database, Check for those of the body alone,
//     AfterCreate and BeforeDelete for what moves with it, Present for what is answered
//
// The OpenAPI document describes it with nothing more (openapi.go), and the e2e tests check
// every answer against that document.
package core
