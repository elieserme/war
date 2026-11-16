// Package docs is the OpenAPI document (/openapi/v1.json) and the Scalar page that reads it
// (/docs). The document is built at the start from the routes (core.Router.OpenAPI): the
// generic CRUD of each Spec describes itself (core/openapi.go), and custom.json, written by
// hand, has the rest: info, the Problem schema, the routes outside the CRUD and what a hook
// adds to the schema of a record. tenancy/contract_test.go checks that every route served is
// documented and back.
package docs

import (
	"bytes"
	_ "embed"
	"encoding/json"
	"html/template"
	"net/http"

	"github.com/gofiber/fiber/v3"

	"decisao/internal/core"
)

// Custom is the part of the document written by hand
//
//go:embed custom.json
var Custom []byte

// customCSS gives Scalar the colors of decisao.net, in its light and dark modes. Scalar adds it
// after its own theme, so these variables win.
const customCSS = `
.light-mode {
  --scalar-color-accent: ` + core.BrandNavy + `;
  --scalar-background-accent: rgba(34, 49, 112, 0.08);
  --scalar-sidebar-color-active: ` + core.BrandNavy + `;
  --scalar-sidebar-item-active-background: rgba(34, 49, 112, 0.08);
}
.dark-mode {
  --scalar-color-accent: ` + core.BrandNavyDark + `;
  --scalar-background-accent: rgba(169, 180, 234, 0.12);
  --scalar-sidebar-color-active: ` + core.BrandNavyDark + `;
  --scalar-sidebar-item-active-background: rgba(169, 180, 234, 0.12);
}
`

// scalar is the page: a bar with the logo of decisao.net above the reference, whose sticky
// parts start below it (--scalar-custom-header-height). The bar follows the mode of Scalar,
// the class light-mode or dark-mode of the body.
var scalar = template.Must(template.New("docs").Parse(`<!doctype html>
<html lang="pt-BR">
<head>
<title>decisao.net API</title>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1" />
<meta name="theme-color" content="#223170" />
<link rel="icon" type="image/svg+xml" href="{{.Favicon}}" />
<style>
  :root { --scalar-custom-header-height: 56px; }
  body { margin: 0; }
  .brand-bar {
    position: sticky; top: 0; z-index: 100; box-sizing: border-box;
    height: 56px; padding: 0 20px; display: flex; align-items: center; gap: 12px;
    font: 500 14px/1 Inter, ui-sans-serif, system-ui, -apple-system, "Segoe UI", Roboto, Arial, sans-serif;
    background: #fff; color: #1a1a1c; border-bottom: 1px solid #e5e7eb;
  }
  .brand-bar a { color: inherit; text-decoration: none; }
  .brand-bar .brand { display: flex; align-items: center; gap: 10px; }
  .brand-bar a:focus-visible { outline: 2px solid #223170; outline-offset: 3px; border-radius: 4px; }
  .brand-logo { display: block; height: 26px; width: auto; }
  .brand-ring { stroke: #223170; }
  .brand-bar .tag { padding: 4px 8px; border-radius: 6px; font-size: 12px; font-weight: 600; background: rgba(34, 49, 112, 0.08); color: #223170; }
  .brand-bar nav { margin-left: auto; display: flex; gap: 18px; }
  .brand-bar nav a { opacity: 0.75; }
  .brand-bar nav a:hover { opacity: 1; }
  .dark-mode .brand-bar { background: #0f0f0f; color: #fcfcfc; border-bottom-color: rgba(255, 255, 255, 0.1); }
  .dark-mode .brand-ring { stroke: #fcfcfc; }
  .dark-mode .brand-bar .tag { background: rgba(169, 180, 234, 0.12); color: #a9b4ea; }
  .dark-mode .brand-bar a:focus-visible { outline-color: #a9b4ea; }
  @media (max-width: 480px) { .brand-bar nav a.site { display: none; } }
</style>
</head>
<body>
<header class="brand-bar">
  <a class="brand" href="/docs" aria-label="decisao.net API">{{.Logo}}<span class="tag">API</span></a>
  <nav><a class="site" href="https://decisao.net">decisao.net</a><a href="/health">Status</a></nav>
</header>
<script id="api-reference" data-url="/openapi/v1.json" data-configuration="{{.Configuration}}"></script>
<script src="https://cdn.jsdelivr.net/npm/@scalar/api-reference@1.25.130"></script>
</body>
</html>
`))

// page is the Scalar page, written once
var page = func() []byte {
	configuration, err := json.Marshal(map[string]any{"customCss": customCSS})
	if err != nil {
		panic(err)
	}
	var b bytes.Buffer
	if err := scalar.Execute(&b, map[string]any{
		"Logo":          core.BrandLogo,
		"Favicon":       core.BrandFavicon,
		"Configuration": string(configuration),
	}); err != nil {
		panic(err)
	}
	return b.Bytes()
}()

// Document is the OpenAPI document of the API, set by Build
var Document []byte

// document is Document gzipped once
var document *core.Precompressed

func Routes(e *core.Router) {
	e.GET("/openapi/v1.json", func(c fiber.Ctx) error { return document.Send(c) })
	docsPage := func(c fiber.Ctx) error {
		return core.Blob(c, http.StatusOK, fiber.MIMETextHTMLCharsetUTF8, page)
	}
	e.GET("/docs", docsPage)
	e.GET("/docs/", docsPage)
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
