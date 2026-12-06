// Package syncer is what an offline client (the desktop, docs/12 §3) keeps of the company: GET
// /v1/sync/changes answers the records that changed since a cursor, entity by entity, each one
// as GET /{resource}/{id} answers it, and the ones deleted since.
//
// The cursor is opaque to the client: base64 of the (updated_at, id) of the last row answered of
// each entity, the last revision of the deletes it read, and the scope it was made for. Rows
// are read in that order and only up to five seconds ago, so a transaction that wrote an older
// updated_at and committed later is still read: a row may come twice, which the client takes
// as an upsert. A delete comes from the history (audit_record, rev_type 2), the one place every
// delete of a record is written; a record deleted and then restored is not answered as deleted.
//
// The scope is a hash of what the caller sees (the stores of their membership, the permissions
// the entities need and the ones that hide parts of them, the profile): when it changes, a
// cursor made for the old one answers 410 sync_reset and the client loads everything again.
//
// The profile mobile (?profile=mobile, docs/13 §3.2) keeps less, for a phone: only the caller's
// own sales of the last 30 days (even with sales.view_all), the open service orders that are
// theirs and theirs of the last 30 days, and only the open cash sessions.
package syncer

import (
	"context"
	"crypto/sha256"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"slices"
	"strconv"
	"strings"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/registers"
	"decisao/internal/sales"
	"decisao/internal/serviceorders"
)

const (
	// What a client takes per call by default and at most
	defaultLimit = 500
	maxLimit     = 1000
	// Sales and service orders older than this stay on the server
	window = 90
	// The same of the profile mobile
	mobileWindow = 30
	// The version of the cursor: another one answers 410
	cursorVersion = 1
)

// Settle: rows newer than this wait for the next call (a transaction may still be committing).
// The tests set it to 0, so what they wrote is answered at once.
var Settle = 5 * time.Second

// entity is a kind of row the client keeps
type entity struct {
	name       string
	spec       *core.Spec
	permission string
	// The table the cursor reads (the spec's, or stock_balance)
	table string
	// Conditions of the scope (" and ..." on the columns of table)
	scope func(s *session, q *core.Query)
}

type session struct {
	app    *core.App
	caller *core.Caller
	stores []uuid.UUID
	// The profile mobile
	mobile bool
}

func (s *session) storeIn(q *core.Query, column string) {
	if len(s.stores) > 0 {
		q.Push(" and " + column + " = any(").Bind(s.stores).Push(")")
	}
}

func all(*session, *core.Query) {}

func owner(spec *core.Spec) func(s *session, q *core.Query) {
	return func(s *session, q *core.Query) {
		s.storeIn(q, "store_id")
		core.OwnerFilter(s.app, s.caller, spec, q)
	}
}

// The order is the one of the references: a store before its warehouses, a product before its
// balances, a customer before their sales
var entities = []entity{
	{name: "store", spec: &registers.Store, scope: func(s *session, q *core.Query) { s.storeIn(q, "id") }},
	{name: "warehouse", spec: &registers.Warehouse, scope: func(s *session, q *core.Query) { s.storeIn(q, "store_id") }},
	{name: "category", spec: &registers.Category, scope: all},
	{name: "unit", spec: &registers.Unit, scope: all},
	{name: "brand", spec: &registers.Brand, scope: all},
	{name: "payment_method", spec: &registers.PaymentMethod, scope: all},
	{name: "payment_term", spec: &registers.PaymentTerm, scope: all},
	{name: "product", spec: &registers.Product, scope: all},
	// The questionnaire of the opening of the orders
	{name: "service_order_question", spec: &serviceorders.Question, scope: all},
	{name: "stock_balance", table: "stock_balance", permission: "stock.read", scope: func(s *session, q *core.Query) {
		if len(s.stores) > 0 {
			q.Push(" and warehouse_id in (select id from warehouse where tenant_id = ").Bind(s.caller.CompanyID).
				Push(" and store_id = any(").Bind(s.stores).Push("))")
		}
	}},
	{name: "partner", spec: &registers.Partner, scope: func(_ *session, q *core.Query) { q.Push(" and is_customer") }},
	{name: "cash_session", spec: &sales.CashSession, permission: "cash_sessions.open", scope: func(s *session, q *core.Query) {
		s.storeIn(q, "store_id")
		q.Push(" and operator_id = ").Bind(s.caller.UserID)
		if s.mobile {
			q.Push(" and status = 'open'")
			return
		}
		q.Push(" and (status = 'open' or opened_at >= ").Bind(core.Now().AddDate(0, 0, -window)).Push(")")
	}},
	{name: "sales_order", spec: &sales.Order, scope: func(s *session, q *core.Query) {
		if s.mobile {
			s.storeIn(q, "store_id")
			q.Push(" and seller_id = ").Bind(s.caller.UserID)
			q.Push(" and issue_date >= ").Bind(core.Today().AddDate(0, 0, -mobileWindow))
			return
		}
		owner(&sales.Order)(s, q)
		q.Push(" and issue_date >= ").Bind(core.Today().AddDate(0, 0, -window))
	}},
	{name: "service_order", spec: &serviceorders.Order, scope: func(s *session, q *core.Query) {
		days := window
		if s.mobile {
			s.storeIn(q, "store_id")
			q.Push(" and (technician_id = ").Bind(s.caller.UserID).Push(" or attendant_id = ").Bind(s.caller.UserID).Push(")")
			days = mobileWindow
		} else {
			owner(&serviceorders.Order)(s, q)
		}
		q.Push(" and (status not in ('delivered', 'cancelled') or opened_at >= ").Bind(core.Now().AddDate(0, 0, -days)).Push(")")
	}},
}

func init() {
	for i := range entities {
		e := &entities[i]
		if e.spec != nil {
			e.table = e.spec.Table
			if e.permission == "" {
				e.permission = e.spec.Action("read")
			}
		}
		// Its writes reach the event streams (events.go)
		core.SyncTable(e.table, e.name)
	}
}

// byAuditType: the entity of a type of the history
func byAuditType(kind string) *entity {
	for i := range entities {
		if entities[i].spec != nil && entities[i].spec.Entity == kind {
			return &entities[i]
		}
	}
	return nil
}

// What hides part of a record (the costs) or widens what is seen: changing it reloads
const scopePermissions = "products.view_cost sales.view_all service_orders.view_all"

// position is where an entity was left: the updated_at and the id of its last row
type position struct {
	At time.Time `json:"t"`
	ID uuid.UUID `json:"i"`
}

type cursor struct {
	Version  int                 `json:"v"`
	Scope    string              `json:"s"`
	Entities map[string]position `json:"e"`
	// The last revision of the history whose deletes were read
	Deletes int64 `json:"d"`
}

func (c *cursor) encode() string {
	data, _ := json.Marshal(c)
	return base64.RawURLEncoding.EncodeToString(data)
}

func reset() error {
	return core.NewProblem(410, "sync_reset", "Recarregue os dados", "Os dados guardados mudaram de escopo ou estão velhos demais: carregue tudo de novo.")
}

func decode(text, scope string) (*cursor, error) {
	c := &cursor{Version: cursorVersion, Scope: scope, Entities: map[string]position{}}
	if text == "" {
		return c, nil
	}
	data, err := base64.RawURLEncoding.DecodeString(text)
	if err != nil {
		return nil, core.Invalid("since", "Cursor inválido.")
	}
	var read cursor
	if err := json.Unmarshal(data, &read); err != nil {
		return nil, core.Invalid("since", "Cursor inválido.")
	}
	if read.Version != cursorVersion || read.Scope != scope {
		return nil, reset()
	}
	if read.Entities == nil {
		read.Entities = map[string]position{}
	}
	return &read, nil
}

// scopeOf is the hash of what the caller sees
func scopeOf(caller *core.Caller, stores []uuid.UUID, mobile bool) string {
	h := sha256.New()
	if mobile {
		h.Write([]byte("mobile|"))
	}
	ids := make([]string, len(stores))
	for i, s := range stores {
		ids[i] = s.String()
	}
	slices.Sort(ids)
	h.Write([]byte(strings.Join(ids, ",") + "|"))
	for _, e := range entities {
		if caller.Can(e.permission) {
			h.Write([]byte(e.name + ","))
		}
	}
	h.Write([]byte("|"))
	for _, p := range strings.Fields(scopePermissions) {
		if caller.Can(p) {
			h.Write([]byte(p + ","))
		}
	}
	return hex.EncodeToString(h.Sum(nil))[:16]
}

// Routes: GET /v1/sync/changes, GET /v1/sync/events and the devices (devices.go)
func Routes(app *core.App, r *core.Router) {
	g := r.Group("/v1/sync")
	deviceRoutes(app, g)
	g.GET("/changes", func(c fiber.Ctx) error { return changes(app, c) })
	g.Document("GET", "/changes", document())
	g.GET("/events", func(c fiber.Ctx) error { return events(app, c) })
	g.Document("GET", "/events", eventsDocument())
}

func changes(app *core.App, c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := app.Authenticate(c)
	if err != nil {
		return err
	}
	tenant, err := caller.Company()
	if err != nil {
		return err
	}
	if err := caller.Require("products.read"); err != nil {
		return err
	}
	if err := checkDevice(app, c, caller, tenant); err != nil {
		return err
	}
	o := core.OriginOf(c)
	mobile := false
	if profile, ok := o.Param("profile"); ok {
		switch profile {
		case "desktop":
		case "mobile":
			mobile = true
		default:
			return core.Invalid("profile", "Informe desktop ou mobile.")
		}
	}
	limit := defaultLimit
	if text, ok := o.Param("limit"); ok {
		n, err := strconv.Atoi(text)
		if err != nil || n < 1 || n > maxLimit {
			return core.Invalid("limit", "Informe um limite de 1 a 1000.")
		}
		limit = n
	}
	s := &session{app: app, caller: caller, stores: caller.Access().StoreIDs, mobile: mobile}
	scope := scopeOf(caller, s.stores, mobile)
	since, _ := o.Param("since")
	cur, err := decode(since, scope)
	if err != nil {
		return err
	}
	horizon := core.Now().Add(-Settle)
	out := []any{}
	more := false
	err = app.DB.Read(ctx, tenant, func(q core.Querier) error {
		remaining := limit
		for i := range entities {
			e := &entities[i]
			if !caller.Can(e.permission) {
				continue
			}
			if remaining == 0 {
				more = true
				return nil
			}
			rows, full, err := upserts(ctx, q, s, e, cur, horizon, remaining)
			if err != nil {
				return err
			}
			out = append(out, rows...)
			remaining -= len(rows)
			more = more || full
		}
		if remaining == 0 {
			more = true
			return nil
		}
		rows, full, err := deletes(ctx, q, s, cur, horizon, remaining)
		if err != nil {
			return err
		}
		out = append(out, rows...)
		more = more || full
		return nil
	})
	if err != nil {
		return err
	}
	return core.OK(c, core.Obj("cursor", cur.encode(), "more", more, "scope", scope, "changes", out))
}

func change(name, op string, id uuid.UUID, data any) *core.Object {
	o := core.Obj("entity", name, "op", op, "id", id)
	if data != nil {
		o.Set("data", data)
	}
	return o
}

// upserts reads the rows of an entity after its position, up to limit (full: there are more)
func upserts(ctx context.Context, q core.Querier, s *session, e *entity, cur *cursor, horizon time.Time, limit int) ([]any, bool, error) {
	tenant := s.caller.CompanyID
	sel := core.NewQuery("select id, updated_at from " + e.table + " where tenant_id = ").Bind(tenant)
	sel.Tenant = tenant
	e.scope(s, sel)
	sel.Push(" and updated_at <= ").Bind(horizon)
	if p, ok := cur.Entities[e.name]; ok {
		sel.Push(" and (updated_at, id) > (").Bind(p.At).Push(", ").Bind(p.ID).Push(")")
	}
	sel.Push(" order by updated_at, id limit ").Bind(limit + 1)
	rows, err := q.Query(ctx, sel.SQL(), sel.Args...)
	if err != nil {
		return nil, false, core.DBErr(err)
	}
	var ids []uuid.UUID
	var last position
	full := false
	for rows.Next() {
		var p position
		if err := rows.Scan(&p.ID, &p.At); err != nil {
			rows.Close()
			return nil, false, core.DBErr(err)
		}
		// One more than asked: there are more
		if len(ids) == limit {
			full = true
			break
		}
		ids = append(ids, p.ID)
		last = p
	}
	rows.Close()
	if err := rows.Err(); err != nil {
		return nil, false, core.DBErr(err)
	}
	if len(ids) == 0 {
		return nil, false, nil
	}
	views, err := present(ctx, q, s, e, ids)
	if err != nil {
		return nil, false, err
	}
	out := make([]any, 0, len(ids))
	for _, id := range ids {
		if view, ok := views[id]; ok {
			out = append(out, change(e.name, "upsert", id, view))
		}
	}
	cur.Entities[e.name] = last
	return out, full, nil
}

// present: the rows by id, as their GET answers them
func present(ctx context.Context, q core.Querier, s *session, e *entity, ids []uuid.UUID) (map[uuid.UUID]any, error) {
	views := make(map[uuid.UUID]any, len(ids))
	if e.spec == nil {
		return balances(ctx, q, s, ids, views)
	}
	records, err := core.Records(ctx, q, e.spec, func(q *core.Query) { q.Push(" and id = any(").Bind(ids).Push(")") })
	if err != nil {
		return nil, err
	}
	items, err := core.PresentAll(ctx, s.app, s.caller, records)
	if err != nil {
		return nil, err
	}
	for i, r := range records {
		views[r.Id()] = items[i]
	}
	return views, nil
}

// balances: a stock balance as GET /v1/stock/balances lists it, with its id
func balances(ctx context.Context, q core.Querier, s *session, ids []uuid.UUID, views map[uuid.UUID]any) (map[uuid.UUID]any, error) {
	rows, err := q.Query(ctx, `select b.id, b.product_id, b.warehouse_id, w.store_id, b.quantity, b.reserved_quantity,
		b.average_cost, b.last_movement_at from stock_balance b
		join warehouse w on w.tenant_id = b.tenant_id and w.id = b.warehouse_id
		where b.tenant_id = $1 and b.id = any($2)`, s.caller.CompanyID, ids)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	withCost := s.caller.Can(registers.ViewCost)
	for rows.Next() {
		var id, product, warehouse, store uuid.UUID
		var quantity, reserved, average decimal.Decimal
		var last *time.Time
		if err := rows.Scan(&id, &product, &warehouse, &store, &quantity, &reserved, &average, &last); err != nil {
			return nil, core.DBErr(err)
		}
		var cost any
		if withCost {
			cost = core.Scaled(average, 4)
		}
		views[id] = core.Obj("id", id, "productId", product, "warehouseId", warehouse, "storeId", store,
			"quantity", core.Scaled(quantity, 4), "reserved", core.Scaled(reserved, 4),
			"available", core.Scaled(quantity.Sub(reserved), 4), "averageCost", cost,
			"lastMovementAt", core.InstantPtr(last))
	}
	return views, core.DBErr(rows.Err())
}

// deletes reads the deletes of the history after the cursor, up to limit (full: there are more)
func deletes(ctx context.Context, q core.Querier, s *session, cur *cursor, horizon time.Time, limit int) ([]any, bool, error) {
	var kinds []string
	for _, e := range entities {
		if e.spec != nil && s.caller.Can(e.permission) {
			kinds = append(kinds, e.spec.Entity)
		}
	}
	rows, err := q.Query(ctx, `select r.revision_id, r.entity_type, r.entity_id, v.timestamp from audit_record r
		join audit_revision v on v.tenant_id = r.tenant_id and v.id = r.revision_id
		where r.tenant_id = $1 and r.rev_type = 2 and r.revision_id > $2 and r.entity_type = any($3)
		order by r.revision_id limit $4`, s.caller.CompanyID, cur.Deletes, kinds, limit+1)
	if err != nil {
		return nil, false, core.DBErr(err)
	}
	type deleted struct {
		revision int64
		entity   *entity
		id       uuid.UUID
	}
	var found []deleted
	full := false
	for rows.Next() {
		var d deleted
		var kind string
		var at int64
		if err := rows.Scan(&d.revision, &kind, &d.id, &at); err != nil {
			rows.Close()
			return nil, false, core.DBErr(err)
		}
		// Not yet: the ones after it wait as well, in the order of the history
		if time.UnixMilli(at).After(horizon) {
			break
		}
		if len(found) == limit {
			full = true
			break
		}
		d.entity = byAuditType(kind)
		found = append(found, d)
	}
	rows.Close()
	if err := rows.Err(); err != nil {
		return nil, false, core.DBErr(err)
	}
	if len(found) == 0 {
		return nil, false, nil
	}
	// A record restored after its delete is there again: not a delete
	alive := map[uuid.UUID]bool{}
	byTable := map[string][]uuid.UUID{}
	for _, d := range found {
		byTable[d.entity.table] = append(byTable[d.entity.table], d.id)
	}
	for table, ids := range byTable {
		r, err := q.Query(ctx, "select id from "+table+" where tenant_id = $1 and id = any($2)", s.caller.CompanyID, ids)
		if err != nil {
			return nil, false, core.DBErr(err)
		}
		for r.Next() {
			var id uuid.UUID
			if err := r.Scan(&id); err != nil {
				r.Close()
				return nil, false, core.DBErr(err)
			}
			alive[id] = true
		}
		r.Close()
		if err := r.Err(); err != nil {
			return nil, false, core.DBErr(err)
		}
	}
	out := make([]any, 0, len(found))
	for _, d := range found {
		if !alive[d.id] {
			out = append(out, change(d.entity.name, "delete", d.id, nil))
		}
	}
	cur.Deletes = found[len(found)-1].revision
	return out, full, nil
}

// document is the OpenAPI operation of GET /v1/sync/changes and its schemas
func document() core.Doc {
	ref := func(name string) core.JSONObject { return core.JSONObject{"$ref": "#/components/schemas/" + name} }
	problem := func(description string) core.JSONObject {
		return core.JSONObject{"description": description, "content": core.JSONObject{
			"application/problem+json": core.JSONObject{"schema": ref("Problem")}}}
	}
	names := make([]any, len(entities))
	for i, e := range entities {
		names[i] = e.name
	}
	return core.Doc{
		Op: core.JSONObject{
			"tags":        []any{"Sync"},
			"summary":     "O que mudou desde o cursor (os apps desktop e mobile, offline)",
			"description": "Cada linha como o GET do recurso a responde; as excluídas com op delete. Sem since, a carga inicial. Com more, chame de novo com o cursor. 410 sync_reset: o escopo mudou (lojas, permissões, perfil) ou o cursor é de outra versão; carregue tudo de novo. O perfil mobile guarda menos: só as vendas do usuário dos últimos 30 dias, as OS abertas dele e as dele dos últimos 30 dias e só os caixas abertos. Com deviceId, um aparelho desconectado recebe 401 device_revoked e o de outro usuário 409 device_conflict.",
			"security":    []any{core.JSONObject{"Bearer": []any{}}},
			"parameters": []any{
				core.JSONObject{"name": "since", "in": "query", "description": "O cursor da chamada anterior",
					"schema": core.JSONObject{"type": "string"}},
				core.JSONObject{"name": "limit", "in": "query", "description": "Quantas mudanças (1 a 1000, padrão 500)",
					"schema": core.JSONObject{"type": "integer", "minimum": 1, "maximum": maxLimit}},
				core.JSONObject{"name": "profile", "in": "query", "description": "O que o app guarda (padrão desktop)",
					"schema": core.JSONObject{"type": "string", "enum": []any{"desktop", "mobile"}}},
				deviceIDParameter(),
			},
			"responses": core.JSONObject{
				"200": core.JSONObject{"description": "As mudanças", "content": core.JSONObject{
					"application/json": core.JSONObject{"schema": ref("SyncChanges")}}},
				"401": problem("Autenticação necessária, ou o aparelho foi desconectado"),
				"403": problem("Sem a permissão"),
				"409": problem("O aparelho é de outro usuário"),
				"410": problem("Carregue tudo de novo"),
				"422": problem("Cursor, limite, perfil ou aparelho inválido"),
			},
		},
		Schemas: map[string]core.JSONObject{
			"SyncChanges": {
				"type":     "object",
				"required": []any{"cursor", "more", "scope", "changes"},
				"properties": core.JSONObject{
					"cursor":  core.JSONObject{"type": "string", "description": "O since da próxima chamada"},
					"more":    core.JSONObject{"type": "boolean", "description": "Há mais: chame de novo"},
					"scope":   core.JSONObject{"type": "string", "description": "O que o usuário vê (lojas e permissões), em hash"},
					"changes": core.JSONObject{"type": "array", "items": ref("SyncChange")},
				},
			},
			"SyncChange": {
				"type":     "object",
				"required": []any{"entity", "op", "id"},
				"properties": core.JSONObject{
					"entity": core.JSONObject{"type": "string", "enum": names},
					"op":     core.JSONObject{"type": "string", "enum": []any{"upsert", "delete"}},
					"id":     core.JSONObject{"type": "string", "format": "uuid"},
					"data": core.JSONObject{"type": "object", "additionalProperties": true,
						"description": "A linha, como o GET do recurso (só no upsert)"},
				},
			},
		},
	}
}

func deviceIDParameter() core.JSONObject {
	return core.JSONObject{"name": "deviceId", "in": "query", "description": "O aparelho que sincroniza (PUT /v1/sync/devices/{id})",
		"schema": core.JSONObject{"type": "string", "format": "uuid"}}
}
