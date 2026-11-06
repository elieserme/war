package e2e_test

// The API answers only by its domains (API_DOMAIN): another Host is refused with 403

import (
	"strings"
	"testing"

	"decisao/internal/core"
)

func TestOnlyTheDomainOfTheAPIIsAnswered(t *testing.T) {
	api := start(t, "API_DOMAIN", "api.decisao.test, API2.Decisao.Test.")
	// The test server is called by 127.0.0.1: refused, with the problem and its request id
	api.send("GET", "/v1/enums", nil, "", "X-Request-Id", "dominio-1").Problem(403, "forbidden_host")
	api.post("/v1/auth/signin", M{"email": "x@e2e.test", "password": password}, nil).Problem(403, "forbidden_host")
	api.get("/openapi/v1.json", nil).Problem(403, "forbidden_host")
	api.get("/nada", nil).Problem(403, "forbidden_host")
	// The domains, with a port, in any case and with the final dot, pass
	for _, host := range []string{"api.decisao.test", "api.decisao.test:8443", "API.DECISAO.TEST", "api2.decisao.test.", "api2.decisao.test:443"} {
		api.send("GET", "/v1/enums", nil, "", "Host", host).Problem(401, "unauthorized")
	}
	// A subdomain, a suffix or the IP are not the domain
	for _, host := range []string{"x.api.decisao.test", "api.decisao.test.evil.com", "decisao.test", "127.0.0.1"} {
		api.send("GET", "/v1/enums", nil, "", "Host", host).Problem(403, "forbidden_host")
	}
	// The health checks answer any host: the healthcheck of the container calls localhost
	api.get("/health/live", nil).Expect(200)
	api.get("/health/ready", nil).Expect(200)
	api.get("/health", nil).Expect(200)
	// A preflight of CORS from another host is refused too
	api.send("OPTIONS", "/v1/enums", nil, "", "Origin", "https://app.decisao.net").Expect(403)
}

func TestWithoutDomainsAnyHostIsAnswered(t *testing.T) {
	api := start(t)
	api.send("GET", "/v1/enums", nil, "", "Host", "qualquer.exemplo").Problem(401, "unauthorized")
}

func TestTheDomainsAreHostNames(t *testing.T) {
	for _, value := range []string{"https://api.decisao.net", "api.decisao.net:443", "api.decisao.net/v1"} {
		_, err := core.SettingsFrom(func(k string) string {
			if k == "API_DOMAIN" {
				return value
			}
			return ""
		})
		truth(t, err != nil && strings.Contains(err.Error(), "API_DOMAIN"), value, ": ", err)
	}
}
