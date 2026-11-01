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
	"github.com/jackc/pgx/v5/pgxpool"
	"github.com/shopspring/decimal"

	pgxdecimal "github.com/jackc/pgx-shopspring-decimal"
	pgxuuid "github.com/vgarvardt/pgx-google-uuid/v5"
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
	// The session search_path of each connection (on)
	paths sync.Map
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
		pgxuuid.Register(c.TypeMap())
		pgxdecimal.Register(c.TypeMap())
		return nil
	}
	db := &DB{AcquireTimeout: s.DatabaseAcquisitionTimeout}
	config.BeforeClose = func(c *pgx.Conn) { db.paths.Delete(c) }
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

// SchemaOf is the schema of a company: t_ and its CNPJ in lower case
func SchemaOf(company string) (string, error) {
	if !cnpjShape.MatchString(company) {
		return "", Internalf("not a company id: %q", company)
	}
	return "t_" + strings.ToLower(company), nil
}

// SearchPath is the search_path of the tables of a company (its schema, then the global
// tables), or of the global tables alone
func SearchPath(company string) (string, error) {
	if company == "" {
		return "public", nil
	}
	schema, err := SchemaOf(company)
	if err != nil {
		return "", err
	}
	return schema + ", public", nil
}

// beginOptions opens a transaction that already sees the tables of the company: BEGIN and
// SET LOCAL search_path in one round trip (the schema is checked by SchemaOf)
func beginOptions(company string) (pgx.TxOptions, error) {
	if company == "" {
		return pgx.TxOptions{BeginQuery: "begin; set local search_path to public"}, nil
	}
	schema, err := SchemaOf(company)
	if err != nil {
		return pgx.TxOptions{}, err
	}
	return pgx.TxOptions{BeginQuery: `begin; set local search_path to "` + schema + `", public`}, nil
}

// on takes a connection whose session search_path is the one of the company (or of the
// global tables). Each connection remembers its path, so SET runs only when the company
// changes: a read is then its own queries alone, without BEGIN, SET and COMMIT. The write
// transactions use SET LOCAL, which falls back to this path at their end.
func (d *DB) on(ctx context.Context, company string) (*pgxpool.Conn, error) {
	path := "public"
	if company != "" {
		schema, err := SchemaOf(company)
		if err != nil {
			return nil, err
		}
		path = `"` + schema + `", public`
	}
	conn, err := d.Acquire(ctx)
	if err != nil {
		return nil, err
	}
	raw := conn.Conn()
	if current, ok := d.paths.Load(raw); !ok || current.(string) != path {
		if _, err := conn.Exec(ctx, "set search_path to "+path); err != nil {
			d.paths.Delete(raw)
			conn.Release()
			return nil, DBErr(err)
		}
		d.paths.Store(raw, path)
	}
	return conn, nil
}

// Read runs fn on a connection that sees the tables of the company (search_path set for
// it), its statements each in its own snapshot, as the reads of the Rust API
func (d *DB) Read(ctx context.Context, company string, fn func(q Querier) error) error {
	conn, err := d.on(ctx, company)
	if err != nil {
		return err
	}
	defer conn.Release()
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

// scanTarget is where a column of a kind is read
func scanTarget(kind Kind) any {
	switch kind {
	case Text:
		return new(*string)
	case UUID:
		return new(*uuid.UUID)
	case Bool:
		return new(*bool)
	case SmallInt:
		return new(*int16)
	case Int:
		return new(*int32)
	case BigInt:
		return new(*int64)
	case Decimal:
		return new(decimal.NullDecimal)
	case DateKind, InstantKind:
		return new(*time.Time)
	case TextList:
		return new([]string)
	case UUIDList:
		return new([]uuid.UUID)
	}
	return new([]byte)
}

// scanned is the value read into a target of scanTarget
func scanned(kind Kind, target any) (any, error) {
	switch t := target.(type) {
	case **string:
		if *t == nil {
			return nil, nil
		}
		return **t, nil
	case **uuid.UUID:
		if *t == nil {
			return nil, nil
		}
		return **t, nil
	case **bool:
		if *t == nil {
			return nil, nil
		}
		return **t, nil
	case **int16:
		if *t == nil {
			return nil, nil
		}
		return int64(**t), nil
	case **int32:
		if *t == nil {
			return nil, nil
		}
		return int64(**t), nil
	case **int64:
		if *t == nil {
			return nil, nil
		}
		return **t, nil
	case *decimal.NullDecimal:
		if !t.Valid {
			return nil, nil
		}
		return t.Decimal, nil
	case **time.Time:
		if *t == nil {
			return nil, nil
		}
		if kind == DateKind {
			y, m, d := (**t).Date()
			return Date{time.Date(y, m, d, 0, 0, 0, 0, time.UTC)}, nil
		}
		return (**t).UTC(), nil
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
