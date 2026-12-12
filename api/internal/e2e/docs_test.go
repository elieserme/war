package e2e_test

// The OpenAPI document and the Scalar page, and the health checks

import (
	"strings"
	"testing"
)

func TestTheDocumentHasTheRoutesAndTheirSchemas(t *testing.T) {
	api := start(t)
	doc := api.get("/openapi/v1.json", nil).Expect(200)
	eqJSON(t, at(doc, "servers"), `[{"url": "/"}]`)
	paths := at(doc, "paths").(map[string]any)
	for _, path := range []string{
		"/v1/auth/signin", "/v1/colors", "/v1/colors/{id}", "/v1/brands/{id}/revisions", "/v1/users/{id}",
		"/v1/permissions", "/v1/product-categories/tree", "/v1/products/{id}/images/order",
		"/v1/partners/lookup", "/v1/stock/balances", "/v1/stock/movements/{id}/reverse",
		"/v1/stock/transfers/{id}/complete", "/v1/inventory-counts/{id}/items",
		"/v1/financial-accounts/{id}/statement", "/v1/financial-titles/{id}",
		"/v1/financial-installments/settle-batch", "/v1/financial-transactions/{id}/reverse",
		"/v1/financial-transfers", "/v1/purchase-orders/{id}/receive", "/v1/purchase-receipts/{id}/confirm",
		"/v1/sales-orders/{id}/complete", "/v1/sales-orders/calculate", "/v1/cash-sessions/{id}/close",
		"/v1/cash-sessions/current", "/v1/service-orders/{id}/deliver", "/v1/service-orders/board",
		"/v1/partners/{id}/summary", "/v1/reports/{id}", "/v1/dashboard/summary",
	} {
		_, ok := paths[path].(map[string]any)
		truth(t, ok, "no ", path)
	}
	eqJSON(t, at(paths["/v1/auth/signin"], "post.security"), `[]`)
	schemas := at(doc, "components.schemas").(map[string]any)
	truth(t, at(schemas, "Brand.properties.models") != nil, "Brand.models")
	truth(t, at(schemas, "FinancialTitleInput.properties.paymentTermId") != nil, "FinancialTitleInput.paymentTermId")
	truth(t, at(schemas, "AuthResponse.properties.accessToken") != nil, "accessToken")
	_, ok := at(schemas, "SignInRequest.properties.tenantId.description").(string)
	truth(t, ok, "tenantId description")
	// Every reference points at a schema of the document
	text := jsonOf(doc)
	for _, reference := range strings.Split(text, `"#/components/schemas/`)[1:] {
		name := reference[:strings.Index(reference, `"`)]
		_, ok := schemas[name].(map[string]any)
		truth(t, ok, "no schema ", name)
	}
	page := api.get("/docs", nil)
	eq(t, page.Status, 200)
	truth(t, strings.Contains(page.Text(), "/openapi/v1.json"), "the page loads the document")
}

func TestHealth(t *testing.T) {
	api := start(t)
	eqJSON(t, api.get("/health/live", nil).Expect(200), `{"status": "UP", "checks": []}`)
	ready := api.get("/health/ready", nil).Expect(200)
	eq(t, s(t, ready, "status"), "UP")
	eq(t, s(t, ready, "checks[0].name"), "Database connections health check")
	// The whole /health also asks the storage
	full := api.get("/health", nil).Expect(200)
	eq(t, s(t, full, "checks[1].name"), "Storage health check")
	eq(t, s(t, full, "checks[1].status"), "UP")
	// Draining before the shutdown (SHUTDOWN_DELAY): not ready, though still live and serving
	api.app.Draining.Store(true)
	draining := api.get("/health/ready", nil).Expect(503)
	eq(t, s(t, draining, "checks[0].name"), "Shutting down")
	api.get("/health/live", nil).Expect(200)
	api.get("/openapi/v1.json", nil).Expect(200)
}
