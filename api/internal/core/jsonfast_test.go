package core

import (
	"encoding/json"
	"testing"
	"time"

	"github.com/google/uuid"
	"github.com/shopspring/decimal"
)

// The direct writer gives the bytes encoding/json gave (without HTML escaping)
func TestTheJSONIsTheOneOfEncodingJSON(t *testing.T) {
	values := []any{
		nil, "", "plain", `quote " back \ slash`, "a<b>&c", "tab\tnew\nline\rcr\bbs\fff\x01\x1f\x7f",
		"ação — ünïcode 😀", "line sep ", "bad \xff utf8", true, false, 0, -12, int64(1) << 60,
		int16(7), int32(-3), json.Number("12.50"), []any{}, []any{"a", 1, nil, []any{true}}, []string{"x", "y"},
		map[string]any{"b": 1, "a": "z"}, 1.5, decimal.RequireFromString("1.10"), uuid.Nil, time.Unix(0, 0).UTC(),
		struct {
			A string `json:"a"`
		}{"<x>"},
	}
	for _, v := range values {
		want, err := marshalStd(v)
		if err != nil {
			t.Fatal(err)
		}
		if got := Marshal(v); string(got) != string(want) {
			t.Errorf("%#v: %s, want %s", v, got, want)
		}
	}
	o := Obj("id", "1", "name", "Ação \"x\"", "items", []any{Obj("q", "2.000", "n", nil)}, "none", (*Object)(nil),
		"list", []*Object{Obj("a", true)})
	want := `{"id":"1","name":"Ação \"x\"","items":[{"q":"2.000","n":null}],"none":null,"list":[{"a":true}]}`
	if got := string(Marshal(o)); got != want {
		t.Fatal(got)
	}
	// Inside a value encoding/json writes, the objects keep their order
	if got := string(Marshal(map[string]any{"o": Obj("z", 1, "a", 2)})); got != `{"o":{"z":1,"a":2}}` {
		t.Fatal(got)
	}
}
