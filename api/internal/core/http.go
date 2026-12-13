package core

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"log/slog"
	"net"
	"net/http"
	"net/url"
	"reflect"
	"regexp"
	"strconv"
	"strings"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"
)

const errorType = "https://decisao.net/errors/"

var safeID = regexp.MustCompile(`^[A-Za-z0-9._-]{1,64}$`)

func AsProblem(err error, target **Problem) bool { return errors.As(err, target) }

const requestIDKey = "requestId"

// RequestID gives every request an id (02 §3): the client's X-Request-Id when it is a safe
// token, otherwise a new UUID, answered in the X-Request-Id header and in every problem.
// The request runs to its end even if the client goes away: the context of a fiber request
// (c.Context()) is never cancelled, as a query cut halfway would close its connection.
func RequestID(c fiber.Ctx) error {
	id := c.Get("X-Request-Id")
	if !safeID.MatchString(id) {
		id = uuid.NewString()
	}
	c.Locals(requestIDKey, id)
	c.Set("X-Request-Id", id)
	return c.Next()
}

// RequestIDOf is the id of the request; one is made for a request refused before the
// middlewares (a body above the limit)
func RequestIDOf(c fiber.Ctx) string {
	if id, _ := c.Locals(requestIDKey).(string); id != "" {
		return id
	}
	id := uuid.NewString()
	c.Locals(requestIDKey, id)
	c.Set("X-Request-Id", id)
	return id
}

// Domain refuses with 403 a request whose Host is none of the domains (API_DOMAIN), so the
// API answers only by its own name, not by the IP of the server nor a name pointed at it by
// someone else. The health checks are open: the healthcheck of the container calls localhost.
// Without domains, any host passes.
func Domain(domains []string) fiber.Handler {
	allowed := make(map[string]bool, len(domains))
	for _, d := range domains {
		allowed[d] = true
	}
	return func(c fiber.Ctx) error {
		if len(allowed) == 0 {
			return c.Next()
		}
		path := c.Path()
		if path == "/health" || strings.HasPrefix(path, "/health/") {
			return c.Next()
		}
		host := string(c.Request().Host())
		if h, _, err := net.SplitHostPort(host); err == nil {
			host = h
		}
		if !allowed[strings.TrimSuffix(strings.ToLower(host), ".")] {
			return Forbidden("forbidden_host", "Domínio não permitido.")
		}
		return c.Next()
	}
}

// ErrorHandler writes every failure as application/problem+json (02 §8.2), with the request
// id: the problems of the handlers, the conflicts of the database (409 without a body) and
// the answers of the routing and of the server (404, 405, 413); the 404 of the routing asked
// by a browser is a page (notfound.html)
func ErrorHandler(c fiber.Ctx, err error) error {
	id := RequestIDOf(c)
	method, path := c.Method(), c.Path()
	var problem *Problem
	var fiberErr *fiber.Error
	var internal *Internal
	switch {
	case errors.Is(err, ErrConflict):
		return Status(c, http.StatusConflict)
	case errors.As(err, &problem):
	case errors.As(err, &fiberErr):
		// A browser on an address the API does not have: the page of the 404
		if fiberErr.Code == http.StatusNotFound && wantsPage(c) {
			return writeNotFoundPage(c, id)
		}
		if problem = OfStatus(fiberErr.Code); problem == nil {
			if fiberErr.Code >= 500 {
				slog.Error("unexpected failure", "requestId", id, "method", method, "path", path, "error", err)
				problem = InternalProblem()
			} else {
				problem = BadRequest(fiberErr.Message)
			}
		}
	default:
		if !errors.As(err, &internal) {
			internal = &Internal{Cause: err}
		}
		slog.Error("unexpected failure", "requestId", id, "method", method, "path", path, "error", internal.Cause)
		problem = InternalProblem()
	}
	if problem.Status >= 500 && internal == nil {
		slog.Warn(problem.Detail, "requestId", id, "method", method, "path", path, "status", problem.Status)
	}
	body := Obj("type", errorType+problem.Code, "title", problem.Title, "status", problem.Status,
		"code", problem.Code, "detail", problem.Detail)
	if problem.Errors != nil {
		body.Set("errors", problem.Errors)
	}
	body.Set("requestId", id)
	if problem.Status == 503 {
		c.Set("Retry-After", "1")
	}
	return Blob(c, problem.Status, "application/problem+json", Marshal(body))
}

// Body is the JSON body of a request: Present false when it is empty or null
type Body struct {
	Raw     []byte
	Value   any
	Present bool
}

// ReadBody reads the JSON body as the Java API did: 415 for another content type, 400 when
// it does not parse (a body above the limit is refused by the server with 413 before)
func ReadBody(c fiber.Ctx) (Body, error) {
	data := c.Body()
	if len(bytes.TrimSpace(data)) == 0 {
		return Body{}, nil
	}
	kind := strings.ToLower(c.Get(fiber.HeaderContentType))
	if kind != "" && !strings.HasPrefix(kind, "application/json") && !strings.Contains(kind, "+json") {
		return Body{}, UnsupportedMediaType()
	}
	v, err := Decode(data)
	if err != nil {
		return Body{}, BadRequest("JSON inválido: " + err.Error())
	}
	return Body{Raw: data, Value: v, Present: v != nil}, nil
}

// Required is the body, or 422 naming it as the parameter of the Java API
func (b Body) Required(name string) (any, error) {
	if !b.Present {
		return nil, Invalid(name, "não deve ser nulo")
	}
	return b.Value, nil
}

// Parse reads the body into dst (a struct with json tags): 422 when it is absent, 400 when
// a value is of another type
func (b Body) Parse(name string, dst any) error {
	v, err := b.Required(name)
	if err != nil {
		return err
	}
	if len(b.Raw) > 0 {
		return decodeInto(b.Raw, v, dst)
	}
	return Into(v, dst)
}

// ParseOptional reads the body into dst when there is one
func (b Body) ParseOptional(dst any) error {
	if !b.Present {
		return nil
	}
	if len(b.Raw) > 0 {
		return decodeInto(b.Raw, b.Value, dst)
	}
	return Into(b.Value, dst)
}

// Into converts a decoded JSON value into dst; 400 for a value of another type
func Into(v any, dst any) error {
	return decodeInto(Marshal(v), v, dst)
}

func decodeInto(raw []byte, v any, dst any) error {
	if _, ok := v.(map[string]any); !ok && reflect.TypeOf(dst).Elem().Kind() == reflect.Struct {
		return BadRequest("JSON inválido: o corpo deve ser um objeto.")
	}
	dec := json.NewDecoder(bytes.NewReader(raw))
	dec.UseNumber()
	err := dec.Decode(dst)
	var typeErr *json.UnmarshalTypeError
	if errors.As(err, &typeErr) {
		return BadRequest(fmt.Sprintf("JSON inválido: o valor de '%s' deve ser %s.", typeErr.Field, describe(typeErr.Type)))
	}
	if err != nil {
		return BadRequest("JSON inválido: " + err.Error())
	}
	return nil
}

// ReadReason reads a JSON body containing a required non-blank "reason" field (up to maxLen runes).
func ReadReason(c fiber.Ctx, name string, maxLen int) (string, error) {
	body, err := ReadBody(c)
	if err != nil {
		return "", err
	}
	var req struct {
		Reason *string `json:"reason"`
	}
	if err := body.Parse(name, &req); err != nil {
		return "", err
	}
	var errs Errors
	var reason any
	if req.Reason != nil {
		reason = *req.Reason
	}
	Check(&errs, "reason", reason, []Rule{NotBlank, Max(maxLen)})
	if err := errs.Check(); err != nil {
		return "", err
	}
	return strings.TrimSpace(*req.Reason), nil
}

func describe(t reflect.Type) string {
	for t.Kind() == reflect.Pointer {
		t = t.Elem()
	}
	switch t {
	case reflect.TypeOf(uuid.UUID{}):
		return "um UUID"
	case reflect.TypeOf(decimal.Decimal{}):
		return "um número"
	case reflect.TypeOf(Day{}):
		return "uma data (aaaa-mm-dd)"
	case reflect.TypeOf(time.Time{}):
		return "um instante (ISO 8601)"
	}
	switch t.Kind() {
	case reflect.String:
		return "um texto"
	case reflect.Bool:
		return "true ou false"
	case reflect.Int, reflect.Int16, reflect.Int32, reflect.Int64:
		return "um número inteiro"
	case reflect.Float32, reflect.Float64:
		return "um número"
	case reflect.Slice, reflect.Array:
		return "uma lista"
	}
	return "um objeto"
}

// Origin is where the request came to: for the Location of a create and the Link of pages
type Origin struct {
	Scheme, Host, Path string
	// The query parameters, in their order
	Params [][2]string
}

func OriginOf(c fiber.Ctx) Origin {
	header := func(name string) string {
		v, _, _ := strings.Cut(c.Get(name), ",")
		return strings.TrimSpace(v)
	}
	// The forwarded scheme and host only from a trusted proxy: from anyone else they would
	// go into the Location and Link of the answer (API-19)
	o := Origin{Path: c.Path()}
	if fromTrustedProxy(c) {
		o.Scheme, o.Host = header("X-Forwarded-Proto"), header("X-Forwarded-Host")
	}
	if o.Scheme != "http" && o.Scheme != "https" {
		o.Scheme = ""
	}
	if o.Scheme == "" {
		// Without a proxy in front, the scheme of the connection (the API serving TLS itself)
		o.Scheme = "http"
		if c.RequestCtx().IsTLS() {
			o.Scheme = "https"
		}
	}
	if o.Host == "" {
		o.Host = string(c.Request().Host())
	}
	if o.Host == "" {
		o.Host = "localhost"
	}
	for _, part := range strings.Split(string(c.Request().URI().QueryString()), "&") {
		if part == "" {
			continue
		}
		key, value, _ := strings.Cut(part, "=")
		k, err1 := url.QueryUnescape(key)
		v, err2 := url.QueryUnescape(value)
		if err1 != nil || err2 != nil {
			continue
		}
		o.Params = append(o.Params, [2]string{k, v})
	}
	return o
}

func (o Origin) Base() string { return o.Scheme + "://" + o.Host }
func (o Origin) URL() string  { return o.Base() + o.Path }

func (o Origin) Param(name string) (string, bool) {
	for _, p := range o.Params {
		if p[0] == name {
			return p[1], true
		}
	}
	return "", false
}

func (o Origin) Values(name string) []string {
	var list []string
	for _, p := range o.Params {
		if p[0] == name {
			list = append(list, p[1])
		}
	}
	return list
}

func (o Origin) filled(name string) (string, bool) {
	v, ok := o.Param(name)
	return v, ok && strings.TrimSpace(v) != ""
}

// UUIDParam is a UUID parameter; 400 when it is not one
func (o Origin) UUIDParam(name string) (*uuid.UUID, error) {
	text, ok := o.filled(name)
	if !ok {
		return nil, nil
	}
	id, ok := ParseUUID(strings.TrimSpace(text))
	if !ok {
		return nil, BadRequest(fmt.Sprintf("Valor inválido no filtro '%s'.", name))
	}
	return &id, nil
}

// DateParam is a yyyy-MM-dd parameter; 400 when it is not one
func (o Origin) DateParam(name string) (*time.Time, error) {
	text, ok := o.filled(name)
	if !ok {
		return nil, nil
	}
	t, err := time.Parse("2006-01-02", text)
	if err != nil {
		return nil, BadRequest(fmt.Sprintf("Valor inválido no filtro '%s'.", name))
	}
	return &t, nil
}

// Flag is true (in any case) or not
func (o Origin) Flag(name string) bool {
	v, _ := o.Param(name)
	return strings.EqualFold(v, "true")
}

// MaxPageSize is the upper bound for ?size= on paginated endpoints.
const MaxPageSize = 500

// Paging is page (from 0) and size (20, up to MaxPageSize) of a list; 400 when they are not
// numbers or out of range
func Paging(o Origin) (int64, int64, error) {
	read := func(name string, fallback int64) (int64, error) {
		text, ok := o.Param(name)
		if !ok || text == "" {
			return fallback, nil
		}
		n, err := strconv.ParseInt(text, 10, 32)
		if err != nil {
			return 0, BadRequest("page ou size inválido.")
		}
		return n, nil
	}
	page, err := read("page", 0)
	if err != nil {
		return 0, 0, err
	}
	size, err := read("size", 20)
	if err != nil {
		return 0, 0, err
	}
	if page < 0 || size < 1 || size > MaxPageSize {
		return 0, 0, BadRequest("page ou size inválido.")
	}
	return page, size, nil
}

// escape is Uri.EscapeDataString: everything but the unreserved characters
func escape(text string) string {
	var b strings.Builder
	for _, c := range []byte(text) {
		if c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z' || c >= '0' && c <= '9' || strings.IndexByte("-_.~", c) >= 0 {
			b.WriteByte(c)
		} else {
			fmt.Fprintf(&b, "%%%02X", c)
		}
	}
	return b.String()
}

func link(o Origin, page, size int64, rel string) string {
	var q strings.Builder
	for _, p := range o.Params {
		if p[0] == "page" || p[0] == "size" {
			continue
		}
		if q.Len() == 0 {
			q.WriteByte('?')
		} else {
			q.WriteByte('&')
		}
		q.WriteString(escape(p[0]) + "=" + escape(p[1]))
	}
	if q.Len() == 0 {
		q.WriteByte('?')
	} else {
		q.WriteByte('&')
	}
	fmt.Fprintf(&q, "page=%d&size=%d", page, size)
	return fmt.Sprintf("<%s%s>; rel=\"%s\"", o.URL(), q.String(), rel)
}

// Page answers a page of a list: X-Total-Count with the number of matching rows, and Link
// with the first, last, previous and next pages
func Page(c fiber.Ctx, o Origin, items []any, page, size, total int64) error {
	last := max((total-1)/size, 0)
	links := []string{link(o, 0, size, "first"), link(o, last, size, "last")}
	if page > 0 {
		links = append(links, link(o, min(page-1, last), size, "previous"))
	}
	if page < last {
		links = append(links, link(o, page+1, size, "next"))
	}
	c.Set("Link", strings.Join(links, ", "))
	c.Set("X-Total-Count", strconv.FormatInt(total, 10))
	if items == nil {
		items = []any{}
	}
	return OK(c, items)
}

// PathID is an id of the path; 400 when it is not a UUID
func PathID(c fiber.Ctx, name string) (uuid.UUID, error) {
	id, err := uuid.Parse(c.Params(name))
	if err != nil {
		return uuid.UUID{}, BadRequest("Parâmetro inválido no caminho.")
	}
	return id, nil
}

// Blob answers body with the status and content type
func Blob(c fiber.Ctx, status int, contentType string, body []byte) error {
	c.Set(fiber.HeaderContentType, contentType)
	return c.Status(status).Send(body)
}

func JSONStatus(c fiber.Ctx, status int, v any) error {
	if list, ok := v.([]any); ok && list == nil {
		v = []any{}
	}
	return Blob(c, status, "application/json", Marshal(v))
}

func OK(c fiber.Ctx, v any) error { return JSONStatus(c, http.StatusOK, v) }

func Created(c fiber.Ctx, v any, location string) error {
	c.Set("Location", location)
	return JSONStatus(c, http.StatusCreated, v)
}

func NoContent(c fiber.Ctx) error { return Status(c, http.StatusNoContent) }

// Status answers the status without a body (fiber's SendStatus writes the text of the status
// as the body)
func Status(c fiber.Ctx, status int) error {
	c.Response().ResetBody()
	c.Status(status)
	return nil
}
