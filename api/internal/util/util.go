// Package util is the lookups of public data (04 §13) and the enums of the API with their
// labels. CEP and CNPJ are public, as the signup uses them; cities and banks need a session.
package util

import (
	"context"
	"strings"

	"github.com/danielgtaylor/huma/v2"

	"decisao/internal/core"
)

// Label is the pt-BR label of a value of an enum, or the value itself
func Label(name, value string) string {
	for _, e := range Enums {
		if e.Name == name {
			for _, o := range e.Options {
				if o.Value == value {
					return o.Label
				}
			}
		}
	}
	return value
}

// All is GET /v1/enums: {name: [{value, label}]}
func All() *core.Object {
	o := core.NewObject()
	for _, e := range Enums {
		list := []any{}
		for _, option := range e.Options {
			list = append(list, core.Obj("value", option.Value, "label", option.Label))
		}
		o.Set(e.Name, list)
	}
	return o
}

// AllOptions is GET /v1/enums: the options of each enum, by its name
func AllOptions() map[string][]Option {
	out := make(map[string][]Option, len(Enums))
	for _, e := range Enums {
		out[e.Name] = e.Options
	}
	return out
}

type cepInput struct {
	CEP string `path:"cep" doc:"CEP, com ou sem hífen" example:"01310-100" pattern:"^[0-9]{5}-?[0-9]{3}$" patternDescription:"um CEP de 8 dígitos"`
}

type cnpjInput struct {
	CNPJ string `path:"cnpj" doc:"CNPJ, com ou sem pontuação; também o alfanumérico" example:"19131243000197"`
}

// Resolve checks the digits of the CNPJ, which the schema cannot
func (i *cnpjInput) Resolve(huma.Context) []error {
	i.CNPJ = core.NormalizeCNPJ(i.CNPJ)
	if !core.IsValidCNPJ(i.CNPJ) {
		return []error{core.FieldError("path.cnpj", "CNPJ inválido.", i.CNPJ)}
	}
	return nil
}

type citiesInput struct {
	State string `query:"state" required:"true" doc:"UF, em maiúsculas ou minúsculas" example:"SP"`
}

// Resolve takes the state in any case
func (i *citiesInput) Resolve(huma.Context) []error {
	i.State = strings.ToUpper(strings.TrimSpace(i.State))
	if !core.IsValidState(i.State) {
		return []error{core.FieldError("query.state", "UF inválida.", i.State)}
	}
	return nil
}

type body[T any] struct{ Body T }

func Routes(lookups *Lookups, api huma.API) {
	doc := func(id, summary, description string) func(*huma.Operation) {
		return func(o *huma.Operation) {
			o.OperationID, o.Summary, o.Description, o.Tags = id, summary, description, []string{"Consultas"}
		}
	}
	huma.Get(api, "/v1/utils/cep/{cep}", func(ctx context.Context, in *cepInput) (*body[*Address], error) {
		found, err := lookups.CEP(ctx, strings.ReplaceAll(in.CEP, "-", ""))
		if err != nil {
			return nil, err
		}
		return &body[*Address]{found}, nil
	}, doc("lookup-cep", "Endereço de um CEP",
		"BrasilAPI, ou ViaCEP quando a BrasilAPI falha; guardado por 30 dias. Público, como o signup usa."),
		core.Answers(404, 503))
	huma.Get(api, "/v1/utils/cnpj/{cnpj}", func(ctx context.Context, in *cnpjInput) (*body[*Company], error) {
		found, err := lookups.CNPJ(ctx, in.CNPJ)
		if err != nil {
			return nil, err
		}
		return &body[*Company]{found}, nil
	}, doc("lookup-cnpj", "Dados de um CNPJ", "BrasilAPI; guardado por 7 dias. Público, como o signup usa."),
		core.Answers(404, 503))
	huma.Get(api, "/v1/utils/ibge/cities", func(ctx context.Context, in *citiesInput) (*body[[]City], error) {
		found, err := lookups.Cities(ctx, in.State)
		if err != nil {
			return nil, err
		}
		return &body[[]City]{found}, nil
	}, doc("list-cities", "Municípios de uma UF", "IBGE, por nome; guardados por 30 dias."),
		core.Auth(""), core.Answers(503))
	huma.Get(api, "/v1/utils/banks", func(ctx context.Context, _ *struct{}) (*body[[]Bank], error) {
		found, err := lookups.Banks(ctx)
		if err != nil {
			return nil, err
		}
		return &body[[]Bank]{found}, nil
	}, doc("list-banks", "Bancos com código COMPE", "BrasilAPI, por código; guardados por 30 dias."),
		core.Auth(""), core.Answers(503))
	huma.Get(api, "/v1/enums", func(context.Context, *struct{}) (*body[map[string][]Option], error) {
		return &body[map[string][]Option]{AllOptions()}, nil
	}, doc("list-enums", "Enums da API com os rótulos pt-BR", ""), core.Auth(""))
}
