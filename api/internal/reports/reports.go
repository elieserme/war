// Package reports is the reports (04 §12.2, 02 §17): the catalog of what the user may emit,
// and each report in JSON, CSV or PDF from the same query. The queries run as the company
// (app.tenant_id): the row level security keeps them to its rows, so their "tenant_id = $1"
// conditions become true (tenantCondition).
package reports

import (
	"context"
	"fmt"
	"log/slog"
	"net/http"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"time"

	"github.com/danielgtaylor/huma/v2"
	"github.com/google/uuid"
	"github.com/jackc/pgx/v5"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/util"
)

// MaxPeriodDays is the period of dateFrom and dateTo (04 §12.2)
const MaxPeriodDays = 366

var saoPaulo = time.FixedZone("BRT", -3*3600)

// Type is how a column is formatted
type Type string

const (
	Text     Type = "text"
	Money    Type = "money"
	Quantity Type = "quantity"
	Percent  Type = "percent"
	Integer  Type = "integer"
	DateType Type = "date"
	DateTime Type = "datetime"
)

// Column is a column of the rows: key of the row, label for the CSV and the screens, type for
// the formatting, and whether it is summed (by group and in the total)
type Column struct {
	Key, Label string
	Kind       Type
	Sum        bool
}

func col(key, label string) Column               { return Column{key, label, Text, false} }
func typed(key, label string, kind Type) Column  { return Column{key, label, kind, false} }
func money(key, label string) Column             { return Column{key, label, Money, true} }
func summed(key, label string, kind Type) Column { return Column{key, label, kind, true} }

// ReportColumn is a column of a report
type ReportColumn struct {
	Key   string `json:"key"`
	Label string `json:"label"`
	Type  string `json:"type" enum:"text,money,quantity,percent,integer,date,datetime"`
	Sum   bool   `json:"sum" doc:"Somada nos totais"`
}

func (c Column) json() ReportColumn {
	return ReportColumn{Key: c.Key, Label: c.Label, Type: string(c.Kind), Sum: c.Sum}
}

// Kind is the type of a parameter of the catalog
type Kind string

const (
	DateParam    Kind = "date"
	MonthParam   Kind = "month"
	UUIDParam    Kind = "uuid"
	EnumParam    Kind = "enum"
	BooleanParam Kind = "boolean"
	DecimalParam Kind = "decimal"
)

type Param struct {
	Name, Label string
	Kind        Kind
	Required    bool
	Default     *string
	// The allowed values of an enum: listed, or those of an enum of /v1/enums
	List []string
	Enum string
}

func ptr(s string) *string { return &s }

func of(name, label string, kind Kind) Param { return Param{Name: name, Label: label, Kind: kind} }
func need(name, label string, kind Kind) Param {
	return Param{Name: name, Label: label, Kind: kind, Required: true}
}
func choice(name, label, def string, values ...string) Param {
	return Param{Name: name, Label: label, Kind: EnumParam, Default: ptr(def), List: values}
}
func list(name, label string, required bool, values ...string) Param {
	return Param{Name: name, Label: label, Kind: EnumParam, Required: required, List: values}
}
func flag(name, label string, def bool) Param {
	return Param{Name: name, Label: label, Kind: BooleanParam, Default: ptr(strconv.FormatBool(def))}
}
func number(name, label, def string) Param {
	return Param{Name: name, Label: label, Kind: DecimalParam, Default: ptr(def)}
}
func enumerated(name, label string, required bool, enum string) Param {
	return Param{Name: name, Label: label, Kind: EnumParam, Required: required, Enum: enum}
}

func enumValues(name string) []string {
	for _, e := range util.Enums {
		if e.Name == name {
			values := make([]string, len(e.Options))
			for i, o := range e.Options {
				values[i] = o.Value
			}
			return values
		}
	}
	return []string{}
}

func (p Param) values() []string {
	if p.Enum != "" {
		return enumValues(p.Enum)
	}
	return p.List
}

// ReportParam is a parameter of a report, given in the query
type ReportParam struct {
	Name         string   `json:"name"`
	Label        string   `json:"label"`
	Type         string   `json:"type" enum:"date,month,uuid,enum,boolean,decimal"`
	Required     bool     `json:"required"`
	DefaultValue *string  `json:"defaultValue"`
	Values       []string `json:"values" nullable:"true" doc:"Os valores de um enum"`
}

func (p Param) json() ReportParam {
	return ReportParam{Name: p.Name, Label: p.Label, Type: string(p.Kind), Required: p.Required,
		DefaultValue: p.Default, Values: p.values()}
}

// A Cell is a value of a row or of a query: nil, string, int64, decimal.Decimal, core.Date,
// time.Time (an instant), uuid.UUID or bool

func str(v any) (string, bool) { s, ok := v.(string); return s, ok }

func stringOr(v any, fallback string) string {
	if s, ok := v.(string); ok {
		return s
	}
	return fallback
}

// Number is a number (decimal or integer), for the sums
func Number(v any) (decimal.Decimal, bool) {
	switch n := v.(type) {
	case decimal.Decimal:
		return n, true
	case int64:
		return decimal.NewFromInt(n), true
	}
	return decimal.Zero, false
}

func dec(v any) decimal.Decimal { d, _ := Number(v); return d }

func integer(v any) int64 { n, _ := v.(int64); return n }

func uuidOf(v any) *uuid.UUID {
	if id, ok := v.(uuid.UUID); ok {
		return &id
	}
	return nil
}

func dateOf(v any) (time.Time, bool) {
	d, ok := v.(core.Date)
	return d.Time, ok
}

func cellJSON(v any) any {
	switch c := v.(type) {
	case decimal.Decimal:
		return core.Plain(c)
	case core.Date:
		return core.FormatDate(c.Time)
	case time.Time:
		return core.Instant(c)
	}
	return v
}

// Row is a row of a report: the values by key, in their order (with "group" when grouped)
type Row struct {
	keys   []string
	values map[string]any
}

func row(pairs ...any) *Row {
	r := &Row{values: map[string]any{}}
	for i := 0; i+1 < len(pairs); i += 2 {
		r.Set(pairs[i].(string), pairs[i+1])
	}
	return r
}

func (r *Row) Get(key string) any { return r.values[key] }

// Set sets a value; a nil pointer is null
func (r *Row) Set(key string, value any) {
	switch v := value.(type) {
	case *decimal.Decimal:
		if v == nil {
			value = nil
		} else {
			value = *v
		}
	case *string:
		if v == nil {
			value = nil
		} else {
			value = *v
		}
	}
	if _, ok := r.values[key]; !ok {
		r.keys = append(r.keys, key)
	}
	r.values[key] = value
}

func (r *Row) json() *core.Object {
	o := core.NewObject()
	for _, k := range r.keys {
		o.Set(k, cellJSON(r.values[k]))
	}
	return o
}

// Data is the result: the visible columns (without the cost columns when the user cannot
// see them), the rows, and the lines after the totals
type Data struct {
	Columns []Column
	Rows    []*Row
	Notes   []string
}

func newData(columns []Column, rows []*Row) *Data { return &Data{Columns: columns, Rows: rows} }

// without is the columns less the keys
func without(columns []Column, keys ...string) []Column {
	var out []Column
	for _, c := range columns {
		if !slices.Contains(keys, c.Key) {
			out = append(out, c)
		}
	}
	return out
}

// Access is who may emit a report: the permission, the permission and products.view_cost
// (all cost), or the operators of a cash session (or cash_sessions.read_all)
type Access struct {
	Permission  string
	WithCost    bool
	CashSession bool
}

type Query func(c *Context) (*Data, error)

// Report is a report of 04 §12.2: its catalog entry (parameters, columns, orientation of the
// PDF) and the query that the three formats share (02 §17.1)
type Report struct {
	ID, Title, Description, FileName string
	Access                           Access
	Landscape                        bool
	Columns                          []Column
	Params                           []Param
	// The label of the groups, when the rows carry "group" (a header and subtotals in the PDF)
	Group string
	Query Query
}

func (r *Report) permission() any {
	if r.Access.CashSession {
		return nil
	}
	return r.Access.Permission
}

func (r *Report) allowed(caller *core.Caller) bool {
	switch {
	case r.Access.CashSession:
		return caller.Can(cashReadAll) || caller.Can("cash_sessions.open")
	case r.Access.WithCost:
		return caller.Can(r.Access.Permission) && caller.Can(viewCost)
	}
	return caller.Can(r.Access.Permission)
}

var tenantCondition = regexp.MustCompile(`(\w+\.)?tenant_id = \$1\b`)

// Sql is the SQL of a report; the conditions are added only when their value is given
// (with "?" for it)
type Sql struct {
	text strings.Builder
	args []any
}

func newSQL(text string) *Sql {
	s := &Sql{}
	s.text.WriteString(tenantCondition.ReplaceAllString(text, "true"))
	return s
}

func (s *Sql) push(text string) *Sql {
	s.text.WriteString(tenantCondition.ReplaceAllString(text, "true"))
	return s
}

// value is the placeholder of an argument, pushed with it
func (s *Sql) value(arg any) *Sql {
	s.args = append(s.args, arg)
	fmt.Fprintf(&s.text, "$%d", len(s.args))
	return s
}

func present(value any) bool {
	switch v := value.(type) {
	case nil:
		return false
	case *uuid.UUID:
		return v != nil
	case *string:
		return v != nil
	case *time.Time:
		return v != nil
	case []uuid.UUID:
		return v != nil
	}
	return true
}

func (s *Sql) and(condition string, value any) *Sql {
	if !present(value) {
		return s
	}
	switch v := value.(type) {
	case *uuid.UUID:
		value = *v
	case *string:
		value = *v
	case *time.Time:
		value = *v
	}
	s.args = append(s.args, value)
	s.text.WriteString(" and " + strings.ReplaceAll(condition, "?", fmt.Sprintf("$%d", len(s.args))))
	return s
}

func (s *Sql) when(on bool, condition string) *Sql {
	if on {
		s.text.WriteString(" and " + condition)
	}
	return s
}

// Context is the validated parameters, the user, the connection and the filters as text
// (02 §17.2)
type Context struct {
	ctx     context.Context
	app     *core.App
	caller  *core.Caller
	tenant  string
	q       core.Querier
	values  map[string]any
	filters []string
	names   map[uuid.UUID]string
}

func (c *Context) date(name string) *time.Time {
	if d, ok := c.values[name].(time.Time); ok {
		return &d
	}
	return nil
}

func (c *Context) uuid(name string) *uuid.UUID {
	if id, ok := c.values[name].(uuid.UUID); ok {
		return &id
	}
	return nil
}

func (c *Context) string(name string) *string {
	if s, ok := c.values[name].(string); ok {
		return &s
	}
	return nil
}

func (c *Context) stringOr(name, fallback string) string {
	if s := c.string(name); s != nil {
		return *s
	}
	return fallback
}

func (c *Context) flag(name string) bool { b, _ := c.values[name].(bool); return b }

func (c *Context) decimal(name string) decimal.Decimal {
	d, _ := c.values[name].(decimal.Decimal)
	return d
}

func (c *Context) can(permission string) bool { return c.caller.Can(permission) }

func (c *Context) userID() uuid.UUID { return c.caller.UserID }

func orToday(d *time.Time) time.Time {
	if d == nil {
		return core.Today()
	}
	return *d
}

// start is dateFrom as an instant of the company: the start of the day
func (c *Context) start() time.Time { return core.StartOfDay(orToday(c.date("dateFrom"))) }

// end is the start of the day after dateTo
func (c *Context) end() time.Time { return core.StartOfDay(orToday(c.date("dateTo")).AddDate(0, 0, 1)) }

// filter is a filter shown in the PDF header, when it has a value
func (c *Context) filter(label string, value *string) {
	if value != nil && strings.TrimSpace(*value) != "" {
		c.filters = append(c.filters, label+": "+*value)
	}
}

// nameOf is the name of the row of the parameter, for the filters; 422 when it does not
// exist
func (c *Context) nameOf(table, param string) (*string, error) {
	return c.fieldOf(table, param, "name")
}

func (c *Context) fieldOf(table, param, field string) (*string, error) {
	id := c.uuid(param)
	if id == nil {
		return nil, nil
	}
	sql := newSQL("select " + field + " from " + table + " where id = ")
	sql.value(*id)
	rows, err := c.rows(sql)
	if err != nil {
		return nil, err
	}
	if len(rows) == 0 {
		return nil, core.Invalid(param, "Registro não encontrado.")
	}
	if s, ok := rows[0][0].(string); ok {
		return &s, nil
	}
	return nil, nil
}

// rows is the rows of a query; dates, instants, numbers (integers or decimals), texts,
// uuids and booleans by the types of the columns
func (c *Context) rows(sql *Sql) ([][]any, error) {
	rows, err := c.q.Query(c.ctx, sql.text.String(), sql.args...)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	var out [][]any
	fields := rows.FieldDescriptions()
	for rows.Next() {
		values, err := rows.Values()
		if err != nil {
			return nil, core.DBErr(err)
		}
		cells := make([]any, len(values))
		for i, v := range values {
			cells[i] = cellOf(v, fields[i].DataTypeOID)
		}
		out = append(out, cells)
	}
	return out, core.DBErr(rows.Err())
}

const dateOID = 1082

func cellOf(v any, oid uint32) any {
	switch c := v.(type) {
	case nil:
		return nil
	case int16:
		return int64(c)
	case int32:
		return int64(c)
	case int64:
		return c
	case time.Time:
		if oid == dateOID {
			return core.Date{Time: time.Date(c.Year(), c.Month(), c.Day(), 0, 0, 0, 0, time.UTC)}
		}
		return c.UTC()
	case [16]byte:
		return uuid.UUID(c)
	case decimal.Decimal, uuid.UUID, bool, string:
		return c
	}
	return fmt.Sprint(v)
}

func (c *Context) scalar(sql *Sql) (any, error) {
	rows, err := c.rows(sql)
	if err != nil || len(rows) == 0 || len(rows[0]) == 0 {
		return nil, err
	}
	return rows[0][0], nil
}

// withSubcategories is the category and its subcategories
func (c *Context) withSubcategories(id uuid.UUID) ([]uuid.UUID, error) {
	sql := newSQL("with recursive tree (id) as (select id from product_category where id = ")
	sql.value(id).push(" union select c.id from product_category c join tree t on c.parent_id = t.id) select id from tree")
	rows, err := c.rows(sql)
	if err != nil {
		return nil, err
	}
	ids := []uuid.UUID{}
	for _, r := range rows {
		if id := uuidOf(r[0]); id != nil {
			ids = append(ids, *id)
		}
	}
	return ids, nil
}

// userName is the name of a user, looked up once each
func (c *Context) userName(id *uuid.UUID) (*string, error) {
	if id == nil {
		return nil, nil
	}
	if name, ok := c.names[*id]; ok {
		return &name, nil
	}
	var name string
	err := c.q.QueryRow(c.ctx, "select name from public.custom_user where id = $1", *id).Scan(&name)
	if err == pgx.ErrNoRows {
		name = id.String()
	} else if err != nil {
		return nil, core.DBErr(err)
	}
	c.names[*id] = name
	return &name, nil
}

// grouped is 1234567.891 -> "1.234.567,891" with the places given (rounded half away from
// zero)
func grouped(value decimal.Decimal, places int32, trim bool) string {
	rounded := value.Round(places)
	text := rounded.Abs().StringFixed(places)
	integer, fraction, _ := strings.Cut(text, ".")
	var out strings.Builder
	if rounded.IsNegative() && !rounded.IsZero() {
		out.WriteByte('-')
	}
	for i, c := range integer {
		if i > 0 && (len(integer)-i)%3 == 0 {
			out.WriteByte('.')
		}
		out.WriteRune(c)
	}
	if trim {
		fraction = strings.TrimRight(fraction, "0")
	}
	if fraction != "" {
		out.WriteString("," + fraction)
	}
	return out.String()
}

// brl is R$ 1.234,56, for the lines of text of the reports
func brl(value decimal.Decimal) string { return "R$ " + grouped(value, 2, false) }

// cnpj is 12.345.678/0001-95 (also the alphanumeric CNPJ)
func cnpj(value string) string {
	if len(value) != 14 {
		return value
	}
	return value[:2] + "." + value[2:5] + "." + value[5:8] + "/" + value[8:12] + "-" + value[12:]
}

func day(date time.Time) string { return date.Format("02/01/2006") }

// CellText is the text of a value in the CSV: a decimal comma, dates as dd/MM/yyyy, as a
// spreadsheet in pt-BR opens them
func CellText(value any) string {
	switch v := value.(type) {
	case nil:
		return ""
	case string:
		return v
	case int64:
		return strconv.FormatInt(v, 10)
	case decimal.Decimal:
		return strings.ReplaceAll(core.Plain(v), ".", ",")
	case core.Date:
		return day(v.Time)
	case time.Time:
		return v.In(saoPaulo).Format("02/01/2006 15:04")
	case uuid.UUID:
		return v.String()
	case bool:
		if v {
			return "Sim"
		}
		return "Não"
	}
	return fmt.Sprint(value)
}

// Format is a number in a PDF cell: R$ #,##0.00, #,##0.00%, #,##0 and #,##0.###
func Format(number decimal.Decimal, kind Type) string {
	switch kind {
	case Money:
		return brl(number)
	case Percent:
		return grouped(number, 2, false) + "%"
	case Integer:
		return grouped(number, 0, false)
	}
	return grouped(number, 3, true)
}

// FormatCell is the value in a PDF cell
func FormatCell(value any, kind Type) string {
	switch v := value.(type) {
	case decimal.Decimal:
		return Format(v, kind)
	case int64:
		return grouped(decimal.NewFromInt(v), 0, false)
	}
	return CellText(value)
}

// csv is the CSV of a report (04 §12.2): ";" separated, UTF-8 with BOM, CRLF
func csv(report *Report, data *Data) string {
	var out strings.Builder
	out.WriteRune(0xFEFF)
	line := func(values []string) {
		for i, v := range values {
			if strings.ContainsAny(v, ";\"\n") {
				v = `"` + strings.ReplaceAll(v, `"`, `""`) + `"`
			}
			if i > 0 {
				out.WriteByte(';')
			}
			out.WriteString(v)
		}
		out.WriteString("\r\n")
	}
	var header []string
	if report.Group != "" {
		header = append(header, report.Group)
	}
	for _, c := range data.Columns {
		header = append(header, c.Label)
	}
	line(header)
	for _, row := range data.Rows {
		var values []string
		if report.Group != "" {
			values = append(values, CellText(row.Get("group")))
		}
		for _, c := range data.Columns {
			values = append(values, CellText(row.Get(c.Key)))
		}
		line(values)
	}
	return out.String()
}

// Total is a total of the report: count and the sums of the summed columns
type Total struct {
	Key   string
	Value any
}

func totalsOf(data *Data) []Total {
	totals := []Total{{"count", int64(len(data.Rows))}}
	for _, column := range data.Columns {
		if !column.Sum {
			continue
		}
		sum := decimal.Zero
		for _, row := range data.Rows {
			if n, ok := Number(row.Get(column.Key)); ok {
				sum = sum.Add(n)
			}
		}
		var value any = sum
		if column.Kind == Integer {
			value = sum.Truncate(0).IntPart()
		}
		totals = append(totals, Total{column.Key, value})
	}
	return totals
}

type handlers struct {
	app     *core.App
	permits chan struct{}
}

// ReportEntry is a report of the catalog
type ReportEntry struct {
	ID          string         `json:"id"`
	Title       string         `json:"title"`
	Description string         `json:"description"`
	Permission  *string        `json:"permission" doc:"Nulo para o fechamento de caixa: o operador do caixa, ou cash_sessions.read_all"`
	Orientation string         `json:"orientation" enum:"portrait,landscape" doc:"Do PDF"`
	Params      []ReportParam  `json:"params"`
	Columns     []ReportColumn `json:"columns"`
	Formats     []string       `json:"formats"`
}

func (h *handlers) list(ctx context.Context, _ *struct{}) (*core.Out[[]ReportEntry], error) {
	caller := core.CallerOf(ctx)
	entries := []ReportEntry{}
	for _, report := range All() {
		if !report.allowed(caller) {
			continue
		}
		entry := ReportEntry{ID: report.ID, Title: report.Title, Description: report.Description, Orientation: "portrait",
			Params: []ReportParam{}, Columns: []ReportColumn{}, Formats: []string{"json", "csv", "pdf"}}
		if permission, ok := report.permission().(string); ok {
			entry.Permission = &permission
		}
		if report.Landscape {
			entry.Orientation = "landscape"
		}
		for _, p := range report.Params {
			entry.Params = append(entry.Params, p.json())
		}
		for _, column := range report.Columns {
			entry.Columns = append(entry.Columns, column.json())
		}
		entries = append(entries, entry)
	}
	return core.Typed(entries), nil
}

func formatOf(format, accept string) string {
	if format == "" {
		switch {
		case strings.Contains(accept, "application/pdf"):
			return "pdf"
		case strings.Contains(accept, "text/csv"):
			return "csv"
		}
		return "json"
	}
	return format
}

// values is the parameters by the catalog: defaults, types, allowed values; a period of
// dateFrom and dateTo of at most 366 days (04 §12.2)
func values(report *Report, o core.Origin) (map[string]any, error) {
	values := map[string]any{}
	for _, param := range report.Params {
		raw, _ := o.Param(param.Name)
		raw = strings.TrimSpace(raw)
		if raw == "" && param.Default != nil {
			raw = *param.Default
		}
		if raw == "" {
			if param.Required {
				return nil, core.Invalid("query."+param.Name, "é obrigatório")
			}
			continue
		}
		invalid := core.Invalid("query."+param.Name, "Valor inválido.")
		switch param.Kind {
		case DateParam, MonthParam:
			text := raw
			if param.Kind == MonthParam {
				text += "-01"
			}
			d, err := time.Parse("2006-01-02", text)
			if err != nil {
				return nil, invalid
			}
			values[param.Name] = d
		case UUIDParam:
			id, err := uuid.Parse(raw)
			if err != nil || len(raw) != 36 {
				return nil, invalid
			}
			values[param.Name] = id
		case BooleanParam:
			switch raw {
			case "true":
				values[param.Name] = true
			case "false":
				values[param.Name] = false
			default:
				return nil, invalid
			}
		case DecimalParam:
			d, err := decimal.NewFromString(raw)
			if err != nil {
				return nil, invalid
			}
			values[param.Name] = d
		case EnumParam:
			allowed := param.values()
			if !slices.Contains(allowed, raw) {
				return nil, core.Invalid("query."+param.Name, "Use "+strings.Join(allowed, ", ")+".")
			}
			values[param.Name] = raw
		}
	}
	from, okFrom := values["dateFrom"].(time.Time)
	to, okTo := values["dateTo"].(time.Time)
	if okFrom && okTo {
		if to.Before(from) {
			return nil, core.Invalid("query.dateTo", "A data final deve ser depois da inicial.")
		}
		if to.Sub(from).Hours()/24 >= MaxPeriodDays {
			return nil, core.Invalid("query.dateTo", fmt.Sprintf("O período é de no máximo %d dias.", MaxPeriodDays))
		}
	}
	return values, nil
}

// filtersOf is the period first, then what the report added
func filtersOf(c *Context) []string {
	filters := []string{}
	from, to := c.date("dateFrom"), c.date("dateTo")
	if from != nil || to != nil {
		show := func(d *time.Time) string {
			if d == nil {
				return "…"
			}
			return day(*d)
		}
		filters = append(filters, fmt.Sprintf("Período: %s a %s", show(from), show(to)))
	}
	return append(filters, c.filters...)
}

func (h *handlers) pdfHeader(ctx context.Context, caller *core.Caller, report *Report, filters []string) (*Header, error) {
	var id, legal, trade string
	var logoPath, user *string
	pool := h.app.DB.Pool
	if err := pool.QueryRow(ctx, "select id, legal_name, trade_name, logo_path from public.company where id = $1",
		caller.CompanyID).Scan(&id, &legal, &trade, &logoPath); err != nil {
		return nil, core.DBErr(err)
	}
	err := pool.QueryRow(ctx, "select name from public.custom_user where id = $1", caller.UserID).Scan(&user)
	if err != nil && err != pgx.ErrNoRows {
		return nil, core.DBErr(err)
	}
	var logo []byte
	if logoPath != nil {
		data, found, err := h.app.Images.Storage.Read(ctx, *logoPath)
		if err != nil {
			slog.Warn("Could not read the logo", "path", *logoPath, "error", err)
		} else if found {
			logo = data
		}
	}
	name := trade
	if strings.TrimSpace(trade) == "" {
		name = legal
	}
	return &Header{CompanyName: name, CompanyCNPJ: cnpj(id), Logo: logo, Title: report.Title,
		Filters: strings.Join(filters, " · "), GeneratedAt: core.Now(), GeneratedBy: user}, nil
}

// render: at most REPORT_MAX_CONCURRENT at once; the others wait up to
// REPORT_TIMEOUT_SECONDS
func (h *handlers) render(report *Report, data *Data, totals []Total, header *Header) ([]byte, error) {
	select {
	case h.permits <- struct{}{}:
	case <-time.After(time.Duration(h.app.Settings.ReportTimeoutSeconds) * time.Second):
		return nil, core.NewProblem(503, "service_unavailable", "Serviço indisponível",
			"Muitos relatórios sendo gerados; tente de novo em instantes.")
	}
	defer func() { <-h.permits }()
	return Render(report, data, totals, header), nil
}

// emitted is a report in its format: the JSON, or the file to download
type emitted struct {
	ContentType        string  `header:"Content-Type"`
	ContentDisposition *string `header:"Content-Disposition"`
	CacheControl       *string `header:"Cache-Control"`
	Body               []byte
}

// download is curva-abc-2026-07-01-a-2026-09-30.pdf: the period, the month or the day of
// emission (02 §17.3)
func download(body []byte, contentType string, report *Report, ctx *Context, extension string) *emitted {
	var suffix string
	from, to, month := ctx.date("dateFrom"), ctx.date("dateTo"), ctx.date("month")
	switch {
	case from != nil && to != nil:
		suffix = core.FormatDate(*from) + "-a-" + core.FormatDate(*to)
	case month != nil:
		suffix = month.Format("2006-01")
	default:
		suffix = core.FormatDate(core.Today())
	}
	disposition := fmt.Sprintf(`attachment; filename="%s-%s.%s"`, report.FileName, suffix, extension)
	noStore := "no-store"
	return &emitted{ContentType: contentType, ContentDisposition: &disposition, CacheControl: &noStore, Body: body}
}

type emitInput struct {
	ID     string `path:"id" doc:"O id do relatório no catálogo"`
	Format string `query:"format" enum:"json,csv,pdf" doc:"Sem ele, pelo Accept (application/pdf, text/csv), ou json"`
	Accept string `header:"Accept"`
}

// ReportResult is a report in JSON
type ReportResult struct {
	Report      string         `json:"report"`
	Title       string         `json:"title"`
	Filters     []string       `json:"filters"`
	Columns     []ReportColumn `json:"columns"`
	Rows        []*core.Object `json:"rows"`
	Totals      *core.Object   `json:"totals"`
	Notes       []string       `json:"notes"`
	GeneratedAt string         `json:"generatedAt"`
}

func (h *handlers) emit(ctx context.Context, in *emitInput) (*emitted, error) {
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	var report *Report
	for _, r := range All() {
		if r.ID == in.ID {
			report = r
		}
	}
	if report == nil {
		return nil, core.NotFound()
	}
	if !report.allowed(caller) {
		permission := "cash_sessions.open"
		if !report.Access.CashSession {
			permission = report.Access.Permission
		}
		return nil, core.Forbidden("forbidden", "Permissão necessária: "+permission)
	}
	format := formatOf(in.Format, in.Accept)
	params, err := values(report, core.OriginFrom(ctx))
	if err != nil {
		return nil, err
	}
	clock := time.Now()
	var data *Data
	var context *Context
	err = h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		context = &Context{ctx: ctx, app: h.app, caller: caller, tenant: tenant, q: q, values: params,
			names: map[uuid.UUID]string{}}
		var err error
		data, err = report.Query(context)
		return err
	})
	if err != nil {
		return nil, err
	}
	if len(data.Rows) > h.app.Settings.ReportMaxRows {
		return nil, core.NewProblem(422, "report_too_large", "Relatório muito grande",
			fmt.Sprintf("O relatório passa de %d linhas; restrinja os filtros.", h.app.Settings.ReportMaxRows))
	}
	filters := filtersOf(context)
	totals := totalsOf(data)
	defer func() {
		slog.Info(fmt.Sprintf("Report %s (%s): %d rows in %d ms, tenant %s, user %s", report.ID, format, len(data.Rows),
			time.Since(clock).Milliseconds(), tenant, caller.UserID))
	}()
	switch format {
	case "csv":
		return download([]byte(csv(report, data)), "text/csv; charset=UTF-8", report, context, "csv"), nil
	case "pdf":
		header, err := h.pdfHeader(ctx, caller, report, filters)
		if err != nil {
			return nil, err
		}
		body, err := h.render(report, data, totals, header)
		if err != nil {
			return nil, err
		}
		return download(body, "application/pdf", report, context, "pdf"), nil
	}
	result := ReportResult{Report: report.ID, Title: report.Title, Filters: filters, Columns: []ReportColumn{},
		Rows: []*core.Object{}, Totals: core.NewObject(), Notes: data.Notes, GeneratedAt: core.Instant(core.Now())}
	for _, t := range totals {
		result.Totals.Set(t.Key, cellJSON(t.Value))
	}
	for _, column := range data.Columns {
		result.Columns = append(result.Columns, column.json())
	}
	for _, r := range data.Rows {
		result.Rows = append(result.Rows, r.json())
	}
	if result.Notes == nil {
		result.Notes = []string{}
	}
	return &emitted{ContentType: "application/json", Body: core.Marshal(result)}, nil
}

func Routes(app *core.App, api huma.API) {
	h := &handlers{app: app, permits: make(chan struct{}, max(app.Settings.ReportMaxConcurrent, 1))}
	huma.Register(api, core.Op(http.MethodGet, "/v1/reports", "list-reports", "Reports",
		"O catálogo: os relatórios que o usuário pode emitir", core.Auth("")), h.list)
	cell := &huma.Schema{Description: "Texto, número, data, instante, UUID, booleano ou nulo, pelo tipo da coluna"}
	result := core.ObjectSchema(map[string]*huma.Schema{
		"report":      {Type: "string"},
		"title":       {Type: "string"},
		"filters":     {Type: "array", Items: &huma.Schema{Type: "string"}, Description: "O período primeiro, e o que o relatório acrescenta"},
		"columns":     core.ListOf(core.SchemaOf(api, ReportColumn{})),
		"rows":        {Type: "array", Items: &huma.Schema{Type: "object", AdditionalProperties: cell}, Description: "Pela key das colunas"},
		"totals":      {Type: "object", AdditionalProperties: cell, Description: "As colunas somadas"},
		"notes":       {Type: "array", Items: &huma.Schema{Type: "string"}},
		"generatedAt": {Type: "string", Format: "date-time"},
	})
	file := func(description string) *huma.Schema {
		return &huma.Schema{Type: "string", ContentEncoding: "binary", Description: description}
	}
	emit := core.Op(http.MethodGet, "/v1/reports/{id}", "emit-reports", "Reports",
		"Emite o relatório em JSON, CSV ou PDF; os parâmetros do catálogo vão na query", core.Auth(""),
		core.Answers(http.StatusForbidden, http.StatusNotFound, http.StatusServiceUnavailable),
		func(op *huma.Operation) {
			op.Description = "Os parâmetros de cada relatório estão no catálogo (GET /v1/reports); dateFrom e dateTo " +
				"cobrem no máximo 366 dias. Muitos PDFs ao mesmo tempo: 503 com Retry-After."
			op.Metadata = map[string]any{"freeQuery": true}
			op.Responses = map[string]*huma.Response{"200": {Description: "O relatório",
				Content: map[string]*huma.MediaType{
					"application/json": {Schema: result},
					"text/csv":         {Schema: file("CSV")},
					"application/pdf":  {Schema: file("PDF")},
				}}}
		})
	huma.Register(api, emit, h.emit)
}
