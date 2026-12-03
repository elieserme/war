package contracts

import (
	"context"
	"fmt"
	"strings"
	"time"

	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
)

// The values of the fields the documents share: the company, the store, the customer and
// the date of the print. The sale and the order add their own (sales/print.go,
// serviceorders.printOrder).

var saoPaulo = time.FixedZone("BRT", -3*3600)

var months = []string{"janeiro", "fevereiro", "março", "abril", "maio", "junho", "julho", "agosto", "setembro",
	"outubro", "novembro", "dezembro"}

// Today are data and data_extenso, the day of now in São Paulo
func Today(now time.Time, values Values) {
	day := now.In(saoPaulo)
	values["data"] = day.Format("02/01/2006")
	values["data_extenso"] = fmt.Sprintf("%d de %s de %d", day.Day(), months[day.Month()-1], day.Year())
}

// Day is dd/mm/aaaa of a date or an instant (in São Paulo); empty without one
func Day(v any) string {
	switch t := v.(type) {
	case core.Date:
		return t.Format("02/01/2006")
	case time.Time:
		return t.In(saoPaulo).Format("02/01/2006")
	}
	return ""
}

// Moment is dd/mm/aaaa hh:mm of an instant, in São Paulo
func Moment(v any) string {
	if t, ok := v.(time.Time); ok {
		return t.In(saoPaulo).Format("02/01/2006 15:04")
	}
	return ""
}

// Money is R$ 1.234,56
func Money(d decimal.Decimal) string {
	text := d.Round(2).Abs().StringFixed(2)
	integer, fraction, _ := strings.Cut(text, ".")
	var out strings.Builder
	if d.Round(2).IsNegative() {
		out.WriteString("-")
	}
	out.WriteString("R$ ")
	for i, c := range integer {
		if i > 0 && (len(integer)-i)%3 == 0 {
			out.WriteByte('.')
		}
		out.WriteRune(c)
	}
	return out.String() + "," + fraction
}

// Document is "CPF 123.456.789-09" or "CNPJ 12.345.678/0001-95"; empty without one
func Document(document string) string {
	switch len(document) {
	case 11:
		return "CPF " + document[:3] + "." + document[3:6] + "." + document[6:9] + "-" + document[9:]
	case 14:
		return "CNPJ " + document[:2] + "." + document[2:5] + "." + document[5:8] + "/" + document[8:12] + "-" + document[12:]
	}
	return document
}

// Phone is (11) 98765-4321 for the 10 or 11 digits of a phone of Brazil, else as stored
func Phone(phone string) string {
	switch len(phone) {
	case 10:
		return "(" + phone[:2] + ") " + phone[2:6] + "-" + phone[6:]
	case 11:
		return "(" + phone[:2] + ") " + phone[2:7] + "-" + phone[7:]
	}
	return phone
}

func text(s *string) string {
	if s == nil {
		return ""
	}
	return strings.TrimSpace(*s)
}

// Address is "Rua X, 10, apto 2 — Bairro — Cidade/UF"
func Address(street, number, complement, district, city, state *string) string {
	var parts []string
	line := text(street)
	if line != "" && text(number) != "" {
		line += ", " + text(number)
	}
	if line != "" && text(complement) != "" {
		line += ", " + text(complement)
	}
	if line != "" {
		parts = append(parts, line)
	}
	if text(district) != "" {
		parts = append(parts, text(district))
	}
	if place := City(city, state); place != "" {
		parts = append(parts, place)
	}
	return strings.Join(parts, " — ")
}

// City is "Cidade/UF"
func City(city, state *string) string {
	if text(city) != "" && text(state) != "" {
		return text(city) + "/" + text(state)
	}
	return text(city)
}

// Company are the empresa.* fields
func Company(ctx context.Context, q core.Querier, values Values) error {
	var id, legal, trade string
	var email, phone, street, number, complement, district, city, state *string
	err := q.QueryRow(ctx, `select id, legal_name, trade_name, email, phone, street, number, complement, district, city, state
		from public.company where id = $1`, q.TenantID()).
		Scan(&id, &legal, &trade, &email, &phone, &street, &number, &complement, &district, &city, &state)
	if core.IsNoRows(err) {
		return nil
	}
	if err != nil {
		return core.DBErr(err)
	}
	values["empresa.nome"] = legal
	values["empresa.fantasia"] = trade
	values["empresa.documento"] = Document(id)
	values["empresa.endereco"] = Address(street, number, complement, district, city, state)
	values["empresa.telefone"] = Phone(text(phone))
	values["empresa.email"] = text(email)
	values["empresa.cidade"] = City(city, state)
	return nil
}

// Store is loja.nome
func Store(ctx context.Context, q core.Querier, store *uuid.UUID, values Values) error {
	if store == nil {
		return nil
	}
	var name string
	err := q.QueryRow(ctx, "select name from store where tenant_id = $1 and id = $2", q.TenantID(), *store).Scan(&name)
	if err != nil && !core.IsNoRows(err) {
		return core.DBErr(err)
	}
	values["loja.nome"] = name
	return nil
}

// Customer are the cliente.* fields of the partner: its register and its main address (the
// default one, else the first)
func Customer(ctx context.Context, q core.Querier, partner *uuid.UUID, values Values) error {
	if partner == nil {
		return nil
	}
	var name string
	var document, registration, email, phone, mobile *string
	err := q.QueryRow(ctx, `select name, document, state_registration, email, phone, mobile from partner
		where tenant_id = $1 and id = $2`, q.TenantID(), *partner).Scan(&name, &document, &registration, &email, &phone, &mobile)
	if core.IsNoRows(err) {
		return nil
	}
	if err != nil {
		return core.DBErr(err)
	}
	values["cliente.nome"] = name
	values["cliente.documento"] = Document(text(document))
	values["cliente.rg_ie"] = text(registration)
	values["cliente.email"] = text(email)
	values["cliente.telefone"] = Phone(text(mobile))
	if text(mobile) == "" {
		values["cliente.telefone"] = Phone(text(phone))
	}
	var street, number, complement, district, city, state *string
	err = q.QueryRow(ctx, `select street, number, complement, district, city, state from partner_address
		where tenant_id = $1 and partner_id = $2 order by is_default desc, kind = 'main' desc, id limit 1`, q.TenantID(), *partner).
		Scan(&street, &number, &complement, &district, &city, &state)
	if core.IsNoRows(err) {
		return nil
	}
	if err != nil {
		return core.DBErr(err)
	}
	values["cliente.endereco"] = Address(street, number, complement, district, city, state)
	return nil
}
