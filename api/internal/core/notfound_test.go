package core

import (
	"io"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"

	"github.com/gofiber/fiber/v3"
)

func answer(t *testing.T, method, path, accept string) *http.Response {
	t.Helper()
	app := fiber.New(fiber.Config{ErrorHandler: ErrorHandler})
	app.Get("/known", func(c fiber.Ctx) error { return NotFound() })
	request := httptest.NewRequest(method, path, nil)
	if accept != "" {
		request.Header.Set("Accept", accept)
	}
	response, err := app.Test(request)
	if err != nil {
		t.Fatal(err)
	}
	return response
}

func body(t *testing.T, response *http.Response) string {
	t.Helper()
	raw, err := io.ReadAll(response.Body)
	if err != nil {
		t.Fatal(err)
	}
	return string(raw)
}

const browser = "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8"

func TestABrowserGetsThePageOfThe404(t *testing.T) {
	r := answer(t, "GET", "/nada/<script>", browser)
	if r.StatusCode != 404 || !strings.HasPrefix(r.Header.Get("Content-Type"), "text/html") {
		t.Fatalf("%d %s", r.StatusCode, r.Header.Get("Content-Type"))
	}
	body := body(t, r)
	if !strings.Contains(body, "Página não encontrada") || !strings.Contains(body, `href="/docs"`) {
		t.Fatal(body)
	}
	// The address is shown escaped
	if strings.Contains(body, "<script>") || !strings.Contains(body, "/nada/%3Cscript%3E") && !strings.Contains(body, "&lt;script&gt;") {
		t.Fatal("the path is not escaped")
	}
	if head := answer(t, "HEAD", "/nada", browser); head.StatusCode != 404 || head.Body != nil && head.ContentLength > 0 {
		t.Fatalf("HEAD: %d %d bytes", head.StatusCode, head.ContentLength)
	}
}

func TestTheClientsOfTheAPIKeepTheProblem(t *testing.T) {
	for _, c := range []struct{ method, path, accept string }{
		{"GET", "/nada", "application/json"},
		{"GET", "/nada", ""},
		{"POST", "/nada", browser},
		// A record not found by a handler is a problem, also for a browser
		{"GET", "/known", browser},
	} {
		r := answer(t, c.method, c.path, c.accept)
		if r.StatusCode != http.StatusNotFound || r.Header.Get("Content-Type") != "application/problem+json" {
			t.Fatalf("%+v: %d %s", c, r.StatusCode, r.Header.Get("Content-Type"))
		}
	}
}
