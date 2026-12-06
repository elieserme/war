package tenancy_test

import (
	"bytes"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"regexp"
	"strings"
	"testing"

	"decisao/internal/core"
	"decisao/internal/docs"
)

// The OpenAPI document is the contract of this API: every route it describes is a route
// of this API and back. The CRUD of each Spec writes its own part of the document
// (core/openapi.go); the rest is internal/docs/custom.json, which this test keeps honest.

type document struct {
	Paths      map[string]map[string]json.RawMessage `json:"paths"`
	Components struct {
		Schemas map[string]struct {
			Properties map[string]json.RawMessage `json:"properties"`
		} `json:"schemas"`
	} `json:"components"`
}

func contract(t *testing.T) document {
	var doc document
	if err := json.Unmarshal(docs.Document, &doc); err != nil {
		t.Fatal(err)
	}
	return doc
}

var param = regexp.MustCompile(`:(\w+)`)

func TestEveryDocumentedRouteIsServedAndBack(t *testing.T) {
	doc := contract(t)
	served := map[string]bool{}
	for _, r := range fiberApp.GetRoutes(true) {
		// fiber answers HEAD on every GET by itself
		if r.Method == http.MethodHead {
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
	// Besides the document: the health checks, the document and its page, the favicon
	for key := range served {
		if !documented[key] && !strings.Contains(key, " /q/") && !strings.Contains(key, "/docs") &&
			!strings.Contains(key, "/openapi/") && key != "head /" && !strings.HasSuffix(key, " /favicon.ico") && !strings.HasPrefix(key, "options ") {
			t.Errorf("served, not documented: %s", key)
		}
	}
}

func TestTheDocumentAndItsPageAreServed(t *testing.T) {
	status, body := call(t, http.MethodGet, "/openapi/v1.json", nil, "")
	if status != 200 || body["openapi"] != "3.1.1" {
		t.Fatalf("%d %v", status, body["openapi"])
	}
	// The favicon of the website, which a browser asks for by itself
	recorder := httptest.NewRecorder()
	api.ServeHTTP(recorder, httptest.NewRequest(http.MethodGet, "/favicon.ico", nil))
	if recorder.Code != 200 || recorder.Header().Get("Content-Type") != "image/x-icon" || !bytes.Equal(recorder.Body.Bytes(), core.BrandFaviconICO) {
		t.Fatalf("/favicon.ico: %d %s", recorder.Code, recorder.Header().Get("Content-Type"))
	}
}
