// Package docs is the OpenAPI document (/openapi/v1.json) and the Scalar page that reads it
// (/docs). The document is the contract of the Rust API (../backend), which this API
// implements: generated there with
//
//	cargo run --example openapi > ../api/internal/docs/openapi.json
//
// and checked against the specs and the routes of this API by its tests.
package docs

import (
	_ "embed"
	"net/http"

	"github.com/labstack/echo/v4"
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

func Routes(e *echo.Echo) {
	e.GET("/openapi/v1.json", func(c echo.Context) error {
		return c.Blob(http.StatusOK, "application/json", Document)
	})
	page := func(c echo.Context) error { return c.HTML(http.StatusOK, scalar) }
	e.GET("/docs", page)
	e.GET("/docs/", page)
}
