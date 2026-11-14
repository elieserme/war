package core

import (
	"slices"
	"strings"

	"github.com/gofiber/fiber/v3"
)

// Router collects the routes of the modules and mounts them on fiber in the order of their
// specificity. Fiber matches the routes in the order they are registered, so a GET /:id
// registered before a GET /lookup would take "lookup" as an id; the modules register their
// routes in any order (the generic CRUD of a Spec first, its extra actions after) and Mount
// puts, at the first segment where two paths differ in kind, the static segment before the
// parameter, as a router by priority does.
type Router struct {
	prefix string
	routes *[]route
}

type route struct {
	method, path string
	handler      fiber.Handler
	// The OpenAPI operation of the route, when it carries its own (openapi.go)
	doc *Doc
}

func NewRouter() *Router { return &Router{routes: &[]route{}} }

// Group is a router of the paths under prefix
func (r *Router) Group(prefix string) *Router {
	return &Router{prefix: r.prefix + prefix, routes: r.routes}
}

func (r *Router) add(method, path string, h fiber.Handler) {
	*r.routes = append(*r.routes, route{method: method, path: r.prefix + path, handler: h})
}

func (r *Router) GET(path string, h fiber.Handler)    { r.add(fiber.MethodGet, path, h) }
func (r *Router) POST(path string, h fiber.Handler)   { r.add(fiber.MethodPost, path, h) }
func (r *Router) PUT(path string, h fiber.Handler)    { r.add(fiber.MethodPut, path, h) }
func (r *Router) PATCH(path string, h fiber.Handler)  { r.add(fiber.MethodPatch, path, h) }
func (r *Router) DELETE(path string, h fiber.Handler) { r.add(fiber.MethodDelete, path, h) }

// Mount registers the routes on app, the static segments before the parameters
func (r *Router) Mount(app *fiber.App) {
	routes := slices.Clone(*r.routes)
	slices.SortStableFunc(routes, func(a, b route) int { return slices.Compare(kinds(a.path), kinds(b.path)) })
	for _, rt := range routes {
		app.Add([]string{rt.method}, rt.path, rt.handler)
	}
}

// kinds is the kind of each segment of a path: 0 static, 1 a parameter. Two paths that can
// match the same request have equal static text before their first difference of kind, so
// comparing these lists orders the static one first; paths that cannot overlap keep any order.
func kinds(path string) []int {
	segments := strings.Split(strings.Trim(path, "/"), "/")
	out := make([]int, len(segments))
	for i, s := range segments {
		if strings.HasPrefix(s, ":") || strings.HasPrefix(s, "*") || strings.HasPrefix(s, "+") {
			out[i] = 1
		}
	}
	return out
}
