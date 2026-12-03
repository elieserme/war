// Package contracts is the contract of the sale and the contract of the provision of services
// of the service order (04 §8.1). Each company may personalize the text of each one (a
// contract_template of the kind sale or service_order, one per kind, contract_templates.*);
// without one, the text of the platform (Defaults) is used. The text takes fields, as
// {{cliente.nome}}, filled by the API with the data of the document when it is printed
// (GET /v1/sales-orders/{id}/print and GET /v1/service-orders/{id}/print answer contract,
// the name and the text filled), so the contract comes out personalized and every client
// prints the same.
//
// The text is plain: a line that starts with "# " is a title, **x** is bold and an empty line
// ends a paragraph. A field unknown to its kind is refused when the text is saved; one without
// a value in the document is filled with a line to be completed by hand.
package contracts

import (
	"context"
	"fmt"
	"regexp"
	"strings"

	"decisao/internal/core"
)

const (
	Sale         = "sale"
	ServiceOrder = "service_order"
	// The text of a contract, at most
	MaxBody = 50000
	// What a field without a value prints
	Blank = "________________"
)

var Kinds = []string{Sale, ServiceOrder}

var Template = core.Spec{
	Entity:     "ContractTemplate",
	Table:      "contract_template",
	Permission: "contract_templates",
	Fields: []core.Field{
		// sale or service_order: one of each per company
		core.F("kind", "kind", core.Text).With(core.NotNull, core.Pattern(strings.Join(Kinds, "|"))).OneOf(Kinds...),
		// The title of the contract (printed above it)
		core.F("name", "name", core.Text).With(core.NotBlank, core.Max(255)),
		// The text, with the fields of its kind ({{cliente.nome}}...)
		core.F("body", "body", core.Text).With(core.NotBlank, core.Max(MaxBody)),
	},
	Search: []string{"name"},
	Hooks:  templateHooks{},
}

type templateHooks struct{ core.NoHooks }

// The kind does not change; the fields of the text are those of the kind
func (templateHooks) Validate(_ *core.Tx, _ *core.Caller, record, existing *core.Record) error {
	kind, _ := record.Text("kind")
	if existing != nil {
		if was, _ := existing.Text("kind"); was != kind {
			return core.Invalid("kind", "O tipo do contrato não muda: exclua este e personalize o outro.")
		}
	}
	name, _ := record.Text("name")
	record.Set("name", strings.TrimSpace(name))
	body, _ := record.Text("body")
	body = strings.TrimSpace(strings.ReplaceAll(body, "\r\n", "\n"))
	record.Set("body", body)
	if unknown := Unknown(kind, body); len(unknown) > 0 {
		return core.Invalid("body", fmt.Sprintf("Campo desconhecido no contrato: %s.", strings.Join(unknown, ", ")))
	}
	return nil
}

// Field is a field the text of a contract takes
type Field struct {
	Key     string
	Label   string
	Example string
	// The kinds that have it (nil: both)
	Kinds []string
}

func (f Field) of(kind string) bool { return f.Kinds == nil || contains(f.Kinds, kind) }

func contains(list []string, s string) bool {
	for _, item := range list {
		if item == s {
			return true
		}
	}
	return false
}

var (
	both      []string
	orderOnly = []string{ServiceOrder}
	saleOnly  = []string{Sale}
)

// Fields are the fields of the contracts, in the order the editor offers them
var Fields = []Field{
	{"cliente.nome", "Nome do cliente", "Maria da Silva", both},
	{"cliente.documento", "CPF ou CNPJ do cliente", "CPF 123.456.789-09", both},
	{"cliente.rg_ie", "Inscrição estadual do cliente", "123.456.789.110", both},
	{"cliente.endereco", "Endereço do cliente", "Rua das Flores, 100 — Centro — São Paulo/SP", both},
	{"cliente.telefone", "Telefone do cliente", "(11) 98765-4321", both},
	{"cliente.email", "E-mail do cliente", "maria@exemplo.com.br", both},
	{"empresa.nome", "Razão social da empresa", "Assistência Exemplo Ltda", both},
	{"empresa.fantasia", "Nome fantasia da empresa", "Assistência Exemplo", both},
	{"empresa.documento", "CNPJ ou CPF da empresa", "CNPJ 12.345.678/0001-95", both},
	{"empresa.endereco", "Endereço da empresa", "Av. Brasil, 500 — Centro — São Paulo/SP", both},
	{"empresa.telefone", "Telefone da empresa", "(11) 3333-4444", both},
	{"empresa.email", "E-mail da empresa", "contato@exemplo.com.br", both},
	{"empresa.cidade", "Cidade da empresa", "São Paulo/SP", both},
	{"loja.nome", "Loja", "Loja Centro", both},
	{"data", "Data da impressão", "03/12/2026", both},
	{"data_extenso", "Data da impressão por extenso", "3 de dezembro de 2026", both},
	{"os.numero", "Número da OS", "OS-000123", orderOnly},
	{"os.abertura", "Data de abertura da OS", "03/12/2026 14:30", orderOnly},
	{"os.previsao", "Previsão de entrega da OS", "10/12/2026", orderOnly},
	{"os.equipamentos", "Equipamentos deixados", "Celular Samsung Galaxy A54 (série R58N123)", orderOnly},
	{"os.problema", "Problema relatado", "Não liga", orderOnly},
	{"os.garantia_dias", "Dias de garantia", "90", orderOnly},
	{"os.total", "Valor total da OS", "R$ 350,00", orderOnly},
	{"os.total_extenso", "Valor total da OS por extenso", "trezentos e cinquenta reais", orderOnly},
	{"venda.numero", "Número da venda", "PV-000123", saleOnly},
	{"venda.data", "Data de emissão da venda", "03/12/2026", saleOnly},
	{"venda.entrega", "Data de entrega da venda", "10/12/2026", saleOnly},
	{"venda.itens", "Itens da venda", "1 UN Geladeira Frost Free 450 L", saleOnly},
	{"venda.pagamento", "Forma de pagamento da venda", "Cartão de crédito em 10x: R$ 3.500,00", saleOnly},
	{"venda.total", "Valor total da venda", "R$ 3.500,00", saleOnly},
	{"venda.total_extenso", "Valor total da venda por extenso", "três mil e quinhentos reais", saleOnly},
}

// FieldsOf are the fields of the kind
func FieldsOf(kind string) []Field {
	var list []Field
	for _, f := range Fields {
		if f.of(kind) {
			list = append(list, f)
		}
	}
	return list
}

var field = regexp.MustCompile(`\{\{\s*([a-zA-Z0-9_.]+)\s*\}\}`)

// Unknown are the fields of the text the kind does not have, as written
func Unknown(kind, body string) []string {
	var unknown []string
	for _, match := range field.FindAllStringSubmatch(body, -1) {
		known := false
		for _, f := range FieldsOf(kind) {
			if f.Key == strings.ToLower(match[1]) {
				known = true
				break
			}
		}
		if !known && !contains(unknown, match[0]) {
			unknown = append(unknown, match[0])
		}
	}
	return unknown
}

// Values are the values of the fields of a document, by key
type Values map[string]string

// Render is the text with each field replaced by its value; a field without one, by Blank
func Render(body string, values Values) string {
	return field.ReplaceAllStringFunc(body, func(match string) string {
		key := strings.ToLower(field.FindStringSubmatch(match)[1])
		if value := strings.TrimSpace(values[key]); value != "" {
			return value
		}
		return Blank
	})
}

// Of is the contract of the kind the company uses: its own, or the default
func Of(ctx context.Context, q core.Querier, kind string) (name, body string, err error) {
	err = q.QueryRow(ctx, "select name, body from contract_template where tenant_id = $1 and kind = $2", q.TenantID(), kind).
		Scan(&name, &body)
	if core.IsNoRows(err) {
		d := DefaultOf(kind)
		return d.Name, d.Body, nil
	}
	return name, body, core.DBErr(err)
}

// Filled is the contract of the kind, filled with the values: what the print answers
func Filled(ctx context.Context, q core.Querier, kind string, values Values) (*core.Object, error) {
	name, body, err := Of(ctx, q, kind)
	if err != nil {
		return nil, err
	}
	return core.Obj("kind", kind, "name", name, "body", Render(body, values)), nil
}
