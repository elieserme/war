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
// letters): the id goes into the write slots and into every query of the company as a
// parameter, and an invalid one would only answer empty lists
func CheckTenant(company string) error {
	if !cnpjShape.MatchString(company) {
		return Internalf("not a company id: %q", company)
	}
	return nil
}

// Read runs fn on a connection of the pool. Every query of the company carries its
// tenant_id filter itself (no row level security), so Read takes no company.
func (d *DB) Read(ctx context.Context, fn func(q Querier) error) error {
	conn, err := d.Acquire(ctx)
	if err != nil {
		return err
	}
	defer conn.Release()
	return fn(conn)
}

// Global is Read: the global tables and the company tables are only a filter apart
func (d *DB) Global(ctx context.Context, fn func(q Querier) error) error {
	return d.Read(ctx, fn)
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
