package core

import (
	"bytes"
	"encoding/json"
	"fmt"
	"reflect"
	"strings"
	"time"

	"github.com/shopspring/decimal"
)

// The JSON conventions of the API (01 §5): camelCase, nulls written, objects in the order
// their keys were set; money, quantities and percentages as strings with the scale of their
// column ("1234.50"), taken as strings or numbers; instants as Java writes them
// (2026-10-25T02:28:28.486282Z).

// Object is a JSON object that keeps the order of its keys: the keys and values side by side,
// a key found by a scan, as most have a few dozen keys at most; past linearKeys, by an index
// made on the first lookup that needs it
type Object struct {
	keys   []string
	values []any
	index  map[string]int
}

const linearKeys = 64

func NewObject() *Object { return &Object{} }

// NewObjectSize is an object with room for size keys
func NewObjectSize(size int) *Object {
	return &Object{keys: make([]string, 0, size), values: make([]any, 0, size)}
}

// Obj builds an object from key, value pairs
func Obj(pairs ...any) *Object {
	o := NewObjectSize(len(pairs) / 2)
	for i := 0; i+1 < len(pairs); i += 2 {
		o.Set(pairs[i].(string), pairs[i+1])
	}
	return o
}

// find is the position of the key, -1 when it is not there
func (o *Object) find(key string) int {
	if o.index == nil && len(o.keys) > linearKeys {
		o.index = make(map[string]int, len(o.keys))
		for i, k := range o.keys {
			o.index[k] = i
		}
	}
	if o.index != nil {
		if i, ok := o.index[key]; ok {
			return i
		}
		return -1
	}
	for i, k := range o.keys {
		if k == key {
			return i
		}
	}
	return -1
}

func (o *Object) Set(key string, value any) *Object {
	if i := o.find(key); i >= 0 {
		o.values[i] = value
		return o
	}
	return o.add(key, value)
}

// add appends a key the object does not have, without looking for it
func (o *Object) add(key string, value any) *Object {
	if o.index != nil {
		o.index[key] = len(o.keys)
	}
	o.keys = append(o.keys, key)
	o.values = append(o.values, value)
	return o
}

func (o *Object) Get(key string) (any, bool) {
	if i := o.find(key); i >= 0 {
		return o.values[i], true
	}
	return nil, false
}

func (o *Object) Keys() []string { return o.keys }

func (o *Object) MarshalJSON() ([]byte, error) { return o.appendJSON(make([]byte, 0, 256)) }

// marshal writes a value without escaping <, > and & (as serde_json does)
func marshal(v any) ([]byte, error) { return appendValue(make([]byte, 0, 1024), v) }

// marshalStd is marshal through encoding/json, for the types appendValue does not know
func marshalStd(v any) ([]byte, error) {
	var b bytes.Buffer
	enc := json.NewEncoder(&b)
	enc.SetEscapeHTML(false)
	if err := enc.Encode(v); err != nil {
		return nil, err
	}
	return bytes.TrimRight(b.Bytes(), "\n"), nil
}

// Marshal is json.Marshal without HTML escaping
func Marshal(v any) []byte {
	out, err := marshal(v)
	if err != nil {
		return []byte("null")
	}
	return out
}

// Instant is Java's Instant.toString: the fraction in groups of 3 digits, none when zero
func Instant(t time.Time) string {
	t = t.UTC()
	base := t.Format("2006-01-02T15:04:05")
	nanos := t.Nanosecond()
	if nanos == 0 {
		return base + "Z"
	}
	fraction := fmt.Sprintf("%09d", nanos)
	switch {
	case strings.HasSuffix(fraction, "000000"):
		fraction = fraction[:3]
	case strings.HasSuffix(fraction, "000"):
		fraction = fraction[:6]
	}
	return base + "." + fraction + "Z"
}

// InstantPtr is Instant, or nil
func InstantPtr(t *time.Time) any {
	if t == nil {
		return nil
	}
	return Instant(*t)
}

// ParseInstant takes an instant with an offset (2026-10-25T02:28:28Z, ...-03:00), or without
// one as UTC
func ParseInstant(text string) (time.Time, bool) {
	if t, err := time.Parse(time.RFC3339Nano, text); err == nil {
		return t.UTC(), true
	}
	if t, err := time.Parse("2006-01-02T15:04:05.999999999", text); err == nil {
		return t.UTC(), true
	}
	return time.Time{}, false
}

// ParseDate takes yyyy-MM-dd
func ParseDate(text string) (time.Time, bool) {
	if len(text) != 10 {
		return time.Time{}, false
	}
	t, err := time.Parse("2006-01-02", text)
	return t, err == nil
}

func FormatDate(t time.Time) string { return t.Format("2006-01-02") }

// Scaled is a decimal with the scale of its column ("12.50" for numeric(15,2)), rounded
// half to even
func Scaled(d decimal.Decimal, scale int32) string {
	return d.RoundBank(scale).StringFixed(scale)
}

// Plain is a decimal with the digits it has, trailing zeros included: "100", "33.3334",
// "90.0000"
func Plain(d decimal.Decimal) string {
	if d.Exponent() < 0 {
		return d.StringFixed(-d.Exponent())
	}
	return d.String()
}

// ParseDecimal takes a string or a number of the body, kept exactly
func ParseDecimal(v any) (decimal.Decimal, bool) {
	var text string
	switch t := v.(type) {
	case string:
		text = strings.TrimSpace(t)
	case json.Number:
		text = t.String()
	default:
		return decimal.Decimal{}, false
	}
	if text == "" {
		return decimal.Decimal{}, false
	}
	d, err := decimal.NewFromString(text)
	if err != nil {
		return decimal.Decimal{}, false
	}
	return d, true
}

// Decode reads JSON keeping numbers as json.Number
func Decode(data []byte) (any, error) {
	dec := json.NewDecoder(bytes.NewReader(data))
	dec.UseNumber()
	var v any
	if err := dec.Decode(&v); err != nil {
		return nil, err
	}
	if dec.More() {
		return nil, fmt.Errorf("trailing characters")
	}
	return v, nil
}

// Day is a yyyy-mm-dd of a request body (a calendar day, UTC midnight)
type Day struct{ time.Time }

func (d *Day) UnmarshalJSON(data []byte) error {
	if string(data) == "null" {
		return nil
	}
	var text string
	if err := json.Unmarshal(data, &text); err == nil {
		if t, ok := ParseDate(text); ok {
			d.Time = t
			return nil
		}
	}
	return &json.UnmarshalTypeError{Value: string(data), Type: reflect.TypeOf(Day{})}
}

func (d Day) MarshalJSON() ([]byte, error) { return json.Marshal(FormatDate(d.Time)) }
