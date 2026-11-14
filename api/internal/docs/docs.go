// Package docs is the OpenAPI document (/openapi/v1.json) and the Scalar page that reads it
// (/docs). The document is the contract of this API, written by hand: a change of a route or
// of a field is written in openapi.json too, and tenancy/contract_test.go checks it against
// the routes and the specs of the resources.
package docs

import (
	_ "embed"
	"net/http"

	"github.com/gofiber/fiber/v3"

	"decisao/internal/core"
)

//go:embed openapi.json
var Document []byte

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

// document is the OpenAPI document gzipped once, at the start
var document = core.NewPrecompressed("application/json", Document)

func Routes(e *core.Router) {
	e.GET("/openapi/v1.json", document.Send)
	page := func(c fiber.Ctx) error {
		return core.Blob(c, http.StatusOK, fiber.MIMETextHTMLCharsetUTF8, []byte(scalar))
	}
	e.GET("/docs", page)
	e.GET("/docs/", page)
}
