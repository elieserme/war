package core

// The API of huma (02 §15): the operations are registered with huma on the echo of the
// server (humaecho), which reads, validates and documents their input and output from their
// Go types, so the OpenAPI document is generated from the code. The errors of every route,
// of huma or of echo, are huma's RFC 9457 model (application/problem+json): type names the
// code of the error (https://decisao.net/errors/<code>), instance the request id, errors the
// fields, each with its location (body.name, query.state, path.id) and message.

import (
	"context"
	"errors"
	"log/slog"
	"net/http"
	"slices"
	"sort"
	"strings"

	"github.com/danielgtaylor/huma/v2"
	"github.com/danielgtaylor/huma/v2/adapters/humaecho"
	"github.com/danielgtaylor/huma/v2/validation"
	"github.com/labstack/echo/v5"
)

// Bearer is the security scheme of the operations that need a session
const Bearer = "bearer"

// NewAPI is the huma API on the echo of the server. The document is served by the docs
// package (/openapi/v1.json and /docs), so huma serves neither; $schema links are left out
// of the bodies.
func NewAPI(e *echo.Echo) huma.API {
	config := huma.DefaultConfig("decisao.net API", "1")
	aliases(config.Components.Schemas)
	config.Info.Description = "API do ERP decisao.net. Erros em application/problem+json (RFC 9457): " +
		"o código do erro é o fim de type (https://decisao.net/errors/<código>) e instance é o id da requisição."
	config.Servers = []*huma.Server{{URL: "/"}}
	config.OpenAPIPath, config.DocsPath, config.SchemasPath = "", "", ""
	config.CreateHooks = nil
	config.Components.SecuritySchemes = map[string]*huma.SecurityScheme{
		Bearer: {Type: "http", Scheme: "bearer", BearerFormat: "JWT",
			Description: "O accessToken do signin, do signup ou do refresh."},
	}
	return humaecho.New(e, config)
}

// Group is where the modules register their operations: the defaults of this API on each
// one (the body limit is echo's, MAX_BODY_BYTES, and an upload is not cut by the 5 s read
// timeout of huma) and the session of the operations marked by Auth
func Group(app *App, api huma.API) *huma.Group {
	g := huma.NewGroup(api)
	g.UseModifier(func(op *huma.Operation, next func(*huma.Operation)) {
		op.MaxBodyBytes = -1
		op.BodyReadTimeout = -1
		// A query parameter the operation does not declare is a 422; a list of a Spec takes
		// the filters by field and checks them itself
		op.RejectUnknownQueryParameters = op.Metadata[freeQuery] == nil
		next(op)
	})
	g.UseMiddleware(func(ctx huma.Context, next func(huma.Context)) {
		op := ctx.Operation()
		ctx = huma.WithValue(ctx, originKey{}, OriginOf(humaecho.Unwrap(ctx)))
		// No session, or an optional one (an empty requirement) the handler reads itself
		if len(op.Security) == 0 || slices.ContainsFunc(op.Security, func(r map[string][]string) bool { return len(r) == 0 }) {
			next(ctx)
			return
		}
		caller, err := app.Authenticate(humaecho.Unwrap(ctx))
		if err == nil {
			if permission, _ := op.Metadata[permissionKey].(string); permission != "" {
				err = caller.Require(permission)
			}
		}
		if err != nil {
			huma.WriteErr(api, ctx, http.StatusInternalServerError, "", err)
			return
		}
		next(huma.WithValue(ctx, callerKey{}, caller))
	})
	return g
}

const (
	permissionKey = "permission"
	freeQuery     = "freeQuery"
)

type callerKey struct{}

// Auth marks an operation that needs a session and, when given, the permission (403 without
// it); the handler reads the caller with CallerOf
func Auth(permission string) func(op *huma.Operation) {
	return func(op *huma.Operation) {
		op.Security = []map[string][]string{{Bearer: {}}}
		op.Errors = append(op.Errors, http.StatusUnauthorized)
		if permission != "" {
			if op.Metadata == nil {
				op.Metadata = map[string]any{}
			}
			op.Metadata[permissionKey] = permission
			op.Errors = append(op.Errors, http.StatusForbidden)
			op.Description = strings.TrimSpace(op.Description + "\n\nPermissão: `" + permission + "`.")
		}
	}
}

// Answers adds to the document the statuses of errors the operation answers besides the ones
// of its input (422) and of its session (401, 403)
func Answers(statuses ...int) func(op *huma.Operation) {
	return func(op *huma.Operation) { op.Errors = append(op.Errors, statuses...) }
}

// CallerOf is the caller of an operation marked by Auth
func CallerOf(ctx context.Context) *Caller {
	caller, _ := ctx.Value(callerKey{}).(*Caller)
	return caller
}

// FieldError is a validation error of a field for huma: location is where it is (body.name,
// query.state, path.cep), message what is wrong
func FieldError(location, message string, value any) error {
	return &huma.ErrorDetail{Location: location, Message: message, Value: value}
}

// ErrorModel is the body of a failure: a problem of the API as huma's error model, or a
// failure no one expected as 500, logged with its cause and the request id
func ErrorModel(c *echo.Context, err error) *huma.ErrorModel {
	id, _ := c.Get("requestId").(string)
	request := c.Request()
	var problem *Problem
	var internal *Internal
	status := echo.StatusCode(err)
	switch {
	case errors.Is(err, ErrConflict):
		problem = Conflict("conflict", "O registro conflita com outro já existente (um valor único repetido ou um registro em uso).")
	case errors.As(err, &problem):
	case status != 0:
		if problem = OfStatus(status); problem == nil {
			if status >= 500 {
				slog.Error("unexpected failure", "requestId", id, "method", request.Method,
					"path", request.URL.Path, "error", err)
				problem = InternalProblem()
			} else {
				message := http.StatusText(status)
				if httpErr := (*echo.HTTPError)(nil); errors.As(err, &httpErr) {
					message = httpErr.Message
				}
				problem = BadRequest(message)
			}
		}
	default:
		if !errors.As(err, &internal) {
			internal = &Internal{Cause: err}
		}
		slog.Error("unexpected failure", "requestId", id, "method", request.Method,
			"path", request.URL.Path, "error", internal.Cause)
		problem = InternalProblem()
	}
	if problem.Status >= 500 && internal == nil {
		slog.Warn(problem.Detail, "requestId", id, "method", request.Method, "path", request.URL.Path,
			"status", problem.Status)
	}
	return problem.Model(id)
}

// Model is the problem as huma's error model, for the request id
func (p *Problem) Model(id string) *huma.ErrorModel {
	m := &huma.ErrorModel{Type: errorType + p.Code, Title: p.Title, Status: p.Status, Detail: p.Detail,
		Instance: id}
	fields := make([]string, 0, len(p.Errors))
	for field := range p.Errors {
		fields = append(fields, field)
	}
	sort.Strings(fields)
	for _, field := range fields {
		for _, message := range p.Errors[field] {
			m.Errors = append(m.Errors, &huma.ErrorDetail{Location: Location(field), Message: message})
		}
	}
	return m
}

// Location is where a field of a problem is: a body field unless it says otherwise (query.,
// path., header.); the whole body is body
func Location(field string) string {
	switch {
	case field == "entity" || field == "body":
		return "body"
	case strings.HasPrefix(field, "body.") || strings.HasPrefix(field, "query.") ||
		strings.HasPrefix(field, "path.") || strings.HasPrefix(field, "header."):
		return field
	}
	return "body." + field
}

// requiredSuffix ends the message of a required property (validation.MsgExpectedRequiredProperty)
const requiredSuffix = " é obrigatório"

// The codes of the errors of huma itself, by status
var humaCodes = map[int]string{400: "bad_request", 404: "not_found", 406: "not_acceptable", 413: "payload_too_large",
	415: "unsupported_media_type", 422: "validation_error", 500: "internal_error"}

func init() {
	defaultError := huma.NewError
	huma.NewErrorWithContext = func(ctx huma.Context, status int, message string, errs ...error) huma.StatusError {
		c := humaecho.Unwrap(ctx)
		// The error of a handler (huma sends it as 500) or of the session: the problem it is
		var problem *Problem
		if len(errs) == 1 && (status == http.StatusInternalServerError || errors.As(errs[0], &problem)) {
			if _, detail := errs[0].(huma.ErrorDetailer); !detail {
				m := ErrorModel(c, errs[0])
				if m.Status == http.StatusServiceUnavailable {
					ctx.SetHeader("Retry-After", "1")
				}
				return m
			}
		}
		// The errors of huma: the request does not match the operation
		m := defaultError(status, message, errs...).(*huma.ErrorModel)
		// A required property huma reports at its object: at the property itself, so a form
		// shows it next to the field
		for _, detail := range m.Errors {
			if detail == nil {
				continue
			}
			if name, ok := strings.CutSuffix(detail.Message, requiredSuffix); ok && !strings.Contains(name, " ") {
				detail.Location, detail.Message, detail.Value = detail.Location+"."+name, "é obrigatório", nil
			}
			// The object of a field not expected is the whole body: the location says it
			switch detail.Message {
			case validation.MsgUnexpectedProperty:
				detail.Value = nil
			case "unknown query parameter":
				detail.Message = "parâmetro não esperado"
			}
		}
		code := humaCodes[m.Status]
		if code == "" {
			code = strings.ReplaceAll(strings.ToLower(http.StatusText(m.Status)), " ", "_")
		}
		id, _ := c.Get("requestId").(string)
		m.Type, m.Instance = errorType+code, id
		if p := OfStatus(m.Status); p != nil && m.Status != 422 {
			m.Title = p.Title
		}
		switch {
		case m.Status == 422:
			m.Title, m.Detail = "Dados inválidos", "Um ou mais campos são inválidos."
		case m.Status == 400 && message == "request body is required":
			m.Title, m.Detail = "Requisição inválida", "O corpo da requisição é obrigatório."
		case m.Status == 400:
			m.Title, m.Detail = "Requisição inválida", "JSON inválido."
			if len(m.Errors) > 0 && m.Errors[0] != nil {
				m.Detail = "JSON inválido: " + m.Errors[0].Message
			}
		case m.Status == 415:
			m.Detail = "Envie o corpo como application/json."
		}
		return m
	}
}
