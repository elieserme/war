package core

import (
	"context"
	"errors"
	"log/slog"
	"slices"
	"strings"
	"sync"
	"time"

	"github.com/jackc/pgx/v5"
)

// The changes of the tables an offline client keeps (the desktop, docs/12 §3.3) reach the event
// streams (GET /v1/sync/events) of every replica through Postgres. The connection of each Tx is
// watched (the tracer of guard.go): a statement that writes a synced table marks its entity, and before
// the commit the Tx sends NOTIFY decisao_sync 'tenant|entity,entity', which Postgres delivers
// only if the commit succeeds. Listen, on a connection of its own, hands each notification to the
// streams of the company. A lost connection is opened again a second later, and every stream is
// told everything changed (a notification may have been missed meanwhile).

const changesChannel = "decisao_sync"

// Everything: what a stream is told when a notification may have been missed
const AllEntities = "*"

// syncedTables: the entity of each synced table (SyncTable, from internal/syncer)
var syncedTables = map[string]string{}

// SyncTable makes the writes of a table a change of the entity (at init only)
func SyncTable(table, entity string) { syncedTables[table] = entity }

// The words before the table a statement writes. A scan, not a regexp: it runs on every
// statement of a Tx (a regexp took 23 µs on a long insert)
var writeWords = []string{"update", "insert into", "delete from", "UPDATE", "INSERT INTO", "DELETE FROM"}

// writtenTables calls found with each table the statement writes
func writtenTables(sql string, found func(table string)) {
	for _, word := range writeWords {
		rest := sql
		for {
			i := strings.Index(rest, word)
			if i < 0 {
				break
			}
			whole := i == 0 || !identifier(rest[i-1])
			rest = rest[i+len(word):]
			if !whole || rest == "" || !space(rest[0]) {
				continue
			}
			name := strings.TrimLeft(rest, " \t\r\n")
			for _, prefix := range []string{"only ", "ONLY ", "public.", "PUBLIC."} {
				name = strings.TrimPrefix(name, prefix)
			}
			end := 0
			for end < len(name) && identifier(name[end]) {
				end++
			}
			if end > 0 {
				found(strings.ToLower(name[:end]))
			}
		}
	}
}

func identifier(c byte) bool {
	return c == '_' || c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9'
}

func space(c byte) bool { return c == ' ' || c == '\t' || c == '\r' || c == '\n' }

// watched: the Tx of each connection that runs one
var watched sync.Map

func (t *Tx) noteWrites(sql string) {
	writtenTables(sql, func(table string) {
		if entity, ok := syncedTables[table]; ok {
			if t.touched == nil {
				t.touched = map[string]bool{}
			}
			t.touched[entity] = true
		}
	})
}

func noteWrites(conn *pgx.Conn, sql string) {
	if t, ok := watched.Load(conn); ok {
		t.(*Tx).noteWrites(sql)
	}
}

// notifyChanges queues the notification of what the Tx wrote, delivered by its commit
func (t *Tx) notifyChanges() error {
	if t.Tenant == "" || len(t.touched) == 0 {
		return nil
	}
	entities := make([]string, 0, len(t.touched))
	for e := range t.touched {
		entities = append(entities, e)
	}
	slices.Sort(entities)
	return NotifyChanges(t.ctx, t.Tx, t.Tenant, entities...)
}

// NotifyChanges tells the event streams that the entities of the company changed, when the
// transaction commits: for the writes made outside a Tx (the jobs of the system)
func NotifyChanges(ctx context.Context, tx pgx.Tx, tenant string, entities ...string) error {
	_, err := tx.Exec(ctx, "select pg_notify($1, $2)", changesChannel, tenant+"|"+strings.Join(entities, ","))
	return DBErr(err)
}

// Changes hands the changes of each company to the streams open on this replica
type Changes struct {
	mu     sync.Mutex
	subs   map[string]map[*Subscription]bool
	done   chan struct{}
	closed sync.Once
	// Closed once the first LISTEN is on
	ready     chan struct{}
	listening sync.Once
	// A LISTEN was on before: one again may have missed notifications
	again bool
	// Told of every change of every company (the push to the phones, syncer.Pusher)
	watchers []func(tenant string, entities []string)
}

// Watch calls fn with every change of a company heard here (not the "everything" of a LISTEN
// opened again); fn must not block
func (c *Changes) Watch(fn func(tenant string, entities []string)) {
	c.mu.Lock()
	c.watchers = append(c.watchers, fn)
	c.mu.Unlock()
}

func NewChanges() *Changes {
	return &Changes{subs: map[string]map[*Subscription]bool{}, done: make(chan struct{}), ready: make(chan struct{})}
}

// Subscription: the entities that changed in a company since the last Take
type Subscription struct {
	mu      sync.Mutex
	pending map[string]bool
	ready   chan struct{}
	cancel  func()
}

func (s *Subscription) add(entities []string) {
	s.mu.Lock()
	for _, e := range entities {
		s.pending[e] = true
	}
	s.mu.Unlock()
	select {
	case s.ready <- struct{}{}:
	default:
	}
}

// Ready receives when there is something to Take
func (s *Subscription) Ready() <-chan struct{} { return s.ready }

// Take: what changed since the last call (AllEntities when anything may have)
func (s *Subscription) Take() []string {
	s.mu.Lock()
	defer s.mu.Unlock()
	out := make([]string, 0, len(s.pending))
	for e := range s.pending {
		out = append(out, e)
	}
	clear(s.pending)
	return out
}

// Cancel ends the subscription
func (s *Subscription) Cancel() { s.cancel() }

// Subscribe: the changes of the company from now on, until Cancel
func (c *Changes) Subscribe(tenant string) *Subscription {
	s := &Subscription{pending: map[string]bool{}, ready: make(chan struct{}, 1)}
	c.mu.Lock()
	if c.subs[tenant] == nil {
		c.subs[tenant] = map[*Subscription]bool{}
	}
	c.subs[tenant][s] = true
	c.mu.Unlock()
	s.cancel = func() {
		c.mu.Lock()
		delete(c.subs[tenant], s)
		if len(c.subs[tenant]) == 0 {
			delete(c.subs, tenant)
		}
		c.mu.Unlock()
	}
	return s
}

// Open: the number of streams open on this replica
func (c *Changes) Open() int {
	c.mu.Lock()
	defer c.mu.Unlock()
	n := 0
	for _, subs := range c.subs {
		n += len(subs)
	}
	return n
}

func (c *Changes) deliver(tenant string, entities []string) {
	c.mu.Lock()
	defer c.mu.Unlock()
	if tenant != "" {
		for _, watch := range c.watchers {
			watch(tenant, entities)
		}
	}
	if tenant == "" {
		for _, subs := range c.subs {
			for s := range subs {
				s.add(entities)
			}
		}
		return
	}
	for s := range c.subs[tenant] {
		s.add(entities)
	}
}

// Done is closed when the replica shuts down: the streams end, and their clients connect again
// (to another replica)
func (c *Changes) Done() <-chan struct{} { return c.done }

// Ready is closed once this replica hears the others (the tests wait for it)
func (c *Changes) Ready() <-chan struct{} { return c.ready }

// Close ends every stream
func (c *Changes) Close() { c.closed.Do(func() { close(c.done) }) }

// Listen hands the notifications of every replica to the streams until ctx ends
func (c *Changes) Listen(ctx context.Context, db *DB) {
	go func() {
		for {
			err := c.listen(ctx, db)
			if ctx.Err() != nil {
				return
			}
			slog.Warn("Sync events: listening again", "error", err)
			select {
			case <-ctx.Done():
				return
			case <-time.After(time.Second):
			}
		}
	}()
}

func (c *Changes) listen(ctx context.Context, db *DB) error {
	conn, err := pgx.ConnectConfig(ctx, db.Pool.Config().ConnConfig.Copy())
	if err != nil {
		return err
	}
	defer conn.Close(context.WithoutCancel(ctx))
	if _, err := conn.Exec(ctx, "listen "+changesChannel); err != nil {
		return err
	}
	// What changed while nobody here listened
	if c.again {
		c.deliver("", []string{AllEntities})
	}
	c.again = true
	c.listening.Do(func() { close(c.ready) })
	for {
		notification, err := conn.WaitForNotification(ctx)
		if err != nil {
			if ctx.Err() != nil {
				return nil
			}
			return errors.Join(errors.New("the connection was lost"), err)
		}
		tenant, list, ok := strings.Cut(notification.Payload, "|")
		if ok && tenant != "" {
			c.deliver(tenant, strings.Split(list, ","))
		}
	}
}
