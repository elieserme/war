package contracts

import (
	"github.com/gofiber/fiber/v3"

	"decisao/internal/core"
)

// defaults are the texts of the platform and the fields of each kind, for the editor
func defaults(app *core.App) fiber.Handler {
	return func(c fiber.Ctx) error {
		if _, _, err := app.Start(c, Template.Action("read")); err != nil {
			return err
		}
		list := []any{}
		for _, d := range Defaults {
			fields := []any{}
			for _, f := range FieldsOf(d.Kind) {
				fields = append(fields, core.Obj("key", f.Key, "label", f.Label, "example", f.Example))
			}
			list = append(list, core.Obj("kind", d.Kind, "name", d.Name, "body", d.Body, "fields", fields))
		}
		return core.OK(c, list)
	}
}

var defaultsDoc = core.Doc{
	Op: core.JSONObject{
		"tags":        []any{"ContractTemplate"},
		"summary":     "Os contratos padrão e os campos de cada tipo",
		"description": "O texto da plataforma de cada tipo (sale e service_order), usado enquanto a empresa não personaliza o seu, e os campos que o texto aceita ({{cliente.nome}}...), com um exemplo para a pré-visualização.",
		"security":    []any{core.JSONObject{"Bearer": []any{}}},
		"responses": core.JSONObject{
			"200": core.JSONObject{"description": "Um por tipo", "content": core.JSONObject{"application/json": core.JSONObject{
				"schema": core.JSONObject{"type": "array", "items": core.JSONObject{"$ref": "#/components/schemas/ContractTemplateDefault"}}}}},
			"401": problem("Autenticação necessária"),
			"403": problem("Sem a permissão"),
		},
	},
	Schemas: map[string]core.JSONObject{
		"ContractTemplateDefault": {
			"type": "object",
			"properties": core.JSONObject{
				"kind": core.JSONObject{"type": "string", "enum": []any{Sale, ServiceOrder}},
				"name": core.JSONObject{"type": "string"},
				"body": core.JSONObject{"type": "string"},
				"fields": core.JSONObject{"type": "array", "items": core.JSONObject{
					"type": "object",
					"properties": core.JSONObject{
						"key":     core.JSONObject{"type": "string"},
						"label":   core.JSONObject{"type": "string"},
						"example": core.JSONObject{"type": "string"},
					},
					"required": []any{"key", "label", "example"},
				}},
			},
			"required": []any{"kind", "name", "body", "fields"},
		},
	},
}

func problem(description string) core.JSONObject {
	return core.JSONObject{"description": description, "content": core.JSONObject{"application/problem+json": core.JSONObject{
		"schema": core.JSONObject{"$ref": "#/components/schemas/Problem"}}}}
}

func Routes(app *core.App, e *core.Router) {
	g := e.Group("/v1/contract-templates")
	g.GET("/defaults", defaults(app))
	g.Document("GET", "/defaults", defaultsDoc)
	core.Routes(app, g, &Template)
}
