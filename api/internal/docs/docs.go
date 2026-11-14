// Package docs is the OpenAPI document (/openapi/v1.json) and the Scalar page that reads it
// (/docs). The document is built at the start from the routes (core.Router.OpenAPI): the
// generic CRUD of each Spec describes itself (core/openapi.go), and custom.json, written by
// hand, has the rest: info, the Problem schema, the routes outside the CRUD and what a hook
// adds to the schema of a record. tenancy/contract_test.go checks that every route served is
// documented and back.
package docs

import (
	_ "embed"
	"net/http"

	"github.com/gofiber/fiber/v3"

	"decisao/internal/core"
)

// Custom is the part of the document written by hand
//
//go:embed custom.json
var Custom []byte

const scalar = `<!doctype html>
<html>
<head>
<title>decisao.net API</title>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1" />
</head>
<body>
<script id="api-reference" data-url="/openapi/v1.json"></script>
<script src="https://cdn.jsdelivr.net/npm/@scalar/api-reference@1.25.130"></script>
</body>
</html>
`

// Document is the OpenAPI document of the API, set by Build
var Document []byte

// document is Document gzipped once
var document *core.Precompressed

func Routes(e *core.Router) {
	e.GET("/openapi/v1.json", func(c fiber.Ctx) error { return document.Send(c) })
	page := func(c fiber.Ctx) error {
		return core.Blob(c, http.StatusOK, fiber.MIMETextHTMLCharsetUTF8, []byte(scalar))
	}
	e.GET("/docs", page)
	e.GET("/docs/", page)
}

// Build makes the document of the routes of r, once they are all registered
func Build(r *core.Router) error {
	doc, err := r.OpenAPI(Custom)
	if err != nil {
		return err
	}
	Document = doc
	document = core.NewPrecompressed("application/json", doc)
	return nil
}
