package core

import (
	"bytes"
	"encoding/json"
	"fmt"
	"reflect"
	"slices"
	"strconv"
	"strings"
	"time"

	"github.com/google/uuid"
	"github.com/shopspring/decimal"
)

// The records of the company, described by their fields (Spec), so one generic CRUD
// (resource.go) reads, checks, stores, answers and audits all of them. A field has a JSON
// name, a column, a kind, the Bean Validation rules of the Java models, a transform applied
// before the checks (upper case names, CNPJ without punctuation) and a default.

type Kind int

const (
	Text Kind = iota
	UUID
	Bool
	// int2, int4 and int8
	SmallInt
	Int
	BigInt
	// numeric, answered as a string with the scale of the field
	Decimal
	DateKind
	InstantKind
	TextList
	UUIDList
	// jsonb, checked by the hooks of the resource
	JSONKind
)

func (k Kind) described() string {
	switch k {
	case Text:
		return "um texto"
	case UUID:
		return "um UUID"
	case Bool:
		return "true ou false"
	case SmallInt, Int, BigInt:
		return "um número inteiro"
	case Decimal:
		return "um número"
	case DateKind:
		return "uma data (aaaa-mm-dd)"
	case InstantKind:
		return "um instante (ISO 8601)"
	case TextList:
		return "uma lista de textos"
	case UUIDList:
		return "uma lista de UUIDs"
	}
	return "um valor JSON"
}

func (k Kind) IsList() bool { return k == TextList || k == UUIDList || k == JSONKind }

// A value of a field is one of: nil, string, uuid.UUID, bool, int64, decimal.Decimal, Date,
// time.Time (an instant), []string, []uuid.UUID, JSON

// Date is a calendar day (UTC midnight)
type Date struct{ time.Time }

// JSON is a jsonb value, decoded with its numbers as json.Number
type JSON struct{ V any }

type Transform int

const (
	NoTransform Transform = iota
	// Names are kept and answered in upper case (02 §7.1)
	Upper
	// Codes: trimmed and in upper case
	TrimUpper
	// Optional e-mails: trimmed, lower case, blank as null
	EmailTransform
	// CNPJ without punctuation, blank as null
	CNPJ
	// Documents and CEP: digits (and the letters of the CNPJ), blank as null
	DigitsTransform
	// Optional texts: trimmed, blank as null
	BlankNull
	// Codes that may be absent: trimmed, upper case, blank as null
	UpperOrNull
)

type Mode int

const (
	// Taken from the body and answered
	ReadWrite Mode = iota
	// Answered, ignored in the body (kept by the API: isSystem, averageCost)
	ReadOnly
	// Stored and audited, never in the API (the key of an image)
	Hidden
	// Answered, ignored in the body and not kept in the history (a balance)
	Derived
)

// Default is the value of a field absent from the body: a value, or one of DefaultToday,
// DefaultEmptyList
type Default struct {
	Value any
	Today bool
	Empty bool
}

type Field struct {
	Name   string
	Column string
	Kind   Kind
	// Scale of a Decimal
	Scale int32
	// A value type of the Java model (bool, int, decimal): a null in the body is refused
	RequiredValue bool
	Rules         []Rule
	Transform     Transform
	Default       Default
	Mode          Mode
	// Permission required to filter or sort by this field (matching redaction in Hooks.Present)
	ReadPermission string
	// The values a field the API keeps can take, for the OpenAPI document (the enum)
	OneOfValues []string
	// Of a JSON list: the schema of its elements (components/schemas), for the OpenAPI document
	ItemsSchema string
}

// F is a read-write field without rules
func F(name, column string, kind Kind) Field { return Field{Name: name, Column: column, Kind: kind} }

// Dec is a decimal field with its scale
func Dec(name, column string, scale int32) Field {
	return Field{Name: name, Column: column, Kind: Decimal, Scale: scale}
}

func (f Field) With(rules ...Rule) Field      { f.Rules = rules; return f }
func (f Field) As(t Transform) Field          { f.Transform = t; return f }
func (f Field) In(mode Mode) Field            { f.Mode = mode; return f }
func (f Field) Guard(permission string) Field { f.ReadPermission = permission; return f }

// OneOf documents the values of a field the API keeps (a status): the enum of the document,
// which the e2e tests check against every answer
// ListOf documents a JSON field as a list of the schema (of components/schemas)
func (f Field) ListOf(schema string) Field { f.ItemsSchema = schema; return f }

func (f Field) OneOf(values ...string) Field { f.OneOfValues = values; return f }

// Value makes a value type with its default: absent takes it, null is refused
func (f Field) Value(v any) Field {
	f.Default = Default{Value: normalize(v)}
	f.RequiredValue = true
	return f
}

// Or gives a nullable field a default when absent
func (f Field) Or(v any) Field { f.Default = Default{Value: normalize(v)}; return f }

// Today makes a date value type that defaults to today (São Paulo)
func (f Field) Today() Field {
	f.Default = Default{Today: true}
	f.RequiredValue = true
	return f
}

// OrEmpty defaults a list to empty (and reads a null list as empty)
func (f Field) OrEmpty() Field { f.Default = Default{Empty: true}; return f }

func normalize(v any) any {
	switch t := v.(type) {
	case int:
		return int64(t)
	case string:
		return t
	}
	return v
}

// DecimalOf is a decimal of a default ("0", "100")
func DecimalOf(text string) decimal.Decimal { return decimal.RequireFromString(text) }

func (f Field) DefaultValue() any {
	switch {
	case f.Default.Today:
		return Date{Today()}
	case f.Default.Empty:
		switch f.Kind {
		case UUIDList:
			return []uuid.UUID{}
		case JSONKind:
			return JSON{V: []any{}}
		}
		return []string{}
	}
	if s, ok := f.Default.Value.(string); ok && f.Kind == Decimal {
		return DecimalOf(s)
	}
	if s, ok := f.Default.Value.(string); ok && f.Kind == JSONKind {
		v, _ := Decode([]byte(s))
		return JSON{V: v}
	}
	return f.Default.Value
}

func (f Field) Answered() bool { return f.Mode != Hidden }
func (f Field) Audited() bool  { return f.Mode != Derived }
func (f Field) FromBody() bool { return f.Mode == ReadWrite }

// Read takes the value of a JSON body: 400 when it is not of the kind
func (f Field) Read(value any, present bool, path string) (any, error) {
	if !present {
		return f.DefaultValue(), nil
	}
	if value == nil {
		if f.RequiredValue {
			return nil, BadJSON(path, f.Kind)
		}
		if f.Default.Empty {
			return f.DefaultValue(), nil
		}
		return nil, nil
	}
	v, ok := ReadKind(f.Kind, value)
	if !ok {
		return nil, BadJSON(path, f.Kind)
	}
	return v, nil
}

// Apply is what the setter of the Java model did to a text, before the checks
func (f Field) Apply(value any) any {
	text, ok := value.(string)
	if !ok {
		return value
	}
	switch f.Transform {
	case Upper:
		return strings.ToUpper(text)
	case TrimUpper:
		return strings.ToUpper(strings.TrimSpace(text))
	case EmailTransform:
		return blankNull(strings.ToLower(strings.TrimSpace(text)))
	case CNPJ:
		if strings.TrimSpace(text) == "" {
			return nil
		}
		return NormalizeCNPJ(text)
	case DigitsTransform:
		if d, ok := Digits(text); ok {
			return d
		}
		return nil
	case BlankNull:
		return blankNull(strings.TrimSpace(text))
	case UpperOrNull:
		return blankNull(strings.ToUpper(strings.TrimSpace(text)))
	}
	return text
}

func blankNull(text string) any {
	if text == "" {
		return nil
	}
	return text
}

func BadJSON(path string, kind Kind) error {
	return BadRequest(fmt.Sprintf("JSON inválido: o valor de '%s' deve ser %s.", path, kind.described()))
}

// ReadKind takes a JSON value (decoded with json.Number) of a kind; false when it is not of it
func ReadKind(kind Kind, value any) (any, bool) {
	switch kind {
	case Text:
		s, ok := value.(string)
		return s, ok
	case UUID:
		s, ok := value.(string)
		if !ok {
			return nil, false
		}
		id, ok := ParseUUID(s)
		return id, ok
	case Bool:
		b, ok := value.(bool)
		return b, ok
	case SmallInt, Int, BigInt:
		var n int64
		var err error
		switch t := value.(type) {
		case json.Number:
			n, err = strconv.ParseInt(t.String(), 10, 64)
		case string:
			n, err = strconv.ParseInt(strings.TrimSpace(t), 10, 64)
		default:
			return nil, false
		}
		if err != nil {
			return nil, false
		}
		lo, hi := int64(-1<<63), int64(1<<63-1)
		switch kind {
		case SmallInt:
			lo, hi = -32768, 32767
		case Int:
			lo, hi = -2147483648, 2147483647
		}
		if n < lo || n > hi {
			return nil, false
		}
		return n, true
	case Decimal:
		d, ok := ParseDecimal(value)
		return d, ok
	case DateKind:
		s, ok := value.(string)
		if !ok {
			return nil, false
		}
		t, ok := ParseDate(s)
		return Date{t}, ok
	case InstantKind:
		s, ok := value.(string)
		if !ok {
			return nil, false
		}
		t, ok := ParseInstant(s)
		return t, ok
	case TextList:
		list, ok := value.([]any)
		if !ok {
			return nil, false
		}
		out := make([]string, 0, len(list))
		for _, each := range list {
			s, ok := each.(string)
			if !ok {
				return nil, false
			}
			out = append(out, s)
		}
		return out, true
	case UUIDList:
		list, ok := value.([]any)
		if !ok {
			return nil, false
		}
		out := make([]uuid.UUID, 0, len(list))
		for _, each := range list {
			s, _ := each.(string)
			id, ok := ParseUUID(s)
			if !ok {
				return nil, false
			}
			out = append(out, id)
		}
		return out, true
	}
	return JSON{V: value}, true
}

// ToJSON is the value as the API writes it
func (f Field) ToJSON(value any) any {
	switch t := value.(type) {
	case nil:
		return nil
	case uuid.UUID:
		return t.String()
	case decimal.Decimal:
		if f.Kind == Decimal {
			return Scaled(t, f.Scale)
		}
		return Plain(t)
	case Date:
		return FormatDate(t.Time)
	case time.Time:
		return Instant(t)
	case JSON:
		return t.V
	}
	return value
}

// Equal compares two values of fields (decimals by value)
func Equal(a, b any) bool {
	switch x := a.(type) {
	case decimal.Decimal:
		y, ok := b.(decimal.Decimal)
		return ok && x.Equal(y)
	case JSON:
		y, ok := b.(JSON)
		return ok && bytes.Equal(Marshal(x.V), Marshal(y.V))
	case time.Time:
		y, ok := b.(time.Time)
		return ok && x.Equal(y)
	case Date:
		y, ok := b.(Date)
		return ok && x.Equal(y.Time)
	case []string:
		y, ok := b.([]string)
		return ok && slices.Equal(x, y)
	case []uuid.UUID:
		y, ok := b.([]uuid.UUID)
		return ok && slices.Equal(x, y)
	}
	return reflect.DeepEqual(a, b)
}

func equalValues(a, b []any) bool {
	if len(a) != len(b) {
		return false
	}
	for i := range a {
		if !Equal(a[i], b[i]) {
			return false
		}
	}
	return true
}

// Child is a collection of rows kept with their record (the models of a brand, the items of
// an order)
type Child struct {
	Name  string
	Table string
	// The column pointing at the record
	ParentColumn string
	// The order of the rows, as SQL
	Order  string
	Fields []Field
	// Rules of the list itself (Size(max = 50))
	Rules []Rule
	// Precomputed JSON field name -> index in Fields (built by Spec.Init / Routes)
	fieldIdx map[string]int
}

// ChildRecord is a row of a child collection; ID nil when new
type ChildRecord struct {
	ID     *uuid.UUID
	Values []any
}

func (c *Child) Index(name string) int {
	if c.fieldIdx != nil {
		if i, ok := c.fieldIdx[name]; ok {
			return i
		}
		panic("no field " + name + " in " + c.Name)
	}
	for i, f := range c.Fields {
		if f.Name == name {
			return i
		}
	}
	panic("no field " + name + " in " + c.Name)
}

// ReadRows takes the rows of a JSON list (a missing or null list is empty): 400 when it does
// not parse
func (c *Child) ReadRows(value any) ([]ChildRecord, error) {
	if value == nil {
		return nil, nil
	}
	list, ok := value.([]any)
	if !ok {
		return nil, BadRequest(fmt.Sprintf("JSON inválido: o valor de '%s' deve ser uma lista.", c.Name))
	}
	rows := make([]ChildRecord, 0, len(list))
	for n, each := range list {
		path := fmt.Sprintf("%s[%d]", c.Name, n)
		item, ok := each.(map[string]any)
		if !ok {
			return nil, BadRequest(fmt.Sprintf("JSON inválido: '%s' deve ser um objeto.", path))
		}
		var row ChildRecord
		if raw, ok := item["id"]; ok && raw != nil {
			s, _ := raw.(string)
			id, ok := ParseUUID(s)
			if !ok {
				return nil, BadJSON(path+".id", UUID)
			}
			row.ID = &id
		}
		for _, field := range c.Fields {
			if !field.FromBody() {
				row.Values = append(row.Values, field.DefaultValue())
				continue
			}
			raw, present := item[field.Name]
			v, err := field.Read(raw, present, path+"."+field.Name)
			if err != nil {
				return nil, err
			}
			row.Values = append(row.Values, field.Apply(v))
		}
		rows = append(rows, row)
	}
	return rows, nil
}

// Check runs the rules of the collection and of each row into errs
func (c *Child) Check(rows []ChildRecord, errs *Errors) {
	for _, rule := range c.Rules {
		if strings.HasPrefix(rule.Tag, "size=") {
			min, max := 0, 0
			fmt.Sscanf(strings.TrimPrefix(rule.Tag, "size="), "%d_%d", &min, &max)
			if len(rows) < min || len(rows) > max {
				errs.Add(c.Name, fmt.Sprintf("tamanho deve ser entre %d e %d", min, max))
			}
		}
		if rule.Tag == "notempty" && len(rows) == 0 {
			errs.Add(c.Name, "não deve estar vazio")
		}
	}
	for n, row := range rows {
		for i, field := range c.Fields {
			Check(errs, fmt.Sprintf("%s[%d].%s", c.Name, n, field.Name), row.Values[i], field.Rules)
		}
	}
}

// Row is a new row with the defaults of the fields
func (c *Child) Row() ChildRecord {
	row := ChildRecord{}
	for _, f := range c.Fields {
		row.Values = append(row.Values, f.DefaultValue())
	}
	return row
}

func (r *ChildRecord) Get(c *Child, name string) any    { return r.Values[c.Index(name)] }
func (r *ChildRecord) Set(c *Child, name string, v any) { r.Values[c.Index(name)] = v }

func (r *ChildRecord) Text(c *Child, name string) (string, bool) {
	s, ok := r.Get(c, name).(string)
	return s, ok
}

func (r *ChildRecord) Bool(c *Child, name string) bool {
	b, _ := r.Get(c, name).(bool)
	return b
}

func (r *ChildRecord) UUIDPtr(c *Child, name string) *uuid.UUID {
	return UUIDPtr(r.Get(c, name))
}

func (r *ChildRecord) DecimalOrZero(c *Child, name string) decimal.Decimal {
	return DecimalOrZero(r.Get(c, name))
}

func (r ChildRecord) equal(o ChildRecord) bool {
	if (r.ID == nil) != (o.ID == nil) || r.ID != nil && *r.ID != *o.ID {
		return false
	}
	return equalValues(r.Values, o.Values)
}

// Record is a record of a Spec: its id, its values in the order of the fields, and its
// children
type Record struct {
	Spec     *Spec
	ID       *uuid.UUID
	Values   []any
	Children [][]ChildRecord
	// The JSON body it came from, for what the hooks read and the record does not keep
	Body map[string]any
	// What Preloader.Preload read for the Present of the record, when it was in a page
	Preloaded any
}

func EmptyRecord(spec *Spec) *Record {
	r := &Record{Spec: spec, Children: make([][]ChildRecord, len(spec.Children))}
	for _, f := range spec.Fields {
		r.Values = append(r.Values, f.DefaultValue())
	}
	return r
}

// Clone copies the record (its values and rows)
func (r *Record) Clone() *Record {
	c := *r
	c.Values = slices.Clone(r.Values)
	c.Children = make([][]ChildRecord, len(r.Children))
	for i, rows := range r.Children {
		for _, row := range rows {
			row.Values = slices.Clone(row.Values)
			c.Children[i] = append(c.Children[i], row)
		}
	}
	return &c
}

func (r *Record) index(name string) int {
	if r.Spec.fieldIdx != nil {
		if i, ok := r.Spec.fieldIdx[name]; ok {
			return i
		}
		panic("no field " + name + " in " + r.Spec.Entity)
	}
	for i, f := range r.Spec.Fields {
		if f.Name == name {
			return i
		}
	}
	panic("no field " + name + " in " + r.Spec.Entity)
}

func (r *Record) Get(name string) any    { return r.Values[r.index(name)] }
func (r *Record) Set(name string, v any) { r.Values[r.index(name)] = v }

func (r *Record) Text(name string) (string, bool) {
	s, ok := r.Get(name).(string)
	return s, ok
}

func (r *Record) UUIDOf(name string) (uuid.UUID, bool) {
	id, ok := r.Get(name).(uuid.UUID)
	return id, ok
}

func (r *Record) UUIDPtr(name string) *uuid.UUID {
	return UUIDPtr(r.Get(name))
}

func (r *Record) Bool(name string) bool { b, _ := r.Get(name).(bool); return b }

func (r *Record) DecimalOf(name string) (decimal.Decimal, bool) {
	d, ok := r.Get(name).(decimal.Decimal)
	return d, ok
}

func (r *Record) DecimalOrZero(name string) decimal.Decimal {
	return DecimalOrZero(r.Get(name))
}

// UUIDPtr extracts a *uuid.UUID from a record value, returning nil when absent or not a UUID.
func UUIDPtr(v any) *uuid.UUID {
	if id, ok := v.(uuid.UUID); ok {
		return &id
	}
	return nil
}

// DecimalOrZero extracts a decimal.Decimal from a record value, returning decimal.Zero when absent.
func DecimalOrZero(v any) decimal.Decimal {
	if d, ok := v.(decimal.Decimal); ok {
		return d
	}
	return decimal.Zero
}

// Id is the id of a stored record
func (r *Record) Id() uuid.UUID { return *r.ID }

// Equal compares the id, the values and the children
func (r *Record) Equal(o *Record) bool {
	if (r.ID == nil) != (o.ID == nil) || r.ID != nil && *r.ID != *o.ID || !equalValues(r.Values, o.Values) {
		return false
	}
	for i := range r.Children {
		if len(r.Children[i]) != len(o.Children[i]) {
			return false
		}
		for j := range r.Children[i] {
			if !r.Children[i][j].equal(o.Children[i][j]) {
				return false
			}
		}
	}
	return true
}

// RecordFromBody reads a request body: 400 for a value of another kind; the fields the API
// keeps (read only, hidden) take their defaults, and are copied from the stored record on an
// update
func RecordFromBody(spec *Spec, body any) (*Record, error) {
	object, ok := body.(map[string]any)
	if !ok {
		return nil, BadRequest("JSON inválido: o corpo deve ser um objeto.")
	}
	r := EmptyRecord(spec)
	r.Body = object
	if raw, ok := object["id"]; ok && raw != nil {
		s, _ := raw.(string)
		id, ok := ParseUUID(s)
		if !ok {
			return nil, BadJSON("id", UUID)
		}
		r.ID = &id
	}
	for i, field := range spec.Fields {
		if !field.FromBody() {
			continue
		}
		raw, present := object[field.Name]
		v, err := field.Read(raw, present, field.Name)
		if err != nil {
			return nil, err
		}
		r.Values[i] = field.Apply(v)
	}
	for c := range spec.Children {
		rows, err := spec.Children[c].ReadRows(object[spec.Children[c].Name])
		if err != nil {
			return nil, err
		}
		r.Children[c] = rows
	}
	return r, nil
}

// RecordFromSnapshot reads the record as the history keeps it (restore): every audited field
func RecordFromSnapshot(spec *Spec, data any) *Record {
	object, _ := data.(map[string]any)
	r := EmptyRecord(spec)
	if s, ok := object["id"].(string); ok {
		if id, ok := ParseUUID(s); ok {
			r.ID = &id
		}
	}
	for i, field := range spec.Fields {
		raw, ok := object[field.Name]
		if !ok || !field.Audited() {
			continue
		}
		r.Values[i] = nil
		if raw != nil {
			if v, ok := ReadKind(field.Kind, raw); ok {
				r.Values[i] = v
			}
		}
	}
	for c := range spec.Children {
		child := &spec.Children[c]
		items, _ := object[child.Name].([]any)
		for _, each := range items {
			item, _ := each.(map[string]any)
			row := ChildRecord{}
			if s, ok := item["id"].(string); ok {
				if id, ok := ParseUUID(s); ok {
					row.ID = &id
				}
			}
			for _, field := range child.Fields {
				raw, present := item[field.Name]
				switch {
				case !present:
					row.Values = append(row.Values, field.DefaultValue())
				case raw == nil:
					row.Values = append(row.Values, nil)
				default:
					v, ok := ReadKind(field.Kind, raw)
					if !ok {
						v = nil
					}
					row.Values = append(row.Values, v)
				}
			}
			r.Children[c] = append(r.Children[c], row)
		}
	}
	return r
}

// CheckRules runs the rules of the fields and of the children into errs
func (r *Record) CheckRules(errs *Errors) {
	for i, field := range r.Spec.Fields {
		if field.FromBody() {
			Check(errs, field.Name, r.Values[i], field.Rules)
		}
	}
	for c := range r.Spec.Children {
		r.Spec.Children[c].Check(r.Children[c], errs)
	}
}

// View is the JSON of the API: id first, then the answered fields and the children
func (r *Record) View() *Object { return r.json(Field.Answered) }

// Snapshot is the JSON of the history: every audited field, the hidden ones too
func (r *Record) Snapshot() *Object { return r.json(Field.Audited) }

func idJSON(id *uuid.UUID) any {
	if id == nil {
		return nil
	}
	return id.String()
}

// json is the record as JSON. The names of the fields and children are unique (a Spec), so
// they are added without a lookup; the room left is for what Present adds.
func (r *Record) json(include func(Field) bool) *Object {
	o := NewObjectSize(1+len(r.Spec.Fields)+len(r.Spec.Children)+8).add("id", idJSON(r.ID))
	for i, field := range r.Spec.Fields {
		if include(field) {
			o.add(field.Name, field.ToJSON(r.Values[i]))
		}
	}
	for c := range r.Spec.Children {
		child := &r.Spec.Children[c]
		items := make([]any, 0, len(r.Children[c]))
		for _, row := range r.Children[c] {
			item := NewObjectSize(1+len(child.Fields)).add("id", idJSON(row.ID))
			for i, field := range child.Fields {
				if include(field) {
					item.add(field.Name, field.ToJSON(row.Values[i]))
				}
			}
			items = append(items, item)
		}
		o.add(child.Name, items)
	}
	return o
}

// Param is a value as a query parameter of its kind
func Param(kind Kind, value any) any {
	switch t := value.(type) {
	case nil:
		return nil
	case Date:
		return t.Time
	case JSON:
		return string(Marshal(t.V))
	case []string:
		if t == nil {
			return []string{}
		}
	case []uuid.UUID:
		if t == nil {
			return []uuid.UUID{}
		}
	}
	if (kind == TextList || kind == UUIDList) && value == nil {
		return []string{}
	}
	return value
}

// fixedValues says whether a text field only takes a fixed list of lowercase values: the ones
// of OneOf, or a pattern that is just their alternatives ("draft|confirmed|cancelled"). Such a
// column is filtered as it is (Column.Exact)
func (f Field) fixedValues() bool {
	if f.Kind != Text {
		return false
	}
	if len(f.OneOfValues) > 0 {
		for _, v := range f.OneOfValues {
			if !lowerWords(v, false) {
				return false
			}
		}
		return true
	}
	for _, r := range f.Rules {
		if r.Pattern != "" {
			return lowerWords(r.Pattern, true)
		}
	}
	return false
}

// lowerWords: only a-z, 0-9 and _ (and, in a pattern, the | between the alternatives)
func lowerWords(s string, alternatives bool) bool {
	if s == "" {
		return false
	}
	for i := 0; i < len(s); i++ {
		c := s[i]
		switch {
		case c >= 'a' && c <= 'z', c >= '0' && c <= '9', c == '_':
		case c == '|' && alternatives && i > 0 && i < len(s)-1 && s[i-1] != '|':
		default:
			return false
		}
	}
	return true
}
