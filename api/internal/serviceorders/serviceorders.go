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
	"regexp"
	"slices"
	"strconv"
	"strings"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/contracts"
	"decisao/internal/core"
	"decisao/internal/finance"
	"decisao/internal/registers"
	"decisao/internal/sales"
	"decisao/internal/stock"
)

const (
	ViewAll  = "service_orders.view_all"
	ViewCost = "products.view_cost"
	// Who opens orders without connection (the desktop, the mobile): sends offlineAt
	Offline = "service_orders.offline"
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
	StoreField: "storeId",
	Fields: []core.Field{
		core.F("number", "number", core.BigInt).In(core.ReadOnly),
		// OS-000001
		core.F("code", "code", core.Text).In(core.ReadOnly),
		core.F("status", "status", core.Text).In(core.ReadOnly).OneOf("open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts", "completed", "delivered", "cancelled").Or("open"),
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
		// When it was opened at a counter without connection (the desktop, 12 §4.3): taken on
		// create only, it gives the openedAt
		core.F("offlineAt", "offline_at", core.InstantKind),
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
				core.F("kind", "kind", core.Text).In(core.ReadOnly).Value("product").OneOf("product", "service"),
				core.F("productId", "product_id", core.UUID).With(core.NotNull),
				core.F("description", "description", core.Text).With(core.Max(255)),
				// The código de tributação nacional of the service when the item was saved (11 §11.2)
				core.F("serviceCode", "service_code", core.Text).In(core.ReadOnly),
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
				// Of a part tracked by lot or serial: [{code, quantity}] that leave, adding to the
				// quantity; required to complete
				core.F("lots", "lots", core.JSONKind).ListOf("LotInput").OrEmpty(),
			},
			Rules: []core.Rule{core.Max(500)},
		},
		// The questionnaire of the opening (questions.go): the answer to a question of the
		// company, with the text and the type of the question when it was answered
		{
			Name: "answers", Table: "service_order_answer", ParentColumn: "service_order_id", Order: "line, id",
			Fields: []core.Field{
				core.F("line", "line", core.SmallInt).In(core.ReadOnly).Value(0),
				core.F("questionId", "question_id", core.UUID).With(core.NotNull),
				core.F("question", "question", core.Text).In(core.ReadOnly).Value(""),
				core.F("answerType", "answer_type", core.Text).In(core.ReadOnly).Value("text").OneOf(answerTypes...),
				// A yes_no is answered Sim or Não; a choice, one of the options
				core.F("answer", "answer", core.Text).With(core.Max(2000)),
			},
			Rules: []core.Rule{core.Max(100)},
		},
	},
	// q is handled by the filter: it also looks in the customer and the equipments
	Extra: []string{"q", "openedFrom", "openedTo", "promisedFrom", "promisedTo", "overdue"},
	Hooks: orderHooks{},
	// The desktop sends the orders it opened offline again until it gets an answer
	ClientIDs: true,
}

func equipments() *core.Child { return &Order.Children[0] }
func items() *core.Child      { return &Order.Children[1] }
func answers() *core.Child    { return &Order.Children[2] }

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
			line := stock.NewLine(*uuidOf(row.Get(child, "productId")), &quantity)
			line.Lots = stock.ItemLots(child, &row)
			lines = append(lines, line)
		}
	}
	return lines
}

func requireMember(tx *core.Tx, user uuid.UUID, field string) error {
	var active bool
	if err := tx.Row("select exists (select 1 from membership where tenant_id = $2 and user_id = $1 and status = 'active')", user, tx.Tenant).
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
	if err := stock.CheckItemLots(tx, order, 1, false, nil); err != nil {
		return err
	}
	child := items()
	type itemProduct struct {
		kind, name string
		price      decimal.Decimal
		active     bool
		code       *string
	}
	prodIDs := make([]uuid.UUID, 0, len(order.Children[1]))
	techIDs := make([]uuid.UUID, 0, len(order.Children[1]))
	for i := range order.Children[1] {
		row := &order.Children[1][i]
		if id := uuidOf(row.Get(child, "productId")); id != nil {
			prodIDs = append(prodIDs, *id)
		}
		if tech := uuidOf(row.Get(child, "technicianId")); tech != nil {
			techIDs = append(techIDs, *tech)
		}
	}
	byProd := make(map[uuid.UUID]itemProduct, len(prodIDs))
	if len(prodIDs) > 0 {
		rows, err := tx.Query(tx.Ctx(),
			"select id, kind, name, sale_price, active, service_code from product where tenant_id = $1 and id = any($2)",
			tx.Tenant, prodIDs)
		if err != nil {
			return core.DBErr(err)
		}
		for rows.Next() {
			var pid uuid.UUID
			var p itemProduct
			if err := rows.Scan(&pid, &p.kind, &p.name, &p.price, &p.active, &p.code); err != nil {
				rows.Close()
				return core.DBErr(err)
			}
			byProd[pid] = p
		}
		rows.Close()
		if err := rows.Err(); err != nil {
			return core.DBErr(err)
		}
	}
	activeMembers := make(map[uuid.UUID]bool, len(techIDs))
	if len(techIDs) > 0 {
		rows, err := tx.Query(tx.Ctx(),
			"select user_id from membership where tenant_id = $1 and user_id = any($2) and status = 'active'",
			tx.Tenant, techIDs)
		if err != nil {
			return core.DBErr(err)
		}
		for rows.Next() {
			var uid uuid.UUID
			if err := rows.Scan(&uid); err != nil {
				rows.Close()
				return core.DBErr(err)
			}
			activeMembers[uid] = true
		}
		rows.Close()
		if err := rows.Err(); err != nil {
			return core.DBErr(err)
		}
	}
	products, services := decimal.Zero, decimal.Zero
	for i := range order.Children[1] {
		field := fmt.Sprintf("items[%d]", i)
		row := &order.Children[1][i]
		var p itemProduct
		if id := uuidOf(row.Get(child, "productId")); id != nil {
			p = byProd[*id]
		}
		if !p.active {
			return core.Invalid(field+".productId", "Produto não encontrado ou inativo.")
		}
		if technician := uuidOf(row.Get(child, "technicianId")); technician != nil && !activeMembers[*technician] {
			return core.Invalid(field+".technicianId", "O usuário não é um membro ativo da empresa.")
		}
		kind, name, price, code := p.kind, p.name, p.price, p.code
		row.Set(child, "line", int64(i+1))
		if kind != "service" {
			kind = "product"
		}
		row.Set(child, "kind", kind)
		if kind == "service" && code != nil && *code != "" {
			row.Set(child, "serviceCode", *code)
		} else {
			row.Set(child, "serviceCode", nil)
		}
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
	return tx.X(`insert into service_order_status_history (tenant_id, id, created_at, created_by, service_order_id, from_status,
		to_status, notes, changed_at) values ($8, $1, $2, $3, $4, $5, $6, $7, $2)`,
		core.NewID(), tx.Now, tx.Actor, order, from, to, text, tx.Tenant)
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
		record.Set("offlineAt", existing.Get("offlineAt"))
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
			// The warranty the company chose, unless the order says its own (02 §11)
			if _, sent := record.Body["warrantyDays"]; !sent {
				settings, err := core.LoadCompanySettings(tx.Ctx(), tx, tx.Tenant)
				if err != nil {
					return err
				}
				record.Set("warrantyDays", int64(settings.DefaultWarrantyDays))
			}
			if at, ok := record.Get("offlineAt").(time.Time); ok {
				// Opened without connection: who may (13 §1)
				if err := caller.Require(Offline); err != nil {
					return err
				}
				// A clock ahead of the server's is taken as now
				if at.After(tx.Now) {
					at = tx.Now
					record.Set("offlineAt", at)
				}
				record.Set("openedAt", at)
			}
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
		err := tx.Row("select name, active from partner where tenant_id = $1 and id = $2", tx.Tenant, *customer).Scan(&name, &active)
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
	if err := stock.ResolveStoreWarehouse(tx, record, false, "O depósito deve ser da loja da OS."); err != nil {
		return err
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
	if err := checkAnswers(tx, record, existing); err != nil {
		return err
	}
	if err := totals(tx, record); err != nil {
		return err
	}
	// While the work is on, the reservation follows the parts
	if existing != nil && existing.Bool("stockReserved") {
		return stock.RebalanceReservation(tx, warehouse(existing), parts(existing), warehouse(record), parts(record))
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
func (orderHooks) Present(ctx context.Context, app *core.App, caller *core.Caller, record *core.Record, view *core.Object) error {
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
		view.Set(signature[1], app.Images.URLOf(ctx, record.Get(signature[0])))
	}
	var promised *time.Time
	if at, ok := record.Get("promisedAt").(time.Time); ok {
		promised = &at
	}
	view.Set("overdue", overdue(promised, status(record)))
	loaded, ok := record.Preloaded.(preloaded)
	if !ok {
		all, err := preload(ctx, app, caller, []uuid.UUID{record.Id()})
		if err != nil {
			return err
		}
		loaded = all[record.Id()]
	}
	view.Set("history", orEmpty(loaded.history))
	view.Set("payments", orEmpty(loaded.payments))
	return nil
}

// preloaded is the status history and the payments of an order
type preloaded struct{ history, payments []any }

func orEmpty(list []any) []any {
	if list == nil {
		return []any{}
	}
	return list
}

// preload is the history and the payments of the orders
func preload(ctx context.Context, app *core.App, caller *core.Caller, ids []uuid.UUID) (map[uuid.UUID]preloaded, error) {
	histories, err := statusHistories(ctx, app, caller, ids)
	if err != nil {
		return nil, err
	}
	payments, err := orderPayments(ctx, app, caller, ids)
	if err != nil {
		return nil, err
	}
	all := map[uuid.UUID]preloaded{}
	for _, id := range ids {
		all[id] = preloaded{histories[id], payments[id]}
	}
	return all, nil
}

// orderPayments are the payments of the delivery of the orders, with the name and the kind of
// the method
func orderPayments(ctx context.Context, app *core.App, caller *core.Caller, orders []uuid.UUID) (map[uuid.UUID][]any, error) {
	payments := map[uuid.UUID][]any{}
	err := app.DB.Read(ctx, caller.CompanyID, func(q core.Querier) error {
		rows, err := q.Query(ctx, `select p.id, p.service_order_id, p.payment_method_id, m.name, m.kind, p.amount, p.installments,
			p.received_amount, p.authorization_code, p.card_brand, p.pix_txid, p.first_due_date, p.notes
			from service_order_payment p join payment_method m on m.tenant_id = p.tenant_id and m.id = p.payment_method_id
			where p.tenant_id = $2 and p.service_order_id = any($1) order by p.service_order_id, p.id`, orders, q.TenantID())
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			var id, order, method uuid.UUID
			var name, kind string
			var value decimal.Decimal
			var installments int16
			var received *decimal.Decimal
			var authorization, brand, txid, notes *string
			var due *time.Time
			if err := rows.Scan(&id, &order, &method, &name, &kind, &value, &installments, &received, &authorization,
				&brand, &txid, &due, &notes); err != nil {
				return core.DBErr(err)
			}
			var receivedAmount, firstDue any
			if received != nil {
				receivedAmount = received.StringFixed(2)
			}
			if due != nil {
				firstDue = due.Format(time.DateOnly)
			}
			payments[order] = append(payments[order], core.Obj("id", id, "paymentMethodId", method,
				"paymentMethodName", name, "paymentMethodKind", kind, "amount", value.StringFixed(2),
				"installments", installments, "receivedAmount", receivedAmount,
				"authorizationCode", optionalText(authorization), "cardBrand", optionalText(brand),
				"pixTxid", optionalText(txid), "firstDueDate", firstDue, "notes", optionalText(notes)))
		}
		return core.DBErr(rows.Err())
	})
	return payments, err
}

// Preload is the status history and the payments of a page of orders, in two queries
// (core.Preloader)
func (orderHooks) Preload(ctx context.Context, app *core.App, caller *core.Caller, records []*core.Record) error {
	ids := make([]uuid.UUID, len(records))
	for i, r := range records {
		ids[i] = r.Id()
	}
	all, err := preload(ctx, app, caller, ids)
	if err != nil {
		return err
	}
	for _, r := range records {
		r.Preloaded = all[r.Id()]
	}
	return nil
}

// statusHistories are the status changes of the orders, each in the order they happened
func statusHistories(ctx context.Context, app *core.App, caller *core.Caller, orders []uuid.UUID) (map[uuid.UUID][]any, error) {
	histories := map[uuid.UUID][]any{}
	err := app.DB.Read(ctx, caller.CompanyID, func(q core.Querier) error {
		rows, err := q.Query(ctx, `select id, created_at, created_by, service_order_id, from_status, to_status, notes,
			changed_at from service_order_status_history where tenant_id = $2 and service_order_id = any($1)
			order by service_order_id, changed_at, id`, orders, q.TenantID())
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
		q.Push(" or customer_id in (select id from partner where tenant_id = service_order.tenant_id and ")
		core.PushSearch(q, like, "name")
		q.Push(") or exists (select 1 from service_order_equipment e where e.tenant_id = service_order.tenant_id" +
			" and e.service_order_id = service_order.id and ")
		core.PushSearch(q, like, "e.serial_number", "e.imei", "e.model", "e.equipment_type")
		q.Push("))")
	}
	return nil
}

type handlers struct{ app *core.App }

// begin is an action on an order the caller can see
func (h handlers) begin(c fiber.Ctx, permission string) (*core.Action, error) {
	a, err := core.BeginAction(h.app, c, &Order, permission)
	if err != nil {
		return nil, err
	}
	if err := core.RequireVisible(h.app, a.Caller, a.Existing); err != nil {
		a.Tx.Close()
		return nil, err
	}
	return a, nil
}

// replace changes a part of the order with the checks of a PUT
func (h handlers) replace(c fiber.Ctx, child int) error {
	if _, err := h.app.Authenticate(c); err != nil {
		return err
	}
	name := Order.Children[child].Name
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	value, err := body.Required(name)
	if err != nil {
		return err
	}
	given, _ := value.(map[string]any)
	list, present := given[name]
	rows, err := sales.ReplacingRows(&Order.Children[child], list, present)
	if err != nil {
		return err
	}
	a, err := h.begin(c, "service_orders.update")
	if err != nil {
		return err
	}
	defer a.Tx.Close()
	if s := a.Status(); !slices.Contains(editable, s) {
		return core.InvalidStatus(s, "alterar")
	}
	before := parts(a.Record)
	a.Record.Children[child] = rows
	if err := totals(a.Tx, a.Record); err != nil {
		return err
	}
	if a.Record.Bool("stockReserved") {
		if err := stock.RebalanceReservation(a.Tx, warehouse(a.Record), before, warehouse(a.Record), parts(a.Record)); err != nil {
			return err
		}
	}
	return a.Finish(h.app, c)
}

type assignRequest struct {
	TechnicianID *uuid.UUID `json:"technicianId"`
}

func (h handlers) assign(c fiber.Ctx) error {
	if _, err := h.app.Authenticate(c); err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var r assignRequest
	if err := body.Parse("assign", &r); err != nil {
		return err
	}
	if r.TechnicianID == nil {
		return core.Invalid("technicianId", "não deve ser nulo")
	}
	a, err := core.BeginAction(h.app, c, &Order, "service_orders.assign")
	if err != nil {
		return err
	}
	defer a.Tx.Close()
	if s := a.Status(); s == "delivered" || s == "cancelled" {
		return core.InvalidStatus(s, "atribuir")
	}
	if err := requireMember(a.Tx, *r.TechnicianID, "technicianId"); err != nil {
		return err
	}
	a.Record.Set("technicianId", *r.TechnicianID)
	return a.Finish(h.app, c)
}

// returnParts: the parts that left the stock come back at the cost they left with
func returnParts(tx *core.Tx, order *core.Record) error {
	child := items()
	var applied []stock.Line
	for _, row := range order.Children[1] {
		if done, _ := row.Get(child, "stockApplied").(bool); done {
			quantity := dec(row.Get(child, "quantity"))
			line := stock.NewLine(*uuidOf(row.Get(child, "productId")), &quantity)
			line.Lots = stock.ItemLots(child, &row)
			if cost, ok := row.Get(child, "unitCost").(decimal.Decimal); ok {
				line.UnitCost = &cost
			}
			applied = append(applied, line)
		}
	}
	source := stock.SourceOf("service_order_return", "service_order", order.Id())
	source.LotsOptional = true
	if _, err := stock.MoveLines(tx, warehouse(order), stock.In, source, applied, false); err != nil {
		return err
	}
	for i := range order.Children[1] {
		order.Children[1][i].Set(child, "stockApplied", false)
	}
	return nil
}

type statusRequest struct {
	Status *string `json:"status"`
	Notes  *string `json:"notes"`
}

// moveStatus is the transitions of 04 §11.4 that need no data: into in_progress the parts
// are reserved (and startedAt set the first time); reopening a completed order brings its
// parts back to the stock and needs service_orders.complete; cancelled is /cancel
func (h handlers) moveStatus(c fiber.Ctx) error {
	if _, err := h.app.Authenticate(c); err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var r statusRequest
	if err := body.Parse("status", &r); err != nil {
		return err
	}
	var errs core.Errors
	core.Check(&errs, "status", optionalText(r.Status),
		[]core.Rule{core.NotNull, core.Pattern("diagnosing|awaiting_approval|in_progress|awaiting_parts|cancelled")})
	core.Check(&errs, "notes", optionalText(r.Notes), []core.Rule{core.Max(1000)})
	if err := errs.Check(); err != nil {
		return err
	}
	to := *r.Status
	if to == "cancelled" {
		reason := "Cancelada"
		if r.Notes != nil && strings.TrimSpace(*r.Notes) != "" {
			reason = *r.Notes
		}
		return h.cancel(c, reason)
	}
	a, err := h.begin(c, "service_orders.update")
	if err != nil {
		return err
	}
	defer a.Tx.Close()
	from := a.Status()
	if !slices.Contains(transitions(from), to) {
		return core.Conflict("invalid_transition", fmt.Sprintf("A OS não vai de %s para %s.", from, to))
	}
	order := a.Record
	if from == "completed" {
		if err := a.Caller.Require("service_orders.complete"); err != nil {
			return err
		}
		if err := returnParts(a.Tx, order); err != nil {
			return err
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
				return err
			}
			order.Set("stockReserved", true)
		}
	}
	if to == "awaiting_approval" {
		order.Set("approvalStatus", "pending")
	}
	if err := moveTo(a.Tx, order, to, r.Notes); err != nil {
		return err
	}
	return a.Finish(h.app, c)
}

type approvalRequest struct {
	Approved       *bool   `json:"approved"`
	ApprovedByName *string `json:"approvedByName"`
	Channel        *string `json:"channel"`
}

// approval is the customer's answer to the quote
func (h handlers) approval(c fiber.Ctx) error {
	if _, err := h.app.Authenticate(c); err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var r approvalRequest
	if err := body.Parse("approval", &r); err != nil {
		return err
	}
	var errs core.Errors
	if r.Approved == nil {
		errs.Add("approved", "não deve ser nulo")
	}
	core.Check(&errs, "approvedByName", optionalText(r.ApprovedByName), []core.Rule{core.Max(255)})
	core.Check(&errs, "channel", optionalText(r.Channel), []core.Rule{core.Pattern("presencial|whatsapp|telefone|email")})
	if err := errs.Check(); err != nil {
		return err
	}
	a, err := h.begin(c, "service_orders.update")
	if err != nil {
		return err
	}
	defer a.Tx.Close()
	current := a.Status()
	if current != "awaiting_approval" {
		return core.InvalidStatus(current, "aprovar")
	}
	order := a.Record
	approved := *r.Approved
	if approved {
		order.Set("approvalStatus", "approved")
	} else {
		order.Set("approvalStatus", "rejected")
	}
	order.Set("approvedAt", a.Tx.Now)
	order.Set("approvedByName", optionalText(r.ApprovedByName))
	order.Set("approvalChannel", optionalText(r.Channel))
	// Rejected, it stays waiting: it is completed with what was done (the diagnosis fee)
	if approved {
		by := "cliente"
		if r.ApprovedByName != nil {
			by = *r.ApprovedByName
		}
		err = moveTo(a.Tx, order, "approved", ptr("Aprovada por "+by))
	} else {
		err = history(a.Tx, order.Id(), &current, current, ptr("Orçamento recusado"))
	}
	if err != nil {
		return err
	}
	return a.Finish(h.app, c)
}

type completeRequest struct {
	Diagnosis    *string `json:"diagnosis"`
	Solution     *string `json:"solution"`
	WarrantyDays *int64  `json:"warrantyDays"`
}

// complete takes the parts out of the stock: -> completed
func (h handlers) complete(c fiber.Ctx) error {
	if _, err := h.app.Authenticate(c); err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var r completeRequest
	if err := body.Parse("complete", &r); err != nil {
		return err
	}
	var errs core.Errors
	core.Check(&errs, "diagnosis", optionalText(r.Diagnosis), []core.Rule{core.Max(5000)})
	core.Check(&errs, "solution", optionalText(r.Solution), []core.Rule{core.Max(5000)})
	var days any
	if r.WarrantyDays != nil {
		days = *r.WarrantyDays
	}
	core.Check(&errs, "warrantyDays", days, []core.Rule{core.Min(0), core.MaxValue(3650)})
	if err := errs.Check(); err != nil {
		return err
	}
	a, err := h.begin(c, "service_orders.complete")
	if err != nil {
		return err
	}
	defer a.Tx.Close()
	order := a.Record
	current := a.Status()
	approval, _ := order.Text("approvalStatus")
	if current != "in_progress" && !(current == "awaiting_approval" && approval == "rejected") {
		return core.InvalidStatus(current, "concluir")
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
		return core.Invalid("solution", "Informe o diagnóstico ou a solução.")
	}
	if order.Bool("stockReserved") {
		if err := stock.Release(a.Tx, warehouse(order), parts(order)); err != nil {
			return err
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
		return err
	}
	for n, i := range pieces {
		row := &order.Children[1][i]
		var unitCost decimal.Decimal
		if n < len(moved) && moved[n] != nil {
			unitCost = moved[n].UnitCost
		} else {
			err := a.Tx.Row("select average_cost from product where tenant_id = $1 and id = $2", a.Tx.Tenant, row.Get(child, "productId")).Scan(&unitCost)
			if err != nil && !core.IsNoRows(err) {
				return core.DBErr(err)
			}
		}
		row.Set(child, "unitCost", unitCost.Round(4))
		row.Set(child, "stockApplied", true)
	}
	order.Set("completedAt", a.Tx.Now)
	warranty, _ := order.Get("warrantyDays").(int64)
	order.Set("warrantyUntil", core.Date{Time: core.Today().AddDate(0, 0, int(max(warranty, 0)))})
	if err := moveTo(a.Tx, order, "completed", nil); err != nil {
		return err
	}
	return a.Finish(h.app, c)
}

// deliverWork delivers a completed order: payments covering the total or a payment term
// (one receivable), with the rules of the sale (04 §11.3), in the category of what weighs
// more (services or parts). The payments are kept in service_order_payment (11 §11.1), for
// the NF-e of the parts
func deliverWork(tx *core.Tx, order *core.Record, term *uuid.UUID, rows []core.ChildRecord) error {
	payments := sales.PaymentsOf(rows)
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
		if err := keepPayments(tx, order.Id(), rows); err != nil {
			return err
		}
	}
	order.Set("paidAmount", total.Round(2))
	order.Set("deliveredAt", tx.Now)
	return moveTo(tx, order, "delivered", nil)
}

// keepPayments writes the payments of the delivery, with the columns of the payments of a sale
func keepPayments(tx *core.Tx, order uuid.UUID, rows []core.ChildRecord) error {
	child := sales.PaymentsChild()
	for _, row := range rows {
		values := []any{tx.Tenant, core.NewID(), order, tx.Now, tx.Actor}
		for _, name := range paymentFields {
			value := row.Get(child, name)
			if name == "installments" && value == nil {
				value = int64(1)
			}
			values = append(values, value)
		}
		if err := tx.X(`insert into service_order_payment (tenant_id, id, service_order_id, created_at, created_by,
			payment_method_id, amount, installments, received_amount, authorization_code, card_brand, pix_txid,
			first_due_date, notes) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14)`, values...); err != nil {
			return err
		}
	}
	return nil
}

var paymentFields = []string{"paymentMethodId", "amount", "installments", "receivedAmount", "authorizationCode",
	"cardBrand", "pixTxid", "firstDueDate", "notes"}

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

type deliverRequest struct {
	PaymentTermID *uuid.UUID `json:"paymentTermId"`
	// PNG of the customer's signature, in base64
	Signature *string `json:"signature"`
	Payments  any     `json:"payments"`
}

var dataURL = regexp.MustCompile("^data:image/[a-z]+;base64,")

func (h handlers) deliver(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var r deliverRequest
	if err := body.Parse("deliver", &r); err != nil {
		return err
	}
	child := sales.PaymentsChild()
	rows, err := child.ReadRows(r.Payments)
	if err != nil {
		return err
	}
	var errs core.Errors
	child.Check(rows, &errs)
	if err := errs.Check(); err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	tenant, err := caller.Allow("service_orders.complete")
	if err != nil {
		return err
	}
	var signature []byte
	if r.Signature != nil && strings.TrimSpace(*r.Signature) != "" {
		data := dataURL.ReplaceAllString(strings.TrimSpace(*r.Signature), "")
		if signature, err = base64.StdEncoding.DecodeString(data); err != nil {
			return core.Invalid("signature", "A assinatura deve ser uma imagem PNG em base64.")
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
		if err := deliverWork(tx, order, r.PaymentTermID, rows); err != nil {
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
		return err
	}
	view, err := core.Answer(ctx, h.app, caller, &Order, id)
	if err != nil {
		return err
	}
	return core.OK(c, view)
}

func (h handlers) cancelOrder(c fiber.Ctx) error {
	if _, err := h.app.Authenticate(c); err != nil {
		return err
	}
	reason, err := sales.ReadReason(c)
	if err != nil {
		return err
	}
	return h.cancel(c, reason)
}

// cancel is any status before delivered -> cancelled
func (h handlers) cancel(c fiber.Ctx, reason string) error {
	a, err := h.begin(c, "service_orders.cancel")
	if err != nil {
		return err
	}
	defer a.Tx.Close()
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
	if err := moveTo(a.Tx, order, "cancelled", &reason); err != nil {
		return err
	}
	return a.Finish(h.app, c)
}

// signature is the PNG of the customer's or the technician's signature
func (h handlers) signature(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	data, fields, err := core.Upload(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	if err := caller.Require("service_orders.update"); err != nil {
		return err
	}
	var field string
	switch fields["kind"] {
	case "customer":
		field = "customerSignaturePath"
	case "technician":
		field = "technicianSignaturePath"
	default:
		return core.Invalid("kind", "Informe customer ou technician.")
	}
	tenant, err := caller.Company()
	if err != nil {
		return err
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
		return err
	}
	view, err := core.Answer(ctx, h.app, caller, &Order, id)
	if err != nil {
		return err
	}
	return core.OK(c, view)
}

// board is the open orders by status, with the counts
func (h handlers) board(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, err := h.app.Start(c, Order.Action("read"))
	if err != nil {
		return err
	}
	all := caller.Can(ViewAll)
	storeScope := caller.StoreScope()
	mine := func(q *core.Query) {
		q.Push(" and o.status = any(").Bind(board).Push(")")
		if !all {
			q.Push(" and (o.technician_id = ").Bind(caller.UserID).Push(" or o.attendant_id = ").Bind(caller.UserID).Push(")")
		}
		if len(storeScope) > 0 {
			q.Push(" and o.store_id = any(").Bind(storeScope).Push(")")
		}
	}
	counts := core.NewQuery("select o.status, count(*) from service_order o where o.tenant_id = ").Bind(tenant)
	mine(counts)
	counts.Push(" group by o.status")
	cards := core.NewQuery(`select * from (select o.id, o.code, o.priority, o.customer_id, p.name as customer_name,
		o.technician_id, o.promised_at, o.status, o.total, o.number, row_number() over (partition by o.status
		order by o.promised_at is null, o.promised_at, o.number) as position
		from service_order o left join partner p on p.tenant_id = o.tenant_id and p.id = o.customer_id
		where o.tenant_id = `).Bind(tenant)
	mine(cards)
	cards.Push(") ranked where position <= 50 order by promised_at is null, promised_at, number")
	byStatus := map[string]int64{}
	orders := map[string][]any{}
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
		if err := rows.Err(); err != nil {
			return core.DBErr(err)
		}
		if rows, err = q.Query(ctx, cards.SQL(), cards.Args...); err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			var id, customer uuid.UUID
			var code, priority, s string
			var name *string
			var technician *uuid.UUID
			var promised *time.Time
			var total decimal.Decimal
			var number, position int64
			if err := rows.Scan(&id, &code, &priority, &customer, &name, &technician, &promised, &s, &total, &number, &position); err != nil {
				return core.DBErr(err)
			}
			var tech any
			if technician != nil {
				tech = *technician
			}
			orders[s] = append(orders[s], core.Obj("id", id, "code", code, "priority", priority, "customerId", customer,
				"customerName", optionalText(name), "technicianId", tech, "promisedAt", core.InstantPtr(promised),
				"overdue", overdue(promised, s), "total", core.Scaled(total, 2)))
		}
		return core.DBErr(rows.Err())
	})
	if err != nil {
		return err
	}
	columns := []any{}
	for _, s := range board {
		list := orders[s]
		if list == nil {
			list = []any{}
		}
		columns = append(columns, core.Obj("status", s, "count", byStatus[s], "orders", list))
	}
	return core.OK(c, columns)
}

// printOrder is the data of the printed order (entry and delivery)
func (h handlers) printOrder(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, id, err := h.app.StartWithID(c, Order.Action("read"), "id")
	if err != nil {
		return err
	}
	var order *core.Record
	var customer, company, store, contract any
	err = h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		var err error
		if order, err = core.Find(ctx, q, &Order, id, false); err != nil {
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
		err = q.QueryRow(ctx, "select name, document, email, coalesce(phone, mobile) from partner where tenant_id = $1 and id = $2", q.TenantID(), order.Get("customerId")).
			Scan(&name, &document, &email, &phone)
		if err != nil && !core.IsNoRows(err) {
			return core.DBErr(err)
		}
		if err == nil {
			contact := optionalText(phone)
			if p, ok := order.Text("contactPhone"); ok {
				contact = p
			}
			customer = core.Obj("name", name, "document", optionalText(document), "email", optionalText(email),
				"phone", contact, "address", nil)
		}
		if company, err = sales.CompanyParty(ctx, q, tenant); err != nil {
			return err
		}
		if store, err = sales.StoreParty(ctx, q, uuidOf(order.Get("storeId"))); err != nil {
			return err
		}
		values, err := contractValues(ctx, q, order)
		if err != nil {
			return err
		}
		if customer != nil {
			customer.(*core.Object).Set("address", blankNil(values["cliente.endereco"]))
		}
		contract, err = contracts.Filled(ctx, q, contracts.ServiceOrder, values)
		return err
	})
	if err != nil {
		return err
	}
	view, err := core.Present(ctx, h.app, caller, order)
	if err != nil {
		return err
	}
	return core.OK(c, core.Obj("company", company, "store", store, "customer", customer, "order", view,
		"totalInWords", sales.InWords(amount(order, "total")), "contract", contract))
}

func blankNil(s string) any {
	if s == "" {
		return nil
	}
	return s
}

// contractValues are the fields of the contract of provision of services (04 §8.1): the
// company, the store, the customer and the order
func contractValues(ctx context.Context, q core.Querier, order *core.Record) (contracts.Values, error) {
	values := contracts.Values{}
	contracts.Today(time.Now(), values)
	if err := contracts.Company(ctx, q, values); err != nil {
		return nil, err
	}
	if err := contracts.Store(ctx, q, uuidOf(order.Get("storeId")), values); err != nil {
		return nil, err
	}
	if err := contracts.Customer(ctx, q, uuidOf(order.Get("customerId")), values); err != nil {
		return nil, err
	}
	if phone, ok := order.Text("contactPhone"); ok && values["cliente.telefone"] == "" {
		values["cliente.telefone"] = contracts.Phone(phone)
	}
	values["os.numero"], _ = order.Text("code")
	values["os.abertura"] = contracts.Moment(order.Get("openedAt"))
	values["os.previsao"] = contracts.Day(order.Get("promisedAt"))
	values["os.problema"], _ = order.Text("reportedIssue")
	child := equipments()
	var list []string
	for _, row := range order.Children[0] {
		var parts []string
		for _, name := range []string{"equipmentType", "brand", "model"} {
			if s, _ := row.Get(child, name).(string); strings.TrimSpace(s) != "" {
				parts = append(parts, strings.TrimSpace(s))
			}
		}
		equipment := strings.Join(parts, " ")
		var marks []string
		if s, _ := row.Get(child, "serialNumber").(string); s != "" {
			marks = append(marks, "série "+s)
		}
		if s, _ := row.Get(child, "imei").(string); s != "" {
			marks = append(marks, "IMEI "+s)
		}
		if len(marks) > 0 {
			equipment += " (" + strings.Join(marks, ", ") + ")"
		}
		list = append(list, equipment)
	}
	values["os.equipamentos"] = strings.Join(list, "; ")
	if days, ok := order.Get("warrantyDays").(int64); ok {
		values["os.garantia_dias"] = strconv.FormatInt(days, 10)
	}
	values["os.total"] = contracts.Money(amount(order, "total"))
	values["os.total_extenso"] = sales.InWords(amount(order, "total"))
	return values, nil
}

func Routes(app *core.App, e *core.Router) {
	h := handlers{app: app}
	g := e.Group("/v1/service-orders")
	g.GET("/board", h.board)
	g.PUT("/:id/items", func(c fiber.Ctx) error { return h.replace(c, 1) })
	g.PUT("/:id/equipments", func(c fiber.Ctx) error { return h.replace(c, 0) })
	g.POST("/:id/assign", h.assign)
	g.POST("/:id/status", h.moveStatus)
	g.POST("/:id/approval", h.approval)
	g.POST("/:id/complete", h.complete)
	g.POST("/:id/deliver", h.deliver)
	g.POST("/:id/cancel", h.cancelOrder)
	g.PUT("/:id/signature", h.signature)
	g.GET("/:id/print", h.printOrder)
	g.GET("/:id/attachments", h.attachments)
	g.POST("/:id/attachments", h.addAttachment)
	g.DELETE("/:id/attachments/:attachmentId", h.removeAttachment)
	core.Routes(app, g, &Order)
	core.Routes(app, e.Group("/v1/service-order-questions"), &Question)
}
