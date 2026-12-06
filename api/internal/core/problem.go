package core

import (
	"context"
	"errors"
	"fmt"
	"net/http"
	"sort"
	"strings"

	"github.com/jackc/pgx/v5"
	"github.com/jackc/pgx/v5/pgconn"
)

// Problem is a failure answered as application/problem+json (02 §8.2). Code is the stable
// identifier clients switch on; Detail is for people. The body, with the request id, is
// written by the error handler of the server.
type Problem struct {
	Status int
	Code   string
	Title  string
	Detail string
	Errors map[string][]string
}

func (p *Problem) Error() string { return fmt.Sprintf("%d %s: %s", p.Status, p.Code, p.Detail) }

// ErrConflict is a constraint violation of the database: 409 without a body
var ErrConflict = errors.New("conflict")

// Internal is an unexpected failure: 500, logged with its cause
type Internal struct{ Cause error }

func (e *Internal) Error() string { return e.Cause.Error() }
func (e *Internal) Unwrap() error { return e.Cause }

func Internalf(format string, args ...any) error {
	return &Internal{Cause: fmt.Errorf(format, args...)}
}

func NewProblem(status int, code, title, detail string) *Problem {
	return &Problem{Status: status, Code: code, Title: title, Detail: detail}
}

func Validation(fields map[string][]string) *Problem {
	for _, messages := range fields {
		sort.Strings(messages)
	}
	return &Problem{Status: 422, Code: "validation_error", Title: "Dados inválidos",
		Detail: "Um ou mais campos são inválidos.", Errors: fields}
}

func Invalid(field, message string) *Problem {
	return Validation(map[string][]string{field: {message}})
}

func Unauthorized(code, detail string) *Problem {
	return NewProblem(401, code, "Não autenticado", detail)
}

func Forbidden(code, detail string) *Problem {
	return NewProblem(403, code, "Acesso negado", detail)
}

func NotFound() *Problem {
	return NewProblem(404, "not_found", "Não encontrado", "Registro não encontrado.")
}

func NotFoundBecause(detail string) *Problem {
	return NewProblem(404, "not_found", "Não encontrado", detail)
}

func Conflict(code, detail string) *Problem { return NewProblem(409, code, "Conflito", detail) }

func BadRequest(detail string) *Problem {
	return NewProblem(400, "bad_request", "Requisição inválida", detail)
}

func UnsupportedMediaType() *Problem {
	return NewProblem(415, "unsupported_media_type", "Tipo de conteúdo não suportado",
		"Tipo de conteúdo não suportado nesta rota.")
}

func TooLarge() *Problem {
	return NewProblem(413, "payload_too_large", "Requisição muito grande",
		"O corpo da requisição excede o limite.")
}

func TooManyRequests() *Problem {
	return NewProblem(429, "rate_limited", "Muitas tentativas",
		"Aguarde alguns instantes antes de tentar novamente.")
}

func Unavailable() *Problem {
	return NewProblem(503, "service_unavailable", "Serviço indisponível",
		"A API está ocupada; tente de novo em instantes.")
}

func InternalProblem() *Problem {
	return NewProblem(500, "internal_error", "Erro interno",
		"Erro inesperado. Informe o requestId ao suporte.")
}

// InvalidReference is 422: an id of the body that does not exist in the company
func InvalidReference(field string) *Problem {
	return &Problem{Status: 422, Code: "invalid_reference", Title: "Referência inválida",
		Detail: "Um ou mais registros informados não existem.",
		Errors: map[string][]string{field: {"Registro não encontrado."}}}
}

// OfStatus is the problem of a status the routing answers without a body
func OfStatus(status int) *Problem {
	switch status {
	case 401:
		return Unauthorized("unauthorized", "Autenticação necessária.")
	case 404:
		return NotFound()
	case 405:
		return NewProblem(405, "method_not_allowed", "Método não permitido", "Método não permitido nesta rota.")
	case 406:
		return NewProblem(406, "not_acceptable", "Formato não aceito", "A API responde em application/json.")
	case 408:
		return NewProblem(408, "request_timeout", "Tempo esgotado", "A requisição não chegou inteira a tempo.")
	case 413:
		return TooLarge()
	case 415:
		return UnsupportedMediaType()
	case 431:
		return NewProblem(431, "header_too_large", "Cabeçalhos grandes demais", "Os cabeçalhos da requisição passam do limite.")
	}
	return nil
}

// DB maps an error of the database: a constraint violation (SQLSTATE 23*) is a conflict, a
// pool that gave no connection in time is 503, anything else is internal
func DBErr(err error) error {
	if err == nil {
		return nil
	}
	var problem *Problem
	if errors.As(err, &problem) || errors.Is(err, ErrConflict) {
		return err
	}
	var internal *Internal
	if errors.As(err, &internal) {
		return err
	}
	var pgErr *pgconn.PgError
	if errors.As(err, &pgErr) && strings.HasPrefix(pgErr.Code, "23") {
		return ErrConflict
	}
	if errors.Is(err, context.DeadlineExceeded) || errors.Is(err, ErrPoolTimeout) {
		return Unavailable()
	}
	return &Internal{Cause: fmt.Errorf("database: %w", err)}
}

// ErrPoolTimeout is a connection the pool did not give within DATABASE_ACQUISITION_TIMEOUT
var ErrPoolTimeout = errors.New("pool timed out")

// IsNoRows tells a query that found nothing
func IsNoRows(err error) bool { return errors.Is(err, pgx.ErrNoRows) }

// Errors collects the messages of a body by field (its path)
type Errors struct{ fields map[string][]string }

func (e *Errors) Add(field, message string) {
	if e.fields == nil {
		e.fields = map[string][]string{}
	}
	e.fields[field] = append(e.fields[field], message)
}

func (e *Errors) Has(field string) bool { _, ok := e.fields[field]; return ok }

func (e *Errors) Empty() bool { return len(e.fields) == 0 }

// Check is nil without messages, else 422 validation_error with them
func (e *Errors) Check() error {
	if len(e.fields) == 0 {
		return nil
	}
	return Validation(e.fields)
}

// StatusText of a status, for logs
func StatusText(status int) string { return http.StatusText(status) }
