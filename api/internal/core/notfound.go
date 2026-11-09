package core

import (
	"bytes"
	_ "embed"
	"html/template"
	"net/http"
	"strings"

	"github.com/labstack/echo/v5"
)

//go:embed notfound.html
var notFoundHTML string

var notFoundPage = template.Must(template.New("notfound").Parse(notFoundHTML))

// wantsPage is a browser opening an address (GET or HEAD asking for text/html): it gets the
// page of the 404 instead of the problem. The clients of the API ask for JSON and keep it.
func wantsPage(request *http.Request) bool {
	if request.Method != http.MethodGet && request.Method != http.MethodHead {
		return false
	}
	return strings.Contains(request.Header.Get(echo.HeaderAccept), echo.MIMETextHTML)
}

// writeNotFoundPage answers the 404 of the routing as an HTML page: the address, the links
// to the documentation and to the health, and the request id
func writeNotFoundPage(c *echo.Context, requestID string) {
	var page bytes.Buffer
	notFoundPage.Execute(&page, map[string]string{"Path": c.Request().URL.Path, "RequestID": requestID})
	header := c.Response().Header()
	header.Set(echo.HeaderContentType, echo.MIMETextHTMLCharsetUTF8)
	header.Set("Cache-Control", "no-store")
	c.Response().WriteHeader(http.StatusNotFound)
	if c.Request().Method != http.MethodHead {
		c.Response().Write(page.Bytes())
	}
}
