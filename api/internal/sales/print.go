package sales

import (
	"context"
	"fmt"
	"math"
	"strconv"
	"strings"

	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
)

// The data of a printed document (04 §8): company, store, customer, items, payments and the
// total in words, ready for the layout.

func party(name, document, email, phone, address any) *core.Object {
	return core.Obj("name", name, "document", document, "email", email, "phone", phone, "address", address)
}

func orNil(s *string) any {
	if s == nil {
		return nil
	}
	return *s
}

func CompanyParty(ctx context.Context, q core.Querier, company string) (any, error) {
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
	return party(name, id, orNil(email), orNil(phone), address(street, number, district, city, state)), nil
}

func StoreParty(ctx context.Context, q core.Querier, store *uuid.UUID) (any, error) {
	if store == nil {
		return nil, nil
	}
	var name string
	var cnpj, hours, email, phone, street, number, district, city, state *string
	err := q.QueryRow(ctx, "select name, cnpj, opening_hours, email, phone, street, number, district, city, state from store "+
		"where tenant_id = $1 and id = $2", q.TenantID(), *store).Scan(&name, &cnpj, &hours, &email, &phone, &street, &number, &district, &city, &state)
	if core.IsNoRows(err) {
		return nil, nil
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	// The store's own contact and address, when it has them (its documents print them)
	var where any
	if street != nil || city != nil {
		where = address(street, number, district, city, state)
	}
	result := party(name, orNil(cnpj), orNil(email), orNil(phone), where)
	result.Set("openingHours", orNil(hours))
	return result, nil
}

// Contact is the partner's e-mail and phone, for the customer of the document
func Contact(ctx context.Context, q core.Querier, partner *uuid.UUID) (any, any, error) {
	if partner == nil {
		return nil, nil, nil
	}
	var email, phone *string
	err := q.QueryRow(ctx, "select email, phone from partner where tenant_id = $1 and id = $2", q.TenantID(), *partner).Scan(&email, &phone)
	if core.IsNoRows(err) {
		return nil, nil, nil
	}
	if err != nil {
		return nil, nil, core.DBErr(err)
	}
	return orNil(email), orNil(phone), nil
}

func Customer(name, document string, email, phone any) *core.Object {
	if name == "" {
		name = "Consumidor final"
	}
	var doc any
	if document != "" {
		doc = document
	}
	return party(name, doc, email, phone, nil)
}

func address(street, number, district, city, state *string) any {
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
	return strings.Join(parts, " — ")
}

var (
	units = []string{"zero", "um", "dois", "três", "quatro", "cinco", "seis", "sete", "oito", "nove", "dez", "onze",
		"doze", "treze", "quatorze", "quinze", "dezesseis", "dezessete", "dezoito", "dezenove"}
	tens     = []string{"", "", "vinte", "trinta", "quarenta", "cinquenta", "sessenta", "setenta", "oitenta", "noventa"}
	hundreds = []string{"", "cento", "duzentos", "trezentos", "quatrocentos", "quinhentos", "seiscentos", "setecentos",
		"oitocentos", "novecentos"}
	scales = [][2]string{{"", ""}, {"mil", "mil"}, {"milhão", "milhões"}, {"bilhão", "bilhões"}, {"trilhão", "trilhões"},
		{"quatrilhão", "quatrilhões"}, {"quintilhão", "quintilhões"}}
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

// Integer is the number in words, up to the quintillions (all of an int64; API-24). A
// negative number is its absolute value preceded by "menos".
func Integer(value int64) string {
	if value == 0 {
		return units[0]
	}
	if value < 0 {
		if value == math.MinInt64 {
			return strconv.FormatInt(value, 10) // has no positive counterpart; never an amount
		}
		return "menos " + Integer(-value)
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

// PartnerParty is a partner as a party of a document (the supplier of a purchase order): the
// name, document, e-mail, phone and the default address (the main one when none is default)
func PartnerParty(ctx context.Context, q core.Querier, partner *uuid.UUID) (any, error) {
	if partner == nil {
		return nil, nil
	}
	var name string
	var document, email, phone, street, number, district, city, state *string
	err := q.QueryRow(ctx, `select p.name, p.document, p.email, p.phone, a.street, a.number, a.district, a.city, a.state
		from partner p left join lateral (select street, number, district, city, state from partner_address
		    where tenant_id = p.tenant_id and partner_id = p.id order by is_default desc, kind = 'main' desc, created_at limit 1) a on true
		where p.tenant_id = $1 and p.id = $2`, q.TenantID(), *partner).
		Scan(&name, &document, &email, &phone, &street, &number, &district, &city, &state)
	if core.IsNoRows(err) {
		return nil, nil
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	return party(name, orNil(document), orNil(email), orNil(phone), address(street, number, district, city, state)), nil
}
