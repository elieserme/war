package server

import (
	"net/http/httptest"
	"strings"
	"testing"
	"time"

	"github.com/gofiber/fiber/v3"
)

func TestTheMetricsCountTheRequestsByRoute(t *testing.T) {
	m := newMetrics()
	m.observe("GET", "/v1/stores/:id", 200, 30*time.Millisecond)
	m.observe("GET", "/v1/stores/:id", 404, 2*time.Second)
	m.observe("GET", "", 404, time.Millisecond)
	var out strings.Builder
	m.write(&out, nil)
	text := out.String()
	for _, line := range []string{
		`http_requests_total{method="GET",route="/v1/stores/:id",status="2xx"} 1`,
		`http_requests_total{method="GET",route="/v1/stores/:id",status="4xx"} 1`,
		`http_requests_total{method="GET",route="unmatched",status="4xx"} 1`,
		`http_request_duration_seconds_bucket{method="GET",route="/v1/stores/:id",le="0.05"} 1`,
		`http_request_duration_seconds_bucket{method="GET",route="/v1/stores/:id",le="2.5"} 2`,
		`http_request_duration_seconds_bucket{method="GET",route="/v1/stores/:id",le="+Inf"} 2`,
		`http_request_duration_seconds_count{method="GET",route="/v1/stores/:id"} 2`,
		`http_requests_in_flight 0`,
		"# TYPE go_goroutines gauge",
	} {
		if !strings.Contains(text, line+"\n") {
			t.Errorf("no %q in\n%s", line, text)
		}
	}
	if strings.Contains(text, "db_pool") {
		t.Error("the pool without a database")
	}
}

func TestTheRequestsMiddlewareObservesTheRoutePattern(t *testing.T) {
	before := processMetrics.series("GET", "/metrics-test/:id").count.Load()
	f := fiber.New()
	f.Use(requests)
	f.Get("/metrics-test/:id", func(c fiber.Ctx) error { return c.SendStatus(204) })
	if _, err := f.Test(httptest.NewRequest("GET", "/metrics-test/42", nil)); err != nil {
		t.Fatal(err)
	}
	if got := processMetrics.series("GET", "/metrics-test/:id").count.Load(); got != before+1 {
		t.Errorf("count %d, want %d", got, before+1)
	}
}
