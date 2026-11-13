package core

import (
	"io"
	"net/http/httptest"
	"testing"

	"github.com/gofiber/fiber/v3"
)

// The parameter routes registered first do not take the static paths registered after them
func TestTheStaticSegmentsGoBeforeTheParameters(t *testing.T) {
	r := NewRouter()
	g := r.Group("/v1/products")
	answer := func(name string) fiber.Handler {
		return func(c fiber.Ctx) error { return c.SendString(name + c.Params("id") + c.Params("imageId")) }
	}
	g.GET("/:id", answer("one:"))
	g.DELETE("/:id/images/:imageId", answer("image:"))
	g.GET("/:id/images", answer("gallery:"))
	g.GET("/lookup", answer("lookup"))
	g.GET("/count", answer("count"))
	g.DELETE("/:id/images/order", answer("never"))
	g.PUT("/:id/images/order", answer("order:"))
	app := fiber.New(fiber.Config{StrictRouting: true, CaseSensitive: true})
	r.Mount(app)
	for _, c := range []struct{ method, path, want string }{
		{"GET", "/v1/products/lookup", "lookup"},
		{"GET", "/v1/products/count", "count"},
		{"GET", "/v1/products/7", "one:7"},
		{"GET", "/v1/products/7/images", "gallery:7"},
		{"PUT", "/v1/products/7/images/order", "order:7"},
		{"DELETE", "/v1/products/7/images/9", "image:79"},
	} {
		response, err := app.Test(httptest.NewRequest(c.method, c.path, nil))
		if err != nil {
			t.Fatal(err)
		}
		body, _ := io.ReadAll(response.Body)
		if string(body) != c.want {
			t.Errorf("%s %s: %q, want %q", c.method, c.path, body, c.want)
		}
	}
}
