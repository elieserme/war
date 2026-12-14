package core

import (
	"fmt"
	"slices"
	"strconv"
	"strings"

	"github.com/google/uuid"
	"github.com/shopspring/decimal"
)

// The generic filters of the lists:
//   - ?name=RED (equals) or ?name:op=value, op one of eq, ne, contains, ncontains, startswith,
//     endswith, in (repeat the parameter per value), null and nnull (both ignore the value and
//     treat "" as null). Text comparisons ignore case.
//   - Boolean, UUID, number and date fields take eq, ne, in, null and nnull, and numbers and
//     dates also gt, gte, lt and lte (?salePrice:gte=10).
//   - ?q=text searches the given fields, ignoring case; ?sort=name,-rgb orders, then by id.

var reserved = []string{"page", "size", "sort", "q", "format"}

// Column is what a filter or sort may name, by its JSON name
type Column struct {
	Name, SQL string
	Kind      Kind
	Nullable  bool
	// A text column of fixed lowercase values (a status, a kind): compared as it is, without
	// lower(), so that its indexes serve the filter
	Exact bool
}

// EscapeLike escapes with '!' (not '\\': some databases read a backslash in a literal)
func EscapeLike(v string) string {
	return strings.NewReplacer("!", "!!", "%", "!%", "_", "!_").Replace(v)
}

// SearchPattern is the LIKE pattern of a text search (?q=): contains the text, its wildcards
// escaped with '!'; PushSearch compares it without case and accents
func SearchPattern(text string) string { return "%" + EscapeLike(strings.TrimSpace(text)) + "%" }

// PushSearch pushes "(search_text(c1) like search_text(pattern) escape '!' or ...)": the
// columns that contain the pattern, without case and accents ("joao" finds "João"), on the
// trigram indexes of public.search_text (db/schema.sql)
func PushSearch(q *Query, pattern string, columns ...string) *Query {
	q.Push("(")
	for i, column := range columns {
		if i > 0 {
			q.Push(" or ")
		}
		q.Push("public.search_text(" + column + ") like public.search_text(").Bind(pattern).Push(") escape '!'")
	}
	return q.Push(")")
}

func invalidFilter(key string) error { return BadRequest(fmt.Sprintf("Filtro inválido: '%s'.", key)) }

func badFilterValue(key, value string) error {
	return BadRequest(fmt.Sprintf("Valor inválido no filtro '%s': '%s'.", key, value))
}

type group struct {
	key    string
	values []string
}

func grouped(params [][2]string) []group {
	var groups []group
	for _, p := range params {
		i := slices.IndexFunc(groups, func(g group) bool { return g.key == p[0] })
		if i < 0 {
			groups = append(groups, group{key: p[0]})
			i = len(groups) - 1
		}
		groups[i].values = append(groups[i].values, p[1])
	}
	return groups
}

func findColumn(columns []Column, name string) *Column {
	for i := range columns {
		if columns[i].Name == name && !columns[i].Kind.IsList() {
			return &columns[i]
		}
	}
	return nil
}

// ApplyFilters adds " and ..." conditions of the filters of params to a query whose where
// clause is open
func ApplyFilters(q *Query, columns []Column, params [][2]string, extra, search []string) error {
	for _, g := range grouped(params) {
		if slices.Contains(reserved, g.key) || slices.Contains(extra, g.key) {
			continue
		}
		name, op, found := strings.Cut(g.key, ":")
		if !found {
			op = "eq"
		}
		column := findColumn(columns, name)
		if column == nil {
			return invalidFilter(g.key)
		}
		var err error
		if column.Kind == Text {
			err = textFilter(q, column, op, g.values, g.key)
		} else {
			err = valueFilter(q, column, op, g.values, g.key)
		}
		if err != nil {
			return err
		}
	}
	for _, p := range params {
		if p[0] != "q" {
			continue
		}
		text := strings.TrimSpace(p[1])
		if text == "" || len(search) == 0 {
			break
		}
		q.Push(" and ")
		PushSearch(q, SearchPattern(text), search...)
		break
	}
	return nil
}

func textFilter(q *Query, c *Column, op string, values []string, key string) error {
	sql := c.SQL
	// The column in lowercase, for the comparisons with a whole value (eq, ne, in)
	lowered := "lower(" + sql + ")"
	if c.Exact {
		lowered = sql
	}
	switch op {
	case "null":
		q.Push(fmt.Sprintf(" and (%s is null or %s = '')", sql, sql))
		return nil
	case "nnull":
		q.Push(fmt.Sprintf(" and (%s is not null and %s <> '')", sql, sql))
		return nil
	case "in":
		list := make([]string, len(values))
		for i, v := range values {
			list[i] = strings.ToLower(v)
		}
		q.Push(" and " + lowered + " = any(").Bind(list).Push(")")
		return nil
	case "eq", "ne", "contains", "ncontains", "startswith", "endswith":
	default:
		return invalidFilter(key)
	}
	for _, value := range values {
		lower := strings.ToLower(value)
		escaped := EscapeLike(lower)
		switch op {
		case "eq":
			q.Push(" and " + lowered + " = ").Bind(lower)
		case "ne":
			q.Push(fmt.Sprintf(" and (%s is null or %s <> ", sql, lowered)).Bind(lower).Push(")")
		case "contains":
			q.Push(" and lower(" + sql + ") like ").Bind("%" + escaped + "%").Push(" escape '!'")
		case "ncontains":
			q.Push(fmt.Sprintf(" and (%s is null or lower(%s) not like ", sql, sql)).Bind("%" + escaped + "%").Push(" escape '!')")
		case "startswith":
			q.Push(" and lower(" + sql + ") like ").Bind(escaped + "%").Push(" escape '!'")
		default:
			q.Push(" and lower(" + sql + ") like ").Bind("%" + escaped).Push(" escape '!'")
		}
	}
	return nil
}

func parseFilter(kind Kind, value, key string) (any, error) {
	var parsed any
	ok := false
	switch kind {
	case Bool:
		switch strings.ToLower(value) {
		case "true":
			parsed, ok = true, true
		case "false":
			parsed, ok = false, true
		}
	case UUID:
		var id uuid.UUID
		if id, ok = ParseUUID(value); !ok {
			var err error
			id, err = uuid.Parse(value)
			ok = err == nil
		}
		parsed = id
	case SmallInt, Int, BigInt:
		n, err := strconv.ParseInt(value, 10, 64)
		parsed, ok = n, err == nil
	case Decimal:
		d, err := decimal.NewFromString(value)
		parsed, ok = d, err == nil
	case DateKind:
		t, valid := ParseDate(value)
		parsed, ok = t, valid
	case InstantKind:
		if strings.HasSuffix(value, "Z") {
			t, valid := ParseInstant(value)
			parsed, ok = t, valid
		}
	default:
		return nil, invalidFilter(key)
	}
	if !ok {
		return nil, badFilterValue(key, value)
	}
	return parsed, nil
}

// Booleans, UUIDs, numbers and dates: compared by value
func valueFilter(q *Query, c *Column, op string, values []string, key string) error {
	sql := c.SQL
	ordered := c.Kind != Bool && c.Kind != UUID
	switch op {
	case "null":
		if c.Nullable {
			q.Push(" and " + sql + " is null")
		} else {
			q.Push(" and false")
		}
		return nil
	case "nnull":
		if c.Nullable {
			q.Push(" and " + sql + " is not null")
		} else {
			q.Push(" and true")
		}
		return nil
	case "in":
		var parsed []any
		for _, v := range values {
			p, err := parseFilter(c.Kind, v, key)
			if err != nil {
				return err
			}
			parsed = append(parsed, p)
		}
		q.Push(" and " + sql + " in (")
		for i, p := range parsed {
			if i > 0 {
				q.Push(", ")
			}
			q.Bind(p)
		}
		q.Push(")")
		return nil
	case "eq", "ne":
	case "gt", "gte", "lt", "lte":
		if !ordered {
			return invalidFilter(key)
		}
	default:
		return invalidFilter(key)
	}
	operators := map[string]string{"eq": "=", "ne": "<>", "gt": ">", "gte": ">=", "lt": "<", "lte": "<="}
	for _, text := range values {
		value, err := parseFilter(c.Kind, text, key)
		if err != nil {
			return err
		}
		if op == "ne" && c.Nullable {
			q.Push(fmt.Sprintf(" and (%s is null or %s <> ", sql, sql)).Bind(value).Push(")")
		} else {
			q.Push(fmt.Sprintf(" and %s %s ", sql, operators[op])).Bind(value)
		}
	}
	return nil
}

// OrderBy is the order by of ?sort=name,-rgb (or repeated), then the id so pages never
// repeat a row
func OrderBy(columns []Column, params [][2]string, id string) (string, error) {
	var parts []string
	for _, p := range params {
		if p[0] != "sort" {
			continue
		}
		for _, part := range strings.Split(p[1], ",") {
			name := strings.TrimSpace(part)
			if name == "" {
				continue
			}
			descending := strings.HasPrefix(name, "-")
			name = strings.TrimPrefix(name, "-")
			column := findColumn(columns, name)
			if column == nil {
				return "", BadRequest(fmt.Sprintf("Ordenação inválida: '%s'.", p[1]))
			}
			if descending {
				parts = append(parts, column.SQL+" desc")
			} else {
				parts = append(parts, column.SQL)
			}
		}
	}
	parts = append(parts, id)
	return " order by " + strings.Join(parts, ", "), nil
}
