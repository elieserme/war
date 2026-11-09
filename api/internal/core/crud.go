package core

// The CRUD of a Spec as huma operations (02 §8.1): the schema of the record and of its
// children is generated from the fields of the spec and registered in the document by the
// entity (Color, BrandModel); huma checks the body against it (types, required fields,
// lengths, limits), and the rules it cannot say stay in ReadRecord and the hooks. The
// record goes out as Marshal writes it, the one JSON of the API.

import (
	"context"
	"net/http"
	"strconv"
	"strings"
	"unicode"

	"github.com/danielgtaylor/huma/v2"
	"github.com/danielgtaylor/huma/v2/adapters/humaecho"
	"github.com/google/uuid"
)

type listInput struct {
	Page   int64  `query:"page" minimum:"0" default:"0" doc:"Página, a partir de 0"`
	Size   int64  `query:"size" minimum:"1" default:"20" doc:"Itens por página"`
	Sort   string `query:"sort" doc:"Campos da ordenação, separados por vírgula; - antes do campo para decrescente (sort=name,-createdAt)"`
	Q      string `query:"q" doc:"Busca pelo texto nos campos de busca do recurso, sem diferenciar maiúsculas e acentos"`
	origin Origin
}

// Resolve keeps the address of the request: the filters by field (campo=valor,
// campo:contains=, campo:in=a&campo:in=b, campo:gte=, campo:null=true), the sort and the
// links of the pages
func (i *listInput) Resolve(ctx huma.Context) []error {
	i.origin = OriginOf(humaecho.Unwrap(ctx))
	return nil
}

type pageInput struct {
	Page   int64 `query:"page" minimum:"0" default:"0" doc:"Página, a partir de 0"`
	Size   int64 `query:"size" minimum:"1" default:"20" doc:"Itens por página"`
	origin Origin
}

func (i *pageInput) Resolve(ctx huma.Context) []error {
	i.origin = OriginOf(humaecho.Unwrap(ctx))
	return nil
}

type idInput struct {
	ID string `path:"id" format:"uuid" doc:"O id do registro (UUID v7)"`
}

func (i *idInput) id() uuid.UUID { return uuid.MustParse(i.ID) }

type bodyInput struct {
	Body    map[string]any
	RawBody []byte
	origin  Origin
}

func (i *bodyInput) Resolve(ctx huma.Context) []error {
	i.origin = OriginOf(humaecho.Unwrap(ctx))
	return nil
}

type idBodyInput struct {
	ID      string `path:"id" format:"uuid" doc:"O id do registro (UUID v7)"`
	Body    map[string]any
	RawBody []byte
	origin  Origin
}

func (i *idBodyInput) Resolve(ctx huma.Context) []error {
	i.origin = OriginOf(humaecho.Unwrap(ctx))
	return nil
}

// body is the JSON of a request body, decoded as every body of the API (numbers kept as
// they were written)
func body(raw []byte) (Body, error) {
	if strings.TrimSpace(string(raw)) == "" {
		return Body{}, nil
	}
	v, err := Decode(raw)
	if err != nil {
		return Body{}, BadRequest("JSON inválido: " + err.Error())
	}
	return Body{Value: v, Present: v != nil}, nil
}

const jsonType = "application/json"

type jsonOutput struct {
	ContentType string `header:"Content-Type"`
	Body        []byte
}

type pageOutput struct {
	ContentType string `header:"Content-Type"`
	Link        string `header:"Link" doc:"As páginas first, last, previous e next (RFC 8288)"`
	TotalCount  string `header:"X-Total-Count" doc:"O total de registros dos filtros"`
	Body        []byte
}

type createdOutput struct {
	ContentType string `header:"Content-Type"`
	Location    string `header:"Location" doc:"O endereço do registro"`
	Body        []byte
}

type putOutput struct {
	Status      int
	ContentType *string `header:"Content-Type"`
	Location    *string `header:"Location" doc:"O endereço do registro criado"`
	Body        []byte
}

func jsonAnswer(v any) *jsonOutput { return &jsonOutput{ContentType: jsonType, Body: Marshal(v)} }

func page(o Origin, items []any, page, size, total int64) *pageOutput {
	if items == nil {
		items = []any{}
	}
	return &pageOutput{ContentType: jsonType, Link: PageLinks(o, page, size, total),
		TotalCount: strconv.FormatInt(total, 10), Body: Marshal(items)}
}

// register adds the operations of the resource at path
func (r *resource) register(api huma.API, path string) {
	spec := r.spec
	name := strings.TrimPrefix(path, "/v1/")
	key := strings.ReplaceAll(name, "/", "-")
	tag := tagOf(name)
	record := SpecSchema(api, spec)
	list := &huma.Schema{Type: "array", Items: record}
	revisions := &huma.Schema{Type: "array", Items: revisionSchema(api, record)}
	op := func(id, method, route, summary, permission string, status int, request *huma.Schema, response *huma.Schema) huma.Operation {
		o := huma.Operation{OperationID: id + "-" + key, Method: method, Path: path + route, Summary: summary,
			Tags: []string{tag}, DefaultStatus: status, Responses: map[string]*huma.Response{}}
		if request != nil {
			o.RequestBody = &huma.RequestBody{Required: true,
				Content: map[string]*huma.MediaType{jsonType: {Schema: request}}}
		}
		if response != nil {
			o.Responses[strconv.Itoa(status)] = &huma.Response{Description: http.StatusText(status),
				Content: map[string]*huma.MediaType{jsonType: {Schema: response}}}
		}
		Auth(permission)(&o)
		return o
	}
	listing := op("list", http.MethodGet, "", "Lista", spec.Action("read"), 200, nil, list)
	if listing.Metadata == nil {
		listing.Metadata = map[string]any{}
	}
	listing.Metadata[freeQuery] = true
	huma.Register(api, listing,
		func(ctx context.Context, in *listInput) (*pageOutput, error) {
			items, total, err := r.list(ctx, CallerOf(ctx), in.origin, in.Page, in.Size)
			if err != nil {
				return nil, err
			}
			return page(in.origin, items, in.Page, in.Size, total), nil
		})
	created := op("create", http.MethodPost, "", "Cria", spec.Action("create"), 201, record, record)
	created.Errors = append(created.Errors, http.StatusConflict)
	huma.Register(api, created, func(ctx context.Context, in *bodyInput) (*createdOutput, error) {
		b, err := body(in.RawBody)
		if err != nil {
			return nil, err
		}
		view, id, err := r.create(ctx, CallerOf(ctx), b)
		if err != nil {
			return nil, err
		}
		return &createdOutput{ContentType: jsonType, Body: Marshal(view),
			Location: strings.TrimRight(in.origin.URL(), "/") + "/" + id.String()}, nil
	})
	huma.Register(api, op("count", http.MethodGet, "/count", "Total de registros", spec.Action("read"), 200, nil,
		&huma.Schema{Type: "integer", Format: "int64"}),
		func(ctx context.Context, _ *struct{}) (*jsonOutput, error) {
			total, err := r.count(ctx, CallerOf(ctx))
			if err != nil {
				return nil, err
			}
			return jsonAnswer(total), nil
		})
	huma.Register(api, op("trash", http.MethodGet, "/trash", "Lixeira: os excluídos, com a revisão da exclusão",
		spec.trash(), 200, nil, revisions),
		func(ctx context.Context, in *pageInput) (*pageOutput, error) {
			items, total, err := r.trashList(ctx, CallerOf(ctx), in.Page, in.Size)
			if err != nil {
				return nil, err
			}
			return page(in.origin, items, in.Page, in.Size, total), nil
		})
	get := op("get", http.MethodGet, "/{id}", "Um registro", spec.Action("read"), 200, nil, record)
	get.Errors = append(get.Errors, http.StatusNotFound)
	huma.Register(api, get,
		func(ctx context.Context, in *idInput) (*jsonOutput, error) {
			view, err := r.one(ctx, CallerOf(ctx), in.id())
			if err != nil {
				return nil, err
			}
			return jsonAnswer(view), nil
		})
	put := op("put", http.MethodPut, "/{id}", "Altera, ou cria com o id", "", 204, record, nil)
	put.Description = "Altera o registro inteiro (`" + spec.Action("update") + "`), ou cria com o id do caminho (`" +
		spec.Action("create") + "`): 204 sem corpo ao alterar, 201 com o registro ao criar."
	put.Errors = append(put.Errors, http.StatusForbidden, http.StatusConflict)
	put.Responses["201"] = &huma.Response{Description: "Criado com o id do caminho",
		Content: map[string]*huma.MediaType{jsonType: {Schema: record}}}
	huma.Register(api, put, func(ctx context.Context, in *idBodyInput) (*putOutput, error) {
		b, err := body(in.RawBody)
		if err != nil {
			return nil, err
		}
		view, created, err := r.put(ctx, CallerOf(ctx), uuid.MustParse(in.ID), b)
		if err != nil {
			return nil, err
		}
		if !created {
			return &putOutput{Status: http.StatusNoContent}, nil
		}
		ct, location := jsonType, in.origin.URL()
		return &putOutput{Status: http.StatusCreated, ContentType: &ct, Location: &location, Body: Marshal(view)}, nil
	})
	remove := op("delete", http.MethodDelete, "/{id}", "Exclui (vai para a lixeira)", spec.Action("delete"), 204, nil, nil)
	remove.Errors = append(remove.Errors, http.StatusNotFound, http.StatusConflict)
	huma.Register(api, remove,
		func(ctx context.Context, in *idInput) (*struct{}, error) {
			return nil, r.remove(ctx, CallerOf(ctx), in.id())
		})
	history := op("revisions", http.MethodGet, "/{id}/revisions", "Histórico do registro", spec.Action("audit"), 200, nil, revisions)
	history.Errors = append(history.Errors, http.StatusNotFound)
	huma.Register(api, history,
		func(ctx context.Context, in *idInput) (*jsonOutput, error) {
			items, err := r.revisions(ctx, CallerOf(ctx), in.id())
			if err != nil {
				return nil, err
			}
			return jsonAnswer(items), nil
		})
	restore := op("restore", http.MethodPost, "/{id}/restore", "Restaura da lixeira, com o mesmo id", spec.trash(), 200, nil, record)
	restore.Errors = append(restore.Errors, http.StatusNotFound, http.StatusConflict)
	huma.Register(api, restore, func(ctx context.Context, in *idInput) (*jsonOutput, error) {
		view, err := r.restore(ctx, CallerOf(ctx), in.id())
		if err != nil {
			return nil, err
		}
		return jsonAnswer(view), nil
	})
}

// tagOf is the tag of the operations of a path: financial-titles is FinancialTitles,
// stock/transfers is StockTransfers
func tagOf(name string) string {
	var out strings.Builder
	upper := true
	for _, c := range name {
		if c == '-' || c == '/' {
			upper = true
			continue
		}
		if upper {
			c = unicode.ToUpper(c)
			upper = false
		}
		out.WriteRune(c)
	}
	return out.String()
}

// BodyField is a property of the body a hook reads, besides the fields of the record
type BodyField struct {
	Name string
	Kind Kind
	Doc  string
}

// SpecSchema registers the schema of the record of spec (and of each child) by its entity
// and answers its reference
func SpecSchema(api huma.API, spec *Spec) *huma.Schema {
	registry := api.OpenAPI().Components.Schemas
	object := recordSchema(spec.Fields)
	for _, f := range spec.Body {
		s, _ := fieldSchema(Field{Name: f.Name, Kind: f.Kind})
		s.WriteOnly, s.Description = true, f.Doc
		object.Properties[f.Name] = s
	}
	for i := range spec.Children {
		child := &spec.Children[i]
		name := childName(spec, child)
		childSchema := recordSchema(child.Fields)
		childSchema.PrecomputeMessages()
		registry.Map()[name] = childSchema
		items := &huma.Schema{Type: "array", Items: &huma.Schema{Ref: "#/components/schemas/" + name}, Nullable: true}
		applyListRules(items, child.Rules)
		object.Properties[child.Name] = items
	}
	object.PrecomputeMessages()
	registry.Map()[spec.Entity] = object
	return &huma.Schema{Ref: "#/components/schemas/" + spec.Entity}
}

// childName is the name of the schema of a child of spec: ServiceOrderItem
func childName(spec *Spec, child *Child) string {
	singular := strings.TrimSuffix(child.Name, "s")
	return spec.Entity + strings.ToUpper(singular[:1]) + singular[1:]
}

// ChildRef is the reference of the schema of the rows of a child of spec, registered in api
func ChildRef(api huma.API, spec *Spec, child *Child) *huma.Schema {
	Ref(api, spec)
	return &huma.Schema{Ref: "#/components/schemas/" + childName(spec, child)}
}

// RevisionSchema is the schema of a revision of the records of the schema record (a
// reference), registered as <name>Revision
func RevisionSchema(api huma.API, record *huma.Schema) *huma.Schema {
	return revisionSchema(api, record)
}

// revisionSchema is a revision of a record: the record in data
func revisionSchema(api huma.API, record *huma.Schema) *huma.Schema {
	registry := api.OpenAPI().Components.Schemas
	name := strings.TrimPrefix(record.Ref, "#/components/schemas/") + "Revision"
	schema := &huma.Schema{Type: "object", AdditionalProperties: true, Properties: map[string]*huma.Schema{
		"revision":  {Type: "integer", Format: "int64", Description: "O número da revisão"},
		"type":      {Type: "string", Enum: []any{"create", "update", "delete"}},
		"timestamp": {Type: "string", Format: "date-time"},
		"userId":    {Type: "string", Format: "uuid", Nullable: true, Description: "Quem fez a alteração"},
		"data":      record,
	}}
	schema.PrecomputeMessages()
	registry.Map()[name] = schema
	return &huma.Schema{Ref: "#/components/schemas/" + name}
}

// recordSchema is an object with the id and the answered fields; other properties pass (a
// client sends back what it read, with what the hooks add)
func recordSchema(fields []Field) *huma.Schema {
	object := &huma.Schema{Type: "object", AdditionalProperties: true, Properties: map[string]*huma.Schema{
		"id": {Type: "string", Format: "uuid", Description: "UUID v7; num POST, opcional (o servidor gera)"},
	}}
	for _, f := range fields {
		if !f.Answered() {
			continue
		}
		schema, required := fieldSchema(f)
		object.Properties[f.Name] = schema
		if required {
			object.Required = append(object.Required, f.Name)
		}
	}
	return object
}

// fieldSchema is the schema of a field and whether the body must have it
func fieldSchema(f Field) (*huma.Schema, bool) {
	s := &huma.Schema{}
	switch f.Kind {
	case Text:
		s.Type = "string"
	case UUID:
		s.Type, s.Format = "string", "uuid"
	case Bool:
		s.Type = "boolean"
	case SmallInt, Int:
		s.Type, s.Format = "integer", "int32"
	case BigInt:
		s.Type, s.Format = "integer", "int64"
	case Decimal:
		// A decimal goes out as a string with the scale of the field and is taken as a string
		// or a number
		s.AnyOf = []*huma.Schema{{Type: "string"}, {Type: "number"}}
		s.Description = "Decimal, como texto (\"1234.50\"); um número também é aceito"
		if f.Scale > 0 {
			s.Description += ", com " + strconv.Itoa(int(f.Scale)) + " casas na resposta"
		}
	case DateKind:
		s.Type, s.Format = "string", "date"
	case InstantKind:
		s.Type, s.Format = "string", "date-time"
	case TextList:
		s.Type, s.Items = "array", &huma.Schema{Type: "string"}
	case UUIDList:
		s.Type, s.Items = "array", &huma.Schema{Type: "string", Format: "uuid"}
	}
	required := false
	for _, rule := range f.Rules {
		switch {
		case rule.Tag == "notnull" || rule.Tag == "notblank" || rule.Tag == "notempty":
			required = true
			if rule.Tag == "notblank" && f.Kind == Text {
				s.MinLength = ptr(1)
			}
			if rule.Tag == "notempty" && f.Kind.IsList() {
				s.MinItems = ptr(1)
			}
		case strings.HasPrefix(rule.Tag, "size="):
			lo, hi := sizeOf(rule.Tag)
			if f.Kind == Text {
				if lo > 0 {
					s.MinLength = ptr(lo)
				}
				s.MaxLength = ptr(hi)
			} else if f.Kind.IsList() {
				if lo > 0 {
					s.MinItems = ptr(lo)
				}
				s.MaxItems = ptr(hi)
			}
		case strings.HasPrefix(rule.Tag, "minimum=") && s.Type == "integer":
			n, _ := strconv.ParseFloat(strings.TrimPrefix(rule.Tag, "minimum="), 64)
			s.Minimum = &n
		case strings.HasPrefix(rule.Tag, "maximum=") && s.Type == "integer":
			n, _ := strconv.ParseFloat(strings.TrimPrefix(rule.Tag, "maximum="), 64)
			s.Maximum = &n
		case rule.Elements && s.Items != nil && rule.ElementMax > 0:
			s.Items.MaxLength = ptr(rule.ElementMax)
		}
	}
	// A field with a default may be absent: it takes the default
	if f.Default.Value != nil || f.Default.Today || f.Default.Empty {
		required = false
	}
	readOnly := f.Mode == ReadOnly || f.Mode == Derived
	if readOnly {
		s.ReadOnly, required = true, false
	}
	// A value type (absent takes its default) or a required field is never null
	if !f.RequiredValue && !required && s.AnyOf == nil {
		s.Nullable = true
	} else if !f.RequiredValue && !required {
		s.AnyOf = append(s.AnyOf, &huma.Schema{Type: "null"})
	}
	return s, required
}

func applyListRules(s *huma.Schema, rules []Rule) {
	for _, rule := range rules {
		if strings.HasPrefix(rule.Tag, "size=") {
			lo, hi := sizeOf(rule.Tag)
			if lo > 0 {
				s.MinItems = ptr(lo)
			}
			s.MaxItems = ptr(hi)
		}
	}
}

func sizeOf(tag string) (int, int) {
	lo, hi, _ := strings.Cut(strings.TrimPrefix(tag, "size="), "_")
	a, _ := strconv.Atoi(lo)
	b, _ := strconv.Atoi(hi)
	return a, b
}

func ptr[T any](v T) *T { return &v }
