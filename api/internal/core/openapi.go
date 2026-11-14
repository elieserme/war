package core

import (
	"encoding/json"
	"fmt"
	"regexp"
	"slices"
	"strconv"
	"strings"
)

// The OpenAPI document of the API is built from its routes (Router.OpenAPI): a route of the
// generic CRUD carries its operation, written here from its Spec (the fields, their rules,
// the children, the permissions), and the other routes take theirs from a document written
// by hand (internal/docs/custom.json), as do the schemas a hook adds to an answer. A field
// added to a Spec is in the contract with nothing else to write.

// JSONObject is a JSON object of the OpenAPI document (unordered: encoding/json sorts its keys)
type JSONObject = map[string]any

// Doc is the OpenAPI operation of a route and the schemas it refers to
type Doc struct {
	Op      JSONObject
	Schemas map[string]JSONObject
}

// Document attaches the description of a route, for routes written by hand that would
// rather describe themselves in the code than in custom.json
func (r *Router) Document(method, path string, doc Doc) {
	for i := range *r.routes {
		rt := &(*r.routes)[i]
		if rt.method == method && rt.path == r.prefix+path {
			rt.doc = &doc
			return
		}
	}
	panic(fmt.Sprintf("Document: no route %s %s", method, r.prefix+path))
}

var routeParam = regexp.MustCompile(`:(\w+)`)

// OpenAPI is the document of the routes: base (info, servers, components and the operations
// written by hand, keyed by path and method), with the operations and schemas of the routes
// that carry their own. A schema both generated and in base takes the properties of base
// over its own, and the union of the required: base adds what a hook answers.
func (r *Router) OpenAPI(base []byte) ([]byte, error) {
	var doc JSONObject
	if err := json.Unmarshal(base, &doc); err != nil {
		return nil, fmt.Errorf("the base of the OpenAPI document: %w", err)
	}
	paths := objectAt(doc, "paths")
	components := objectAt(doc, "components")
	schemas := objectAt(components, "schemas")
	generated := map[string]JSONObject{}
	for _, rt := range *r.routes {
		if rt.doc == nil {
			continue
		}
		path := routeParam.ReplaceAllString(rt.path, "{$1}")
		item := objectAt(paths, path)
		item[strings.ToLower(rt.method)] = rt.doc.Op
		for name, schema := range rt.doc.Schemas {
			generated[name] = schema
		}
	}
	for name, schema := range generated {
		hand, ok := schemas[name].(JSONObject)
		if !ok {
			schemas[name] = schema
			continue
		}
		merged := JSONObject{}
		for k, v := range schema {
			merged[k] = v
		}
		properties := JSONObject{}
		if p, ok := schema["properties"].(JSONObject); ok {
			for k, v := range p {
				properties[k] = v
			}
		}
		if p, ok := hand["properties"].(JSONObject); ok {
			for k, v := range p {
				properties[k] = v
			}
		}
		merged["properties"] = properties
		required := names(schema["required"])
		for _, n := range names(hand["required"]) {
			if !slices.Contains(required, n) {
				required = append(required, n)
			}
		}
		if len(required) > 0 {
			merged["required"] = required
		}
		schemas[name] = merged
	}
	return json.Marshal(doc)
}

func objectAt(parent JSONObject, key string) JSONObject {
	if o, ok := parent[key].(JSONObject); ok {
		return o
	}
	o := JSONObject{}
	parent[key] = o
	return o
}

func names(v any) []string {
	var out []string
	switch list := v.(type) {
	case []string:
		out = append(out, list...)
	case []any:
		for _, n := range list {
			if s, ok := n.(string); ok {
				out = append(out, s)
			}
		}
	}
	return out
}

// The operations of the generic CRUD (Routes)

func ref(name string) JSONObject { return JSONObject{"$ref": "#/components/schemas/" + name} }

func problem(description string) JSONObject {
	return JSONObject{"description": description,
		"content": JSONObject{"application/problem+json": JSONObject{"schema": ref("Problem")}}}
}

func answered(description string, schema JSONObject) JSONObject {
	return JSONObject{"description": description, "content": JSONObject{"application/json": JSONObject{"schema": schema}}}
}

func arrayOf(schema JSONObject) JSONObject { return JSONObject{"type": "array", "items": schema} }

var (
	idParameter = JSONObject{"name": "id", "in": "path", "required": true,
		"schema": JSONObject{"type": "string", "format": "uuid"}}
	pageParameters = []JSONObject{
		{"name": "page", "in": "query", "description": "Página, a partir de 0",
			"schema": JSONObject{"type": "integer", "minimum": 0}},
		{"name": "size", "in": "query", "description": "Itens por página (padrão 20)",
			"schema": JSONObject{"type": "integer", "minimum": 0}},
		{"name": "sort", "in": "query", "description": "Campo da ordenação, com ,asc ou ,desc; pode repetir",
			"schema": JSONObject{"type": "string"}},
	}
	pageAnswer = func(items JSONObject) JSONObject {
		a := answered("Uma página; X-Total-Count tem o total e Link as outras páginas", arrayOf(items))
		a["headers"] = JSONObject{"X-Total-Count": JSONObject{"schema": JSONObject{"type": "integer"}},
			"Link": JSONObject{"schema": JSONObject{"type": "string"}}}
		return a
	}
)

// operation is an operation of the CRUD of spec: signed in, with the permission
func (s *Spec) operation(tag, summary string, byID bool, responses JSONObject) JSONObject {
	responses["401"] = problem("Autenticação necessária")
	responses["403"] = problem("Sem a permissão")
	op := JSONObject{"tags": []string{tag}, "summary": summary, "responses": responses,
		"security": []JSONObject{{"Bearer": []string{}}}}
	if byID {
		op["parameters"] = []JSONObject{idParameter}
	}
	return op
}

func body(schema JSONObject) JSONObject {
	return JSONObject{"required": true, "content": JSONObject{"application/json": JSONObject{"schema": schema}}}
}

// TagOf is the group of the operations of a record in the document: the plural of its entity
// (Brand: Brands, ProductCategory: ProductCategories)
func TagOf(entity string) string {
	switch {
	case strings.HasSuffix(entity, "y") && !strings.HasSuffix(entity, "ay") && !strings.HasSuffix(entity, "ey"):
		return strings.TrimSuffix(entity, "y") + "ies"
	case strings.HasSuffix(entity, "s"), strings.HasSuffix(entity, "x"), strings.HasSuffix(entity, "ch"):
		return entity + "es"
	}
	return entity + "s"
}

// docs are the operations of the nine routes of Routes, and the schemas of the record, of
// its children and of its revisions
func (s *Spec) docs() map[string]Doc {
	tag := TagOf(s.Entity)
	record := ref(s.Entity)
	revision := ref("RevisionOf" + s.Entity)
	schemas := s.schemas()
	list := s.operation(tag, "Lista ("+s.Action("read")+")", false, JSONObject{"200": pageAnswer(record)})
	parameters := slices.Clone(pageParameters)
	// ?q= searches the fields of Search, or what a Filter hook of q searches; without either
	// the API ignores it
	if len(s.Search) > 0 || slices.Contains(s.Extra, "q") {
		description := "Busca por texto, sem diferenciar maiúsculas nem acentos"
		if len(s.Search) > 0 {
			description += ", em " + strings.Join(s.Search, ", ")
		}
		parameters = append(parameters, JSONObject{"name": "q", "in": "query", "description": description,
			"schema": JSONObject{"type": "string"}})
	}
	for _, extra := range s.Extra {
		if extra == "q" {
			continue
		}
		parameters = append(parameters, JSONObject{"name": extra, "in": "query", "schema": JSONObject{"type": "string"}})
	}
	parameters = append(parameters, JSONObject{"name": "filters", "in": "query", "style": "form", "explode": true,
		"description": "Filtros por campo: campo=valor, campo:contains=, campo:in=a&campo:in=b, campo:gte=, campo:null=true ...",
		"schema":      JSONObject{"type": "object", "additionalProperties": JSONObject{"type": "string"}}})
	list["parameters"] = parameters
	trash := s.operation(tag, "Lixeira ("+s.trash()+")", false, JSONObject{"200": pageAnswer(revision)})
	trash["parameters"] = slices.Clone(pageParameters)
	create := s.operation(tag, "Cria ("+s.Action("create")+")", false, JSONObject{
		"201": answered("Criado; Location aponta para ele", record),
		"409": problem("Já existe"),
		"422": problem("Dados inválidos"),
	})
	create["requestBody"] = body(record)
	put := s.operation(tag, "Altera ou cria com o id ("+s.Action("update")+" / "+s.Action("create")+")", true, JSONObject{
		"201": answered("Criado", record),
		"204": JSONObject{"description": "Alterado"},
		"404": problem("Não encontrado"),
		"409": problem("Conflito"),
		"422": problem("Dados inválidos"),
	})
	put["requestBody"] = body(record)
	at := func(op JSONObject) Doc { return Doc{Op: op} }
	return map[string]Doc{
		"GET ":               at(list),
		"POST ":              {Op: create, Schemas: schemas},
		"GET /count":         at(s.operation(tag, "Total ("+s.Action("read")+")", false, JSONObject{"200": answered("O total", JSONObject{"type": "integer", "format": "int64"})})),
		"GET /trash":         at(trash),
		"GET /:id":           at(s.operation(tag, "Um registro ("+s.Action("read")+")", true, JSONObject{"200": answered("O registro", record), "404": problem("Não encontrado")})),
		"PUT /:id":           at(put),
		"DELETE /:id":        at(s.operation(tag, "Exclui ("+s.Action("delete")+")", true, JSONObject{"204": JSONObject{"description": "Excluído"}, "404": problem("Não encontrado"), "409": problem("Em uso")})),
		"GET /:id/revisions": at(s.operation(tag, "Histórico ("+s.Action("audit")+")", true, JSONObject{"200": answered("As revisões, da mais antiga", arrayOf(revision)), "404": problem("Não encontrado")})),
		"POST /:id/restore":  at(s.operation(tag, "Restaura da lixeira ("+s.trash()+")", true, JSONObject{"200": answered("Restaurado", record), "404": problem("Não está na lixeira"), "409": problem("Já existe")})),
	}
}

// schemas are the record, its children and its revisions
func (s *Spec) schemas() map[string]JSONObject {
	out := map[string]JSONObject{}
	record := fieldsSchema(s.Fields)
	properties := record["properties"].(JSONObject)
	for _, child := range s.Children {
		name := s.Entity + ChildSchemaName(child.Name)
		out[name] = fieldsSchema(child.Fields)
		list := arrayOf(ref(name))
		applyListRules(list, child.Rules)
		properties[child.Name] = list
	}
	out[s.Entity] = record
	out["RevisionOf"+s.Entity] = JSONObject{"type": "object", "properties": JSONObject{
		"revision":  JSONObject{"type": "integer", "format": "int64"},
		"timestamp": JSONObject{"type": "string", "format": "date-time"},
		"userId":    JSONObject{"type": "string", "format": "uuid"},
		"type":      JSONObject{"type": "string", "enum": []string{"create", "update", "delete"}},
		"data":      ref(s.Entity),
	}}
	return out
}

// ChildSchemaName is the schema of a row of a child list: items -> Item, addresses -> Address
func ChildSchemaName(list string) string {
	singular := list
	switch {
	case strings.HasSuffix(list, "ies"):
		singular = strings.TrimSuffix(list, "ies") + "y"
	case strings.HasSuffix(list, "sses"):
		singular = strings.TrimSuffix(list, "es")
	case strings.HasSuffix(list, "s"):
		singular = strings.TrimSuffix(list, "s")
	}
	return strings.ToUpper(singular[:1]) + singular[1:]
}

func fieldsSchema(fields []Field) JSONObject {
	properties := JSONObject{"id": JSONObject{"type": "string", "format": "uuid", "readOnly": true}}
	var required []string
	for _, f := range fields {
		if !f.Answered() {
			continue
		}
		schema, isRequired := f.schema()
		properties[f.Name] = schema
		if isRequired {
			required = append(required, f.Name)
		}
	}
	out := JSONObject{"type": "object", "properties": properties}
	if len(required) > 0 {
		out["required"] = required
	}
	return out
}

var decimalPattern = `^-?\d+(\.\d+)?$`

// schema is the JSON schema of the field, and whether a body must carry it
func (f Field) schema() (JSONObject, bool) {
	var s JSONObject
	switch f.Kind {
	case Text:
		s = JSONObject{"type": "string"}
	case UUID:
		s = JSONObject{"type": "string", "format": "uuid"}
	case Bool:
		s = JSONObject{"type": "boolean"}
	case SmallInt, Int:
		s = JSONObject{"type": "integer", "format": "int32"}
	case BigInt:
		s = JSONObject{"type": "integer", "format": "int64"}
	case Decimal:
		s = JSONObject{"type": "string", "format": "decimal", "pattern": decimalPattern}
	case DateKind:
		s = JSONObject{"type": "string", "format": "date"}
	case InstantKind:
		s = JSONObject{"type": "string", "format": "date-time"}
	case TextList:
		s = arrayOf(JSONObject{"type": "string"})
	case UUIDList:
		s = arrayOf(JSONObject{"type": "string", "format": "uuid"})
	default:
		s = JSONObject{}
	}
	if f.Mode != ReadWrite {
		s["readOnly"] = true
	}
	if f.Default.Value != nil {
		s["default"] = f.Default.Value
	}
	required := false
	for _, rule := range f.Rules {
		if rule.Pattern != "" {
			s["pattern"] = "^(?:" + rule.Pattern + ")$"
		}
		if rule.Elements {
			items := s["items"].(JSONObject)
			if rule.ElementNotBlank {
				items["minLength"] = 1
			}
			if rule.ElementMax > 0 {
				items["maxLength"] = rule.ElementMax
			}
		}
		tag, arg, _ := strings.Cut(rule.Tag, "=")
		switch tag {
		case "notnull":
			required = true
		case "notblank":
			required = true
			s["minLength"] = 1
		case "notempty":
			required = true
			if f.Kind.IsList() {
				s["minItems"] = 1
			} else {
				s["minLength"] = 1
			}
		case "emailx":
			s["format"] = "email"
		case "size":
			lo, hi, _ := strings.Cut(arg, "_")
			min, max := "minLength", "maxLength"
			if f.Kind.IsList() {
				min, max = "minItems", "maxItems"
			}
			if n, _ := strconv.Atoi(lo); n > 0 {
				s[min] = n
			}
			if n, err := strconv.Atoi(hi); err == nil {
				s[max] = n
			}
		case "minimum":
			if n, err := strconv.ParseInt(arg, 10, 64); err == nil {
				s["minimum"] = n
			}
		case "maximum":
			if n, err := strconv.ParseInt(arg, 10, 64); err == nil {
				s["maximum"] = n
			}
		case "decmin", "decmax":
			limit, inclusive, _ := strings.Cut(arg, "_")
			word := map[string]string{"decmin": "no mínimo", "decmax": "no máximo"}[tag]
			if inclusive != "true" {
				word = map[string]string{"decmin": "acima de", "decmax": "abaixo de"}[tag]
			}
			if d, ok := s["description"].(string); ok {
				s["description"] = d + "; " + word + " " + limit
			} else {
				s["description"] = strings.ToUpper(word[:1]) + word[1:] + " " + limit
			}
		case "digits":
			integer, fraction, _ := strings.Cut(arg, "_")
			s["x-digits"] = JSONObject{"integer": atoi(integer), "fraction": atoi(fraction)}
		}
	}
	if f.Kind == Decimal && f.Scale > 0 {
		s["x-scale"] = f.Scale
	}
	// A value type absent from the body takes its default: not required, but never null
	if f.RequiredValue {
		required = false
	}
	return s, required && f.Mode == ReadWrite
}

func applyListRules(list JSONObject, rules []Rule) {
	for _, rule := range rules {
		tag, arg, _ := strings.Cut(rule.Tag, "=")
		switch tag {
		case "notempty":
			list["minItems"] = 1
		case "size":
			lo, hi, _ := strings.Cut(arg, "_")
			if n := atoi(lo); n > 0 {
				list["minItems"] = n
			}
			if n, err := strconv.Atoi(hi); err == nil {
				list["maxItems"] = n
			}
		}
	}
}

func atoi(s string) int { n, _ := strconv.Atoi(s); return n }
