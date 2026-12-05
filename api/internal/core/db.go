package core

import (
	"context"
	"errors"
	"fmt"
	"regexp"
	"strings"
	"time"

	"github.com/google/uuid"
	"github.com/jackc/pgx/v5"
	"github.com/jackc/pgx/v5/pgconn"
	"github.com/jackc/pgx/v5/pgtype"
	"github.com/jackc/pgx/v5/pgxpool"
	"github.com/shopspring/decimal"
)

// Querier is what runs SQL: a transaction or a connection, of one company or of the global
// tables alone
type Querier interface {
	Exec(ctx context.Context, sql string, args ...any) (pgconn.CommandTag, error)
	Query(ctx context.Context, sql string, args ...any) (pgx.Rows, error)
	QueryRow(ctx context.Context, sql string, args ...any) pgx.Row
	// SendBatch runs the queued statements in one round trip
	SendBatch(ctx context.Context, b *pgx.Batch) pgx.BatchResults
	// TenantID is the company the statements are of: each one filters every company table
	// it reads or writes by tenant_id = TenantID(). Empty for the global tables alone.
	TenantID() string
}

// TenantOf is the company of q, for a statement on the company tables; a Querier of the
// global tables there is a bug, refused rather than reading every company
func TenantOf(q Querier) (string, error) {
	if tenant := q.TenantID(); tenant != "" {
		return tenant, nil
	}
	return "", Internalf("a statement of the company tables without a company")
}

// DB is the pool of the API: a connection waits at most AcquireTimeout, then 503
type DB struct {
	Pool           *pgxpool.Pool
	AcquireTimeout time.Duration
}

// conn is a connection of the pool for the statements of a company (or of the global tables)
type conn struct {
	*pgxpool.Conn
	tenant string
}

func (c conn) TenantID() string { return c.tenant }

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
	config.BeforeClose = func(c *pgx.Conn) { sessions.Delete(c) }
	config.ConnConfig.Tracer = tracer{guard: TenantGuard != nil}
	db := &DB{AcquireTimeout: s.DatabaseAcquisitionTimeout}
	pool, err := pgxpool.NewWithConfig(ctx, config)
	if err != nil {
		return nil, err
	}
	db.Pool = pool
	return db, nil
}

// Acquire takes a connection of the global contexts (the login role, no company: every
// company's rows, as the jobs read them), waiting at most AcquireTimeout (503 after it)
func (d *DB) Acquire(ctx context.Context) (*pgxpool.Conn, error) {
	c, err := d.acquire(ctx)
	if err != nil {
		return nil, err
	}
	if sessionOf(c.Conn()) != "" {
		if err := setSession(ctx, c, ""); err != nil {
			c.Release()
			return nil, err
		}
	}
	return c, nil
}

// acquire takes a connection as its session is (row level security: session.go)
func (d *DB) acquire(ctx context.Context) (*pgxpool.Conn, error) {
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

// CheckTenant refuses what is not the id of a company (its CNPJ)
func CheckTenant(company string) error {
	if !cnpjShape.MatchString(company) {
		return Internalf("not a company id: %q", company)
	}
	return nil
}

// Read runs fn on a connection for the statements of the company (each in its own
// snapshot): q.TenantID() is the company, for the filters of its statements, and the row level
// security shows it only the rows of that company. Without a company, the login role: every
// company's rows (the global contexts).
func (d *DB) Read(ctx context.Context, company string, fn func(q Querier) error) error {
	if company != "" {
		if err := CheckTenant(company); err != nil {
			return err
		}
	}
	c, err := d.acquire(ctx)
	if err != nil {
		return err
	}
	defer c.Release()
	if sessionOf(c.Conn()) == company {
		return fn(conn{Conn: c, tenant: company})
	}
	return fn(&pendingConn{Conn: c, tenant: company, pending: true})
}

// Global runs fn on a connection of the global tables
func (d *DB) Global(ctx context.Context, fn func(q Querier) error) error {
	return d.Read(ctx, "", fn)
}

// Query is SQL built in pieces, with its arguments as $1, $2, ...
type Query struct {
	sql  strings.Builder
	Args []any
	// Tenant is the company the query reads (set by the selects of a Spec): what a hook pushes
	// into it filters its own company tables by it (BindTenant)
	Tenant string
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

// BindTenant binds the company of the query; one without a company is a bug
func (q *Query) BindTenant() *Query {
	if q.Tenant == "" {
		panic("a query of the company tables without a company")
	}
	return q.Bind(q.Tenant)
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
