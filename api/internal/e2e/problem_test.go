package e2e_test

// Every failure is application/problem+json with the request id (02 §8.2)

import (
	"context"
	"strings"
	"testing"

	"github.com/google/uuid"
)

func isUUID(text string) bool {
	_, err := uuid.Parse(text)
	return err == nil && len(text) == 36
}

func TestTooLargeBodies(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja A")
	big := `{"name":"` + strings.Repeat("a", 12*1024*1024) + `"}`
	api.send("POST", "/v1/colors", rawJSON(big), owner.Access).Problem(413, "payload_too_large")
	// Between the upload limit (10 MB) and the body limit (11 MB): the 413 of the image
	upload := api.send("PUT", "/v1/auth/me/avatar", fileForm(make([]byte, 10*1024*1024+512*1024), "g.png", "image/png"),
		owner.Access).Problem(413, "payload_too_large")
	truth(t, strings.Contains(s(t, upload, "detail"), "10 MB"), jsonOf(upload))
}

func TestEveryResponseHasARequestID(t *testing.T) {
	api := start(t)
	reply := api.get("/health", nil)
	eq(t, reply.Status, 200)
	truth(t, isUUID(reply.Header.Get("X-Request-Id")), reply.Header)
	// The client's id is kept when it is a safe token, and replaced when it is not
	reply = api.send("GET", "/health", nil, "", "X-Request-Id", "pedido-42.a_b")
	eq(t, reply.Header.Get("X-Request-Id"), "pedido-42.a_b")
	reply = api.send("GET", "/health", nil, "", "X-Request-Id", "bad id")
	truth(t, isUUID(reply.Header.Get("X-Request-Id")), reply.Header)
}

func TestTheProblemCarriesTheRequestIDOfTheHeader(t *testing.T) {
	api := start(t)
	reply := api.send("GET", "/v1/colors", nil, "", "X-Request-Id", "rastreio-1")
	body := reply.Problem(401, "unauthorized")
	eq(t, reply.Header.Get("X-Request-Id"), "rastreio-1")
	eq(t, s(t, body, "type"), "https://decisao.net/errors/unauthorized")
}

func TestNotFound(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja A")
	api.get("/v1/nada", owner).Problem(404, "not_found")
	api.get("/v1/colors/"+uuidV7(), owner).Problem(404, "not_found")
	api.delete("/v1/colors/"+uuidV7(), owner).Problem(404, "not_found")
	api.get("/nada", nil).Problem(404, "not_found")
}

func TestABrowserGetsThePageOfThe404(t *testing.T) {
	api := start(t)
	html := "text/html,application/xhtml+xml;q=0.9,*/*;q=0.8"
	reply := api.send("GET", "/nada/<b>", nil, "", "X-Request-Id", "abc-123", "Accept", html)
	eq(t, reply.Status, 404)
	truth(t, strings.HasPrefix(reply.Header.Get("Content-Type"), "text/html"), reply.Header)
	eq(t, reply.Header.Get("Cache-Control"), "no-store")
	eq(t, reply.Header.Get("X-Request-Id"), "abc-123")
	text := reply.Text()
	truth(t, strings.Contains(text, "Página não encontrada"), text)
	truth(t, strings.Contains(text, "<code>abc-123</code>"), text)
	// The address goes escaped into the page
	truth(t, strings.Contains(text, "/nada/%3Cb%3E") || strings.Contains(text, "&lt;b&gt;"), text)
	truth(t, !strings.Contains(text, "<b>"), text)
	// HEAD: the same answer without the page; an API client keeps the problem
	head := api.send("HEAD", "/nada", nil, "", "Accept", html)
	eq(t, head.Status, 404)
	eq(t, len(head.Body), 0)
	api.send("GET", "/nada", nil, "", "Accept", "application/json").Problem(404, "not_found")
	api.send("POST", "/nada", nil, "", "Accept", html).Problem(404, "not_found")
}

func TestBadRequests(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	// The id of the path is a UUID, checked by its schema
	api.get("/v1/colors/abc", o).Invalid("id")
	api.get("/v1/users/abc", o).Problem(400, "bad_request")
	truth(t, strings.Contains(s(t, api.get("/v1/colors?sort=nope", o).Problem(400, "bad_request"), "detail"), "nope"))
	truth(t, strings.Contains(s(t, api.get("/v1/colors?nope=1", o).Problem(400, "bad_request"), "detail"), "nope"))
	api.get("/v1/colors?page=-1", o).Invalid("page")
	// An operation takes only the query parameters it declares
	api.get("/v1/stock/balances?nope=1", o).Invalid("nope")
	truth(t, strings.Contains(s(t, api.send("POST", "/v1/colors", rawJSON("{bad json"), o.Access).Problem(400, "bad_request"), "detail"), "JSON"))
	// A value of another type is checked by the schema
	api.send("POST", "/v1/colors", rawJSON(`{"name": [1]}`), o.Access).Invalid("name")
	// Only UUID v7 ids are taken
	v4 := uuid.NewString()
	body := api.send("PUT", "/v1/colors/"+v4, rawJSON(`{"name": "x"}`), o.Access).Problem(400, "bad_request")
	truth(t, strings.Contains(s(t, body, "detail"), "version 7"), jsonOf(body))
	body = api.post("/v1/colors", M{"id": v4, "name": "x"}, o).Problem(400, "bad_request")
	truth(t, strings.Contains(s(t, body, "detail"), "version 7"), jsonOf(body))
	// A missing body
	api.send("POST", "/v1/colors", nil, o.Access).Problem(400, "bad_request")
}

func TestWrongMethodOrType(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja A")
	api.delete("/v1/colors", owner).Problem(405, "method_not_allowed")
	api.send("POST", "/v1/colors", form{contentType: "text/plain", data: []byte("x")}, owner.Access).
		Problem(415, "unsupported_media_type")
}

func TestADatabaseWithoutFreeConnectionsAnswers503(t *testing.T) {
	api := start(t, "DATABASE_MAX_CONNECTIONS", "1", "DATABASE_ACQUISITION_TIMEOUT", "1S")
	// Every request works with one connection: none holds one while it asks for another
	owner := api.signup("Loja A")
	api.create(owner, "/v1/colors", M{"name": "red"})
	api.put("/v1/colors/"+uuidV7(), M{"name": "blue"}, owner).Expect(201)
	api.get("/v1/auth/me", owner).Expect(200)
	// Something holds the one connection of the pool
	held, err := api.app.DB.Pool.Acquire(context.Background())
	if err != nil {
		t.Fatal(err)
	}
	reply := api.get("/v1/colors", owner)
	reply.Problem(503, "service_unavailable")
	eq(t, reply.Header.Get("Retry-After"), "1")
	held.Release()
	api.get("/v1/colors", owner).Expect(200)
}
