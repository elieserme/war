package core

import (
	"encoding/json"
	"strconv"
	"strings"
	"time"

	"github.com/gofiber/fiber/v3"
)

// export is GET /{r}/export?format=csv (04 §1): the list as the screen filters and sorts it,
// every page, as CSV (";" separated, UTF-8 with BOM, CRLF, the cells neutralized against
// formulas, as the reports). The columns are the record's own fields as the list answers
// them (the hidden ones, such as the cost without products.view_cost, stay hidden); the
// children and the nested objects are left out. Above REPORT_MAX_ROWS rows it asks for a
// narrower filter (422 too_many_rows) rather than holding them all in memory.
func (r *resource) export(c fiber.Ctx) error {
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
	for _, p := range origin.Params {
		if p[0] == "format" && p[1] != "csv" {
			return Invalid("format", "Use format=csv.")
		}
	}
	tenant, where, order, err := r.filtered(caller, origin)
	if err != nil {
		return err
	}
	limit := r.app.Settings.ReportMaxRows
	sel := NewQuery("select " + strings.Join(append([]string{"id"}, spec.fieldColumns()...), ", ") + " from " + spec.Table)
	sel.Tenant = tenant
	sel.Push(where.SQL())
	sel.Args = append(sel.Args, where.Args...)
	sel.Push(order).Push(" limit ").Bind(limit + 1)
	var records []*Record
	err = r.app.DB.Read(ctx, tenant, func(q Querier) error {
		rows, err := q.Query(ctx, sel.SQL(), sel.Args...)
		if err != nil {
			return DBErr(err)
		}
		records, err = scanRecords(rows, spec)
		return err
	})
	if err != nil {
		return err
	}
	if len(records) > limit {
		return NewProblem(422, "too_many_rows", "Muitas linhas",
			"A exportação passa de "+strconv.Itoa(limit)+" linhas. Filtre a lista e exporte de novo.")
	}
	items, err := PresentAll(ctx, r.app, caller, records)
	if err != nil {
		return err
	}
	decimals := map[string]bool{}
	for _, f := range spec.Fields {
		if f.Kind == Decimal {
			decimals[f.Name] = true
		}
	}
	var out strings.Builder
	out.WriteRune(0xFEFF)
	var keys []string
	for _, item := range items {
		object, ok := item.(*Object)
		if !ok {
			continue
		}
		if keys == nil {
			keys = scalarKeys(object)
			CSVLine(&out, keys)
		}
		values := make([]string, len(keys))
		for j, key := range keys {
			value, _ := object.Get(key)
			values[j] = exportCell(value, decimals[key])
		}
		CSVLine(&out, values)
	}
	if keys == nil {
		// No row: the header of the fields alone
		header := []string{"id"}
		for _, f := range spec.Fields {
			header = append(header, f.Name)
		}
		CSVLine(&out, header)
	}
	c.Set(fiber.HeaderContentType, "text/csv; charset=utf-8")
	c.Set(fiber.HeaderContentDisposition, `attachment; filename="`+spec.Table+"-"+Today().Format("2006-01-02")+`.csv"`)
	return c.SendString(out.String())
}

// scalarKeys are the keys of the record whose values are not lists nor objects
func scalarKeys(object *Object) []string {
	var keys []string
	for _, key := range object.Keys() {
		value, _ := object.Get(key)
		raw, err := json.Marshal(value)
		if err != nil || (len(raw) > 0 && (raw[0] == '{' || raw[0] == '[')) {
			continue
		}
		keys = append(keys, key)
	}
	return keys
}

// exportCell is the text of a value: decimals with a comma (pt-BR, as the reports), Sim/Não,
// instants in São Paulo time, null as empty
func exportCell(value any, decimal bool) string {
	raw, err := json.Marshal(value)
	if err != nil || string(raw) == "null" {
		return ""
	}
	switch string(raw) {
	case "true":
		return "Sim"
	case "false":
		return "Não"
	}
	if raw[0] == '{' || raw[0] == '[' {
		return ""
	}
	var text string
	if json.Unmarshal(raw, &text) != nil {
		return string(raw)
	}
	if decimal {
		return strings.Replace(text, ".", ",", 1)
	}
	if at, err := time.Parse(time.RFC3339Nano, text); err == nil && strings.Contains(text, "T") {
		return at.In(SaoPaulo).Format("02/01/2006 15:04:05")
	}
	return text
}
