package registers

import (
	"context"
	"net/http"
	"slices"
	"time"

	"github.com/danielgtaylor/huma/v2"
	"github.com/google/uuid"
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
func (partnerHooks) Present(_ *core.App, _ *core.Caller, _ *core.Record, view *core.Object) error {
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

type lookupInput struct {
	Document string `query:"document" required:"true" minLength:"1" doc:"O CPF ou o CNPJ, com ou sem pontuação"`
}

func partnerRoutes(app *core.App, api huma.API) {
	const base = "/v1/partners"
	read := core.Auth(Partner.Action("read"))
	huma.Register(api, core.Op(http.MethodGet, base+"/lookup", "lookup-partners", "Partners",
		"O parceiro de um CPF ou CNPJ", read, core.Answers(http.StatusNotFound),
		core.Responds(http.StatusOK, core.Ref(api, &Partner))),
		func(ctx context.Context, in *lookupInput) (*core.Raw, error) {
			digits, ok := core.Digits(in.Document)
			if !ok {
				return nil, core.Invalid("query.document", "Informe o documento.")
			}
			caller := core.CallerOf(ctx)
			tenant, err := caller.Company()
			if err != nil {
				return nil, err
			}
			var found []*core.Record
			if err := app.DB.Read(ctx, tenant, func(q core.Querier) error {
				found, err = core.Records(ctx, q, &Partner, func(q *core.Query) {
					q.Push(" and document = ").Bind(digits).Push(" limit 1")
				})
				return err
			}); err != nil {
				return nil, err
			}
			if len(found) == 0 {
				return nil, core.NotFound()
			}
			view, err := core.Present(app, caller, found[0])
			if err != nil {
				return nil, err
			}
			return core.Reply(view), nil
		})
	huma.Register(api, core.Op(http.MethodGet, base+"/{id}/summary", "summary-partners", "Partners",
		"O que a empresa fez com o parceiro", read, core.Answers(http.StatusNotFound)),
		func(ctx context.Context, in *core.ID) (*core.Out[PartnerSummary], error) {
			return summary(ctx, app, in.ID)
		})
	core.Routes(app, api, base, &Partner)
}

// PartnerSummary is what the company did with a partner
type PartnerSummary struct {
	PartnerID         uuid.UUID `json:"partnerId"`
	TotalSold         string    `json:"totalSold" doc:"As vendas concluídas, com 2 casas"`
	SalesCount        int64     `json:"salesCount"`
	LastSaleAt        *string   `json:"lastSaleAt" format:"date-time"`
	TotalPurchased    string    `json:"totalPurchased" doc:"Os recebimentos confirmados"`
	ReceiptsCount     int64     `json:"receiptsCount"`
	OpenReceivable    string    `json:"openReceivable" doc:"O que falta receber"`
	OverdueReceivable string    `json:"overdueReceivable" doc:"Do que falta receber, o vencido"`
	OpenPayable       string    `json:"openPayable" doc:"O que falta pagar"`
	OpenServiceOrders int64     `json:"openServiceOrders" doc:"As OS ainda não entregues"`
}

func money(d *decimal.Decimal) string {
	if d == nil {
		return core.Scaled(decimal.Zero, 2)
	}
	return core.Scaled(*d, 2)
}

// summary is what the company did with the partner (04 §5): completed sales, confirmed
// receipts, what is still to receive and pay (and how much of it is overdue), and the
// service orders not yet delivered
func summary(ctx context.Context, app *core.App, id uuid.UUID) (*core.Out[PartnerSummary], error) {
	tenant, err := core.CallerOf(ctx).Company()
	if err != nil {
		return nil, err
	}
	var response PartnerSummary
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
		if err := q.QueryRow(ctx, `select sum(total), count(*), max(completed_at) from sales_order
			where customer_id = $1 and status = 'completed'`, id).Scan(&sold, &sales, &lastSale); err != nil {
			return core.DBErr(err)
		}
		if err := q.QueryRow(ctx, `select sum(total), count(*) from purchase_receipt
			where supplier_id = $1 and status = 'confirmed'`, id).Scan(&purchased, &receipts); err != nil {
			return core.DBErr(err)
		}
		if err := q.QueryRow(ctx, `select sum(i.amount - i.paid_amount) filter (where t.kind = 'receivable'),
				sum(i.amount - i.paid_amount) filter (where t.kind = 'receivable' and i.due_date < $2),
				sum(i.amount - i.paid_amount) filter (where t.kind = 'payable')
			from financial_installment i join financial_title t on t.id = i.title_id
			where t.partner_id = $1 and i.status in ('open', 'partial')`, id, core.Today()).
			Scan(&receivable, &overdue, &payable); err != nil {
			return core.DBErr(err)
		}
		if err := q.QueryRow(ctx, `select count(*) from service_order where customer_id = $1
			and status not in ('delivered', 'cancelled')`, id).Scan(&services); err != nil {
			return core.DBErr(err)
		}
		response = PartnerSummary{PartnerID: id, TotalSold: money(sold), SalesCount: sales, TotalPurchased: money(purchased),
			ReceiptsCount: receipts, OpenReceivable: money(receivable), OverdueReceivable: money(overdue),
			OpenPayable: money(payable), OpenServiceOrders: services}
		if lastSale != nil {
			at := core.Instant(*lastSale)
			response.LastSaleAt = &at
		}
		return nil
	})
	if err != nil {
		return nil, err
	}
	return core.Typed(response), nil
}
