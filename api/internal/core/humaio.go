package core

// The pieces of the operations of the modules: the inputs every one reads (the id of the path,
// the page), the outputs (a record of a Spec, a page, a created resource), the schemas of the
// types huma cannot derive (decimal, day, UUID) and the action on a document.

import (
	"context"
	"net/http"
	"reflect"
	"sort"
	"strconv"
	"strings"
	"time"

	"github.com/danielgtaylor/huma/v2"
	"github.com/danielgtaylor/huma/v2/adapters/humaecho"
	"github.com/google/uuid"
	"github.com/labstack/echo/v5"
	"github.com/shopspring/decimal"
)

type decimalSchema struct{}

func (decimalSchema) Schema(huma.Registry) *huma.Schema {
	return &huma.Schema{AnyOf: []*huma.Schema{{Type: "string"}, {Type: "number"}},
		Description: "Decimal, como texto (\"1234.50\"); um número também é aceito"}
}

type uuidSchema struct{}

func (uuidSchema) Schema(huma.Registry) *huma.Schema {
	return &huma.Schema{Type: "string", Format: "uuid"}
}

// Schema: a day is a yyyy-mm-dd
func (Day) Schema(huma.Registry) *huma.Schema { return &huma.Schema{Type: "string", Format: "date"} }

// aliases registers the schemas of the types of other packages (decimal, UUID); a pointer
// to one is nullable by its tag (nullable:"true"), as huma derives the schema of the type
func aliases(r huma.Registry) {
	r.RegisterTypeAlias(reflect.TypeOf(decimal.Decimal{}), reflect.TypeOf(decimalSchema{}))
	r.RegisterTypeAlias(reflect.TypeOf(uuid.UUID{}), reflect.TypeOf(uuidSchema{}))
}

// Seal runs once every operation is registered: a nullable schema of no type (a JSON value,
// the anyOf of a decimal) says null without a type list, which cannot have an empty type
func Seal(api huma.API) {
	seen := map[*huma.Schema]bool{}
	var walk func(s *huma.Schema)
	walk = func(s *huma.Schema) {
		if s == nil || seen[s] {
			return
		}
		seen[s] = true
		if s.Nullable && s.Type == "" {
			// A schema of no type takes null already; an anyOf takes it as one of its forms
			s.Nullable = false
			if len(s.AnyOf) > 0 {
				s.AnyOf = append(s.AnyOf, &huma.Schema{Type: "null"})
			}
		}
		walk(s.Items)
		walk(s.Not)
		for _, list := range [][]*huma.Schema{s.AnyOf, s.OneOf, s.AllOf} {
			for _, item := range list {
				walk(item)
			}
		}
		for _, property := range s.Properties {
			walk(property)
		}
		if extra, ok := s.AdditionalProperties.(*huma.Schema); ok {
			walk(extra)
		}
	}
	for _, s := range api.OpenAPI().Components.Schemas.Map() {
		walk(s)
	}
	for _, path := range api.OpenAPI().Paths {
		for _, op := range []*huma.Operation{path.Get, path.Post, path.Put, path.Patch, path.Delete} {
			if op == nil {
				continue
			}
			for _, p := range op.Parameters {
				walk(p.Schema)
			}
			if op.RequestBody != nil {
				for _, media := range op.RequestBody.Content {
					walk(media.Schema)
				}
			}
		}
	}
}

type originKey struct{}

// OriginFrom is the address of the request of an operation
func OriginFrom(ctx context.Context) Origin {
	o, _ := ctx.Value(originKey{}).(Origin)
	return o
}

// ID is the id of the path
type ID struct {
	ID uuid.UUID `path:"id" doc:"O id do registro"`
}

// PageParams is the page of a list
type PageParams struct {
	Page int64 `query:"page" minimum:"0" default:"0" doc:"Página, a partir de 0"`
	Size int64 `query:"size" minimum:"1" default:"20" doc:"Itens por página"`
}

// Window is the limit and offset of the page in a query
func (p PageParams) Window(q *Query) {
	q.Push(" limit ").Bind(p.Size).Push(" offset ").Bind(p.Page * p.Size)
}

// Raw is a body already written as the API writes it (Marshal): the records of a Spec,
// whose schema Responds gives
type Raw struct {
	ContentType string `header:"Content-Type"`
	Body        []byte
}

// Reply is v as the body of the answer
func Reply(v any) *Raw { return &Raw{ContentType: jsonType, Body: Marshal(v)} }

// Out is a typed answer
type Out[T any] struct{ Body T }

// Typed is v as the typed answer
func Typed[T any](v T) *Out[T] { return &Out[T]{Body: v} }

// PageOf is a page of a list, with the links of the pages and the total
type PageOf[T any] struct {
	Link       string `header:"Link" doc:"As páginas first, last, previous e next (RFC 8288)"`
	TotalCount string `header:"X-Total-Count" doc:"O total de registros dos filtros"`
	Body       []T
}

// NewPage is the page of items of the request of ctx
func NewPage[T any](ctx context.Context, p PageParams, items []T, total int64) *PageOf[T] {
	if items == nil {
		items = []T{}
	}
	return &PageOf[T]{Link: PageLinks(OriginFrom(ctx), p.Page, p.Size, total),
		TotalCount: strconv.FormatInt(total, 10), Body: items}
}

// RecordPage is a page of records of a Spec, as JSON
type RecordPage struct {
	ContentType string `header:"Content-Type"`
	Link        string `header:"Link" doc:"As páginas first, last, previous e next (RFC 8288)"`
	TotalCount  string `header:"X-Total-Count" doc:"O total de registros dos filtros"`
	Body        []byte
}

// NewRecordPage is the page of records of the request of ctx
func NewRecordPage(ctx context.Context, p PageParams, items []any, total int64) *RecordPage {
	out := page(OriginFrom(ctx), items, p.Page, p.Size, total)
	return &RecordPage{ContentType: out.ContentType, Link: out.Link, TotalCount: out.TotalCount, Body: out.Body}
}

// CreatedOf is a resource created (201), at Location
type CreatedOf[T any] struct {
	Location string `header:"Location" doc:"O endereço do recurso criado"`
	Body     T
}

// NewCreated is v created with id under the address of the request of ctx
func NewCreated[T any](ctx context.Context, v T, id uuid.UUID) *CreatedOf[T] {
	return &CreatedOf[T]{Location: strings.TrimRight(OriginFrom(ctx).URL(), "/") + "/" + id.String(), Body: v}
}

// CreatedJSON is a record of a Spec created (201), at Location
type CreatedJSON struct {
	ContentType string `header:"Content-Type"`
	Location    string `header:"Location" doc:"O endereço do recurso criado"`
	Body        []byte
}

// NewCreatedJSON is v created at location
func NewCreatedJSON(v any, location string) *CreatedJSON {
	return &CreatedJSON{ContentType: jsonType, Location: location, Body: Marshal(v)}
}

// Ref is the reference of the schema of a record of spec, registered in api
func Ref(api huma.API, spec *Spec) *huma.Schema {
	if _, ok := api.OpenAPI().Components.Schemas.Map()[spec.Entity]; !ok {
		return SpecSchema(api, spec)
	}
	return &huma.Schema{Ref: "#/components/schemas/" + spec.Entity}
}

// Responds documents the body of an answer written as JSON (a record or a list of records)
func Responds(status int, schema *huma.Schema) func(op *huma.Operation) {
	return func(op *huma.Operation) {
		if op.Responses == nil {
			op.Responses = map[string]*huma.Response{}
		}
		op.Responses[strconv.Itoa(status)] = &huma.Response{Description: http.StatusText(status),
			Content: map[string]*huma.MediaType{jsonType: {Schema: schema}}}
		if op.DefaultStatus == 0 {
			op.DefaultStatus = status
		}
	}
}

// ListOf is a list of schema
func ListOf(schema *huma.Schema) *huma.Schema { return &huma.Schema{Type: "array", Items: schema} }

// Op is an operation of the API: the id, the tag and the summary, with the options (Auth,
// Answers, Responds)
func Op(method, path, id, tag, summary string, options ...func(*huma.Operation)) huma.Operation {
	op := huma.Operation{OperationID: id, Method: method, Path: path, Summary: summary, Tags: []string{tag}}
	for _, option := range options {
		option(&op)
	}
	return op
}

// Act locks the document of id for an action (the permission is the operation's); the caller
// defers Close on the transaction
func Act(ctx context.Context, app *App, spec *Spec, id uuid.UUID) (*Action, error) {
	caller := CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	tx, err := Begin(ctx, app, tenant, caller.UserID)
	if err != nil {
		return nil, err
	}
	existing, err := Find(tx.Ctx(), tx, spec, id, true)
	if err == nil && existing == nil {
		err = NotFound()
	}
	if err == nil {
		// A document of someone else, for whoever sees only their own, is not found
		err = RequireVisible(app, caller, existing)
	}
	if err != nil {
		tx.Close()
		return nil, err
	}
	return &Action{Caller: caller, Tx: tx, Existing: existing, Record: existing.Clone()}, nil
}

// Done writes the document, commits and answers it as it is read
func (a *Action) Done(ctx context.Context, app *App) (*Raw, error) {
	spec := a.Existing.Spec
	if err := Write(a.Tx, a.Existing, a.Record); err != nil {
		return nil, err
	}
	if err := a.Tx.Commit(); err != nil {
		return nil, err
	}
	spec.Hooks.AfterWrite(app)
	view, err := Answer(ctx, app, a.Caller, spec, a.Existing.Id())
	if err != nil {
		return nil, err
	}
	return Reply(view), nil
}

// QueryUUID is a UUID of the query, already checked by its schema (format uuid); nil when
// not given
func QueryUUID(text string) *uuid.UUID {
	if text == "" {
		return nil
	}
	id, err := uuid.Parse(text)
	if err != nil {
		return nil
	}
	return &id
}

// QueryDate is a day of the query, already checked by its schema (format date); nil when not
// given
func QueryDate(text string) *time.Time {
	if text == "" {
		return nil
	}
	t, ok := ParseDate(text)
	if !ok {
		return nil
	}
	return &t
}

// ActionOp is the operation of an action on the documents of spec at base (/v1/sales-orders):
// method base/{id}/name, answering the document
func ActionOp(api huma.API, spec *Spec, method, base, name, summary, permission string, options ...func(*huma.Operation)) huma.Operation {
	key := strings.ReplaceAll(strings.TrimPrefix(base, "/v1/"), "/", "-")
	options = append([]func(*huma.Operation){Auth(permission), Answers(http.StatusNotFound, http.StatusConflict),
		Responds(http.StatusOK, Ref(api, spec))}, options...)
	return Op(method, base+"/{id}/"+name, name+"-"+key, tagOf(strings.TrimPrefix(base, "/v1/")), summary, options...)
}

// OnDocument is the handler of an action without a body: do changes the document locked in
// the transaction of a, which is then written and answered
func OnDocument(app *App, spec *Spec, do func(ctx context.Context, a *Action) error) func(context.Context, *ID) (*Raw, error) {
	return func(ctx context.Context, in *ID) (*Raw, error) {
		a, err := Act(ctx, app, spec, in.ID)
		if err != nil {
			return nil, err
		}
		defer a.Tx.Close()
		if err := do(ctx, a); err != nil {
			return nil, err
		}
		return a.Done(ctx, app)
	}
}

// DocumentAction registers POST base/{id}/name, an action without a body on the documents of
// spec
func DocumentAction(api huma.API, app *App, spec *Spec, base, name, summary, permission string,
	do func(ctx context.Context, a *Action) error) {
	huma.Register(api, ActionOp(api, spec, http.MethodPost, base, name, summary, permission), OnDocument(app, spec, do))
}

// CancelInput is the cancel of a document, with its reason
type CancelInput struct {
	ID
	Body struct {
		Reason string `json:"reason" maxLength:"1000" doc:"O motivo do cancelamento"`
	}
}

// Reason is the reason, not blank
func (in *CancelInput) Reason() (string, error) {
	var errs Errors
	Check(&errs, "reason", in.Body.Reason, []Rule{NotBlank})
	return strings.TrimSpace(in.Body.Reason), errs.Check()
}

// Request is the HTTP request of an operation, for what huma does not read: where it comes
// from (the client of a session) or an optional session
type Request struct {
	request *echo.Context
}

func (r *Request) Resolve(ctx huma.Context) []error {
	r.request = humaecho.Unwrap(ctx)
	return nil
}

// Echo is the echo context of the request
func (r *Request) Echo() *echo.Context { return r.request }

// Uploaded is the multipart body of an upload (the file field "file" and the other fields),
// read by the handler with File: the upload limits (MAX_UPLOAD_BYTES, the body limit) answer
// as they do on every route
type Uploaded struct {
	Request
}

// File is the file and the other fields of the form
func (u *Uploaded) File() ([]byte, map[string]string, error) { return Upload(u.request) }

// UploadInput is an upload to the record of the id of the path
type UploadInput struct {
	ID
	Uploaded
}

// RegisterUpload registers an operation that reads an upload (Uploaded) and documents its
// multipart body: the image in file and the text fields named. The body is documented after
// the registration, so huma leaves it to the handler.
func RegisterUpload[I, O any](api huma.API, op huma.Operation, handler func(context.Context, *I) (*O, error), fields ...string) {
	op.Errors = append(op.Errors, http.StatusRequestEntityTooLarge, http.StatusUnsupportedMediaType)
	huma.Register(api, op, handler)
	schema := &huma.Schema{Type: "object", Required: []string{"file"}, Properties: map[string]*huma.Schema{
		"file": {Type: "string", ContentEncoding: "binary", Description: "A imagem (JPEG, PNG, WebP ou GIF)"},
	}}
	for _, name := range fields {
		schema.Properties[name] = &huma.Schema{Type: "string"}
	}
	registered(api, op).RequestBody = &huma.RequestBody{Required: true,
		Content: map[string]*huma.MediaType{"multipart/form-data": {Schema: schema}}}
}

// registered is the operation as registered in api (the one huma's handler reads)
func registered(api huma.API, op huma.Operation) *huma.Operation {
	item := api.OpenAPI().Paths[op.Path]
	for _, each := range []*huma.Operation{item.Get, item.Post, item.Put, item.Patch, item.Delete} {
		if each != nil && each.OperationID == op.OperationID {
			return each
		}
	}
	panic("not registered: " + op.OperationID)
}

// RegisterOptional registers an operation whose body (a RecordBody) may be absent: huma takes
// a raw body as required, so it is made optional once registered
func RegisterOptional[I, O any](api huma.API, op huma.Operation, handler func(context.Context, *I) (*O, error)) {
	huma.Register(api, op, handler)
	registered(api, op).RequestBody.Required = false
}

// ImageRoutes registers PUT and DELETE base/{id}/image: the image of the records of spec in
// field, stored under folder
func ImageRoutes(api huma.API, app *App, spec *Spec, base, field, folder string) {
	key := strings.ReplaceAll(strings.TrimPrefix(base, "/v1/"), "/", "-")
	tag := tagOf(strings.TrimPrefix(base, "/v1/"))
	permission := spec.Action("update")
	RegisterUpload(api, Op(http.MethodPut, base+"/{id}/image", "put-image-"+key, tag, "Troca a imagem",
		Auth(permission), Answers(http.StatusNotFound), Responds(http.StatusOK, Ref(api, spec))),
		func(ctx context.Context, in *UploadInput) (*Raw, error) {
			data, _, err := in.File()
			if err != nil {
				return nil, err
			}
			caller := CallerOf(ctx)
			if err := ReplaceImage(ctx, app, caller, spec, field, folder, in.ID.ID, data); err != nil {
				return nil, err
			}
			view, err := Answer(ctx, app, caller, spec, in.ID.ID)
			if err != nil {
				return nil, err
			}
			return Reply(view), nil
		})
	huma.Register(api, Op(http.MethodDelete, base+"/{id}/image", "delete-image-"+key, tag, "Remove a imagem",
		Auth(permission), Answers(http.StatusNotFound), func(op *huma.Operation) { op.DefaultStatus = http.StatusNoContent }),
		func(ctx context.Context, in *ID) (*struct{}, error) {
			return nil, ReplaceImage(ctx, app, CallerOf(ctx), spec, field, folder, in.ID, nil)
		})
}

// RecordBody is a body that is a record of a Spec (or a piece of one): the operation documents
// its schema (Accepts), huma checks it, and Record reads it as the CRUD does
type RecordBody struct {
	Body    map[string]any
	RawBody []byte
}

// Value is the body as decoded by the API (numbers as written)
func (b *RecordBody) Value() (Body, error) { return body(b.RawBody) }

// Record is the body as a record of spec
func (b *RecordBody) Record(spec *Spec) (*Record, error) {
	value, err := body(b.RawBody)
	if err != nil {
		return nil, err
	}
	return ReadRecord(spec, value)
}

// Accepts documents the body of a RecordBody: required, or not
func Accepts(schema *huma.Schema, required bool) func(op *huma.Operation) {
	return func(op *huma.Operation) {
		op.RequestBody = &huma.RequestBody{Required: required,
			Content: map[string]*huma.MediaType{jsonType: {Schema: schema}}}
	}
}

// ObjectSchema is the schema of an object of the given properties, all required
func ObjectSchema(properties map[string]*huma.Schema) *huma.Schema {
	s := &huma.Schema{Type: "object", Properties: properties}
	for name := range properties {
		s.Required = append(s.Required, name)
	}
	sort.Strings(s.Required)
	s.PrecomputeMessages()
	return s
}

// SchemaOf is the schema (a reference, for a struct) of the type of v in api
func SchemaOf(api huma.API, v any) *huma.Schema {
	return api.OpenAPI().Components.Schemas.Schema(reflect.TypeOf(v), true, "")
}
