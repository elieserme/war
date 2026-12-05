package core

import (
	"context"
	"sync"

	"github.com/jackc/pgx/v5"
	"github.com/jackc/pgx/v5/pgconn"
	"github.com/jackc/pgx/v5/pgxpool"
)

// The row level security of the company tables (02 §6.1, db/security.sql): a policy lets a
// session see and write only the rows whose tenant_id is its app.tenant_id, and it holds for
// TenantRole. The login role of the API owns the tables and is not subject to it (they are not
// forced): it runs the migrations and the global contexts (signin, the platform, the jobs),
// which read every company. The explicit tenant_id filter of each statement stays: it picks
// the rows by index, and the policy only checks them.
//
// A connection of the pool keeps its session (the role and app.tenant_id) between uses, and
// sessions remembers what each one has: a request of the company the connection already has
// sends nothing more, and one of another company sends the change in the same round trip as
// its first statement (pendingConn). A transaction sets both in its BEGIN (Begin).

// TenantRole is the role of the statements of a company: subject to the row level security
const TenantRole = "decisao_tenant"

// sessions is the company the session of each connection is set to: "" its login role, the
// owner (a new connection), unknownSession after a change that may not have run
var sessions sync.Map

const unknownSession = "\x00"

// sessionSQL sets the session of a connection: TenantRole and the company, or the login role
// ('none') and no company. One text, prepared once per connection.
const sessionSQL = "select set_config('role', $1, false), set_config('app.tenant_id', $2, false)"

func sessionArgs(company string) []any {
	if company == "" {
		return []any{"none", ""}
	}
	return []any{TenantRole, company}
}

func sessionOf(c *pgx.Conn) string {
	if v, ok := sessions.Load(c); ok {
		return v.(string)
	}
	return ""
}

// setSession sets the session of the connection in a round trip of its own
func setSession(ctx context.Context, c *pgxpool.Conn, company string) error {
	raw := c.Conn()
	if _, err := c.Exec(ctx, sessionSQL, sessionArgs(company)...); err != nil {
		sessions.Store(raw, unknownSession)
		return DBErr(err)
	}
	sessions.Store(raw, company)
	return nil
}

// beginSQL opens a transaction of the company (or of the global tables) whatever the session of
// its connection: BEGIN and SET LOCAL in one round trip, the company checked by CheckTenant
func beginSQL(company string) string {
	if company == "" {
		return "begin; set local role none; set local app.tenant_id = ''"
	}
	return "begin; set local role " + TenantRole + "; set local app.tenant_id = '" + company + "'"
}

// pendingConn is a connection whose session is not yet of its company: its first statement
// goes in one pipeline with the change; the next ones run as they are
type pendingConn struct {
	*pgxpool.Conn
	tenant  string
	pending bool
}

func (c *pendingConn) TenantID() string { return c.tenant }

// pipeline sends the change of the session and the statements of b in one round trip and
// answers the results with the change already read. When the pipeline fails before the change
// runs (pgx prepares a new statement first, in a round trip of its own, and a statement that
// does not parse fails them all), it sets the session in a round trip of its own and answers
// nil: the caller sends b by itself, with its error.
func (c *pendingConn) pipeline(ctx context.Context, b *pgx.Batch) (pgx.BatchResults, error) {
	c.pending = false
	raw := c.Conn.Conn()
	both := &pgx.Batch{}
	both.Queue(sessionSQL, sessionArgs(c.tenant)...)
	both.QueuedQueries = append(both.QueuedQueries, b.QueuedQueries...)
	results := c.Conn.SendBatch(ctx, both)
	if _, err := results.Exec(); err == nil {
		sessions.Store(raw, c.tenant)
		return results, nil
	}
	results.Close()
	if err := setSession(ctx, c.Conn, c.tenant); err != nil {
		return nil, err
	}
	return nil, nil
}

func (c *pendingConn) SendBatch(ctx context.Context, b *pgx.Batch) pgx.BatchResults {
	if !c.pending {
		return c.Conn.SendBatch(ctx, b)
	}
	results, err := c.pipeline(ctx, b)
	if err != nil {
		return failedBatch{err}
	}
	if results == nil {
		return c.Conn.SendBatch(ctx, b)
	}
	return results
}

func (c *pendingConn) Exec(ctx context.Context, sql string, args ...any) (pgconn.CommandTag, error) {
	if !c.pending {
		return c.Conn.Exec(ctx, sql, args...)
	}
	b := &pgx.Batch{}
	b.Queue(sql, args...)
	results, err := c.pipeline(ctx, b)
	if err != nil {
		return pgconn.CommandTag{}, err
	}
	if results == nil {
		return c.Conn.Exec(ctx, sql, args...)
	}
	tag, err := results.Exec()
	if closeErr := results.Close(); err == nil {
		err = closeErr
	}
	return tag, err
}

func (c *pendingConn) Query(ctx context.Context, sql string, args ...any) (pgx.Rows, error) {
	if !c.pending {
		return c.Conn.Query(ctx, sql, args...)
	}
	b := &pgx.Batch{}
	b.Queue(sql, args...)
	results, err := c.pipeline(ctx, b)
	if err != nil {
		return nil, err
	}
	if results == nil {
		return c.Conn.Query(ctx, sql, args...)
	}
	rows, err := results.Query()
	if err != nil {
		results.Close()
		return nil, err
	}
	return &batchRows{Rows: rows, results: results}, nil
}

func (c *pendingConn) QueryRow(ctx context.Context, sql string, args ...any) pgx.Row {
	if !c.pending {
		return c.Conn.QueryRow(ctx, sql, args...)
	}
	rows, err := c.Query(ctx, sql, args...)
	return &batchRow{rows: rows, err: err}
}

// batchRows are the rows of the statement of a pipeline: closing them closes the pipeline
type batchRows struct {
	pgx.Rows
	results pgx.BatchResults
	closed  bool
}

func (r *batchRows) Close() {
	if r.closed {
		return
	}
	r.closed = true
	r.Rows.Close()
	r.results.Close()
}

func (r *batchRows) Next() bool {
	if r.Rows.Next() {
		return true
	}
	r.Close()
	return false
}

// batchRow is QueryRow over the rows of a pipeline, as pgx answers it: ErrNoRows without a
// row, the first row otherwise
type batchRow struct {
	rows pgx.Rows
	err  error
}

func (r *batchRow) Scan(dest ...any) error {
	if r.err != nil {
		return r.err
	}
	defer r.rows.Close()
	if !r.rows.Next() {
		if err := r.rows.Err(); err != nil {
			return err
		}
		return pgx.ErrNoRows
	}
	if err := r.rows.Scan(dest...); err != nil {
		return err
	}
	r.rows.Close()
	return r.rows.Err()
}

// failedBatch is the results of a batch that could not be sent
type failedBatch struct{ err error }

func (f failedBatch) Exec() (pgconn.CommandTag, error) { return pgconn.CommandTag{}, f.err }
func (f failedBatch) Query() (pgx.Rows, error)         { return nil, f.err }
func (f failedBatch) QueryRow() pgx.Row                { return &batchRow{err: f.err} }
func (f failedBatch) Close() error                     { return f.err }
func (f failedBatch) Tx() pgx.Tx                       { return nil }
