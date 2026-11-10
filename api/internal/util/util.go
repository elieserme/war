// Package util is the lookups of public data (04 §13) and the enums of the API with their
// labels. CEP and CNPJ are public, as the signup uses them; cities and banks need a session.
package util

import (
	"strings"

	"github.com/labstack/echo/v5"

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

func Routes(app *core.App, lookups *Lookups, e *echo.Echo) {
	e.GET("/v1/utils/cep/:cep", func(c *echo.Context) error {
		d, ok := core.Digits(c.Param("cep"))
		if !ok || !core.IsValidZipCode(d) {
			return core.Invalid("cep", "CEP deve ter 8 dígitos.")
		}
		found, err := lookups.CEP(c.Request().Context(), d)
		if err != nil {
			return err
		}
		return core.OK(c, found)
	})
	e.GET("/v1/utils/cnpj/:cnpj", func(c *echo.Context) error {
		value := core.NormalizeCNPJ(c.Param("cnpj"))
		if !core.IsValidCNPJ(value) {
			return core.Invalid("cnpj", "CNPJ inválido.")
		}
		found, err := lookups.CNPJ(c.Request().Context(), value)
		if err != nil {
			return err
		}
		return core.OK(c, found)
	})
	e.GET("/v1/utils/ibge/cities", func(c *echo.Context) error {
		if _, err := app.Authenticate(c); err != nil {
			return err
		}
		raw, _ := core.OriginOf(c).Param("state")
		uf := strings.ToUpper(strings.TrimSpace(raw))
		if !core.IsValidState(uf) {
			return core.Invalid("state", "UF inválida.")
		}
		found, err := lookups.Cities(c.Request().Context(), uf)
		if err != nil {
			return err
		}
		return core.OK(c, found)
	})
	e.GET("/v1/utils/banks", func(c *echo.Context) error {
		if _, err := app.Authenticate(c); err != nil {
			return err
		}
		found, err := lookups.Banks(c.Request().Context())
		if err != nil {
			return err
		}
		return core.OK(c, found)
	})
	e.GET("/v1/enums", func(c *echo.Context) error {
		if _, err := app.Authenticate(c); err != nil {
			return err
		}
		return core.OK(c, All())
	})
}
