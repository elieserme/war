package tenancy_test

import (
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"regexp"
	"slices"
	"strings"
	"testing"

	"github.com/labstack/echo/v5"

	"decisao/internal/core"
	"decisao/internal/finance"
	"decisao/internal/purchases"
	"decisao/internal/registers"
	"decisao/internal/sales"
	"decisao/internal/serviceorders"
	"decisao/internal/stock"
	"decisao/internal/users"
)

// The OpenAPI document is the contract of this API: every route it describes is a route
// of this API and back, and the schema of each resource has the fields of its spec

type document struct {
	Paths      map[string]map[string]json.RawMessage `json:"paths"`
	Components struct {
		Schemas map[string]struct {
			Properties map[string]json.RawMessage `json:"properties"`
		} `json:"schemas"`
	} `json:"components"`
}

// contract is the document the API serves: huma's, completed by docs/legacy.json for the
// routes still on echo
func contract(t *testing.T) document {
	request := httptest.NewRequest(http.MethodGet, "/openapi/v1.json", nil)
	recorder := httptest.NewRecorder()
	api.ServeHTTP(recorder, request)
	var doc document
	if err := json.Unmarshal(recorder.Body.Bytes(), &doc); err != nil {
		t.Fatal(recorder.Code, err)
	}
	return doc
}

var param = regexp.MustCompile(`:(\w+)`)

func TestEveryDocumentedRouteIsServedAndBack(t *testing.T) {
	doc := contract(t)
	served := map[string]bool{}
	for _, r := range api.(*echo.Echo).Router().Routes() {
		if r.Method == "echo_route_not_found" {
			continue
		}
		served[strings.ToLower(r.Method)+" "+param.ReplaceAllString(r.Path, "{$1}")] = true
	}
	documented := map[string]bool{}
	for path, methods := range doc.Paths {
		for method := range methods {
			if method == "parameters" {
				continue
			}
			key := method + " " + path
			documented[key] = true
			if !served[key] {
				t.Errorf("documented, not served: %s", key)
			}
		}
	}
	// Besides the document: the health checks, the document and its page
	for key := range served {
		if !documented[key] && !strings.Contains(key, " /q/") && !strings.Contains(key, "/docs") &&
			!strings.Contains(key, "/openapi/") && key != "head /" && !strings.HasPrefix(key, "options ") {
			t.Errorf("served, not documented: %s", key)
		}
	}
}

func TestEachResourceHasTheFieldsOfItsSpec(t *testing.T) {
	doc := contract(t)
	specs := []*core.Spec{&users.RoleSpec, &stock.Transfer, &stock.Inventory, &registers.Store, &registers.Unit,
		&registers.Brand, &registers.Color, &registers.Warehouse, &registers.Category, &registers.PaymentMethod,
		&registers.PaymentTerm, &registers.Partner, &registers.Product, &finance.CostCenter, &finance.Account,
		&finance.Category, &finance.Title, &finance.Transfer, &purchases.Order, &purchases.Receipt, &sales.Order,
		&serviceorders.Order}
	check := func(name string, fields []core.Field, children []string) {
		schema, ok := doc.Components.Schemas[name]
		if !ok {
			t.Errorf("no schema %s", name)
			return
		}
		var mine []string
		for _, f := range fields {
			if f.Answered() {
				mine = append(mine, f.Name)
				if _, ok := schema.Properties[f.Name]; !ok {
					t.Errorf("%s.%s is not in the contract", name, f.Name)
				}
			}
		}
		// Besides the fields: write-only ones of the body and what the answer adds
		extra := []string{"paymentTermId", "firstDueDate", "complete", "customerSignatureUrl", "technicianSignatureUrl",
			"overdue", "history"}
		for property := range schema.Properties {
			if property != "id" && !slices.Contains(extra, property) && !slices.Contains(mine, property) && !slices.Contains(children, property) {
				t.Errorf("%s.%s of the contract is not in the spec", name, property)
			}
		}
	}
	for _, spec := range specs {
		var children []string
		for _, child := range spec.Children {
			children = append(children, child.Name)
			singular := strings.TrimSuffix(child.Name, "s")
			check(spec.Entity+strings.ToUpper(singular[:1])+singular[1:], child.Fields, nil)
		}
		check(spec.Entity, spec.Fields, children)
	}
}

func TestTheDocumentAndItsPageAreServed(t *testing.T) {
	status, body := call(t, http.MethodGet, "/openapi/v1.json", nil, "")
	if status != 200 || body["openapi"] != "3.1.0" {
		t.Fatalf("%d %v", status, body["openapi"])
	}
}

// Every reference of the document is to a schema it has, and every type is a JSON type
func TestTheDocumentIsWhole(t *testing.T) {
	request := httptest.NewRequest(http.MethodGet, "/openapi/v1.json", nil)
	recorder := httptest.NewRecorder()
	api.ServeHTTP(recorder, request)
	var doc map[string]any
	if err := json.Unmarshal(recorder.Body.Bytes(), &doc); err != nil {
		t.Fatal(err)
	}
	schemas := doc["components"].(map[string]any)["schemas"].(map[string]any)
	types := []string{"string", "number", "integer", "boolean", "array", "object", "null"}
	var walk func(at string, v any)
	walk = func(at string, v any) {
		switch v := v.(type) {
		case map[string]any:
			if ref, ok := v["$ref"].(string); ok {
				if _, found := schemas[strings.TrimPrefix(ref, "#/components/schemas/")]; !found {
					t.Errorf("%s: %s is not in the document", at, ref)
				}
			}
			// A property named type is a schema, and a security scheme has a type of its own
			if kind, ok := v["type"]; ok && !strings.HasPrefix(at, "/components/securitySchemes") {
				if _, isSchema := kind.(map[string]any); isSchema {
					kind = "object"
				}
				list, isList := kind.([]any)
				if !isList {
					list = []any{kind}
				}
				for _, k := range list {
					if name, _ := k.(string); !slices.Contains(types, name) {
						t.Errorf("%s: type %v", at, kind)
					}
				}
			}
			for key, item := range v {
				if key != "examples" && key != "example" && key != "default" {
					walk(at+"/"+key, item)
				}
			}
		case []any:
			for _, item := range v {
				walk(at, item)
			}
		}
	}
	walk("", doc)
}
