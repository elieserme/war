package core

import (
	"io"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"

	"github.com/gofiber/fiber/v3"
)

func answer(t *testing.T, method, path, accept string) *httptest.ResponseRecorder {
	t.Helper()
	app := fiber.New(fiber.Config{ErrorHandler: ErrorHandler, StrictRouting: true, CaseSensitive: true})
	app.Get("/known", func(c fiber.Ctx) error { return NotFound() })
	request := httptest.NewRequest(method, path, nil)
	if accept != "" {
		request.Header.Set("Accept", accept)
	}
	response, err := app.Test(request)
	if err != nil {
		t.Fatal(err)
	}
	defer response.Body.Close()
	recorder := httptest.NewRecorder()
	for name, values := range response.Header {
		recorder.Header()[name] = values
	}
	recorder.WriteHeader(response.StatusCode)
	io.Copy(recorder, response.Body)
	return recorder
}

const browser = "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8"

func TestABrowserGetsThePageOfThe404(t *testing.T) {
	r := answer(t, "GET", "/nada/<script>", browser)
	if r.Code != 404 || !strings.HasPrefix(r.Header().Get("Content-Type"), "text/html") {
		t.Fatalf("%d %s", r.Code, r.Header().Get("Content-Type"))
	}
	body := r.Body.String()
	if !strings.Contains(body, "Página não encontrada") || !strings.Contains(body, `href="/docs"`) {
		t.Fatal(body)
	}
	// The address is shown escaped
	if strings.Contains(body, "<script>") || !strings.Contains(body, "/nada/%3Cscript%3E") && !strings.Contains(body, "&lt;script&gt;") {
		t.Fatal("the path is not escaped")
	}
	if head := answer(t, "HEAD", "/nada", browser); head.Code != 404 || head.Body.Len() != 0 {
		t.Fatalf("HEAD: %d %d bytes", head.Code, head.Body.Len())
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
		if r.Code != http.StatusNotFound || r.Header().Get("Content-Type") != "application/problem+json" {
			t.Fatalf("%+v: %d %s", c, r.Code, r.Header().Get("Content-Type"))
		}
	}
}
