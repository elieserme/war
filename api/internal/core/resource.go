package core

import (
	"bytes"
	"context"
	"fmt"
	"slices"
	"strings"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/jackc/pgx/v5"
)

// The CRUD of a record of the company: GET /, GET /count, GET /{id}, POST /, PUT /{id}
// (upsert), DELETE /{id}, GET /{id}/revisions, GET /trash and POST /{id}/restore.
//
// Every endpoint checks a permission (04 §1): {p}.read for the reads, {p}.create, {p}.update
// and {p}.delete for the writes (a PUT that creates needs .create), {p}.trash for the trash
// and the restore, and {p}.audit for the revisions. The body is checked before the
// permission, as Bean Validation runs first in the Java API.
//
// Writes run in their own transaction; a constraint violation answers 409 without a body,
// and AfterWrite runs once the change is committed. Children are kept with their record: a
// PUT updates those with an id, creates those without one and deletes those missing.

// Hooks is what a resource adds to the generic CRUD; embed NoHooks for the defaults
type Hooks interface {
	// Before a create (existing nil) or an update, in the transaction; refuse with a Problem
	Validate(tx *Tx, caller *Caller, record, existing *Record) error
	// Rules of the body the fields cannot say, checked with them before the permission
	Check(record *Record, errs *Errors)
	// Inside the transaction, right after a record is created or restored
	AfterCreate(tx *Tx, record *Record) error
	BeforeDelete(tx *Tx, record *Record) error
	// After any committed write
	AfterWrite(app *App)
	// On every record answered: the URLs of its images, what the caller may not see
	Present(ctx context.Context, app *App, caller *Caller, record *Record, view *Object) error
	// The fields of the users a record belongs to, when the caller sees only those of theirs
	Owner(app *App, caller *Caller) []string
	// Conditions of the list from parameters the generic filters do not know (Spec.Extra)
	Filter(origin Origin, q *Query) error
}

// Preloader is Hooks whose Present reads from the database: Preload reads it for a whole
// page in one query (into Record.Preloaded) before the Present of each record, instead of a
// query per record. Present still reads it alone for a record outside a page.
type Preloader interface {
	Preload(ctx context.Context, app *App, caller *Caller, records []*Record) error
}

type NoHooks struct{}

func (NoHooks) Validate(*Tx, *Caller, *Record, *Record) error                  { return nil }
func (NoHooks) Check(*Record, *Errors)                                         {}
func (NoHooks) AfterCreate(*Tx, *Record) error                                 { return nil }
func (NoHooks) BeforeDelete(*Tx, *Record) error                                { return nil }
func (NoHooks) AfterWrite(*App)                                                {}
func (NoHooks) Present(context.Context, *App, *Caller, *Record, *Object) error { return nil }
func (NoHooks) Owner(*App, *Caller) []string                                   { return nil }
func (NoHooks) Filter(Origin, *Query) error                                    { return nil }

// Spec is a record of the company and its endpoints
type Spec struct {
	// The type in the history (audit_record.entity_type)
	Entity string
	Table  string
	// The base of the permissions: brands -> brands.read, ...
	Permission string
	// The permission of the trash and the restore, for catalogs without a .trash one
	TrashPermission string
	// One permission for every action, the trash too
	Guard    string
	Fields   []Field
	Children []Child
	// The fields ?q= searches, by JSON name
	Search []string
	// Parameters of Hooks.Filter, skipped by the generic filters
	Extra []string
	// A POST with the id of a record the company already has answers 200 with it rather
	// than 409: a client that creates offline (the desktop, 12 §3.4) sends again safely
	ClientIDs bool
	// Optional JSON name of the store field (e.g. "storeId") enforced against Caller.StoreScope()
	StoreField string
	Hooks      Hooks
	// Precomputed JSON field name -> index in Fields (built by Init / Routes)
	fieldIdx map[string]int
}

// Init validates field uniqueness and precomputes O(1) JSON-name lookup indexes for the Spec
// and all of its Children. Called automatically by Routes; safe to call at startup for Specs
// without generic CRUD routes.
func (s *Spec) Init() { s.checkNames() }

// checkNames panics on a JSON name used twice in the record or in a child: Record.json adds
// them without a lookup. Also builds O(1) fieldIdx maps for the Spec and every Child.
func (s *Spec) checkNames() {
	unique := func(where string, names []string) {
		seen := map[string]bool{"id": true}
		for _, name := range names {
			if seen[name] {
				panic(fmt.Sprintf("%s: the name %q twice", where, name))
			}
			seen[name] = true
		}
	}
	var names []string
	idx := make(map[string]int, len(s.Fields))
	for i, f := range s.Fields {
		names = append(names, f.Name)
		idx[f.Name] = i
	}
	for ci := range s.Children {
		c := &s.Children[ci]
		names = append(names, c.Name)
		var fields []string
		cidx := make(map[string]int, len(c.Fields))
		for i, f := range c.Fields {
			fields = append(fields, f.Name)
			cidx[f.Name] = i
		}
		unique(s.Table+"."+c.Name, fields)
		c.fieldIdx = cidx
	}
	unique(s.Table, names)
	s.fieldIdx = idx
}

func (s *Spec) Action(action string) string {
	if s.Guard != "" {
		return s.Guard
	}
	return s.Permission + "." + action
}

func (s *Spec) trash() string {
	if s.TrashPermission != "" && s.Guard == "" {
		return s.TrashPermission
	}
	return s.Action("trash")
}

func (s *Spec) column(name string) string {
	if s.fieldIdx != nil {
		if i, ok := s.fieldIdx[name]; ok {
			return s.Fields[i].Column
		}
		return name
	}
	for _, f := range s.Fields {
		if f.Name == name {
			return f.Column
		}
	}
	return name
}

// Columns of the filters and the sort: the id, the visible fields and the audit columns
func (s *Spec) Columns() []Column { return s.columns(nil) }

// ColumnsFor are the filterable and sortable columns the caller is allowed to see
func (s *Spec) ColumnsFor(caller *Caller) []Column { return s.columns(caller) }

func (s *Spec) columns(caller *Caller) []Column {
	columns := []Column{{Name: "id", SQL: "id", Kind: UUID}}
	for _, f := range s.Fields {
		if f.Mode == Hidden {
			continue
		}
		if f.ReadPermission != "" && caller != nil && !caller.Can(f.ReadPermission) {
			continue
		}
		columns = append(columns, Column{Name: f.Name, SQL: f.Column, Kind: f.Kind, Nullable: !f.RequiredValue, Exact: f.fixedValues()})
	}
	return append(columns,
		Column{Name: "createdAt", SQL: "created_at", Kind: InstantKind, Nullable: true},
		Column{Name: "createdBy", SQL: "created_by", Kind: UUID, Nullable: true},
		Column{Name: "updatedAt", SQL: "updated_at", Kind: InstantKind, Nullable: true},
		Column{Name: "updatedBy", SQL: "updated_by", Kind: UUID, Nullable: true})
}

// selectSQL selects the records of the company: what follows adds " and ..." conditions
func (s *Spec) selectSQL(q *Query, tenant string) *Query {
	q.Tenant = tenant
	return q.Push("select " + strings.Join(append([]string{"id"}, s.fieldColumns()...), ", ") + " from " + s.Table + " where tenant_id = ").Bind(tenant)
}

func (s *Spec) fieldColumns() []string {
	columns := make([]string, len(s.Fields))
	for i, f := range s.Fields {
		columns[i] = f.Column
	}
	return columns
}

func readRecords(ctx context.Context, q Querier, spec *Spec, query *Query) ([]*Record, error) {
	rows, err := q.Query(ctx, query.SQL(), query.Args...)
	if err != nil {
		return nil, DBErr(err)
	}
	defer rows.Close()
	return scanRecords(rows, spec)
}

// scanRecords reads the rows of a select of the Spec (id and its fields)
func scanRecords(rows pgx.Rows, spec *Spec) ([]*Record, error) {
	var records []*Record
	var err error
	var id uuid.UUID
	targets := scanTargets(spec.Fields, &id)
	for rows.Next() {
		rescan(targets)
		if err := rows.Scan(targets...); err != nil {
			return nil, DBErr(err)
		}
		// Every value is read below: no default to compute first (EmptyRecord)
		r := &Record{Spec: spec, ID: new(uuid.UUID), Values: make([]any, len(spec.Fields)),
			Children: make([][]ChildRecord, len(spec.Children))}
		*r.ID = id
		for i, f := range spec.Fields {
			if r.Values[i], err = scanned(f.Kind, targets[i+1]); err != nil {
				return nil, Internalf("%s.%s: %v", spec.Table, f.Column, err)
			}
		}
		records = append(records, r)
	}
	return records, DBErr(rows.Err())
}

// Records are the records of the company the conditions pushed by build select (" and ..."
// and an " order by"), with their children
func Records(ctx context.Context, q Querier, spec *Spec, build func(*Query)) ([]*Record, error) {
	tenant, err := TenantOf(q)
	if err != nil {
		return nil, err
	}
	query := spec.selectSQL(NewQuery(""), tenant)
	if build != nil {
		build(query)
	}
	records, err := readRecords(ctx, q, spec, query)
	if err != nil {
		return nil, err
	}
	return records, LoadChildren(ctx, q, records)
}

// Find is the record with this id, with its children; lock holds it until the commit
func Find(ctx context.Context, q Querier, spec *Spec, id uuid.UUID, lock bool) (*Record, error) {
	tenant, err := TenantOf(q)
	if err != nil {
		return nil, err
	}
	query := spec.selectSQL(NewQuery(""), tenant).Push(" and id = ").Bind(id)
	if lock {
		query.Push(" for update")
	}
	records, err := readRecords(ctx, q, spec, query)
	if err != nil || len(records) == 0 {
		return nil, err
	}
	return records[0], LoadChildren(ctx, q, records)
}

func Exists(ctx context.Context, q Querier, spec *Spec, id uuid.UUID) (bool, error) {
	tenant, err := TenantOf(q)
	if err != nil {
		return false, err
	}
	var found bool
	err = q.QueryRow(ctx, fmt.Sprintf("select exists (select 1 from %s where tenant_id = $1 and id = $2)", spec.Table), tenant, id).Scan(&found)
	return found, DBErr(err)
}

// LoadChildren reads the children of the records, in the order of their Child
func LoadChildren(ctx context.Context, q Querier, records []*Record) error {
	if len(records) == 0 {
		return nil
	}
	tenant, err := TenantOf(q)
	if err != nil {
		return err
	}
	spec := records[0].Spec
	ids := make([]uuid.UUID, len(records))
	byID := map[uuid.UUID]*Record{}
	for i, r := range records {
		ids[i] = r.Id()
		byID[r.Id()] = r
	}
	for c := range spec.Children {
		child := &spec.Children[c]
		columns := []string{"id", child.ParentColumn}
		for _, f := range child.Fields {
			columns = append(columns, f.Column)
		}
		rows, err := q.Query(ctx, fmt.Sprintf("select %s from %s where tenant_id = $1 and %s = any($2) order by %s",
			strings.Join(columns, ", "), child.Table, child.ParentColumn, child.Order), tenant, ids)
		if err != nil {
			return DBErr(err)
		}
		var id, parent uuid.UUID
		targets := scanTargets(child.Fields, &id, &parent)
		for rows.Next() {
			rescan(targets)
			if err := rows.Scan(targets...); err != nil {
				rows.Close()
				return DBErr(err)
			}
			row := ChildRecord{ID: new(uuid.UUID), Values: make([]any, 0, len(child.Fields))}
			*row.ID = id
			for i, f := range child.Fields {
				v, err := scanned(f.Kind, targets[i+2])
				if err != nil {
					rows.Close()
					return Internalf("%s.%s: %v", child.Table, f.Column, err)
				}
				row.Values = append(row.Values, v)
			}
			if r := byID[parent]; r != nil {
				r.Children[c] = append(r.Children[c], row)
			}
		}
		rows.Close()
		if err := rows.Err(); err != nil {
			return DBErr(err)
		}
	}
	return nil
}

func insertQuery(tx *Tx, table string, extra []string, fields []Field) *Query {
	columns := append([]string{"tenant_id", "id"}, extra...)
	columns = append(columns, "created_at", "created_by", "updated_at", "updated_by")
	for _, f := range fields {
		columns = append(columns, f.Column)
	}
	return NewQuery(fmt.Sprintf("insert into %s (%s) values (", table, strings.Join(columns, ", "))).Bind(tx.Tenant).Push(", ")
}

func pushStamps(q *Query, tx *Tx) {
	q.Push(", ").Bind(tx.Now).Push(", ").Bind(tx.Actor).Push(", ").Bind(tx.Now).Push(", ").Bind(tx.Actor)
}

func pushValues(q *Query, fields []Field, values []any) {
	for i, f := range fields {
		q.Push(", ").Bind(Param(f.Kind, values[i]))
	}
}

// Insert adds the record and its children (new ids for those without one) and records the
// create: the record and every child table in one round trip
func Insert(tx *Tx, record *Record) error {
	spec := record.Spec
	if record.ID == nil {
		id := NewID()
		record.ID = &id
	}
	q := insertQuery(tx, spec.Table, nil, spec.Fields).Bind(record.Id())
	pushStamps(q, tx)
	pushValues(q, spec.Fields, record.Values)
	batch := &pgx.Batch{}
	batch.Queue(q.Push(")").SQL(), q.Args...)
	for c := range spec.Children {
		queueChildren(batch, tx, &spec.Children[c], record.Id(), record.Children[c], nil)
	}
	// The history goes in the same round trip
	if err := tx.queueAudit(batch, spec.Entity, record.Id(), RevCreate, Marshal(record.Snapshot())); err != nil {
		return err
	}
	return tx.Send(batch)
}

// The rows of one insert of children: PostgreSQL takes at most 65535 parameters a statement
const childRowsPerInsert = 1000

// queueChildren queues the insert of the rows (all of them, or those at the positions of
// only) as multi-row inserts, new ids for those without one
func queueChildren(batch *pgx.Batch, tx *Tx, child *Child, parent uuid.UUID, rows []ChildRecord, only []int) {
	positions := only
	if positions == nil {
		positions = make([]int, len(rows))
		for n := range positions {
			positions[n] = n
		}
	}
	for start := 0; start < len(positions); start += childRowsPerInsert {
		chunk := positions[start:min(start+childRowsPerInsert, len(positions))]
		// $1 is the company, for every row
		q := insertQuery(tx, child.Table, []string{child.ParentColumn}, child.Fields)
		for i, n := range chunk {
			row := &rows[n]
			if row.ID == nil {
				id := NewID()
				row.ID = &id
			}
			if i > 0 {
				q.Push("), ($1, ")
			}
			q.Bind(*row.ID).Push(", ").Bind(parent)
			pushStamps(q, tx)
			pushValues(q, child.Fields, row.Values)
		}
		batch.Queue(q.Push(")").SQL(), q.Args...)
	}
}

func updateQuery(tx *Tx, table string, fields []Field, values []any) *Query {
	q := NewQuery("update " + table + " set updated_at = ").Bind(tx.Now).Push(", updated_by = ").Bind(tx.Actor)
	for i, f := range fields {
		q.Push(", " + f.Column + " = ").Bind(Param(f.Kind, values[i]))
	}
	return q
}

// Keep puts the fields the API keeps (read only, hidden, derived) of the stored record over
// the body
func Keep(existing, record *Record) {
	record.ID = existing.ID
	for i, f := range existing.Spec.Fields {
		if f.Mode != ReadWrite {
			record.Values[i] = existing.Values[i]
		}
	}
	for c := range existing.Spec.Children {
		child := &existing.Spec.Children[c]
		for n := range record.Children[c] {
			row := &record.Children[c][n]
			for _, stored := range existing.Children[c] {
				if row.ID == nil || *stored.ID != *row.ID {
					continue
				}
				for i, f := range child.Fields {
					if f.Mode != ReadWrite {
						row.Values[i] = stored.Values[i]
					}
				}
			}
		}
	}
}

// Update stores the record over existing (see Keep), merging the children by id
func Update(tx *Tx, existing, record *Record) error {
	Keep(existing, record)
	return Write(tx, existing, record)
}

// Write stores the record over existing as it is, and records the update when an audited
// value changed: the record, its children and the history in one round trip
func Write(tx *Tx, existing, record *Record) error {
	batch := &pgx.Batch{}
	if err := queueWrite(tx, batch, existing, record); err != nil {
		return err
	}
	return tx.Send(batch)
}

// The records of one round trip of WriteAll: a batch is kept whole in memory, here and in
// PostgreSQL
const recordsPerWrite = 500

// WriteAll is Write of each record over the existing one of the same position, the writes of
// recordsPerWrite records in one round trip: a price change of a whole category, the costs of
// the products of a receipt
func WriteAll(tx *Tx, existing, records []*Record) error {
	for start := 0; start < len(records); start += recordsPerWrite {
		batch := &pgx.Batch{}
		for i := start; i < min(start+recordsPerWrite, len(records)); i++ {
			if err := queueWrite(tx, batch, existing[i], records[i]); err != nil {
				return err
			}
		}
		if err := tx.Send(batch); err != nil {
			return err
		}
	}
	return nil
}

// queueWrite queues the statements of a Write, the history included; nothing when nothing changed
func queueWrite(tx *Tx, batch *pgx.Batch, existing, record *Record) error {
	spec := record.Spec
	id := existing.Id()
	record.ID = existing.ID
	before := batch.Len()
	stamped := !equalValues(record.Values, existing.Values)
	if stamped {
		q := updateQuery(tx, spec.Table, spec.Fields, record.Values).Push(" where tenant_id = ").Bind(tx.Tenant).Push(" and id = ").Bind(id)
		batch.Queue(q.SQL(), q.Args...)
	}
	for c := range spec.Children {
		child := &spec.Children[c]
		stored := make(map[uuid.UUID]*ChildRecord, len(existing.Children[c]))
		for i := range existing.Children[c] {
			stored[*existing.Children[c][i].ID] = &existing.Children[c][i]
		}
		// Deletes, then updates, then inserts: a row that leaves (or changes) frees its
		// unique values before a new row takes them in the same PUT
		kept := map[uuid.UUID]bool{}
		for _, r := range record.Children[c] {
			if r.ID != nil {
				kept[*r.ID] = true
			}
		}
		var removed []uuid.UUID
		for _, s := range existing.Children[c] {
			if !kept[*s.ID] {
				removed = append(removed, *s.ID)
			}
		}
		if len(removed) > 0 {
			batch.Queue("delete from "+child.Table+" where tenant_id = $1 and id = any($2)", tx.Tenant, removed)
		}
		var fresh []int
		for n, row := range record.Children[c] {
			var found *ChildRecord
			if row.ID != nil {
				found = stored[*row.ID]
			}
			switch {
			case found == nil:
				fresh = append(fresh, n)
			case !equalValues(found.Values, row.Values):
				q := updateQuery(tx, child.Table, child.Fields, row.Values).Push(" where tenant_id = ").Bind(tx.Tenant).Push(" and id = ").Bind(*row.ID)
				batch.Queue(q.SQL(), q.Args...)
			}
		}
		if len(fresh) > 0 {
			queueChildren(batch, tx, child, id, record.Children[c], fresh)
		}
	}
	// Nothing written, nothing to record
	if batch.Len() == before {
		return nil
	}
	// Only children changed: the record is stamped all the same, as the sync (GET
	// /v1/sync/changes) follows the updated_at of the record
	if !stamped {
		q := updateQuery(tx, spec.Table, nil, nil).Push(" where tenant_id = ").Bind(tx.Tenant).Push(" and id = ").Bind(id)
		batch.Queue(q.SQL(), q.Args...)
	}
	snapshot := Marshal(record.Snapshot())
	if !bytes.Equal(snapshot, Marshal(existing.Snapshot())) {
		return tx.queueAudit(batch, spec.Entity, id, RevUpdate, snapshot)
	}
	return nil
}

// Delete removes the record (its children go with it) and records the delete with its
// snapshot
func Delete(tx *Tx, record *Record) error {
	spec := record.Spec
	for _, child := range spec.Children {
		if err := tx.X(fmt.Sprintf("delete from %s where tenant_id = $1 and %s = $2", child.Table, child.ParentColumn), tx.Tenant, record.Id()); err != nil {
			return err
		}
	}
	if err := tx.X("delete from "+spec.Table+" where tenant_id = $1 and id = $2", tx.Tenant, record.Id()); err != nil {
		return err
	}
	return tx.Audit(spec.Entity, record.Id(), RevDelete, record.Snapshot())
}

// Present is the record as answered
func Present(ctx context.Context, app *App, caller *Caller, record *Record) (*Object, error) {
	view := record.View()
	if err := record.Spec.Hooks.Present(ctx, app, caller, record, view); err != nil {
		return nil, err
	}
	return view, nil
}

// PresentAll is Present of each record, with the Preload of their hooks in one query
func PresentAll(ctx context.Context, app *App, caller *Caller, records []*Record) ([]any, error) {
	if len(records) > 0 {
		if preloader, ok := records[0].Spec.Hooks.(Preloader); ok {
			if err := preloader.Preload(ctx, app, caller, records); err != nil {
				return nil, err
			}
		}
	}
	items := make([]any, 0, len(records))
	for _, r := range records {
		v, err := Present(ctx, app, caller, r)
		if err != nil {
			return nil, err
		}
		items = append(items, v)
	}
	return items, nil
}

// ReadRecord is the body as a record: 400 when it does not parse, 422 when a rule fails
func ReadRecord(spec *Spec, body Body) (*Record, error) {
	value, err := body.Required("entity")
	if err != nil {
		return nil, err
	}
	record, err := RecordFromBody(spec, value)
	if err != nil {
		return nil, err
	}
	var errs Errors
	record.CheckRules(&errs)
	spec.Hooks.Check(record, &errs)
	return record, errs.Check()
}

// OwnerFilter pushes " and (...)" when the caller sees only their own records of the spec
func OwnerFilter(app *App, caller *Caller, spec *Spec, q *Query) {
	owner := spec.Hooks.Owner(app, caller)
	if owner == nil {
		return
	}
	q.Push(" and (")
	for i, name := range owner {
		if i > 0 {
			q.Push(" or ")
		}
		q.Push(spec.column(name) + " = ").Bind(caller.UserID)
	}
	q.Push(")")
}

// StoreFilter pushes " and <store_col> = any($N)" when the spec is store-scoped and the caller
// is restricted to specific stores (membership_store).
func StoreFilter(caller *Caller, spec *Spec, q *Query) {
	if spec.StoreField == "" {
		return
	}
	scope := caller.StoreScope()
	if len(scope) == 0 {
		return
	}
	q.Push(" and " + spec.column(spec.StoreField) + " = any(").Bind(scope).Push(")")
}

// RequireStoreAccess returns 403 when the caller tries to write a record for a store outside
// their membership_store restriction.
func RequireStoreAccess(caller *Caller, record *Record) error {
	if record.Spec.StoreField == "" {
		return nil
	}
	if storeID, ok := record.UUIDOf(record.Spec.StoreField); ok && !caller.AllowedStore(storeID) {
		return Forbidden("store_forbidden", "Você não tem acesso a esta loja.")
	}
	return nil
}

// RequireVisible is 404 when the record belongs to another user or disallowed store and the
// caller has restricted visibility.
func RequireVisible(app *App, caller *Caller, record *Record) error {
	if record.Spec.StoreField != "" {
		if storeID, ok := record.UUIDOf(record.Spec.StoreField); ok && !caller.AllowedStore(storeID) {
			return NotFound()
		}
	}
	names := record.Spec.Hooks.Owner(app, caller)
	if names == nil {
		return nil
	}
	for _, name := range names {
		if id, ok := record.UUIDOf(name); ok && id == caller.UserID {
			return nil
		}
	}
	return NotFound()
}

// Answer is the record after a write, as answered
func Answer(ctx context.Context, app *App, caller *Caller, spec *Spec, id uuid.UUID) (*Object, error) {
	var record *Record
	err := app.DB.Read(ctx, caller.CompanyID, func(q Querier) error {
		var err error
		record, err = Find(ctx, q, spec, id, false)
		return err
	})
	if err != nil {
		return nil, err
	}
	if record == nil {
		return nil, NotFound()
	}
	return Present(ctx, app, caller, record)
}

// ReplaceImage replaces (or with nil removes) the image of a record, kept in its hidden
// field: the files in {companyId}/{folder}/{id}, the change in the history
func ReplaceImage(ctx context.Context, app *App, caller *Caller, spec *Spec, field, folder string, id uuid.UUID, bytes []byte) error {
	tenant, err := caller.Company()
	if err != nil {
		return err
	}
	found := false
	if err := app.DB.Read(ctx, tenant, func(q Querier) error {
		found, err = Exists(ctx, q, spec, id)
		return err
	}); err != nil {
		return err
	}
	if !found {
		return NotFound()
	}
	return app.Images.Replace(ctx, fmt.Sprintf("%s/%s/%s", tenant, folder, id), bytes, func(key *string) (*string, error) {
		tx, err := Begin(ctx, app, tenant, caller.UserID)
		if err != nil {
			return nil, err
		}
		defer tx.Close()
		existing, err := Find(ctx, tx, spec, id, true)
		if err != nil {
			return nil, err
		}
		if existing == nil {
			return nil, NotFound()
		}
		var previous *string
		if p, ok := existing.Text(field); ok {
			previous = &p
		}
		record := existing.Clone()
		if key != nil {
			record.Set(field, *key)
		} else {
			record.Set(field, nil)
		}
		if err := Write(tx, existing, record); err != nil {
			return nil, err
		}
		return previous, tx.Commit()
	})
}

// Routes adds the CRUD of spec under the group
func Routes(app *App, g *Router, spec *Spec) {
	spec.checkNames()
	r := &resource{app: app, spec: spec}
	g.GET("", r.list)
	g.POST("", r.create)
	g.GET("/count", r.count)
	g.GET("/export", r.export)
	g.GET("/trash", r.trashList)
	g.GET("/:id", r.one)
	g.PUT("/:id", r.put)
	g.DELETE("/:id", r.remove)
	g.GET("/:id/revisions", r.revisions)
	g.POST("/:id/restore", r.restore)
	for key, doc := range spec.docs() {
		method, path, _ := strings.Cut(key, " ")
		g.Document(method, path, doc)
	}
}

type resource struct {
	app  *App
	spec *Spec
}

func (r *resource) list(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := r.app.Authenticate(c)
	if err != nil {
		return err
	}
	spec := r.spec
	if err := caller.Require(spec.Action("read")); err != nil {
		return err
	}
	origin := OriginOf(c)
	page, size, err := Paging(origin)
	if err != nil {
		return err
	}
	tenant, where, order, err := r.filtered(caller, origin)
	if err != nil {
		return err
	}
	countSQL := "select count(*) from " + spec.Table + where.SQL()
	countArgs := slices.Clone(where.Args)
	sel := NewQuery("select " + strings.Join(append([]string{"id"}, spec.fieldColumns()...), ", ") + " from " + spec.Table)
	sel.Tenant = tenant
	sel.Push(where.SQL())
	sel.Args = append(sel.Args, where.Args...)
	sel.Push(order).Push(" limit ").Bind(size).Push(" offset ").Bind(page * size)
	var total int64
	var records []*Record
	// The total and the page in one round trip
	batch := &pgx.Batch{}
	batch.Queue(countSQL, countArgs...).QueryRow(func(row pgx.Row) error { return row.Scan(&total) })
	batch.Queue(sel.SQL(), sel.Args...).Query(func(rows pgx.Rows) error {
		var err error
		records, err = scanRecords(rows, spec)
		return err
	})
	err = r.app.DB.Read(ctx, tenant, func(q Querier) error {
		if err := DBErr(q.SendBatch(ctx, batch).Close()); err != nil {
			return err
		}
		return LoadChildren(ctx, q, records)
	})
	if err != nil {
		return err
	}
	items, err := PresentAll(ctx, r.app, caller, records)
	if err != nil {
		return err
	}
	return Page(c, origin, items, page, size, total)
}

// filtered is the WHERE (the company, the owner and store scopes, the filters of the query
// string and of the hooks) and the ORDER BY of a list, shared by the page and the export
func (r *resource) filtered(caller *Caller, origin Origin) (string, *Query, string, error) {
	spec := r.spec
	tenant, err := caller.Company()
	if err != nil {
		return "", nil, "", err
	}
	columns := spec.ColumnsFor(caller)
	var search []string
	for _, name := range spec.Search {
		search = append(search, spec.column(name))
	}
	where := NewQuery(" where tenant_id = ").Bind(tenant)
	where.Tenant = tenant
	OwnerFilter(r.app, caller, spec, where)
	StoreFilter(caller, spec, where)
	if err := ApplyFilters(where, columns, origin.Params, spec.Extra, search); err != nil {
		return "", nil, "", err
	}
	if err := spec.Hooks.Filter(origin, where); err != nil {
		return "", nil, "", err
	}
	order, err := OrderBy(columns, origin.Params, "id")
	if err != nil {
		return "", nil, "", err
	}
	return tenant, where, order, nil
}

func (r *resource) count(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, err := r.app.Start(c, r.spec.Action("read"))
	if err != nil {
		return err
	}
	q := NewQuery("select count(*) from " + r.spec.Table + " where tenant_id = ").Bind(tenant)
	q.Tenant = tenant
	OwnerFilter(r.app, caller, r.spec, q)
	StoreFilter(caller, r.spec, q)
	var total int64
	err = r.app.DB.Read(ctx, tenant, func(db Querier) error {
		return DBErr(db.QueryRow(ctx, q.SQL(), q.Args...).Scan(&total))
	})
	if err != nil {
		return err
	}
	return OK(c, total)
}

func (r *resource) one(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, id, err := r.app.StartWithID(c, r.spec.Action("read"), "id")
	if err != nil {
		return err
	}
	var record *Record
	if err := r.app.DB.Read(ctx, tenant, func(q Querier) error {
		record, err = Find(ctx, q, r.spec, id, false)
		return err
	}); err != nil {
		return err
	}
	if record == nil {
		return NotFound()
	}
	if err := RequireVisible(r.app, caller, record); err != nil {
		return err
	}
	view, err := Present(ctx, r.app, caller, record)
	if err != nil {
		return err
	}
	return OK(c, view)
}

func checkID(record *Record) error {
	if record.ID != nil && !IsV7(*record.ID) {
		return BadRequest("JSON inválido: " + NotV7Message(*record.ID))
	}
	return nil
}

func (r *resource) create(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := r.app.Authenticate(c)
	if err != nil {
		return err
	}
	body, err := ReadBody(c)
	if err != nil {
		return err
	}
	spec := r.spec
	record, err := ReadRecord(spec, body)
	if err != nil {
		return err
	}
	if err := checkID(record); err != nil {
		return err
	}
	tenant, err := caller.Allow(spec.Action("create"))
	if err != nil {
		return err
	}
	tx, err := Begin(ctx, r.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	if spec.ClientIDs && record.ID != nil {
		existing, err := Find(ctx, tx, spec, *record.ID, false)
		if err != nil {
			return err
		}
		if existing != nil {
			// Sent again: what was created the first time, as it is now
			// Nothing else to read in this transaction: its connection goes back before Present,
			// which may take one of its own (a pool full of queues sending again would wait on itself)
			tx.Close()
			if err := RequireVisible(r.app, caller, existing); err != nil {
				return err
			}
			view, err := Present(ctx, r.app, caller, existing)
			if err != nil {
				return err
			}
			return OK(c, view)
		}
	}
	if err := RequireStoreAccess(caller, record); err != nil {
		return err
	}
	if err := spec.Hooks.Validate(tx, caller, record, nil); err != nil {
		return err
	}
	if err := Insert(tx, record); err != nil {
		return err
	}
	if err := spec.Hooks.AfterCreate(tx, record); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	spec.Hooks.AfterWrite(r.app)
	view, err := Answer(ctx, r.app, caller, spec, record.Id())
	if err != nil {
		return err
	}
	return Created(c, view, strings.TrimRight(OriginOf(c).URL(), "/")+"/"+record.Id().String())
}

func (r *resource) put(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := r.app.Authenticate(c)
	if err != nil {
		return err
	}
	id, err := PathID(c, "id")
	if err != nil {
		return err
	}
	if !IsV7(id) {
		return BadRequest(NotV7Message(id))
	}
	body, err := ReadBody(c)
	if err != nil {
		return err
	}
	spec := r.spec
	record, err := ReadRecord(spec, body)
	if err != nil {
		return err
	}
	record.ID = &id
	tenant, err := caller.Company()
	if err != nil {
		return err
	}
	tx, err := Begin(ctx, r.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	existing, err := Find(ctx, tx, spec, id, true)
	if err != nil {
		return err
	}
	created := existing == nil
	if created {
		if err := caller.Require(spec.Action("create")); err != nil {
			return err
		}
		if err := RequireStoreAccess(caller, record); err != nil {
			return err
		}
		if err := spec.Hooks.Validate(tx, caller, record, nil); err != nil {
			return err
		}
		if err := Insert(tx, record); err != nil {
			return err
		}
		if err := spec.Hooks.AfterCreate(tx, record); err != nil {
			return err
		}
	} else {
		if err := caller.Require(spec.Action("update")); err != nil {
			return err
		}
		if err := RequireVisible(r.app, caller, existing); err != nil {
			return err
		}
		// Kept before validate, which may set what the API keeps (a total, a number)
		Keep(existing, record)
		if err := RequireStoreAccess(caller, record); err != nil {
			return err
		}
		if err := spec.Hooks.Validate(tx, caller, record, existing); err != nil {
			return err
		}
		if err := Write(tx, existing, record); err != nil {
			return err
		}
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	spec.Hooks.AfterWrite(r.app)
	if !created {
		return NoContent(c)
	}
	view, err := Answer(ctx, r.app, caller, spec, id)
	if err != nil {
		return err
	}
	return Created(c, view, OriginOf(c).URL())
}

func (r *resource) remove(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := r.app.Authenticate(c)
	if err != nil {
		return err
	}
	id, err := PathID(c, "id")
	if err != nil {
		return err
	}
	spec := r.spec
	tenant, err := caller.Allow(spec.Action("delete"))
	if err != nil {
		return err
	}
	tx, err := Begin(ctx, r.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	record, err := Find(ctx, tx, spec, id, true)
	if err != nil {
		return err
	}
	if record == nil {
		return NotFound()
	}
	if err := RequireVisible(r.app, caller, record); err != nil {
		return err
	}
	if err := spec.Hooks.BeforeDelete(tx, record); err != nil {
		return err
	}
	if err := Delete(tx, record); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	spec.Hooks.AfterWrite(r.app)
	return NoContent(c)
}

func (r *resource) revisions(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := r.app.Authenticate(c)
	if err != nil {
		return err
	}
	id, err := PathID(c, "id")
	if err != nil {
		return err
	}
	spec := r.spec
	tenant, err := caller.Allow(spec.Action("audit"))
	if err != nil {
		return err
	}
	var revisions []Revision
	var current *Record
	if err := r.app.DB.Read(ctx, tenant, func(q Querier) error {
		if revisions, err = Revisions(ctx, q, spec.Entity, id); err != nil {
			return err
		}
		// A record made without history (the seed of the signup) has none yet; 404 is for an
		// id that never existed in the company
		if len(revisions) == 0 {
			current, err = Find(ctx, q, spec, id, false)
		}
		return err
	}); err != nil {
		return err
	}
	if len(revisions) == 0 {
		if current == nil {
			return NotFound()
		}
		if err := RequireVisible(r.app, caller, current); err != nil {
			return err
		}
	} else {
		latest := RecordFromSnapshot(spec, revisions[len(revisions)-1].Data)
		if err := RequireVisible(r.app, caller, latest); err != nil {
			return err
		}
	}
	records := make([]*Record, len(revisions))
	for i, rev := range revisions {
		records[i] = RecordFromSnapshot(spec, rev.Data)
	}
	views, err := PresentAll(ctx, r.app, caller, records)
	if err != nil {
		return err
	}
	items := make([]any, len(revisions))
	for i, rev := range revisions {
		items[i] = rev.JSON(views[i])
	}
	return OK(c, items)
}

func (r *resource) trashList(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := r.app.Authenticate(c)
	if err != nil {
		return err
	}
	spec := r.spec
	if err := caller.Require(spec.trash()); err != nil {
		return err
	}
	origin := OriginOf(c)
	page, size, err := Paging(origin)
	if err != nil {
		return err
	}
	tenant, err := caller.Company()
	if err != nil {
		return err
	}
	var revisions []Revision
	var total int64
	ownerFields := spec.Hooks.Owner(r.app, caller)
	if err := r.app.DB.Read(ctx, tenant, func(q Querier) error {
		revisions, total, err = TrashFor(ctx, q, spec.Entity, page, size, ownerFields, caller.UserID)
		return err
	}); err != nil {
		return err
	}
	records := make([]*Record, len(revisions))
	for i, rev := range revisions {
		records[i] = RecordFromSnapshot(spec, rev.Data)
	}
	views, err := PresentAll(ctx, r.app, caller, records)
	if err != nil {
		return err
	}
	items := make([]any, len(revisions))
	for i, rev := range revisions {
		items[i] = rev.JSON(views[i])
	}
	return Page(c, origin, items, page, size, total)
}

func (r *resource) restore(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := r.app.Authenticate(c)
	if err != nil {
		return err
	}
	id, err := PathID(c, "id")
	if err != nil {
		return err
	}
	spec := r.spec
	tenant, err := caller.Allow(spec.trash())
	if err != nil {
		return err
	}
	tx, err := Begin(ctx, r.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	if found, err := Exists(ctx, tx, spec, id); err != nil {
		return err
	} else if found {
		return ErrConflict
	}
	snapshot, found, err := DeletedSnapshot(ctx, tx, spec.Entity, id)
	if err != nil {
		return err
	}
	if !found {
		return NotFound()
	}
	record := RecordFromSnapshot(spec, snapshot)
	record.ID = &id
	if err := RequireVisible(r.app, caller, record); err != nil {
		return err
	}
	if err := RequireStoreAccess(caller, record); err != nil {
		return err
	}
	if err := spec.Hooks.Validate(tx, caller, record, nil); err != nil {
		return err
	}
	if err := Insert(tx, record); err != nil {
		return err
	}
	if err := spec.Hooks.AfterCreate(tx, record); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	spec.Hooks.AfterWrite(r.app)
	view, err := Answer(ctx, r.app, caller, spec, id)
	if err != nil {
		return err
	}
	return OK(c, view)
}
