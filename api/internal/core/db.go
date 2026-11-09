package core

import (
	"context"
	"errors"
	"fmt"
	"regexp"
	"strings"
	"sync"
	"time"

	"github.com/google/uuid"
	"github.com/jackc/pgx/v5"
	"github.com/jackc/pgx/v5/pgconn"
	"github.com/jackc/pgx/v5/pgtype"
	"github.com/jackc/pgx/v5/pgxpool"
	"github.com/shopspring/decimal"
)

// Querier is what runs SQL: a transaction or a connection
type Querier interface {
	Exec(ctx context.Context, sql string, args ...any) (pgconn.CommandTag, error)
	Query(ctx context.Context, sql string, args ...any) (pgx.Rows, error)
	QueryRow(ctx context.Context, sql string, args ...any) pgx.Row
}

// DB is the pool of the API: a connection waits at most AcquireTimeout, then 503
type DB struct {
	Pool           *pgxpool.Pool
	AcquireTimeout time.Duration
	// The session app.tenant_id of each connection (on)
	tenants sync.Map
}

// Connect opens the pool, with UUIDs as google/uuid and numerics as shopspring/decimal
func Connect(ctx context.Context, s *Settings) (*DB, error) {
	conn, err := s.ConnString()
	if err != nil {
		return nil, err
	}
	config, err := pgxpool.ParseConfig(conn)
	if err != nil {
		return nil, fmt.Errorf("DATABASE_URL: %w", err)
	}
	config.MaxConns = s.DatabaseMaxConnections
	config.MaxConnIdleTime = 10 * time.Minute
	config.AfterConnect = func(_ context.Context, c *pgx.Conn) error {
		registerTypes(c.TypeMap())
		return nil
	}
	db := &DB{AcquireTimeout: s.DatabaseAcquisitionTimeout}
	config.BeforeClose = func(c *pgx.Conn) { db.tenants.Delete(c) }
	pool, err := pgxpool.NewWithConfig(ctx, config)
	if err != nil {
		return nil, err
	}
	db.Pool = pool
	return db, nil
}

// Acquire takes a connection, waiting at most AcquireTimeout (503 after it)
func (d *DB) Acquire(ctx context.Context) (*pgxpool.Conn, error) {
	wait, cancel := context.WithTimeout(ctx, d.AcquireTimeout)
	defer cancel()
	conn, err := d.Pool.Acquire(wait)
	if err != nil {
		if errors.Is(err, context.DeadlineExceeded) && ctx.Err() == nil {
			return nil, Unavailable()
		}
		return nil, DBErr(err)
	}
	return conn, nil
}

var cnpjShape = regexp.MustCompile(`^[0-9A-Z]{12}[0-9]{2}$`)

// CheckTenant fails for what is not the id of a company (a CNPJ, digits and capital
// letters): the id goes into the SQL of BEGIN (beginOptions)
func CheckTenant(company string) error {
	if !cnpjShape.MatchString(company) {
		return Internalf("not a company id: %q", company)
	}
	return nil
}

// beginOptions opens a transaction that already sees the rows of the company (row level
// security on app.tenant_id, db/migrations): BEGIN and SET LOCAL in one round trip, the
// company checked by CheckTenant. The global tables: app.tenant_id empty, no company row
// visible.
func beginOptions(company string) (pgx.TxOptions, error) {
	if company == "" {
		return pgx.TxOptions{BeginQuery: "begin; set local app.tenant_id = ''"}, nil
	}
	if err := CheckTenant(company); err != nil {
		return pgx.TxOptions{}, err
	}
	return pgx.TxOptions{BeginQuery: "begin; set local app.tenant_id = '" + company + "'"}, nil
}

// on takes a connection for the rows of the company (or the global tables alone). Each
// connection remembers its session app.tenant_id, so it is set only when the company changes,
// and then it does not cost a round trip of its own: it goes to the server in one pipeline
// with the first statement (pathConn). A read is then its own queries alone, without
// BEGIN, SET and COMMIT. The write transactions use SET LOCAL, which falls back to this
// setting at their end.
func (d *DB) on(ctx context.Context, company string) (*pathConn, error) {
	if company != "" {
		if err := CheckTenant(company); err != nil {
			return nil, err
		}
	}
	conn, err := d.Acquire(ctx)
	if err != nil {
		return nil, err
	}
	c := &pathConn{db: d, conn: conn, tenant: company}
	if current, ok := d.tenants.Load(conn.Conn()); !ok || current.(string) != company {
		c.pending = true
	}
	return c, nil
}

// pathConn is a connection of the pool that owes its app.tenant_id: the SET goes in one
// pipeline (pgx.Batch) with the first statement, and the connection remembers the company
// once the SET has run
type pathConn struct {
	db      *DB
	conn    *pgxpool.Conn
	tenant  string
	pending bool
}

// batch sends the SET and the statement in one round trip and answers the results, the SET
// already read, for the caller to read the statement and close. When the batch fails before
// the SET runs (pgx prepares a new statement first, in a round trip of its own), batch sets
// the company in a round trip of its own and answers nil results: the caller runs the
// statement by itself.
func (c *pathConn) batch(ctx context.Context, sql string, args []any) (pgx.BatchResults, error) {
	raw := c.conn.Conn()
	b := &pgx.Batch{}
	// One text for every company, with the company as a parameter: prepared once per
	// connection
	b.Queue("select set_config('app.tenant_id', $1, false)", c.tenant)
	b.Queue(sql, args...)
	results := c.conn.SendBatch(ctx, b)
	c.pending = false
	if _, err := results.Exec(); err == nil {
		c.db.tenants.Store(raw, c.tenant)
		return results, nil
	}
	results.Close()
	c.db.tenants.Delete(raw)
	if _, err := c.conn.Exec(ctx, "select set_config('app.tenant_id', $1, false)", c.tenant); err != nil {
		return nil, DBErr(err)
	}
	c.db.tenants.Store(raw, c.tenant)
	return nil, nil
}

func (c *pathConn) Exec(ctx context.Context, sql string, args ...any) (pgconn.CommandTag, error) {
	if !c.pending {
		return c.conn.Exec(ctx, sql, args...)
	}
	results, err := c.batch(ctx, sql, args)
	if err != nil {
		return pgconn.CommandTag{}, err
	}
	if results == nil {
		return c.conn.Exec(ctx, sql, args...)
	}
	tag, err := results.Exec()
	if closeErr := results.Close(); err == nil {
		err = closeErr
	}
	return tag, err
}

func (c *pathConn) Query(ctx context.Context, sql string, args ...any) (pgx.Rows, error) {
	if !c.pending {
		return c.conn.Query(ctx, sql, args...)
	}
	results, err := c.batch(ctx, sql, args)
	if err != nil {
		return nil, err
	}
	if results == nil {
		return c.conn.Query(ctx, sql, args...)
	}
	rows, err := results.Query()
	if err != nil {
		results.Close()
		return nil, err
	}
	return &batchRows{Rows: rows, results: results}, nil
}

func (c *pathConn) QueryRow(ctx context.Context, sql string, args ...any) pgx.Row {
	if !c.pending {
		return c.conn.QueryRow(ctx, sql, args...)
	}
	rows, err := c.Query(ctx, sql, args...)
	return &batchRow{rows: rows, err: err}
}

func (c *pathConn) release() { c.conn.Release() }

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
// row, only the first row otherwise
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

// Read runs fn on a connection that sees the rows of the company (app.tenant_id set for
// it), its statements each in its own snapshot
func (d *DB) Read(ctx context.Context, company string, fn func(q Querier) error) error {
	conn, err := d.on(ctx, company)
	if err != nil {
		return err
	}
	defer conn.release()
	return fn(conn)
}

// Global runs fn on a connection of the global tables
func (d *DB) Global(ctx context.Context, fn func(q Querier) error) error {
	return d.Read(ctx, "", fn)
}

// Query is SQL built in pieces, with its arguments as $1, $2, ...
type Query struct {
	sql  strings.Builder
	Args []any
}

func NewQuery(sql string) *Query {
	q := &Query{}
	q.sql.WriteString(sql)
	return q
}

func (q *Query) Push(sql string) *Query { q.sql.WriteString(sql); return q }

// Bind adds an argument at this place
func (q *Query) Bind(v any) *Query {
	q.Args = append(q.Args, v)
	fmt.Fprintf(&q.sql, "$%d", len(q.Args))
	return q
}

func (q *Query) SQL() string { return q.sql.String() }

// scanTarget is where a column of a kind is read: the nullable types of pgtype, which pgx
// fills without reflection and without allocating, so the targets of a query serve all its
// rows (scanTargets, rescan)
func scanTarget(kind Kind) any {
	switch kind {
	case Text:
		return new(pgtype.Text)
	case UUID:
		return new(pgtype.UUID)
	case Bool:
		return new(pgtype.Bool)
	case SmallInt:
		return new(pgtype.Int2)
	case Int:
		return new(pgtype.Int4)
	case BigInt:
		return new(pgtype.Int8)
	case Decimal:
		return new(decimal.NullDecimal)
	case DateKind:
		return new(pgtype.Date)
	case InstantKind:
		return new(pgtype.Timestamptz)
	case TextList:
		return new([]string)
	case UUIDList:
		return new([]uuid.UUID)
	}
	return new([]byte)
}

// scanTargets are the targets of the fields, after lead (the columns before them)
func scanTargets(fields []Field, lead ...any) []any {
	targets := append(make([]any, 0, len(lead)+len(fields)), lead...)
	for _, f := range fields {
		targets = append(targets, scanTarget(f.Kind))
	}
	return targets
}

// rescan readies the targets for the next row: the lists and bytes the value of the last
// row keeps are left to it, not filled again
func rescan(targets []any) {
	for _, target := range targets {
		switch t := target.(type) {
		case *[]string:
			*t = nil
		case *[]uuid.UUID:
			*t = nil
		case *[]byte:
			*t = nil
		}
	}
}

// scanned is the value read into a target of scanTarget
func scanned(kind Kind, target any) (any, error) {
	switch t := target.(type) {
	case *pgtype.Text:
		if !t.Valid {
			return nil, nil
		}
		return t.String, nil
	case *pgtype.UUID:
		if !t.Valid {
			return nil, nil
		}
		return uuid.UUID(t.Bytes), nil
	case *pgtype.Bool:
		if !t.Valid {
			return nil, nil
		}
		return t.Bool, nil
	case *pgtype.Int2:
		if !t.Valid {
			return nil, nil
		}
		return int64(t.Int16), nil
	case *pgtype.Int4:
		if !t.Valid {
			return nil, nil
		}
		return int64(t.Int32), nil
	case *pgtype.Int8:
		if !t.Valid {
			return nil, nil
		}
		return t.Int64, nil
	case *decimal.NullDecimal:
		if !t.Valid {
			return nil, nil
		}
		return t.Decimal, nil
	case *pgtype.Date:
		if !t.Valid {
			return nil, nil
		}
		y, m, d := t.Time.Date()
		return Date{time.Date(y, m, d, 0, 0, 0, 0, time.UTC)}, nil
	case *pgtype.Timestamptz:
		if !t.Valid {
			return nil, nil
		}
		if kind == DateKind {
			y, m, d := t.Time.Date()
			return Date{time.Date(y, m, d, 0, 0, 0, 0, time.UTC)}, nil
		}
		return t.Time.UTC(), nil
	case *[]string:
		if *t == nil {
			return []string{}, nil
		}
		return *t, nil
	case *[]uuid.UUID:
		if *t == nil {
			return []uuid.UUID{}, nil
		}
		return *t, nil
	case *[]byte:
		if *t == nil {
			return nil, nil
		}
		v, err := Decode(*t)
		if err != nil {
			return nil, err
		}
		return JSON{V: v}, nil
	}
	return nil, fmt.Errorf("unknown scan target %T", target)
}
