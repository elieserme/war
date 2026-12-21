package core

import (
	"strings"
	"testing"
)

func TestAFieldOfFixedValuesIsFilteredWithoutLower(t *testing.T) {
	fixed := map[string]Field{
		"status":  F("status", "status", Text).With(Pattern("draft|confirmed|cancelled")),
		"kind":    F("kind", "kind", Text).OneOf("in", "out"),
		"zip":     F("zip", "zip", Text).With(Pattern("[0-9]{8}")),
		"state":   F("state", "state", Text).With(Pattern("[A-Z]{2}")),
		"name":    F("name", "name", Text),
		"one":     F("one", "one", Text).With(Pattern("draft")),
		"open":    F("open", "open", Text).With(Pattern("draft|")),
		"version": F("version", "version", Int).OneOf("1"),
	}
	for name, want := range map[string]bool{"status": true, "kind": true, "one": true,
		"zip": false, "state": false, "name": false, "open": false, "version": false} {
		if got := fixed[name].fixedValues(); got != want {
			t.Errorf("%s: fixedValues %v, want %v", name, got, want)
		}
	}

	columns := []Column{{Name: "status", SQL: "status", Kind: Text, Exact: true}, {Name: "name", SQL: "name", Kind: Text}}
	for params, want := range map[string]string{
		"status=Draft":       " and status = $1",
		"status:in=draft":    " and status = any($1)",
		"status:ne=draft":    " and (status is null or status <> $1)",
		"status:contains=dr": " and lower(status) like $1 escape '!'",
		"name=Ana":           " and lower(name) = $1",
	} {
		q := NewQuery("")
		key, value, _ := strings.Cut(params, "=")
		if err := ApplyFilters(q, columns, [][2]string{{key, value}}, nil, nil); err != nil {
			t.Fatalf("%s: %v", params, err)
		}
		if q.SQL() != want {
			t.Errorf("%s: %q, want %q", params, q.SQL(), want)
		}
		if first, _ := q.Args[0].(string); strings.HasPrefix(params, "status=") && first != "draft" {
			t.Errorf("%s: the value goes in lowercase, got %v", params, q.Args[0])
		}
	}
}
