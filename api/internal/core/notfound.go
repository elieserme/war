package core

import (
	"bytes"
	_ "embed"
	"html/template"
	"net/http"
	"strings"

	"github.com/gofiber/fiber/v3"
)

//go:embed notfound.html
var notFoundHTML string

var notFoundPage = template.Must(template.New("notfound").Parse(notFoundHTML))

// wantsPage is a browser opening an address (GET or HEAD asking for text/html): it gets the
// page of the 404 instead of the problem. The clients of the API ask for JSON and keep it.
func wantsPage(c fiber.Ctx) bool {
	if method := c.Method(); method != http.MethodGet && method != http.MethodHead {
		return false
	}
	return strings.Contains(c.Get(fiber.HeaderAccept), fiber.MIMETextHTML)
}

// writeNotFoundPage answers the 404 of the routing as an HTML page: the address, the links
// to the documentation and to the health, and the request id
func writeNotFoundPage(c fiber.Ctx, requestID string) error {
	var page bytes.Buffer
	notFoundPage.Execute(&page, map[string]any{"Path": c.Path(), "RequestID": requestID, "Logo": BrandLogo, "Favicon": BrandFavicon})
	c.Set("Cache-Control", "no-store")
	// The server leaves out the body of a HEAD
	return Blob(c, http.StatusNotFound, fiber.MIMETextHTMLCharsetUTF8, page.Bytes())
}
