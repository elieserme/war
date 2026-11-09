package sales

import (
	"context"
	"fmt"
	"strings"

	"github.com/danielgtaylor/huma/v2"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
)

// The data of a printed document (04 §8): company, store, customer, items, payments and the
// total in words, ready for the layout.

// Party is the company, the store or the customer of a printed document
type Party struct {
	Name     string  `json:"name"`
	Document *string `json:"document" doc:"CNPJ ou CPF, só os dígitos"`
	Email    *string `json:"email"`
	Phone    *string `json:"phone"`
	Address  *string `json:"address" doc:"Numa linha: rua, número — bairro — cidade/UF"`
}

func CompanyParty(ctx context.Context, q core.Querier, company string) (*Party, error) {
	var id, name string
	var email, phone, street, number, district, city, state *string
	err := q.QueryRow(ctx, "select id, legal_name, email, phone, street, number, district, city, state from public.company where id = $1",
		company).Scan(&id, &name, &email, &phone, &street, &number, &district, &city, &state)
	if core.IsNoRows(err) {
		return nil, nil
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	return &Party{Name: name, Document: &id, Email: email, Phone: phone,
		Address: address(street, number, district, city, state)}, nil
}

func StoreParty(ctx context.Context, q core.Querier, store *uuid.UUID) (*Party, error) {
	if store == nil {
		return nil, nil
	}
	var name string
	var cnpj *string
	err := q.QueryRow(ctx, "select name, cnpj from store where id = $1", *store).Scan(&name, &cnpj)
	if core.IsNoRows(err) {
		return nil, nil
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	return &Party{Name: name, Document: cnpj}, nil
}

// Contact is the partner's e-mail and phone, for the customer of the document
func Contact(ctx context.Context, q core.Querier, partner *uuid.UUID) (*string, *string, error) {
	if partner == nil {
		return nil, nil, nil
	}
	var email, phone *string
	err := q.QueryRow(ctx, "select email, phone from partner where id = $1", *partner).Scan(&email, &phone)
	if core.IsNoRows(err) {
		return nil, nil, nil
	}
	if err != nil {
		return nil, nil, core.DBErr(err)
	}
	return email, phone, nil
}

func Customer(name, document string, email, phone *string) Party {
	if name == "" {
		name = "Consumidor final"
	}
	customer := Party{Name: name, Email: email, Phone: phone}
	if document != "" {
		customer.Document = &document
	}
	return customer
}

func address(street, number, district, city, state *string) *string {
	var parts []string
	if street != nil {
		if number != nil {
			parts = append(parts, *street+", "+*number)
		} else {
			parts = append(parts, *street)
		}
	}
	if district != nil {
		parts = append(parts, *district)
	}
	if city != nil {
		if state != nil {
			parts = append(parts, *city+"/"+*state)
		} else {
			parts = append(parts, *city)
		}
	}
	if len(parts) == 0 {
		return nil
	}
	line := strings.Join(parts, " — ")
	return &line
}

// PrintSchema is the schema of the data of a printed document: company, store, customer, the
// document under name (its record) and what else is given
func PrintSchema(api huma.API, name string, document *huma.Schema, others map[string]*huma.Schema) *huma.Schema {
	party := core.SchemaOf(api, Party{})
	nullable := &huma.Schema{AnyOf: []*huma.Schema{party, {Type: "null"}}}
	properties := map[string]*huma.Schema{"company": nullable, "store": nullable, "customer": party, name: document}
	for key, schema := range others {
		properties[key] = schema
	}
	return core.ObjectSchema(properties)
}

var (
	units = []string{"zero", "um", "dois", "três", "quatro", "cinco", "seis", "sete", "oito", "nove", "dez", "onze",
		"doze", "treze", "quatorze", "quinze", "dezesseis", "dezessete", "dezoito", "dezenove"}
	tens     = []string{"", "", "vinte", "trinta", "quarenta", "cinquenta", "sessenta", "setenta", "oitenta", "noventa"}
	hundreds = []string{"", "cento", "duzentos", "trezentos", "quatrocentos", "quinhentos", "seiscentos", "setecentos",
		"oitocentos", "novecentos"}
	scales = [][2]string{{"", ""}, {"mil", "mil"}, {"milhão", "milhões"}, {"bilhão", "bilhões"}}
)

// InWords is "cento e oitenta reais e trinta e cinco centavos"
func InWords(amount decimal.Decimal) string {
	value := amount.Round(2)
	reais := value.Truncate(0).IntPart()
	centavos := value.Sub(value.Truncate(0)).Shift(2).IntPart()
	var words strings.Builder
	if reais > 0 || centavos == 0 {
		words.WriteString(Integer(reais))
		// "um milhão de reais", but "um milhão e cem reais"
		switch {
		case reais == 1:
			words.WriteString(" real")
		case reais >= 1_000_000 && reais%1_000_000 == 0:
			words.WriteString(" de reais")
		default:
			words.WriteString(" reais")
		}
	}
	if centavos > 0 {
		if words.Len() > 0 {
			words.WriteString(" e ")
		}
		words.WriteString(Integer(centavos))
		if centavos == 1 {
			words.WriteString(" centavo")
		} else {
			words.WriteString(" centavos")
		}
	}
	return words.String()
}

func Integer(value int64) string {
	if value == 0 {
		return units[0]
	}
	var groups []*string
	var numbers []int64
	for scale := 0; value > 0; scale++ {
		group := value % 1000
		numbers = append([]int64{group}, numbers...)
		var text *string
		switch {
		case group == 0:
		case scale == 1 && group == 1:
			t := "mil"
			text = &t
		default:
			name := ""
			if scale > 0 {
				if group == 1 {
					name = " " + scales[scale][0]
				} else {
					name = " " + scales[scale][1]
				}
			}
			t := hundredsOf(group) + name
			text = &t
		}
		groups = append([]*string{text}, groups...)
		value /= 1000
	}
	var words strings.Builder
	for i, group := range groups {
		if group == nil {
			continue
		}
		if words.Len() > 0 {
			// "e" before the last group when it is below 100 or a round hundred
			last := true
			for _, later := range groups[i+1:] {
				last = last && later == nil
			}
			if number := numbers[i]; last && (number < 100 || number%100 == 0) {
				words.WriteString(" e ")
			} else {
				words.WriteString(", ")
			}
		}
		words.WriteString(*group)
	}
	return words.String()
}

func hundredsOf(value int64) string {
	if value == 100 {
		return "cem"
	}
	var parts []string
	if value >= 100 {
		parts = append(parts, hundreds[value/100])
	}
	rest := value % 100
	switch {
	case rest >= 20 && rest%10 == 0:
		parts = append(parts, tens[rest/10])
	case rest >= 20:
		parts = append(parts, fmt.Sprintf("%s e %s", tens[rest/10], units[rest%10]))
	case rest > 0:
		parts = append(parts, units[rest])
	}
	return strings.Join(parts, " e ")
}
