package registers

import (
	"context"
	"slices"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
)

// Customers and/or suppliers, person (CPF) or company (CNPJ), with their addresses and
// contacts (03 §4). The document is optional, unique and kept without punctuation.

const states = "AC|AL|AP|AM|BA|CE|DF|ES|GO|MA|MT|MS|MG|PA|PB|PR|PE|PI|RJ|RN|RS|RO|RR|SC|SP|SE|TO"

var Partner = core.Spec{
	Entity:     "Partner",
	Table:      "partner",
	Permission: "partners",
	Fields: []core.Field{
		core.F("code", "code", core.Text).With(core.Max(50)),
		// individual = PF (CPF), company = PJ (CNPJ)
		core.F("personType", "person_type", core.Text).With(core.NotNull, core.Pattern("individual|company")),
		core.F("document", "document", core.Text).As(core.DigitsTransform),
		// Name or legal name
		core.F("name", "name", core.Text).With(core.NotBlank, core.Max(255)),
		core.F("tradeName", "trade_name", core.Text).With(core.Max(255)),
		core.F("stateRegistration", "state_registration", core.Text).With(core.Max(30)),
		core.F("ieIndicator", "ie_indicator", core.Text).
			With(core.NotNull, core.Pattern("contributor|exempt|non_contributor")).Or("non_contributor"),
		core.F("municipalRegistration", "municipal_registration", core.Text).With(core.Max(30)),
		core.F("birthDate", "birth_date", core.DateKind).With(core.Past),
		core.F("email", "email", core.Text).With(core.Email, core.Max(255)).As(core.EmailTransform),
		core.F("phone", "phone", core.Text).With(core.Max(20)),
		core.F("mobile", "mobile", core.Text).With(core.Max(20)),
		core.F("whatsapp", "whatsapp", core.Text).With(core.Max(20)),
		core.F("isCustomer", "is_customer", core.Bool).Value(true),
		core.F("isSupplier", "is_supplier", core.Bool).Value(false),
		core.Dec("creditLimit", "credit_limit", 2).With(core.DecimalMin("0", true), core.DigitsRule(13, 2)).Value("0"),
		core.F("defaultPaymentTermId", "default_payment_term_id", core.UUID),
		core.F("notes", "notes", core.Text).With(core.Max(5000)),
		core.F("tags", "tags", core.TextList).With(core.Elements(true, 50)).OrEmpty(),
		core.F("active", "active", core.Bool).Value(true),
	},
	// Items without id are created, missing ones are deleted (04 §5)
	Children: []core.Child{
		{
			Name: "addresses", Table: "partner_address", ParentColumn: "partner_id", Order: "id",
			Fields: []core.Field{
				core.F("kind", "kind", core.Text).With(core.NotNull, core.Pattern("main|billing|shipping|other")).Or("main"),
				core.F("zipCode", "zip_code", core.Text).With(core.PatternMsg("[0-9]{8}", "CEP deve ter 8 dígitos.")).
					As(core.DigitsTransform),
				core.F("street", "street", core.Text).With(core.NotBlank, core.Max(255)),
				core.F("number", "number", core.Text).With(core.Max(20)),
				core.F("complement", "complement", core.Text).With(core.Max(255)),
				core.F("district", "district", core.Text).With(core.Max(255)),
				core.F("city", "city", core.Text).With(core.NotBlank, core.Max(255)),
				core.F("cityIbgeCode", "city_ibge_code", core.Text).With(core.Pattern("[0-9]{7}")),
				core.F("state", "state", core.Text).With(core.NotNull, core.PatternMsg(states, "UF inválida.")).As(core.TrimUpper),
				core.F("country", "country", core.Text).With(core.NotNull, core.Pattern("[A-Z]{2}")).Or("BR"),
				core.F("isDefault", "is_default", core.Bool).Value(false),
			},
			Rules: []core.Rule{core.Max(50)},
		},
		{
			Name: "contacts", Table: "partner_contact", ParentColumn: "partner_id", Order: "id",
			Fields: []core.Field{
				core.F("name", "name", core.Text).With(core.NotBlank, core.Max(255)),
				core.F("role", "role", core.Text).With(core.Max(255)),
				core.F("email", "email", core.Text).With(core.Email, core.Max(255)).As(core.EmailTransform),
				core.F("phone", "phone", core.Text).With(core.Max(20)),
				core.F("notes", "notes", core.Text).With(core.Max(5000)),
			},
			Rules: []core.Rule{core.Max(50)},
		},
	},
	Search: []string{"name", "tradeName", "document", "email", "phone", "mobile"},
	Hooks:  partnerHooks{},
	// The desktop creates customers offline and sends them again until it gets an answer
	ClientIDs: true,
}

type partnerHooks struct{ core.NoHooks }

func (partnerHooks) Validate(tx *core.Tx, _ *core.Caller, record, _ *core.Record) error {
	if !record.Bool("isCustomer") && !record.Bool("isSupplier") {
		return core.Invalid("isCustomer", "O parceiro deve ser cliente, fornecedor ou ambos.")
	}
	if document, ok := record.Text("document"); ok {
		personType, _ := record.Text("personType")
		individual := personType == "individual"
		if individual && !core.IsValidCPF(document) {
			return core.Invalid("document", "CPF inválido.")
		}
		if !individual && !core.IsValidCNPJ(document) {
			return core.Invalid("document", "CNPJ inválido.")
		}
	}
	if term, ok := record.UUIDOf("defaultPaymentTermId"); ok {
		found, err := core.Exists(tx.Ctx(), tx, &PaymentTerm, term)
		if err != nil {
			return err
		}
		if !found {
			return core.Invalid("defaultPaymentTermId", "Condição de pagamento não encontrada.")
		}
	}
	// At most one default address
	addresses := &Partner.Children[0]
	defaults := 0
	for _, a := range record.Children[0] {
		if b, _ := a.Get(addresses, "isDefault").(bool); b {
			defaults++
		}
	}
	if defaults > 1 {
		return core.Invalid("addresses", "Só um endereço pode ser o padrão.")
	}
	return nil
}

// The default address first
func (partnerHooks) Present(_ context.Context, _ *core.App, _ *core.Caller, _ *core.Record, view *core.Object) error {
	value, _ := view.Get("addresses")
	addresses, _ := value.([]any)
	isDefault := func(a any) int {
		if o, ok := a.(*core.Object); ok {
			if v, _ := o.Get("isDefault"); v == true {
				return 0
			}
		}
		return 1
	}
	slices.SortStableFunc(addresses, func(a, b any) int { return isDefault(a) - isDefault(b) })
	return nil
}

func partnerRoutes(app *core.App, e *core.Router) {
	g := e.Group("/v1/partners")
	// The partner of a CPF or CNPJ, with or without punctuation
	g.GET("/lookup", func(c fiber.Ctx) error {
		ctx := c.Context()
		caller, err := app.Authenticate(c)
		if err != nil {
			return err
		}
		if err := caller.Require(Partner.Action("read")); err != nil {
			return err
		}
		raw, _ := core.OriginOf(c).Param("document")
		digits, ok := core.Digits(raw)
		if !ok {
			return core.Invalid("document", "Informe o documento.")
		}
		tenant, err := caller.Company()
		if err != nil {
			return err
		}
		var found []*core.Record
		if err := app.DB.Read(ctx, tenant, func(q core.Querier) error {
			found, err = core.Records(ctx, q, &Partner, func(q *core.Query) {
				q.Push(" and document = ").Bind(digits).Push(" limit 1")
			})
			return err
		}); err != nil {
			return err
		}
		if len(found) == 0 {
			return core.NotFound()
		}
		view, err := core.Present(ctx, app, caller, found[0])
		if err != nil {
			return err
		}
		return core.OK(c, view)
	})
	g.GET("/:id/summary", func(c fiber.Ctx) error { return summary(app, c) })
	core.Routes(app, g, &Partner)
}

func money(d *decimal.Decimal) string {
	if d == nil {
		return core.Scaled(decimal.Zero, 2)
	}
	return core.Scaled(*d, 2)
}

// summary is what the company did with the partner (04 §5): completed sales, confirmed
// receipts, what is still to receive and pay (and how much of it is overdue), and the
// service orders not yet delivered. Each module figure is gated by its read permission,
// owner visibility, and store scope.
func summary(app *core.App, c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, id, err := app.StartWithID(c, Partner.Action("read"), "id")
	if err != nil {
		return err
	}
	scope := caller.StoreScope()
	var response *core.Object
	err = app.DB.Read(ctx, tenant, func(q core.Querier) error {
		found, err := core.Exists(ctx, q, &Partner, id)
		if err != nil {
			return err
		}
		if !found {
			return core.NotFound()
		}
		var sold, purchased, receivable, overdue, payable *decimal.Decimal
		var sales, receipts, services int64
		var lastSale *time.Time
		if caller.Can("sales.read") {
			sq := core.NewQuery("select sum(total), count(*), max(completed_at) from sales_order where tenant_id = ").
				Bind(tenant).Push(" and customer_id = ").Bind(id).Push(" and status = 'completed'")
			if !caller.Can("sales.view_all") {
				sq.Push(" and seller_id = ").Bind(caller.UserID)
			}
			if len(scope) > 0 {
				sq.Push(" and store_id = any(").Bind(scope).Push(")")
			}
			if err := q.QueryRow(ctx, sq.SQL(), sq.Args...).Scan(&sold, &sales, &lastSale); err != nil {
				return core.DBErr(err)
			}
		}
		if caller.Can("purchase_receipts.read") {
			pq := core.NewQuery("select sum(total), count(*) from purchase_receipt where tenant_id = ").
				Bind(tenant).Push(" and supplier_id = ").Bind(id).Push(" and status = 'confirmed'")
			if len(scope) > 0 {
				pq.Push(" and store_id = any(").Bind(scope).Push(")")
			}
			if err := q.QueryRow(ctx, pq.SQL(), pq.Args...).Scan(&purchased, &receipts); err != nil {
				return core.DBErr(err)
			}
		}
		if caller.Can("financial_titles.read") {
			if err := q.QueryRow(ctx, `select sum(i.amount - i.paid_amount) filter (where t.kind = 'receivable'),
					sum(i.amount - i.paid_amount) filter (where t.kind = 'receivable' and i.due_date < $2),
					sum(i.amount - i.paid_amount) filter (where t.kind = 'payable')
				from financial_installment i join financial_title t on t.tenant_id = i.tenant_id and t.id = i.title_id
				where i.tenant_id = $3 and t.partner_id = $1 and i.status in ('open', 'partial')`, id, core.Today(), tenant).
				Scan(&receivable, &overdue, &payable); err != nil {
				return core.DBErr(err)
			}
		}
		if caller.Can("service_orders.read") {
			oq := core.NewQuery("select count(*) from service_order where tenant_id = ").
				Bind(tenant).Push(" and customer_id = ").Bind(id).Push(" and status not in ('delivered', 'cancelled')")
			if !caller.Can("service_orders.view_all") {
				oq.Push(" and (technician_id = ").Bind(caller.UserID).Push(" or attendant_id = ").Bind(caller.UserID).Push(")")
			}
			if len(scope) > 0 {
				oq.Push(" and store_id = any(").Bind(scope).Push(")")
			}
			if err := q.QueryRow(ctx, oq.SQL(), oq.Args...).Scan(&services); err != nil {
				return core.DBErr(err)
			}
		}
		response = core.Obj("partnerId", id.String(), "totalSold", money(sold), "salesCount", sales,
			"lastSaleAt", core.InstantPtr(lastSale), "totalPurchased", money(purchased), "receiptsCount", receipts,
			"openReceivable", money(receivable), "overdueReceivable", money(overdue), "openPayable", money(payable),
			"openServiceOrders", services)
		return nil
	})
	if err != nil {
		return err
	}
	return core.OK(c, response)
}
