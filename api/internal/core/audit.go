package core

import (
	"context"
	"sync"
	"time"

	"github.com/google/uuid"
	"github.com/jackc/pgx/v5"
	"github.com/jackc/pgx/v5/pgxpool"
)

// RevType is the kind of a revision of a record: 0 create, 1 update, 2 delete
type RevType int16

const (
	RevCreate RevType = 0
	RevUpdate RevType = 1
	RevDelete RevType = 2
)

// WriteSlots holds at most limit write transactions of a company at once: a burst of one
// company (40 sellers closing sales) waits here, without a connection, instead of taking the
// whole pool while it waits for its own locks. Waits at most wait, then 503.
type WriteSlots struct {
	limit     int
	wait      time.Duration
	mu        sync.Mutex
	companies map[string]*slot
}

type slot struct {
	permits chan struct{}
	users   int
}

func NewWriteSlots(limit int, wait time.Duration) *WriteSlots {
	return &WriteSlots{limit: max(limit, 1), wait: wait, companies: map[string]*slot{}}
}

// Take waits for a slot of the company; the function returned gives it back
func (w *WriteSlots) Take(ctx context.Context, company string) (func(), error) {
	w.mu.Lock()
	s, ok := w.companies[company]
	if !ok {
		s = &slot{permits: make(chan struct{}, w.limit)}
		w.companies[company] = s
	}
	s.users++
	w.mu.Unlock()
	leave := func() {
		w.mu.Lock()
		s.users--
		if s.users == 0 {
			delete(w.companies, company)
		}
		w.mu.Unlock()
	}
	timer := time.NewTimer(w.wait)
	defer timer.Stop()
	select {
	case s.permits <- struct{}{}:
		var once sync.Once
		return func() {
			once.Do(func() {
				<-s.permits
				leave()
			})
		}, nil
	case <-timer.C:
		leave()
		return nil, Unavailable()
	case <-ctx.Done():
		leave()
		return nil, Unavailable()
	}
}

// Tx is a write transaction of a company (Tenant, the tenant_id its statements filter and
// write) or of the global tables (Tenant ""), with the history of what it changes: one
// revision per transaction
type Tx struct {
	pgx.Tx
	ctx     context.Context
	conn    *pgxpool.Conn
	release func()
	App     *App
	Tenant  string
	Actor   uuid.UUID
	// Off for the rows of the system (the seed of a company)
	Auditing bool
	Now      time.Time
	revision *int64
	done     bool
	// The synced entities it wrote (changes.go)
	touched map[string]bool
}

// Begin takes the write slot of the company, then a connection, then opens the transaction
func Begin(ctx context.Context, app *App, tenant string, actor uuid.UUID) (*Tx, error) {
	release := func() {}
	if tenant != "" {
		if err := CheckTenant(tenant); err != nil {
			return nil, err
		}
		var err error
		if release, err = app.WriteSlots.Take(ctx, tenant); err != nil {
			return nil, err
		}
	}
	conn, err := app.DB.Acquire(ctx)
	if err != nil {
		release()
		return nil, err
	}
	tx, err := conn.Begin(ctx)
	if err != nil {
		if tx != nil {
			tx.Rollback(ctx)
		}
		conn.Release()
		release()
		return nil, DBErr(err)
	}
	t := &Tx{Tx: tx, ctx: ctx, conn: conn, release: release, App: app, Tenant: tenant, Actor: actor,
		Auditing: true, Now: Now()}
	watched.Store(conn.Conn(), t)
	return t, nil
}

func (t *Tx) Ctx() context.Context { return t.ctx }

// TenantID is the company of the transaction, for the filters of its statements
func (t *Tx) TenantID() string { return t.Tenant }

// Commit ends the transaction, giving back its connection and slot
func (t *Tx) Commit() error {
	if err := t.notifyChanges(); err != nil {
		t.Close()
		return err
	}
	err := t.Tx.Commit(t.ctx)
	t.finish()
	return DBErr(err)
}

// Close rolls back a transaction not committed (deferred by every Begin)
func (t *Tx) Close() {
	if t.done {
		return
	}
	t.Tx.Rollback(context.WithoutCancel(t.ctx))
	t.finish()
}

func (t *Tx) finish() {
	if !t.done {
		t.done = true
		watched.Delete(t.conn.Conn())
		t.conn.Release()
		t.release()
	}
}

// Exec, Query and QueryRow on the context of the transaction
func (t *Tx) X(sql string, args ...any) error {
	_, err := t.Tx.Exec(t.ctx, sql, args...)
	return DBErr(err)
}

func (t *Tx) Row(sql string, args ...any) pgx.Row { return t.Tx.QueryRow(t.ctx, sql, args...) }

// Send runs the statements queued in the batch in one round trip, in order; the first that
// fails is the error
func (t *Tx) Send(b *pgx.Batch) error {
	if b.Len() == 0 {
		return nil
	}
	results := t.Tx.SendBatch(t.ctx, b)
	for range b.Len() {
		if _, err := results.Exec(); err != nil {
			results.Close()
			return DBErr(err)
		}
	}
	return DBErr(results.Close())
}

// Audit records the record as it is after the change, in the revision of this transaction;
// a record created and then changed in it stays a create
func (t *Tx) Audit(entity string, id uuid.UUID, rev RevType, data any) error {
	if !t.Auditing {
		return nil
	}
	return t.auditJSON(entity, id, rev, Marshal(data))
}

const auditRecordSQL = `insert into audit_record (tenant_id, revision_id, entity_type, entity_id, rev_type, data)
		values ($1, $2, $3, $4, $5, $6)
		on conflict (tenant_id, revision_id, entity_type, entity_id) do update set data = excluded.data,
		    rev_type = case when audit_record.rev_type = 0 and excluded.rev_type <> 2 then 0 else excluded.rev_type end`

// auditJSON is Audit of the record already as JSON
func (t *Tx) auditJSON(entity string, id uuid.UUID, rev RevType, data []byte) error {
	if !t.Auditing {
		return nil
	}
	if err := t.openRevision(); err != nil {
		return err
	}
	return t.X(auditRecordSQL, t.Tenant, *t.revision, entity, id, int16(rev), string(data))
}

// queueAudit is auditJSON in the batch of the write it records, sent by the caller: one round
// trip for both (the revision of the transaction, on its first change, is one of its own)
func (t *Tx) queueAudit(b *pgx.Batch, entity string, id uuid.UUID, rev RevType, data []byte) error {
	if !t.Auditing {
		return nil
	}
	if err := t.openRevision(); err != nil {
		return err
	}
	b.Queue(auditRecordSQL, t.Tenant, *t.revision, entity, id, int16(rev), string(data))
	return nil
}

// openRevision makes the revision of the transaction, on its first change
func (t *Tx) openRevision() error {
	if t.revision == nil {
		var revision int64
		err := t.Row("insert into audit_revision (tenant_id, timestamp, user_id) values ($1, $2, $3) returning id",
			t.Tenant, t.Now.UnixMilli(), t.Actor).Scan(&revision)
		if err != nil {
			return DBErr(err)
		}
		t.revision = &revision
	}
	return nil
}

// Revision is a change of a record: the revision, who made it, when, and the record after it
type Revision struct {
	Revision  int64
	Timestamp int64
	UserID    *uuid.UUID
	RevType   int16
	Data      any
}

func revTypeName(t int16) string {
	switch t {
	case 0:
		return "create"
	case 1:
		return "update"
	}
	return "delete"
}

// JSON is the revision as the API answers it, with the record as the resource answers it
func (r *Revision) JSON(data any) *Object {
	var user any
	if r.UserID != nil {
		user = r.UserID.String()
	}
	return Obj("revision", r.Revision, "timestamp", Instant(time.UnixMilli(r.Timestamp)),
		"userId", user, "type", revTypeName(r.RevType), "data", data)
}

func readRevisions(rows pgx.Rows) ([]Revision, error) {
	defer rows.Close()
	var list []Revision
	for rows.Next() {
		var r Revision
		var data []byte
		if err := rows.Scan(&r.Revision, &r.Timestamp, &r.UserID, &r.RevType, &data); err != nil {
			return nil, DBErr(err)
		}
		v, err := Decode(data)
		if err != nil {
			return nil, Internalf("revision data: %v", err)
		}
		r.Data = v
		list = append(list, r)
	}
	return list, DBErr(rows.Err())
}

// Revisions of a record, oldest first; empty when the record never existed
func Revisions(ctx context.Context, q Querier, entity string, id uuid.UUID) ([]Revision, error) {
	tenant, err := TenantOf(q)
	if err != nil {
		return nil, err
	}
	rows, err := q.Query(ctx, `select r.revision_id, v.timestamp, v.user_id, r.rev_type, r.data from audit_record r
		join audit_revision v on v.tenant_id = r.tenant_id and v.id = r.revision_id
		where r.tenant_id = $3 and r.entity_type = $1 and r.entity_id = $2 order by r.revision_id`, entity, id, tenant)
	if err != nil {
		return nil, DBErr(err)
	}
	return readRevisions(rows)
}

// Records whose last revision is a delete: deleted and not restored since ($1 the company,
// $2 the entity)
const deleted = ` audit_record r join audit_revision v on v.tenant_id = r.tenant_id and v.id = r.revision_id
    where r.tenant_id = $1 and r.entity_type = $2 and r.rev_type = 2
    and r.revision_id = (select max(x.revision_id) from audit_record x
                         where x.tenant_id = r.tenant_id and x.entity_type = r.entity_type and x.entity_id = r.entity_id)`

// Trash is the page of the deleted records, newest first, and how many there are
func Trash(ctx context.Context, q Querier, entity string, page, size int64) ([]Revision, int64, error) {
	return TrashFor(ctx, q, entity, page, size, nil, uuid.Nil)
}

// TrashFor is Trash scoped to records whose deleted JSON snapshot matches ownerID in any of
// ownerFields (when ownerFields is non-empty).
func TrashFor(ctx context.Context, q Querier, entity string, page, size int64, ownerFields []string, ownerID uuid.UUID) ([]Revision, int64, error) {
	tenant, err := TenantOf(q)
	if err != nil {
		return nil, 0, err
	}
	sel := NewQuery("select r.revision_id, v.timestamp, v.user_id, r.rev_type, r.data from" +
		" audit_record r join audit_revision v on v.tenant_id = r.tenant_id and v.id = r.revision_id" +
		" where r.tenant_id = ").Bind(tenant).
		Push(" and r.entity_type = ").Bind(entity).
		Push(" and r.rev_type = 2 and r.revision_id = (select max(x.revision_id) from audit_record x" +
			" where x.tenant_id = r.tenant_id and x.entity_type = r.entity_type and x.entity_id = r.entity_id)")
	cnt := NewQuery("select count(*) from" +
		" audit_record r join audit_revision v on v.tenant_id = r.tenant_id and v.id = r.revision_id" +
		" where r.tenant_id = ").Bind(tenant).
		Push(" and r.entity_type = ").Bind(entity).
		Push(" and r.rev_type = 2 and r.revision_id = (select max(x.revision_id) from audit_record x" +
			" where x.tenant_id = r.tenant_id and x.entity_type = r.entity_type and x.entity_id = r.entity_id)")
	if len(ownerFields) > 0 {
		uid := ownerID.String()
		for _, qry := range []*Query{sel, cnt} {
			qry.Push(" and (")
			for i, name := range ownerFields {
				if i > 0 {
					qry.Push(" or ")
				}
				qry.Push("r.data->>").Bind(name).Push(" = ").Bind(uid)
			}
			qry.Push(")")
		}
	}
	sel.Push(" order by r.revision_id desc offset ").Bind(page * size).Push(" limit ").Bind(size)
	rows, err := q.Query(ctx, sel.SQL(), sel.Args...)
	if err != nil {
		return nil, 0, DBErr(err)
	}
	list, err := readRevisions(rows)
	if err != nil {
		return nil, 0, err
	}
	var total int64
	if err := q.QueryRow(ctx, cnt.SQL(), cnt.Args...).Scan(&total); err != nil {
		return nil, 0, DBErr(err)
	}
	return list, total, nil
}

// DeletedSnapshot is the record as it was deleted, to be added again with the same id
func DeletedSnapshot(ctx context.Context, q Querier, entity string, id uuid.UUID) (any, bool, error) {
	tenant, err := TenantOf(q)
	if err != nil {
		return nil, false, err
	}
	var data []byte
	err = q.QueryRow(ctx, "select r.data from"+deleted+" and r.entity_id = $3", tenant, entity, id).Scan(&data)
	if IsNoRows(err) {
		return nil, false, nil
	}
	if err != nil {
		return nil, false, DBErr(err)
	}
	v, err := Decode(data)
	if err != nil {
		return nil, false, Internalf("snapshot: %v", err)
	}
	return v, true, nil
}
