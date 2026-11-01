package core

import (
	"errors"
	"fmt"
	"reflect"
	"regexp"
	"strconv"
	"strings"
	"sync"
	"time"
	"unicode/utf16"

	"github.com/go-playground/validator/v10"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"
)

// Bean Validation of the request bodies, with its messages in pt-BR, on go-playground/
// validator: a failure answers 422 validation_error with the path of the field (user.email,
// items[0].quantity). Handwritten bodies are structs with validate tags; the fields of the
// generic records carry the same tags as Rules.
//
// Tags: notnull, notblank, notempty, size=MIN_MAX, minimum=N, maximum=N, decmin=L_INCLUSIVE,
// decmax=L_INCLUSIVE, digits=INT_FRACTION, emailx, past, istrue. Patterns and the rules of
// the texts of a list are not tags (a regex has the separators of the tags).

// Rule is a validator tag, or a pattern, or the rules of the texts of a list
type Rule struct {
	Tag string
	// The regex the whole text must match, and a message replacing the default
	Pattern string
	Message string
	// List<@NotBlank @Size(max = N) String>
	Elements        bool
	ElementNotBlank bool
	ElementMax      int
}

var (
	NotNull    = Rule{Tag: "notnull"}
	NotBlank   = Rule{Tag: "notblank"}
	NotEmpty   = Rule{Tag: "notempty"}
	Email      = Rule{Tag: "emailx"}
	Past       = Rule{Tag: "past"}
	AssertTrue = Rule{Tag: "istrue"}
)

func Max(n int) Rule              { return Rule{Tag: fmt.Sprintf("size=0_%d", n)} }
func Size(min, max int) Rule      { return Rule{Tag: fmt.Sprintf("size=%d_%d", min, max)} }
func Min(n int64) Rule            { return Rule{Tag: fmt.Sprintf("minimum=%d", n)} }
func MaxValue(n int64) Rule       { return Rule{Tag: fmt.Sprintf("maximum=%d", n)} }
func DigitsRule(i, f int) Rule    { return Rule{Tag: fmt.Sprintf("digits=%d_%d", i, f)} }
func Pattern(p string) Rule       { return Rule{Pattern: p} }
func PatternMsg(p, m string) Rule { return Rule{Pattern: p, Message: m} }
func Elements(notBlank bool, max int) Rule {
	return Rule{Elements: true, ElementNotBlank: notBlank, ElementMax: max}
}
func DecimalMin(limit string, inclusive bool) Rule {
	return Rule{Tag: fmt.Sprintf("decmin=%s_%t", limit, inclusive)}
}
func DecimalMax(limit string, inclusive bool) Rule {
	return Rule{Tag: fmt.Sprintf("decmax=%s_%t", limit, inclusive)}
}

// decimalText is how a decimal reaches the validators (it is a struct, which validator
// would not look into)
type decimalText string

// Validate is the validator of the API
var Validate = newValidator()

func newValidator() *validator.Validate {
	v := validator.New()
	v.RegisterTagNameFunc(func(field reflect.StructField) string {
		name, _, _ := strings.Cut(field.Tag.Get("json"), ",")
		if name == "-" {
			return ""
		}
		return name
	})
	v.RegisterCustomTypeFunc(func(field reflect.Value) any {
		if d, ok := field.Interface().(decimal.Decimal); ok {
			return decimalText(d.String())
		}
		return nil
	}, decimal.Decimal{})
	v.RegisterCustomTypeFunc(func(field reflect.Value) any {
		if j, ok := field.Interface().(JSON); ok {
			return j.V
		}
		return nil
	}, JSON{})
	for tag, fn := range map[string]func(any, string) bool{
		"notnull": func(v any, _ string) bool { return v != nil },
		"notblank": func(v any, _ string) bool {
			s, ok := v.(string)
			return v != nil && (!ok || strings.TrimSpace(s) != "")
		},
		"notempty": checkNotEmpty,
		"size":     checkSize,
		"minimum":  func(v any, p string) bool { return compareLimit(v, p, true, true) },
		"maximum":  func(v any, p string) bool { return compareLimit(v, p, false, true) },
		"decmin": func(v any, p string) bool {
			l, inc, _ := strings.Cut(p, "_")
			return compareLimit(v, l, true, inc == "true")
		},
		"decmax": func(v any, p string) bool {
			l, inc, _ := strings.Cut(p, "_")
			return compareLimit(v, l, false, inc == "true")
		},
		"digits": checkDigits,
		"emailx": func(v any, _ string) bool { s, ok := v.(string); return !ok || s == "" || IsEmail(s) },
		"past":   checkPast,
		"istrue": func(v any, _ string) bool { b, ok := v.(bool); return !ok || b },
	} {
		check := fn
		if err := v.RegisterValidation(tag, func(fl validator.FieldLevel) bool {
			return check(plain(fl.Field()), fl.Param())
		}, true); err != nil {
			panic(err)
		}
	}
	return v
}

// The value of a field: nil for a nil pointer, the pointed value otherwise
func plain(field reflect.Value) any {
	for field.Kind() == reflect.Pointer || field.Kind() == reflect.Interface {
		if field.IsNil() {
			return nil
		}
		field = field.Elem()
	}
	if !field.IsValid() {
		return nil
	}
	return field.Interface()
}

func message(tag, param string) string {
	switch tag {
	case "notnull", "required":
		return "não deve ser nulo"
	case "notblank":
		return "não deve estar em branco"
	case "notempty":
		return "não deve estar vazio"
	case "size":
		min, max, _ := strings.Cut(param, "_")
		return fmt.Sprintf("tamanho deve ser entre %s e %s", min, max)
	case "minimum":
		return "deve ser maior que ou igual à " + param
	case "maximum":
		return "deve ser menor que ou igual à " + param
	case "decmin":
		limit, inclusive, _ := strings.Cut(param, "_")
		if inclusive == "true" {
			return "deve ser maior que ou igual à " + limit
		}
		return "deve ser maior que " + limit
	case "decmax":
		limit, inclusive, _ := strings.Cut(param, "_")
		if inclusive == "true" {
			return "deve ser menor que ou igual à " + limit
		}
		return "deve ser menor que " + limit
	case "digits":
		i, f, _ := strings.Cut(param, "_")
		return fmt.Sprintf("valor numérico fora do limite (<%s dígitos>.<%s dígitos> esperados)", i, f)
	case "emailx":
		return "deve ser um endereço de e-mail bem formado"
	case "past":
		return "deve ser uma data passada"
	case "istrue":
		return "deve ser verdadeiro"
	}
	return "inválido"
}

// Length as Java counts it: UTF-16 code units
func Length(text string) int { return len(utf16.Encode([]rune(text))) }

func checkNotEmpty(v any, _ string) bool {
	switch t := v.(type) {
	case nil:
		return false
	case string:
		return t != ""
	case []string:
		return len(t) > 0
	case []uuid.UUID:
		return len(t) > 0
	case []any:
		return len(t) > 0
	}
	return true
}

func checkSize(v any, param string) bool {
	minText, maxText, _ := strings.Cut(param, "_")
	min, _ := strconv.Atoi(minText)
	max, _ := strconv.Atoi(maxText)
	var n int
	switch t := v.(type) {
	case string:
		n = Length(t)
	case []string:
		n = len(t)
	case []uuid.UUID:
		n = len(t)
	case []any:
		n = len(t)
	default:
		return true
	}
	return n >= min && n <= max
}

func number(v any) (decimal.Decimal, bool) {
	switch t := v.(type) {
	case int64:
		return decimal.NewFromInt(t), true
	case int:
		return decimal.NewFromInt(int64(t)), true
	case int32:
		return decimal.NewFromInt(int64(t)), true
	case int16:
		return decimal.NewFromInt(int64(t)), true
	case decimalText:
		d, err := decimal.NewFromString(string(t))
		return d, err == nil
	case decimal.Decimal:
		return t, true
	}
	return decimal.Decimal{}, false
}

// Whether the number is above (min) or below (max) the limit
func compareLimit(v any, limit string, min, inclusive bool) bool {
	n, ok := number(v)
	if !ok {
		return true
	}
	bound, err := decimal.NewFromString(limit)
	if err != nil {
		return true
	}
	c := n.Cmp(bound)
	if !min {
		c = -c
	}
	if inclusive {
		return c >= 0
	}
	return c > 0
}

func checkDigits(v any, param string) bool {
	text, ok := v.(decimalText)
	if !ok {
		return true
	}
	d, err := decimal.NewFromString(string(text))
	if err != nil {
		return true
	}
	intText, fracText, _ := strings.Cut(param, "_")
	maxInt, _ := strconv.Atoi(intText)
	maxFrac, _ := strconv.Atoi(fracText)
	s := d.Abs().String()
	whole, fraction, _ := strings.Cut(s, ".")
	return len(strings.TrimLeft(whole, "0")) <= maxInt && len(strings.TrimRight(fraction, "0")) <= maxFrac
}

func checkPast(v any, _ string) bool {
	switch t := v.(type) {
	case dateText:
		return string(t) < FormatDate(Today())
	case Date:
		return t.Time.Before(Today())
	case time.Time:
		return t.Before(time.Now())
	}
	return true
}

var (
	emailLocal  = regexp.MustCompile("^[a-zA-Z0-9!#$%&'*+/=?^_`{|}~-]+(\\.[a-zA-Z0-9!#$%&'*+/=?^_`{|}~-]+)*$")
	emailDomain = regexp.MustCompile(`^([a-zA-Z0-9]([a-zA-Z0-9-]*[a-zA-Z0-9])?)(\.[a-zA-Z0-9]([a-zA-Z0-9-]*[a-zA-Z0-9])?)*$`)
)

func IsEmail(text string) bool {
	at := strings.LastIndex(text, "@")
	if at <= 0 || at >= len(text)-1 {
		return false
	}
	return emailLocal.MatchString(text[:at]) && emailDomain.MatchString(text[at+1:])
}

var (
	patterns   = map[string]*regexp.Regexp{}
	patternsMu sync.Mutex
)

// Matches tells whether the whole text matches the regex (compiled once per pattern)
func Matches(pattern, text string) bool {
	patternsMu.Lock()
	re, ok := patterns[pattern]
	if !ok {
		re = regexp.MustCompile("^(?:" + pattern + ")$")
		patterns[pattern] = re
	}
	patternsMu.Unlock()
	return re.MatchString(text)
}

// Var is how a value of a record reaches the validators: a typed nil, so they run on null
func asVar(value any) any {
	switch t := value.(type) {
	case nil:
		return (*string)(nil)
	case Date:
		// validator skips the custom tags of a struct value: a date reaches them as its text
		return dateText(FormatDate(t.Time))
	}
	return value
}

// dateText is a date as yyyy-mm-dd, for the validators
type dateText string

// Check runs the rules of one value into errors, under its path
func Check(errs *Errors, path string, value any, rules []Rule) {
	for _, rule := range rules {
		switch {
		case rule.Elements:
			texts, _ := value.([]string)
			for i, text := range texts {
				at := fmt.Sprintf("%s[%d].<list element>", path, i)
				if rule.ElementNotBlank && strings.TrimSpace(text) == "" {
					errs.Add(at, "não deve estar em branco")
				}
				if Length(text) > rule.ElementMax {
					errs.Add(at, fmt.Sprintf("tamanho deve ser entre 0 e %d", rule.ElementMax))
				}
			}
		case rule.Pattern != "":
			if text, ok := value.(string); ok && !Matches(rule.Pattern, text) {
				if rule.Message != "" {
					errs.Add(path, rule.Message)
				} else {
					errs.Add(path, fmt.Sprintf("deve corresponder a \"%s\"", rule.Pattern))
				}
			}
		default:
			if err := Validate.Var(asVar(value), rule.Tag); err != nil {
				tag, param, _ := strings.Cut(rule.Tag, "=")
				errs.Add(path, message(tag, param))
			}
		}
	}
}

// Struct checks a body with validate tags: nil, or 422 with the messages by path
func Struct(body any) error {
	var errs Errors
	StructInto(&errs, body)
	return errs.Check()
}

// StructInto adds the failures of the tags of a body to errs
func StructInto(errs *Errors, body any) {
	err := Validate.Struct(body)
	var failures validator.ValidationErrors
	if !errors.As(err, &failures) {
		return
	}
	for _, f := range failures {
		path := f.Namespace()
		if _, rest, ok := strings.Cut(path, "."); ok {
			path = rest
		}
		errs.Add(path, message(f.Tag(), f.Param()))
	}
}
