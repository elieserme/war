// Package serviceorders is the service orders (04 §9, §11.4): open, diagnosed, approved by
// the customer, worked on, completed (parts out of the stock) and delivered (money in), or
// cancelled. The order changes (header, equipments, items) until it is completed; the status
// moves by the actions, each one recorded in the history. Without service_orders.view_all a
// user sees only the orders assigned to or opened by them.
package serviceorders

import (
	"context"
	"encoding/base64"
	"fmt"
	"net/http"
	"regexp"
	"slices"
	"strings"
	"time"

	"github.com/danielgtaylor/huma/v2"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/finance"
	"decisao/internal/registers"
	"decisao/internal/sales"
	"decisao/internal/stock"
)

const (
	ViewAll  = "service_orders.view_all"
	ViewCost = "products.view_cost"
)

var (
	done     = []string{"completed", "delivered", "cancelled"}
	editable = []string{"open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts"}
	board    = []string{"open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts", "completed"}
	money    = []core.Rule{core.NotNull, core.DecimalMin("0", true), core.DigitsRule(13, 2)}
	optional = []core.Rule{core.DecimalMin("0", true), core.DigitsRule(13, 2)}
)

// transitions is what POST /status may do; approved, completed and delivered have their own
// actions
func transitions(from string) []string {
	switch from {
	case "open":
		return []string{"diagnosing", "in_progress", "cancelled"}
	case "diagnosing":
		return []string{"awaiting_approval", "in_progress", "cancelled"}
	case "awaiting_approval":
		return []string{"cancelled"}
	case "approved":
		return []string{"in_progress", "cancelled"}
	case "in_progress":
		return []string{"awaiting_parts", "cancelled"}
	case "awaiting_parts":
		return []string{"in_progress", "cancelled"}
	case "completed":
		return []string{"in_progress", "cancelled"}
	}
	return nil
}

var Order = core.Spec{
	Entity:     "ServiceOrder",
	Table:      "service_order",
	Permission: "service_orders",
	Fields: []core.Field{
		core.F("number", "number", core.BigInt).In(core.ReadOnly),
		// OS-000001
		core.F("code", "code", core.Text).In(core.ReadOnly),
		core.F("status", "status", core.Text).In(core.ReadOnly).Or("open"),
		core.F("priority", "priority", core.Text).With(core.NotNull, core.Pattern("low|normal|high|urgent")).Or("normal"),
		core.F("customerId", "customer_id", core.UUID).With(core.NotNull),
		core.F("contactName", "contact_name", core.Text).With(core.Max(255)),
		core.F("contactPhone", "contact_phone", core.Text).With(core.Max(20)),
		core.F("storeId", "store_id", core.UUID).With(core.NotNull),
		// The default warehouse of the store when not given
		core.F("warehouseId", "warehouse_id", core.UUID),
		// Assigned with POST /assign (or on create)
		core.F("technicianId", "technician_id", core.UUID),
		// Who opened it when not given
		core.F("attendantId", "attendant_id", core.UUID),
		core.F("serviceLocation", "service_location", core.Text).
			With(core.NotNull, core.Pattern("in_store|on_site|remote")).Or("in_store"),
		core.F("serviceAddress", "service_address", core.JSONKind),
		core.F("openedAt", "opened_at", core.InstantKind).In(core.ReadOnly),
		core.F("promisedAt", "promised_at", core.InstantKind),
		core.F("startedAt", "started_at", core.InstantKind).In(core.ReadOnly),
		core.F("completedAt", "completed_at", core.InstantKind).In(core.ReadOnly),
		core.F("deliveredAt", "delivered_at", core.InstantKind).In(core.ReadOnly),
		core.F("cancelledAt", "cancelled_at", core.InstantKind).In(core.ReadOnly),
		core.F("cancelReason", "cancel_reason", core.Text).In(core.ReadOnly),
		// What the customer reported
		core.F("reportedIssue", "reported_issue", core.Text).With(core.NotBlank, core.Max(5000)),
		core.F("diagnosis", "diagnosis", core.Text).With(core.Max(5000)),
		core.F("solution", "solution", core.Text).With(core.Max(5000)),
		core.F("internalNotes", "internal_notes", core.Text).With(core.Max(5000)),
		// Printed
		core.F("customerNotes", "customer_notes", core.Text).With(core.Max(5000)),
		// pending (awaiting the customer), approved or rejected
		core.F("approvalStatus", "approval_status", core.Text).In(core.ReadOnly),
		core.F("approvedAt", "approved_at", core.InstantKind).In(core.ReadOnly),
		core.F("approvedByName", "approved_by_name", core.Text).In(core.ReadOnly),
		// presencial, whatsapp, telefone, email
		core.F("approvalChannel", "approval_channel", core.Text).In(core.ReadOnly),
		core.F("warrantyDays", "warranty_days", core.Int).With(core.NotNull, core.Min(0), core.MaxValue(3650)).Or(int64(90)),
		core.F("warrantyUntil", "warranty_until", core.DateKind).In(core.ReadOnly),
		// Σ totals of the parts and of the services
		core.Dec("subtotalProducts", "subtotal_products", 2).In(core.ReadOnly).Value("0.00"),
		core.Dec("subtotalServices", "subtotal_services", 2).In(core.ReadOnly).Value("0.00"),
		// General discount
		core.Dec("discountAmount", "discount_amount", 2).With(money...).Or("0.00"),
		core.Dec("otherAmount", "other_amount", 2).With(money...).Or("0.00"),
		// subtotalProducts + subtotalServices − discountAmount + otherAmount
		core.Dec("total", "total", 2).In(core.ReadOnly).Value("0.00"),
		core.Dec("paidAmount", "paid_amount", 2).In(core.ReadOnly).Value("0.00"),
		// The parts are reserved while the work is on (in_progress, awaiting_parts)
		core.F("stockReserved", "stock_reserved", core.Bool).In(core.ReadOnly).Value(false),
		core.F("customerSignaturePath", "customer_signature_path", core.Text).In(core.ReadOnly),
		core.F("technicianSignaturePath", "technician_signature_path", core.Text).In(core.ReadOnly),
		// When invoiced as a sale (not made by the API yet)
		core.F("salesOrderId", "sales_order_id", core.UUID).In(core.ReadOnly),
		core.F("paymentTermId", "payment_term_id", core.UUID),
	},
	Children: []core.Child{
		// An equipment left for the service
		{
			Name: "equipments", Table: "service_order_equipment", ParentColumn: "service_order_id", Order: "id",
			Fields: []core.Field{
				core.F("equipmentType", "equipment_type", core.Text).With(core.NotBlank, core.Max(100)),
				core.F("brand", "brand", core.Text).With(core.Max(100)),
				core.F("model", "model", core.Text).With(core.Max(100)),
				core.F("serialNumber", "serial_number", core.Text).With(core.Max(100)),
				core.F("imei", "imei", core.Text).With(core.Max(20)),
				core.F("accessories", "accessories", core.Text).With(core.Max(1000)),
				core.F("condition", "condition", core.Text).With(core.Max(1000)),
				// Unlock password or pattern: shown only to the technician (and view_all)
				core.F("passwordHint", "password_hint", core.Text).With(core.Max(255)),
				core.F("notes", "notes", core.Text).With(core.Max(5000)),
			},
			Rules: []core.Rule{core.Max(50)},
		},
		// A part (product) or a service; services are products of kind service
		{
			Name: "items", Table: "service_order_item", ParentColumn: "service_order_id", Order: "line, id",
			Fields: []core.Field{
				core.F("line", "line", core.SmallInt).In(core.ReadOnly).Value(0),
				core.F("kind", "kind", core.Text).In(core.ReadOnly).Value("product"),
				core.F("productId", "product_id", core.UUID).With(core.NotNull),
				core.F("description", "description", core.Text).With(core.Max(255)),
				core.Dec("quantity", "quantity", 4).With(core.NotNull, core.DecimalMin("0", false), core.DigitsRule(11, 4)),
				// The current price of the product when not given
				core.Dec("unitPrice", "unit_price", 2).With(optional...),
				core.Dec("discountAmount", "discount_amount", 2).With(optional...).Value("0.00"),
				core.Dec("total", "total", 2).In(core.ReadOnly).Value("0.00"),
				// Average cost when the part went out
				core.Dec("unitCost", "unit_cost", 4).In(core.ReadOnly).Value("0.0000"),
				core.F("technicianId", "technician_id", core.UUID),
				// The part already left the stock (on completion)
				core.F("stockApplied", "stock_applied", core.Bool).In(core.ReadOnly).Value(false),
			},
			Rules: []core.Rule{core.Max(500)},
		},
	},
	// q is handled by the filter: it also looks in the customer and the equipments
	Extra: []string{"q", "openedFrom", "openedTo", "promisedFrom", "promisedTo", "overdue"},
	Hooks: orderHooks{},
}

func equipments() *core.Child { return &Order.Children[0] }
func items() *core.Child      { return &Order.Children[1] }

func status(order *core.Record) string { s, _ := order.Text("status"); return s }

func amount(order *core.Record, name string) decimal.Decimal { d, _ := order.DecimalOf(name); return d }

func warehouse(order *core.Record) uuid.UUID { id, _ := order.UUIDOf("warehouseId"); return id }

func dec(v any) decimal.Decimal { d, _ := v.(decimal.Decimal); return d }

func uuidOf(v any) *uuid.UUID {
	if id, ok := v.(uuid.UUID); ok {
		return &id
	}
	return nil
}

func unapplied(row core.ChildRecord) bool {
	child := items()
	applied, _ := row.Get(child, "stockApplied").(bool)
	return row.Get(child, "kind") == "product" && !applied
}

// parts are the parts (products) not yet out of the stock
func parts(order *core.Record) []stock.Line {
	child := items()
	var lines []stock.Line
	for _, row := range order.Children[1] {
		if unapplied(row) {
			quantity := dec(row.Get(child, "quantity"))
			lines = append(lines, stock.NewLine(*uuidOf(row.Get(child, "productId")), &quantity))
		}
	}
	return lines
}

func requireMember(tx *core.Tx, user uuid.UUID, field string) error {
	var active bool
	if err := tx.Row("select exists (select 1 from membership where user_id = $1 and status = 'active')", user).
		Scan(&active); err != nil {
		return core.DBErr(err)
	}
	if !active {
		return core.Invalid(field, "O usuário não é um membro ativo da empresa.")
	}
	return nil
}

// totals: item total = round2(quantity × price) − discount; subtotals by kind; total less
// the general discount
func totals(tx *core.Tx, order *core.Record) error {
	child := items()
	products, services := decimal.Zero, decimal.Zero
	for i := range order.Children[1] {
		field := fmt.Sprintf("items[%d]", i)
		row := &order.Children[1][i]
		var kind, name string
		var price decimal.Decimal
		active := false
		if id := uuidOf(row.Get(child, "productId")); id != nil {
			err := tx.Row("select kind, name, sale_price, active from product where id = $1", *id).Scan(&kind, &name, &price, &active)
			if err != nil && !core.IsNoRows(err) {
				return core.DBErr(err)
			}
		}
		if !active {
			return core.Invalid(field+".productId", "Produto não encontrado ou inativo.")
		}
		if technician := uuidOf(row.Get(child, "technicianId")); technician != nil {
			if err := requireMember(tx, *technician, field+".technicianId"); err != nil {
				return err
			}
		}
		row.Set(child, "line", int64(i+1))
		if kind != "service" {
			kind = "product"
		}
		row.Set(child, "kind", kind)
		if text, ok := row.Get(child, "description").(string); ok && strings.TrimSpace(text) != "" {
			row.Set(child, "description", strings.TrimSpace(text))
		} else {
			row.Set(child, "description", name)
		}
		if given, ok := row.Get(child, "unitPrice").(decimal.Decimal); ok {
			price = given
		}
		row.Set(child, "unitPrice", price.Round(2))
		discount := dec(row.Get(child, "discountAmount")).Round(2)
		row.Set(child, "discountAmount", discount)
		gross := dec(row.Get(child, "quantity")).Mul(price).Round(2)
		if discount.GreaterThan(gross) {
			return core.Invalid(field+".discountAmount", "O desconto não pode ser maior que o valor do item.")
		}
		total := gross.Sub(discount)
		row.Set(child, "total", total.Round(2))
		if kind == "service" {
			services = services.Add(total)
		} else {
			products = products.Add(total)
		}
	}
	discount := amount(order, "discountAmount")
	if discount.GreaterThan(products.Add(services)) {
		return core.Invalid("discountAmount", "O desconto não pode ser maior que os itens.")
	}
	order.Set("subtotalProducts", products.Round(2))
	order.Set("subtotalServices", services.Round(2))
	order.Set("total", products.Add(services).Sub(discount).Add(amount(order, "otherAmount")).Round(2))
	return nil
}

// history records a change of status
func history(tx *core.Tx, order uuid.UUID, from *string, to string, notes *string) error {
	var text any
	if notes != nil && strings.TrimSpace(*notes) != "" {
		text = strings.TrimSpace(*notes)
	}
	return tx.X(`insert into service_order_status_history (id, created_at, created_by, service_order_id, from_status,
		to_status, notes, changed_at) values ($1, $2, $3, $4, $5, $6, $7, $2)`,
		core.NewID(), tx.Now, tx.Actor, order, from, to, text)
}

// moveTo moves the status, recording it
func moveTo(tx *core.Tx, order *core.Record, to string, notes *string) error {
	from := status(order)
	order.Set("status", to)
	return history(tx, order.Id(), &from, to, notes)
}

func ptr(s string) *string { return &s }

type orderHooks struct{ core.NoHooks }

func (orderHooks) Validate(tx *core.Tx, caller *core.Caller, record, existing *core.Record) error {
	if existing != nil {
		if err := core.RequireEditable(existing, editable...); err != nil {
			return err
		}
		record.Set("attendantId", existing.Get("attendantId"))
		// The technician changes by /assign
		record.Set("technicianId", existing.Get("technicianId"))
	} else {
		numbered, err := core.Number(tx, record, "service_order")
		if err != nil {
			return err
		}
		if numbered {
			record.Set("status", "open")
			if record.Get("attendantId") == nil || !caller.Can(ViewAll) {
				record.Set("attendantId", caller.UserID)
			}
			if record.Get("technicianId") != nil {
				if err := caller.Require("service_orders.assign"); err != nil {
					return err
				}
			}
			record.Set("openedAt", tx.Now)
			for _, name := range []string{"startedAt", "approvalStatus", "approvedAt", "approvedByName", "approvalChannel",
				"customerSignaturePath", "technicianSignaturePath", "salesOrderId"} {
				record.Set(name, nil)
			}
			record.Set("stockReserved", false)
		}
	}
	for _, name := range []string{"completedAt", "deliveredAt", "cancelledAt", "cancelReason", "warrantyUntil"} {
		record.Set(name, nil)
	}
	record.Set("paidAmount", decimal.New(0, -2))
	for i := range record.Children[1] {
		record.Children[1][i].Set(items(), "unitCost", decimal.New(0, -4))
		record.Children[1][i].Set(items(), "stockApplied", false)
	}
	var name string
	active := false
	if customer := uuidOf(record.Get("customerId")); customer != nil {
		err := tx.Row("select name, active from partner where id = $1", *customer).Scan(&name, &active)
		if err != nil && !core.IsNoRows(err) {
			return core.DBErr(err)
		}
	}
	if !active {
		return core.Invalid("customerId", "Cliente não encontrado.")
	}
	if text, ok := record.Get("contactName").(string); !ok || strings.TrimSpace(text) == "" {
		record.Set("contactName", name)
	}
	store := *uuidOf(record.Get("storeId"))
	found, err := core.Exists(tx.Ctx(), tx, &registers.Store, store)
	if err != nil {
		return err
	}
	if !found {
		return core.Invalid("storeId", "Loja não encontrada.")
	}
	if record.Get("warehouseId") == nil {
		var id uuid.UUID
		err := tx.Row("select id from warehouse where store_id = $1 and is_default order by id limit 1", store).Scan(&id)
		if core.IsNoRows(err) {
			return core.Invalid("warehouseId", "A loja não tem depósito padrão.")
		}
		if err != nil {
			return core.DBErr(err)
		}
		record.Set("warehouseId", id)
	}
	if err := stock.RequireWarehouse(tx, uuidOf(record.Get("warehouseId")), "warehouseId"); err != nil {
		return err
	}
	var ofStore uuid.UUID
	if err := tx.Row("select store_id from warehouse where id = $1", record.Get("warehouseId")).Scan(&ofStore); err != nil {
		return core.DBErr(err)
	}
	if ofStore != store {
		return core.Invalid("warehouseId", "O depósito deve ser da loja da OS.")
	}
	if technician := uuidOf(record.Get("technicianId")); technician != nil {
		if err := requireMember(tx, *technician, "technicianId"); err != nil {
			return err
		}
	}
	if term := uuidOf(record.Get("paymentTermId")); term != nil {
		found, err := core.Exists(tx.Ctx(), tx, &registers.PaymentTerm, *term)
		if err != nil {
			return err
		}
		if !found {
			return core.Invalid("paymentTermId", "Condição de pagamento não encontrada.")
		}
	}
	if err := totals(tx, record); err != nil {
		return err
	}
	// While the work is on, the reservation follows the parts
	if existing != nil && existing.Bool("stockReserved") {
		if err := stock.Release(tx, warehouse(existing), parts(existing)); err != nil {
			return err
		}
		return stock.Reserve(tx, warehouse(record), parts(record))
	}
	return nil
}

func (orderHooks) AfterCreate(tx *core.Tx, record *core.Record) error {
	return history(tx, record.Id(), nil, "open", nil)
}

func (orderHooks) BeforeDelete(_ *core.Tx, record *core.Record) error {
	if status(record) != "open" {
		return core.Conflict("invalid_status", "Só uma OS aberta é excluída; cancele as demais.")
	}
	return nil
}

func overdue(promised *time.Time, status string) bool {
	return promised != nil && promised.Before(core.Now()) && !slices.Contains(done, status)
}

// Present: passwords only for the technician; costs need view_cost; the history and the
// signatures
func (orderHooks) Present(app *core.App, caller *core.Caller, record *core.Record, view *core.Object) error {
	technician := caller.Can(ViewAll)
	if id, ok := record.UUIDOf("technicianId"); ok && id == caller.UserID {
		technician = true
	}
	for _, hide := range []struct {
		list, name string
		hide       bool
	}{{"equipments", "passwordHint", !technician}, {"items", "unitCost", !caller.Can(ViewCost)}} {
		if !hide.hide {
			continue
		}
		list, _ := view.Get(hide.list)
		rows, _ := list.([]any)
		for _, each := range rows {
			if row, ok := each.(*core.Object); ok {
				row.Set(hide.name, nil)
			}
		}
	}
	for _, signature := range [][2]string{{"customerSignaturePath", "customerSignatureUrl"},
		{"technicianSignaturePath", "technicianSignatureUrl"}} {
		view.Set(signature[1], app.Images.URLOf(record.Get(signature[0])))
	}
	var promised *time.Time
	if at, ok := record.Get("promisedAt").(time.Time); ok {
		promised = &at
	}
	view.Set("overdue", overdue(promised, status(record)))
	entries, ok := record.Preloaded.([]any)
	if !ok {
		histories, err := statusHistories(app, caller, []uuid.UUID{record.Id()})
		if err != nil {
			return err
		}
		entries = histories[record.Id()]
	}
	if entries == nil {
		entries = []any{}
	}
	view.Set("history", entries)
	return nil
}

// Preload is the status history of a page of orders in one query (core.Preloader)
func (orderHooks) Preload(app *core.App, caller *core.Caller, records []*core.Record) error {
	ids := make([]uuid.UUID, len(records))
	for i, r := range records {
		ids[i] = r.Id()
	}
	histories, err := statusHistories(app, caller, ids)
	if err != nil {
		return err
	}
	for _, r := range records {
		entries := histories[r.Id()]
		if entries == nil {
			entries = []any{}
		}
		r.Preloaded = entries
	}
	return nil
}

// statusHistories are the status changes of the orders, each in the order they happened
func statusHistories(app *core.App, caller *core.Caller, orders []uuid.UUID) (map[uuid.UUID][]any, error) {
	histories := map[uuid.UUID][]any{}
	ctx := context.Background()
	err := app.DB.Read(ctx, caller.CompanyID, func(q core.Querier) error {
		rows, err := q.Query(ctx, `select id, created_at, created_by, service_order_id, from_status, to_status, notes,
			changed_at from service_order_status_history where service_order_id = any($1)
			order by service_order_id, changed_at, id`, orders)
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			var id, order uuid.UUID
			var created, changed time.Time
			var by *uuid.UUID
			var from, notes *string
			var to string
			if err := rows.Scan(&id, &created, &by, &order, &from, &to, &notes, &changed); err != nil {
				return core.DBErr(err)
			}
			var createdBy any
			if by != nil {
				createdBy = *by
			}
			histories[order] = append(histories[order], core.Obj("id", id, "createdAt", core.Instant(created),
				"createdBy", createdBy, "serviceOrderId", order, "fromStatus", optionalText(from), "toStatus", to,
				"notes", optionalText(notes), "changedAt", core.Instant(changed)))
		}
		return core.DBErr(rows.Err())
	})
	return histories, err
}

func optionalText(s *string) any {
	if s == nil {
		return nil
	}
	return *s
}

func (orderHooks) Owner(_ *core.App, caller *core.Caller) []string {
	if caller.Can(ViewAll) {
		return nil
	}
	return []string{"technicianId", "attendantId"}
}

func (orderHooks) Filter(origin core.Origin, q *core.Query) error {
	for _, f := range []struct {
		name, column string
		after        int
	}{{"openedFrom", "opened_at >= ", 0}, {"openedTo", "opened_at < ", 1},
		{"promisedFrom", "promised_at >= ", 0}, {"promisedTo", "promised_at < ", 1}} {
		date, err := origin.DateParam(f.name)
		if err != nil {
			return err
		}
		if date != nil {
			q.Push(" and " + f.column).Bind(core.StartOfDay(date.AddDate(0, 0, f.after)))
		}
	}
	if origin.Flag("overdue") {
		q.Push(" and promised_at < ").Bind(core.Now()).Push(" and status not in ('completed', 'delivered', 'cancelled')")
	}
	if text, _ := origin.Param("q"); strings.TrimSpace(text) != "" {
		like := core.SearchPattern(text)
		q.Push(" and (")
		core.PushSearch(q, like, "code", "contact_name", "reported_issue")
		q.Push(" or customer_id in (select id from partner where ")
		core.PushSearch(q, like, "name")
		q.Push(") or exists (select 1 from service_order_equipment e where e.service_order_id = service_order.id and ")
		core.PushSearch(q, like, "e.serial_number", "e.imei", "e.model", "e.equipment_type")
		q.Push("))")
	}
	return nil
}

type handlers struct{ app *core.App }

type replaceInput struct {
	core.ID
	core.RecordBody
}

// replace changes a part of the order with the checks of a PUT
func (h handlers) replace(child int) func(context.Context, *replaceInput) (*core.Raw, error) {
	return func(ctx context.Context, in *replaceInput) (*core.Raw, error) {
		name := Order.Children[child].Name
		body, err := in.Value()
		if err != nil {
			return nil, err
		}
		given, _ := body.Value.(map[string]any)
		list, present := given[name]
		rows, err := sales.ReplacingRows(&Order.Children[child], list, present)
		if err != nil {
			return nil, err
		}
		a, err := core.Act(ctx, h.app, &Order, in.ID.ID)
		if err != nil {
			return nil, err
		}
		defer a.Tx.Close()
		if s := a.Status(); !slices.Contains(editable, s) {
			return nil, core.InvalidStatus(s, "alterar")
		}
		before := parts(a.Record)
		a.Record.Children[child] = rows
		if err := totals(a.Tx, a.Record); err != nil {
			return nil, err
		}
		if a.Record.Bool("stockReserved") {
			if err := stock.Release(a.Tx, warehouse(a.Record), before); err != nil {
				return nil, err
			}
			if err := stock.Reserve(a.Tx, warehouse(a.Record), parts(a.Record)); err != nil {
				return nil, err
			}
		}
		return a.Done(ctx, h.app)
	}
}

type assignInput struct {
	core.ID
	Body struct {
		TechnicianID uuid.UUID `json:"technicianId" doc:"Um membro ativo da empresa"`
	}
}

func (h handlers) assign(ctx context.Context, in *assignInput) (*core.Raw, error) {
	a, err := core.Act(ctx, h.app, &Order, in.ID.ID)
	if err != nil {
		return nil, err
	}
	defer a.Tx.Close()
	if s := a.Status(); s == "delivered" || s == "cancelled" {
		return nil, core.InvalidStatus(s, "atribuir")
	}
	if err := requireMember(a.Tx, in.Body.TechnicianID, "technicianId"); err != nil {
		return nil, err
	}
	a.Record.Set("technicianId", in.Body.TechnicianID)
	return a.Done(ctx, h.app)
}

// returnParts: the parts that left the stock come back at the cost they left with
func returnParts(tx *core.Tx, order *core.Record) error {
	child := items()
	var applied []stock.Line
	for _, row := range order.Children[1] {
		if done, _ := row.Get(child, "stockApplied").(bool); done {
			quantity := dec(row.Get(child, "quantity"))
			line := stock.NewLine(*uuidOf(row.Get(child, "productId")), &quantity)
			if cost, ok := row.Get(child, "unitCost").(decimal.Decimal); ok {
				line.UnitCost = &cost
			}
			applied = append(applied, line)
		}
	}
	source := stock.SourceOf("service_order_return", "service_order", order.Id())
	if _, err := stock.MoveLines(tx, warehouse(order), stock.In, source, applied, false); err != nil {
		return err
	}
	for i := range order.Children[1] {
		order.Children[1][i].Set(child, "stockApplied", false)
	}
	return nil
}

type statusInput struct {
	core.ID
	Body struct {
		Status string  `json:"status" enum:"diagnosing,awaiting_approval,in_progress,awaiting_parts,cancelled"`
		Notes  *string `json:"notes,omitempty" nullable:"true" maxLength:"1000" doc:"Vai para o histórico; o motivo, ao cancelar"`
	}
}

// moveStatus is the transitions of 04 §11.4 that need no data: into in_progress the parts
// are reserved (and startedAt set the first time); reopening a completed order brings its
// parts back to the stock and needs service_orders.complete; cancelled needs
// service_orders.cancel
func (h handlers) moveStatus(ctx context.Context, in *statusInput) (*core.Raw, error) {
	r := in.Body
	to := r.Status
	a, err := core.Act(ctx, h.app, &Order, in.ID.ID)
	if err != nil {
		return nil, err
	}
	defer a.Tx.Close()
	if to == "cancelled" {
		if err := a.Caller.Require("service_orders.cancel"); err != nil {
			return nil, err
		}
		reason := "Cancelada"
		if r.Notes != nil && strings.TrimSpace(*r.Notes) != "" {
			reason = *r.Notes
		}
		if err := cancel(a, reason); err != nil {
			return nil, err
		}
		return a.Done(ctx, h.app)
	}
	from := a.Status()
	if !slices.Contains(transitions(from), to) {
		return nil, core.Conflict("invalid_transition", fmt.Sprintf("A OS não vai de %s para %s.", from, to))
	}
	order := a.Record
	if from == "completed" {
		if err := a.Caller.Require("service_orders.complete"); err != nil {
			return nil, err
		}
		if err := returnParts(a.Tx, order); err != nil {
			return nil, err
		}
		order.Set("completedAt", nil)
		order.Set("warrantyUntil", nil)
	}
	if to == "in_progress" {
		if order.Get("startedAt") == nil {
			order.Set("startedAt", a.Tx.Now)
		}
		if !order.Bool("stockReserved") {
			if err := stock.Reserve(a.Tx, warehouse(order), parts(order)); err != nil {
				return nil, err
			}
			order.Set("stockReserved", true)
		}
	}
	if to == "awaiting_approval" {
		order.Set("approvalStatus", "pending")
	}
	if err := moveTo(a.Tx, order, to, r.Notes); err != nil {
		return nil, err
	}
	return a.Done(ctx, h.app)
}

type approvalInput struct {
	core.ID
	Body struct {
		Approved       bool    `json:"approved"`
		ApprovedByName *string `json:"approvedByName,omitempty" nullable:"true" maxLength:"255" doc:"Quem respondeu pelo cliente"`
		Channel        *string `json:"channel,omitempty" nullable:"true" enum:"presencial,whatsapp,telefone,email"`
	}
}

// approval is the customer's answer to the quote
func (h handlers) approval(ctx context.Context, in *approvalInput) (*core.Raw, error) {
	r := in.Body
	a, err := core.Act(ctx, h.app, &Order, in.ID.ID)
	if err != nil {
		return nil, err
	}
	defer a.Tx.Close()
	current := a.Status()
	if current != "awaiting_approval" {
		return nil, core.InvalidStatus(current, "aprovar")
	}
	order := a.Record
	if r.Approved {
		order.Set("approvalStatus", "approved")
	} else {
		order.Set("approvalStatus", "rejected")
	}
	order.Set("approvedAt", a.Tx.Now)
	order.Set("approvedByName", optionalText(r.ApprovedByName))
	order.Set("approvalChannel", optionalText(r.Channel))
	// Rejected, it stays waiting: it is completed with what was done (the diagnosis fee)
	if r.Approved {
		by := "cliente"
		if r.ApprovedByName != nil {
			by = *r.ApprovedByName
		}
		err = moveTo(a.Tx, order, "approved", ptr("Aprovada por "+by))
	} else {
		err = history(a.Tx, order.Id(), &current, current, ptr("Orçamento recusado"))
	}
	if err != nil {
		return nil, err
	}
	return a.Done(ctx, h.app)
}

type completeInput struct {
	core.ID
	Body struct {
		Diagnosis    *string `json:"diagnosis,omitempty" nullable:"true" maxLength:"5000"`
		Solution     *string `json:"solution,omitempty" nullable:"true" maxLength:"5000" doc:"O diagnóstico ou a solução, dados aqui ou já na OS"`
		WarrantyDays *int64  `json:"warrantyDays,omitempty" nullable:"true" minimum:"0" maximum:"3650"`
	}
}

// complete takes the parts out of the stock: -> completed
func (h handlers) complete(ctx context.Context, in *completeInput) (*core.Raw, error) {
	r := in.Body
	a, err := core.Act(ctx, h.app, &Order, in.ID.ID)
	if err != nil {
		return nil, err
	}
	defer a.Tx.Close()
	order := a.Record
	current := a.Status()
	approval, _ := order.Text("approvalStatus")
	if current != "in_progress" && !(current == "awaiting_approval" && approval == "rejected") {
		return nil, core.InvalidStatus(current, "concluir")
	}
	if r.Diagnosis != nil {
		order.Set("diagnosis", *r.Diagnosis)
	}
	if r.Solution != nil {
		order.Set("solution", *r.Solution)
	}
	if r.WarrantyDays != nil {
		order.Set("warrantyDays", *r.WarrantyDays)
	}
	blank := func(name string) bool { t, ok := order.Text(name); return !ok || strings.TrimSpace(t) == "" }
	if blank("diagnosis") && blank("solution") {
		return nil, core.Invalid("solution", "Informe o diagnóstico ou a solução.")
	}
	if order.Bool("stockReserved") {
		if err := stock.Release(a.Tx, warehouse(order), parts(order)); err != nil {
			return nil, err
		}
		order.Set("stockReserved", false)
	}
	child := items()
	var pieces []int
	for i, row := range order.Children[1] {
		if unapplied(row) {
			pieces = append(pieces, i)
		}
	}
	source := stock.SourceOf("service_order", "service_order", order.Id())
	moved, err := stock.MoveLines(a.Tx, warehouse(order), stock.Out, source, parts(order), false)
	if err != nil {
		return nil, err
	}
	for n, i := range pieces {
		row := &order.Children[1][i]
		var unitCost decimal.Decimal
		if n < len(moved) && moved[n] != nil {
			unitCost = moved[n].UnitCost
		} else {
			err := a.Tx.Row("select average_cost from product where id = $1", row.Get(child, "productId")).Scan(&unitCost)
			if err != nil && !core.IsNoRows(err) {
				return nil, core.DBErr(err)
			}
		}
		row.Set(child, "unitCost", unitCost.Round(4))
		row.Set(child, "stockApplied", true)
	}
	order.Set("completedAt", a.Tx.Now)
	warranty, _ := order.Get("warrantyDays").(int64)
	order.Set("warrantyUntil", core.Date{Time: core.Today().AddDate(0, 0, int(max(warranty, 0)))})
	if err := moveTo(a.Tx, order, "completed", nil); err != nil {
		return nil, err
	}
	return a.Done(ctx, h.app)
}

// deliverWork delivers a completed order: payments covering the total or a payment term
// (one receivable), with the rules of the sale (04 §11.3), in the category of what weighs
// more (services or parts)
func deliverWork(tx *core.Tx, order *core.Record, term *uuid.UUID, payments []sales.Payment) error {
	if s := status(order); s != "completed" {
		return core.InvalidStatus(s, "entregar")
	}
	category := finance.SalesCategory
	if !amount(order, "subtotalServices").LessThan(amount(order, "subtotalProducts")) {
		category = finance.ServicesCategory
	}
	if term == nil {
		term = uuidOf(order.Get("paymentTermId"))
	}
	code, _ := order.Text("code")
	store, _ := order.UUIDOf("storeId")
	total := amount(order, "total")
	charge := &sales.Charge{SourceType: "service_order", SourceID: order.Id(), Label: "OS " + code,
		Customer: uuidOf(order.Get("customerId")), Store: store, IssueDate: core.Date{Time: core.Today()},
		PaymentTerm: term, Total: total, CategoryCode: category}
	switch {
	case len(payments) == 0 && total.IsPositive():
		var installments any
		found := false
		if charge.PaymentTerm != nil {
			var err error
			if installments, found, err = finance.TermInstallments(tx, *charge.PaymentTerm); err != nil {
				return err
			}
		}
		if !found {
			return core.Invalid("payments", "Informe os pagamentos ou a condição de pagamento.")
		}
		if err := sales.Receivable(tx, charge, installments); err != nil {
			return err
		}
	case len(payments) > 0:
		checked, err := sales.CheckPayments(tx, charge, payments)
		if err != nil {
			return err
		}
		if err := sales.Collect(tx, charge, payments, checked); err != nil {
			return err
		}
	}
	order.Set("paidAmount", total.Round(2))
	order.Set("deliveredAt", tx.Now)
	return moveTo(tx, order, "delivered", nil)
}

// lock is the order in the transaction, locked, for the signature swaps
func (h handlers) lock(caller *core.Caller, tx *core.Tx, id uuid.UUID) (*core.Record, error) {
	order, err := core.Find(tx.Ctx(), tx, &Order, id, true)
	if err == nil && order == nil {
		err = core.NotFound()
	}
	if err != nil {
		return nil, err
	}
	if err := core.RequireVisible(h.app, caller, order); err != nil {
		return nil, err
	}
	return order, nil
}

type deliverInput struct {
	core.ID
	core.RecordBody
}

var dataURL = regexp.MustCompile("^data:image/[a-z]+;base64,")

func (h handlers) deliver(ctx context.Context, in *deliverInput) (*core.Raw, error) {
	body, err := in.Value()
	if err != nil {
		return nil, err
	}
	given, _ := body.Value.(map[string]any)
	child := sales.PaymentsChild()
	rows, err := child.ReadRows(given["payments"])
	if err != nil {
		return nil, err
	}
	var errs core.Errors
	child.Check(rows, &errs)
	if err := errs.Check(); err != nil {
		return nil, err
	}
	payments := sales.PaymentsOf(rows)
	var term *uuid.UUID
	if text, ok := given["paymentTermId"].(string); ok {
		if id, err := uuid.Parse(text); err == nil {
			term = &id
		}
	}
	id := in.ID.ID
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	var signature []byte
	if text, _ := given["signature"].(string); strings.TrimSpace(text) != "" {
		data := dataURL.ReplaceAllString(strings.TrimSpace(text), "")
		if signature, err = base64.StdEncoding.DecodeString(data); err != nil {
			return nil, core.Invalid("signature", "A assinatura deve ser uma imagem PNG em base64.")
		}
	}
	deliverIn := func(key *string) (*string, error) {
		tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
		if err != nil {
			return nil, err
		}
		defer tx.Close()
		existing, err := h.lock(caller, tx, id)
		if err != nil {
			return nil, err
		}
		order := existing.Clone()
		if err := deliverWork(tx, order, term, payments); err != nil {
			return nil, err
		}
		var previous *string
		if signature != nil {
			if p, ok := order.Text("customerSignaturePath"); ok {
				previous = &p
			}
			if key != nil {
				order.Set("customerSignaturePath", *key)
			} else {
				order.Set("customerSignaturePath", nil)
			}
		}
		if err := core.Write(tx, existing, order); err != nil {
			return nil, err
		}
		return previous, tx.Commit()
	}
	if signature == nil {
		_, err = deliverIn(nil)
	} else {
		err = h.app.Images.Replace(ctx, fmt.Sprintf("%s/service-orders/%s/signature", tenant, id), signature, deliverIn)
	}
	if err != nil {
		return nil, err
	}
	view, err := core.Answer(ctx, h.app, caller, &Order, id)
	if err != nil {
		return nil, err
	}
	return core.Reply(view), nil
}

func (h handlers) cancelOrder(ctx context.Context, in *core.CancelInput) (*core.Raw, error) {
	reason, err := in.Reason()
	if err != nil {
		return nil, err
	}
	a, err := core.Act(ctx, h.app, &Order, in.ID.ID)
	if err != nil {
		return nil, err
	}
	defer a.Tx.Close()
	if err := cancel(a, reason); err != nil {
		return nil, err
	}
	return a.Done(ctx, h.app)
}

// cancel is any status before delivered -> cancelled
func cancel(a *core.Action, reason string) error {
	if s := a.Status(); s == "delivered" || s == "cancelled" {
		return core.InvalidStatus(s, "cancelar")
	}
	order := a.Record
	if order.Bool("stockReserved") {
		if err := stock.Release(a.Tx, warehouse(order), parts(order)); err != nil {
			return err
		}
		order.Set("stockReserved", false)
	}
	if err := returnParts(a.Tx, order); err != nil {
		return err
	}
	reason = strings.TrimSpace(reason)
	order.Set("cancelledAt", a.Tx.Now)
	order.Set("cancelReason", reason)
	return moveTo(a.Tx, order, "cancelled", &reason)
}

// signature is the PNG of the customer's or the technician's signature
func (h handlers) signature(ctx context.Context, in *core.UploadInput) (*core.Raw, error) {
	data, fields, err := in.File()
	if err != nil {
		return nil, err
	}
	id := in.ID.ID
	caller := core.CallerOf(ctx)
	var field string
	switch fields["kind"] {
	case "customer":
		field = "customerSignaturePath"
	case "technician":
		field = "technicianSignaturePath"
	default:
		return nil, core.Invalid("kind", "Informe customer ou technician.")
	}
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	err = h.app.Images.Replace(ctx, fmt.Sprintf("%s/service-orders/%s/signature", tenant, id), data, func(key *string) (*string, error) {
		tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
		if err != nil {
			return nil, err
		}
		defer tx.Close()
		existing, err := h.lock(caller, tx, id)
		if err != nil {
			return nil, err
		}
		if status(existing) == "cancelled" {
			return nil, core.InvalidStatus("cancelled", "assinar")
		}
		var previous *string
		if p, ok := existing.Text(field); ok {
			previous = &p
		}
		order := existing.Clone()
		if key != nil {
			order.Set(field, *key)
		} else {
			order.Set(field, nil)
		}
		if err := core.Write(tx, existing, order); err != nil {
			return nil, err
		}
		return previous, tx.Commit()
	})
	if err != nil {
		return nil, err
	}
	view, err := core.Answer(ctx, h.app, caller, &Order, id)
	if err != nil {
		return nil, err
	}
	return core.Reply(view), nil
}

// BoardCard is an order on the board
type BoardCard struct {
	ID           uuid.UUID  `json:"id"`
	Code         string     `json:"code"`
	Priority     string     `json:"priority"`
	CustomerID   uuid.UUID  `json:"customerId"`
	CustomerName *string    `json:"customerName"`
	TechnicianID *uuid.UUID `json:"technicianId" nullable:"true"`
	PromisedAt   *string    `json:"promisedAt" format:"date-time"`
	Overdue      bool       `json:"overdue" doc:"Passou da data prometida"`
	Total        string     `json:"total" doc:"Com 2 casas"`
}

// BoardColumn is the orders of a status (the first 50 by the promised date) and how many
type BoardColumn struct {
	Status string      `json:"status"`
	Count  int64       `json:"count"`
	Orders []BoardCard `json:"orders"`
}

// board is the open orders by status, with the counts
func (h handlers) board(ctx context.Context, _ *struct{}) (*core.Out[[]BoardColumn], error) {
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	all := caller.Can(ViewAll)
	mine := func(q *core.Query) {
		if !all {
			q.Push(" and (o.technician_id = ").Bind(caller.UserID).Push(" or o.attendant_id = ").Bind(caller.UserID).Push(")")
		}
	}
	counts := core.NewQuery("select o.status, count(*) from service_order o where true")
	mine(counts)
	counts.Push(" group by o.status")
	cards := core.NewQuery(`select * from (select o.id, o.code, o.priority, o.customer_id, p.name as customer_name,
		o.technician_id, o.promised_at, o.status, o.total, o.number, row_number() over (partition by o.status
		order by o.promised_at is null, o.promised_at, o.number) as position
		from service_order o left join partner p on p.id = o.customer_id where true`)
	mine(cards)
	cards.Push(") ranked where position <= 50 order by promised_at is null, promised_at, number")
	byStatus := map[string]int64{}
	orders := map[string][]BoardCard{}
	err = h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		rows, err := q.Query(ctx, counts.SQL(), counts.Args...)
		if err != nil {
			return core.DBErr(err)
		}
		for rows.Next() {
			var s string
			var n int64
			if err := rows.Scan(&s, &n); err != nil {
				rows.Close()
				return core.DBErr(err)
			}
			byStatus[s] = n
		}
		rows.Close()
		if rows, err = q.Query(ctx, cards.SQL(), cards.Args...); err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			var card BoardCard
			var s string
			var promised *time.Time
			var total decimal.Decimal
			var number, position int64
			if err := rows.Scan(&card.ID, &card.Code, &card.Priority, &card.CustomerID, &card.CustomerName,
				&card.TechnicianID, &promised, &s, &total, &number, &position); err != nil {
				return core.DBErr(err)
			}
			if promised != nil {
				at := core.Instant(*promised)
				card.PromisedAt = &at
			}
			card.Overdue, card.Total = overdue(promised, s), core.Scaled(total, 2)
			orders[s] = append(orders[s], card)
		}
		return core.DBErr(rows.Err())
	})
	if err != nil {
		return nil, err
	}
	columns := []BoardColumn{}
	for _, s := range board {
		list := orders[s]
		if list == nil {
			list = []BoardCard{}
		}
		columns = append(columns, BoardColumn{Status: s, Count: byStatus[s], Orders: list})
	}
	return core.Typed(columns), nil
}

// Printed is the data of a printed order
type Printed struct {
	Company      *sales.Party `json:"company"`
	Store        *sales.Party `json:"store"`
	Customer     *sales.Party `json:"customer"`
	Order        *core.Object `json:"order"`
	TotalInWords string       `json:"totalInWords"`
}

// printOrder is the data of the printed order (entry and delivery)
func (h handlers) printOrder(ctx context.Context, in *core.ID) (*core.Raw, error) {
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	var order *core.Record
	var printed Printed
	err = h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		var err error
		if order, err = core.Find(ctx, q, &Order, in.ID, false); err != nil {
			return err
		}
		if order == nil {
			return core.NotFound()
		}
		if err := core.RequireVisible(h.app, caller, order); err != nil {
			return err
		}
		var name string
		var document, email, phone *string
		err = q.QueryRow(ctx, "select name, document, email, phone from partner where id = $1", order.Get("customerId")).
			Scan(&name, &document, &email, &phone)
		if err != nil && !core.IsNoRows(err) {
			return core.DBErr(err)
		}
		if err == nil {
			if p, ok := order.Text("contactPhone"); ok {
				phone = &p
			}
			printed.Customer = &sales.Party{Name: name, Document: document, Email: email, Phone: phone}
		}
		if printed.Company, err = sales.CompanyParty(ctx, q, tenant); err != nil {
			return err
		}
		printed.Store, err = sales.StoreParty(ctx, q, uuidOf(order.Get("storeId")))
		return err
	})
	if err != nil {
		return nil, err
	}
	if printed.Order, err = core.Present(h.app, caller, order); err != nil {
		return nil, err
	}
	printed.TotalInWords = sales.InWords(amount(order, "total"))
	return core.Reply(printed), nil
}

func Routes(app *core.App, api huma.API) {
	h := handlers{app: app}
	const base, tag = "/v1/service-orders", "ServiceOrders"
	order := core.Ref(api, &Order)
	core.Routes(app, api, base, &Order)
	huma.Register(api, core.Op(http.MethodGet, base+"/board", "board-service-orders", tag,
		"As OS abertas por status, com as contagens", core.Auth(Order.Action("read"))), h.board)
	for i, summary := range []string{"Troca os equipamentos", "Troca os itens (serviços e peças)"} {
		child := &Order.Children[i]
		body := &huma.Schema{Type: "object", Required: []string{child.Name}, Properties: map[string]*huma.Schema{
			child.Name: {Type: "array", Items: core.ChildRef(api, &Order, child)},
		}}
		body.PrecomputeMessages()
		huma.Register(api, core.ActionOp(api, &Order, http.MethodPut, base, child.Name, summary, "service_orders.update",
			core.Accepts(body, true)), h.replace(i))
	}
	huma.Register(api, core.ActionOp(api, &Order, http.MethodPost, base, "assign", "Atribui o técnico",
		"service_orders.assign"), h.assign)
	huma.Register(api, core.ActionOp(api, &Order, http.MethodPost, base, "status",
		"Muda o status (04 §11.4); para cancelled, service_orders.cancel", "service_orders.update"), h.moveStatus)
	huma.Register(api, core.ActionOp(api, &Order, http.MethodPost, base, "approval",
		"A resposta do cliente ao orçamento", "service_orders.update"), h.approval)
	huma.Register(api, core.ActionOp(api, &Order, http.MethodPost, base, "complete",
		"Conclui: tira as peças do estoque", "service_orders.complete"), h.complete)
	deliver := &huma.Schema{Type: "object", Properties: map[string]*huma.Schema{
		"paymentTermId": {Type: "string", Format: "uuid", Nullable: true,
			Description: "Sem pagamentos: um contas a receber pela condição (a da OS quando não dada)"},
		"signature": {Type: "string", Nullable: true, Description: "A assinatura do cliente, PNG em base64"},
		"payments":  {Type: "array", Items: core.ChildRef(api, &sales.Order, sales.PaymentsChild())},
	}}
	deliver.PrecomputeMessages()
	huma.Register(api, core.ActionOp(api, &Order, http.MethodPost, base, "deliver",
		"Entrega: os pagamentos ou o contas a receber", "service_orders.complete", core.Accepts(deliver, true)), h.deliver)
	huma.Register(api, core.ActionOp(api, &Order, http.MethodPost, base, "cancel", "Cancela antes da entrega",
		"service_orders.cancel"), h.cancelOrder)
	core.RegisterUpload(api, core.ActionOp(api, &Order, http.MethodPut, base, "signature",
		"A assinatura do cliente ou do técnico (kind)", "service_orders.update"), h.signature, "kind")
	party := core.SchemaOf(api, sales.Party{})
	huma.Register(api, core.Op(http.MethodGet, base+"/{id}/print", "print-service-orders", tag,
		"Os dados da OS impressa (entrada e entrega)", core.Auth(Order.Action("read")), core.Answers(http.StatusNotFound),
		core.Responds(http.StatusOK, sales.PrintSchema(api, "order", order, map[string]*huma.Schema{
			"customer":     {AnyOf: []*huma.Schema{party, {Type: "null"}}},
			"totalInWords": {Type: "string", Description: "O total por extenso"},
		}))), h.printOrder)
}
