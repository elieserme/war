// Package testcontract checks the answers of the API against its OpenAPI document, in the
// tests: every JSON answer has each property its schema requires (null only where the schema
// allows it), no property the schema does not declare, and the declared types and enums. The
// e2e tests call every route, so a document that drifts from the code fails them, and the
// clients can trust the types they generate from it.
package testcontract

import (
	"encoding/json"
	"fmt"
	"net/url"
	"sort"
	"strings"
	"sync"
)

// Contract is the document of one run and what its answers broke
type Contract struct {
	paths   []template
	schemas map[string]map[string]any
	mu      sync.Mutex
	issues  map[string]string // a broken rule → the first answer that broke it
}

type template struct {
	segments []string
	ops      map[string]any
}

// New reads the document (/openapi/v1.json)
func New(document []byte) (*Contract, error) {
	var doc struct {
		Paths      map[string]map[string]any `json:"paths"`
		Components struct {
			Schemas map[string]map[string]any `json:"schemas"`
		} `json:"components"`
	}
	if err := json.Unmarshal(document, &doc); err != nil {
		return nil, err
	}
	c := &Contract{schemas: doc.Components.Schemas, issues: map[string]string{}}
	for path, ops := range doc.Paths {
		c.paths = append(c.paths, template{strings.Split(strings.Trim(path, "/"), "/"), ops})
	}
	// The static segments first, as the router matches them (/v1/products/lookup before /{id})
	sort.Slice(c.paths, func(i, j int) bool { return less(c.paths[i].segments, c.paths[j].segments) })
	return c, nil
}

func less(a, b []string) bool {
	for i := 0; i < len(a) && i < len(b); i++ {
		pa, pb := strings.HasPrefix(a[i], "{"), strings.HasPrefix(b[i], "{")
		if pa != pb {
			return !pa
		}
	}
	return len(a) < len(b)
}

// Check records what the answer to method path breaks. Answers that are not JSON (files,
// CSV, PDF, HTML) and those of routes outside the document are not checked.
func (c *Contract) Check(method, path string, status int, contentType string, body []byte) {
	if c == nil || len(body) == 0 || !strings.Contains(contentType, "json") {
		return
	}
	if u, err := url.Parse(path); err == nil {
		path = u.Path
	}
	op := c.operation(strings.ToLower(method), path)
	if op == nil {
		return
	}
	where := fmt.Sprintf("%s %s → %d", method, path, status)
	responses, _ := op["responses"].(map[string]any)
	response, ok := responses[fmt.Sprint(status)].(map[string]any)
	if !ok {
		response, ok = responses["default"].(map[string]any)
	}
	if !ok {
		c.issue(fmt.Sprintf("%s %s: answers %d, not in the document", method, c.templateOf(path), status), where)
		return
	}
	content, _ := response["content"].(map[string]any)
	media, _ := content[strings.TrimSpace(strings.Split(contentType, ";")[0])].(map[string]any)
	schema, _ := media["schema"].(map[string]any)
	if schema == nil {
		return
	}
	var value any
	if err := json.Unmarshal(body, &value); err != nil {
		c.issue(fmt.Sprintf("%s %s %d: not JSON", method, c.templateOf(path), status), where)
		return
	}
	c.check(value, schema, fmt.Sprintf("%s %s %d", method, c.templateOf(path), status), where)
}

func (c *Contract) operation(method, path string) map[string]any {
	if t := c.match(path); t != nil {
		op, _ := t.ops[method].(map[string]any)
		return op
	}
	return nil
}

func (c *Contract) match(path string) *template {
	segments := strings.Split(strings.Trim(path, "/"), "/")
	for i := range c.paths {
		t := &c.paths[i]
		if len(t.segments) != len(segments) {
			continue
		}
		ok := true
		for j, s := range t.segments {
			if !strings.HasPrefix(s, "{") && s != segments[j] {
				ok = false
				break
			}
		}
		if ok {
			return t
		}
	}
	return nil
}

func (c *Contract) templateOf(path string) string {
	if t := c.match(path); t != nil {
		return "/" + strings.Join(t.segments, "/")
	}
	return path
}

func (c *Contract) issue(rule, where string) {
	c.mu.Lock()
	defer c.mu.Unlock()
	if _, ok := c.issues[rule]; !ok {
		c.issues[rule] = where
	}
}

// check walks value against schema; at names the place in the document (a schema and its
// property, or the operation for an inline schema)
func (c *Contract) check(value any, schema map[string]any, at, where string) {
	if ref, ok := schema["$ref"].(string); ok {
		name := strings.TrimPrefix(ref, "#/components/schemas/")
		target := c.schemas[name]
		if target == nil {
			c.issue(at+": $ref "+ref+" not found", where)
			return
		}
		c.check(value, target, name, where)
		return
	}
	types := typesOf(schema)
	if value == nil {
		if !types["null"] && len(types) > 0 {
			c.issue(at+": null, not declared nullable", where)
		}
		return
	}
	if enum, ok := schema["enum"].([]any); ok {
		found := false
		for _, e := range enum {
			found = found || fmt.Sprint(e) == fmt.Sprint(value)
		}
		if !found {
			c.issue(fmt.Sprintf("%s: %v not in the enum", at, value), where)
		}
	}
	switch v := value.(type) {
	case map[string]any:
		if len(types) > 0 && !types["object"] {
			c.issue(at+": an object, declared "+typeNames(types), where)
			return
		}
		properties, _ := schema["properties"].(map[string]any)
		extra, _ := schema["additionalProperties"].(map[string]any)
		required, _ := schema["required"].([]any)
		for _, name := range required {
			if _, ok := v[fmt.Sprint(name)]; !ok {
				c.issue(fmt.Sprintf("%s.%v: required, absent from the answer", at, name), where)
			}
		}
		for name, item := range v {
			if p, ok := properties[name].(map[string]any); ok {
				c.check(item, p, at+"."+name, where)
			} else if extra != nil {
				c.check(item, extra, at+"[*]", where)
			} else if properties != nil && schema["additionalProperties"] != true {
				c.issue(at+"."+name+": answered, not in the schema", where)
			}
		}
	case []any:
		if len(types) > 0 && !types["array"] {
			c.issue(at+": an array, declared "+typeNames(types), where)
			return
		}
		if items, ok := schema["items"].(map[string]any); ok {
			for _, item := range v {
				c.check(item, items, at+"[]", where)
			}
		}
	case string:
		if len(types) > 0 && !types["string"] {
			c.issue(at+": a string, declared "+typeNames(types), where)
		}
	case float64:
		if len(types) > 0 && !types["number"] && !types["integer"] {
			c.issue(at+": a number, declared "+typeNames(types), where)
		}
	case bool:
		if len(types) > 0 && !types["boolean"] {
			c.issue(at+": a boolean, declared "+typeNames(types), where)
		}
	}
}

func typesOf(schema map[string]any) map[string]bool {
	types := map[string]bool{}
	switch t := schema["type"].(type) {
	case string:
		types[t] = true
	case []any:
		for _, x := range t {
			types[fmt.Sprint(x)] = true
		}
	}
	if schema["nullable"] == true {
		types["null"] = true
	}
	return types
}

func typeNames(types map[string]bool) string {
	var names []string
	for t := range types {
		names = append(names, t)
	}
	sort.Strings(names)
	return strings.Join(names, "|")
}

// Issues are the rules the answers broke, sorted, each with the first answer that broke it
func (c *Contract) Issues() []string {
	c.mu.Lock()
	defer c.mu.Unlock()
	var out []string
	for rule, where := range c.issues {
		out = append(out, rule+"   ("+where+")")
	}
	sort.Strings(out)
	return out
}

// Report prints the issues and fails a run that passed but broke the document
func (c *Contract) Report(code int) int {
	issues := c.Issues()
	if len(issues) == 0 {
		return code
	}
	fmt.Printf("\nThe answers broke the OpenAPI document (%d):\n", len(issues))
	for _, issue := range issues {
		fmt.Println("  " + issue)
	}
	if code == 0 {
		return 1
	}
	return code
}
