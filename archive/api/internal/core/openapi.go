package core

import (
	"encoding/json"
	"fmt"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"sync"

	"decisao/db"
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
		if rt.doc.Op != nil {
			objectAt(paths, path)[strings.ToLower(rt.method)] = rt.doc.Op
		}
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
		// What a hook reads from the body (writeOnly in custom.json) belongs to the Input schema,
		// and what it adds to the answer to the record, always answered
		if input, ok := generated[name+"Input"]; ok {
			hand = splitOverlay(hand, input)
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
	// Any route can fail with a problem the operation does not list (400, 413, 415, 503)
	for _, item := range paths {
		for _, op := range item.(JSONObject) {
			if op, ok := op.(JSONObject); ok {
				if responses, ok := op["responses"].(JSONObject); ok && responses["default"] == nil {
					responses["default"] = problem("Erro (problem+json, 02 §8.2)")
				}
			}
		}
	}
	return json.Marshal(doc)
}

// splitOverlay moves the writeOnly properties of a hand-written overlay to input, and answers
// the rest of the overlay, with its properties required
func splitOverlay(hand, input JSONObject) JSONObject {
	properties, _ := hand["properties"].(JSONObject)
	rest := JSONObject{}
	required := names(hand["required"])
	for name, p := range properties {
		if property, ok := p.(JSONObject); ok && property["writeOnly"] == true {
			delete(property, "writeOnly")
			input["properties"].(JSONObject)[name] = property
			continue
		}
		rest[name] = p
		if !slices.Contains(required, name) {
			required = append(required, name)
		}
	}
	out := JSONObject{}
	for k, v := range hand {
		out[k] = v
	}
	out["properties"] = rest
	out["required"] = required
	return out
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
		{"name": "sort", "in": "query", "description": "Campos da ordenação separados por vírgula, com - na frente para decrescente (ex.: name,-createdAt); pode repetir",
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

// docs are the operations of the ten routes of Routes, and the schemas of the record, of
// its children and of its revisions
func (s *Spec) docs() map[string]Doc {
	tag := TagOf(s.Entity)
	record := ref(s.Entity)
	input := ref(s.Entity + "Input")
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
	export := s.operation(tag, "Exporta a lista filtrada em CSV ("+s.Action("read")+")", false, JSONObject{
		"200": JSONObject{"description": "CSV (; e UTF-8 com BOM) de todas as páginas, com os campos da lista",
			"content": JSONObject{"text/csv": JSONObject{"schema": JSONObject{"type": "string", "format": "binary"}}}},
		"422": problem("Filtro inválido, ou mais linhas que REPORT_MAX_ROWS (too_many_rows)"),
	})
	exportParameters := slices.Clone(parameters[3:])
	exportParameters = append([]JSONObject{{"name": "format", "in": "query", "schema": JSONObject{"type": "string", "enum": []string{"csv"}}},
		pageParameters[2]}, exportParameters...)
	export["parameters"] = exportParameters
	trash := s.operation(tag, "Lixeira ("+s.trash()+")", false, JSONObject{"200": pageAnswer(revision)})
	trash["parameters"] = slices.Clone(pageParameters)
	create := s.operation(tag, "Cria ("+s.Action("create")+")", false, JSONObject{
		"201": answered("Criado; Location aponta para ele", record),
		"409": problem("Já existe"),
		"422": problem("Dados inválidos"),
	})
	create["requestBody"] = body(input)
	put := s.operation(tag, "Altera ou cria com o id ("+s.Action("update")+" / "+s.Action("create")+")", true, JSONObject{
		"201": answered("Criado", record),
		"204": JSONObject{"description": "Alterado"},
		"404": problem("Não encontrado"),
		"409": problem("Conflito"),
		"422": problem("Dados inválidos"),
	})
	put["requestBody"] = body(input)
	at := func(op JSONObject) Doc { return Doc{Op: op} }
	return map[string]Doc{
		"GET ":               at(list),
		"POST ":              {Op: create, Schemas: schemas},
		"GET /count":         at(s.operation(tag, "Total ("+s.Action("read")+")", false, JSONObject{"200": answered("O total", JSONObject{"type": "integer", "format": "int64"})})),
		"GET /export":        at(export),
		"GET /trash":         at(trash),
		"GET /:id":           at(s.operation(tag, "Um registro ("+s.Action("read")+")", true, JSONObject{"200": answered("O registro", record), "404": problem("Não encontrado")})),
		"PUT /:id":           at(put),
		"DELETE /:id":        at(s.operation(tag, "Exclui ("+s.Action("delete")+")", true, JSONObject{"204": JSONObject{"description": "Excluído"}, "404": problem("Não encontrado"), "409": problem("Em uso")})),
		"GET /:id/revisions": at(s.operation(tag, "Histórico ("+s.Action("audit")+")", true, JSONObject{"200": answered("As revisões, da mais antiga", arrayOf(revision)), "404": problem("Não encontrado")})),
		"POST /:id/restore":  at(s.operation(tag, "Restaura da lixeira ("+s.trash()+")", true, JSONObject{"200": answered("Restaurado", record), "404": problem("Não está na lixeira"), "409": problem("Já existe")})),
	}
}

// schemas are the record as answered (Entity) and as sent (EntityInput), the same for each
// child, and its revisions. An answer carries every field (required, null where the field
// takes null); a body needs only the fields of its rules, and has no read-only field.
func (s *Spec) schemas() map[string]JSONObject {
	out := map[string]JSONObject{}
	record, input := fieldsSchema(s.Table, s.Fields, false), fieldsSchema(s.Table, s.Fields, true)
	for _, child := range s.Children {
		name := s.Entity + ChildSchemaName(child.Name)
		out[name], out[name+"Input"] = fieldsSchema(child.Table, child.Fields, false), fieldsSchema(child.Table, child.Fields, true)
		for schema, item := range map[*JSONObject]string{&record: name, &input: name + "Input"} {
			list := arrayOf(ref(item))
			applyListRules(list, child.Rules)
			(*schema)["properties"].(JSONObject)[child.Name] = list
		}
		record["required"] = append(record["required"].([]string), child.Name)
	}
	out[s.Entity], out[s.Entity+"Input"] = record, input
	out["RevisionOf"+s.Entity] = JSONObject{"type": "object", "properties": JSONObject{
		"revision":  JSONObject{"type": "integer", "format": "int64"},
		"timestamp": JSONObject{"type": "string", "format": "date-time"},
		"userId":    JSONObject{"type": []string{"string", "null"}, "format": "uuid"},
		"type":      JSONObject{"type": "string", "enum": []string{"create", "update", "delete"}},
		"data":      ref(s.Entity),
	}, "required": []string{"revision", "timestamp", "userId", "type", "data"}}
	return out
}

// Drafts are the schemas of a record not saved yet, as an answer of a calculation:
// EntityDraft and a draft of each child, as the record answered but with null ids
func (s *Spec) Drafts() map[string]JSONObject {
	// Not a row: the columns do not say what is null
	draft := func(fields []Field) JSONObject {
		schema := fieldsSchema("", fields, false)
		nullable(schema["properties"].(JSONObject)["id"].(JSONObject))
		return schema
	}
	out := map[string]JSONObject{}
	record := draft(s.Fields)
	for _, child := range s.Children {
		name := s.Entity + ChildSchemaName(child.Name) + "Draft"
		out[name] = draft(child.Fields)
		record["properties"].(JSONObject)[child.Name] = arrayOf(ref(name))
		record["required"] = append(record["required"].([]string), child.Name)
	}
	out[s.Entity+"Draft"] = record
	return out
}

// columns are the columns of each table of db/schema.sql (a pg_dump), and whether each is
// NOT NULL
var columns = sync.OnceValue(func() map[string]map[string]bool {
	out := map[string]map[string]bool{}
	for _, table := range createTable.FindAllStringSubmatch(db.Schema, -1) {
		columns := map[string]bool{}
		for _, line := range strings.Split(table[2], "\n") {
			if c := column.FindStringSubmatch(line); c != nil {
				columns[c[1]] = strings.Contains(c[2], "NOT NULL")
			}
		}
		out[table[1]] = columns
	}
	return out
})

var (
	createTable = regexp.MustCompile(`(?s)CREATE TABLE public\.(\w+) \((.*?)\n\);`)
	column      = regexp.MustCompile(`^    (\w+) (.*?),?$`)
)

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

// fieldsSchema is the schema of a record: as sent (input), the fields a body can set, required
// by their rules; as answered, every field, all required
func fieldsSchema(table string, fields []Field, input bool) JSONObject {
	properties := JSONObject{}
	required := []string{}
	if input {
		properties["id"] = JSONObject{"type": "string", "format": "uuid", "description": "Opcional: o id v7 do registro novo"}
	} else {
		properties["id"] = JSONObject{"type": "string", "format": "uuid"}
		required = append(required, "id")
	}
	for _, f := range fields {
		if !f.Answered() || (input && f.Mode != ReadWrite) {
			continue
		}
		schema, isRequired := f.schema()
		if f.nullable(table) {
			nullable(schema)
		}
		properties[f.Name] = schema
		if !input || isRequired {
			required = append(required, f.Name)
		}
	}
	out := JSONObject{"type": "object", "properties": properties, "required": required}
	if input && len(required) == 0 {
		delete(out, "required")
	}
	return out
}

// nullable lets the schema take null too
func nullable(schema JSONObject) {
	if t, ok := schema["type"].(string); ok {
		schema["type"] = []string{t, "null"}
	}
	if enum, ok := schema["enum"].([]string); ok {
		values := []any{}
		for _, e := range enum {
			values = append(values, e)
		}
		schema["enum"] = append(values, nil)
	}
}

// nullable is whether the field can be null in an answer: as its column in db/schema.sql
// (an answer is a row), or, for a field that is not a column, not when a rule demands it, or
// it has a default, or it is a value type (false, 0) or a list (empty)
func (f Field) nullable(table string) bool {
	if notNull, ok := columns()[table][f.Column]; ok {
		return !notNull
	}
	if f.RequiredValue || f.Default.Value != nil || f.Kind.IsList() {
		return false
	}
	for _, rule := range f.Rules {
		switch tag, _, _ := strings.Cut(rule.Tag, "="); tag {
		case "notnull", "notblank", "notempty":
			return false
		}
	}
	return true
}

var (
	decimalPattern = `^-?\d+(\.\d+)?$`
	words          = regexp.MustCompile(`^[a-z0-9_]+(\|[a-z0-9_]+)+$`)
)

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
		if f.ItemsSchema != "" {
			s = arrayOf(JSONObject{"$ref": "#/components/schemas/" + f.ItemsSchema})
		}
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
			// A list of words (income|expense) is an enumeration
			if words.MatchString(rule.Pattern) {
				s["enum"] = strings.Split(rule.Pattern, "|")
			} else {
				s["pattern"] = "^(?:" + rule.Pattern + ")$"
			}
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
	if len(f.OneOfValues) > 0 {
		s["enum"] = f.OneOfValues
	}
	if f.Kind == Decimal && f.Scale > 0 {
		s["x-scale"] = f.Scale
	}
	// A field absent from the body takes its default: not required (a value type is never null)
	if f.RequiredValue || f.Default.Value != nil || f.Default.Today || f.Default.Empty {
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
