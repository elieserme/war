package e2e_test

import "testing"

// The settings of the company (02 §11): read by every active member, changed with
// settings.update, and applied to the discount limit, the quote and the service order
func TestCompanySettingsChangeTheRules(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	seller := api.member(o, "seller")
	defaults := api.get("/v1/companies/current/settings", seller).Expect(200)
	eq(t, s(t, defaults, "maxDiscountPercentWithoutApproval"), "10.00")
	eq(t, s(t, defaults, "quoteValidityDays"), "15")
	eq(t, s(t, defaults, "defaultWarrantyDays"), "90")
	api.put("/v1/companies/current/settings", M{"quoteValidityDays": 30}, seller).Problem(403, "forbidden")
	api.put("/v1/companies/current/settings", M{"quoteValidityDays": 0, "maxDiscountPercentWithoutApproval": "101"}, o).Expect(422)
	// Only what is sent changes
	changed := api.put("/v1/companies/current/settings", M{"maxDiscountPercentWithoutApproval": "20", "defaultWarrantyDays": 30}, o).Expect(200)
	eq(t, s(t, changed, "maxDiscountPercentWithoutApproval"), "20.00")
	eq(t, s(t, changed, "quoteValidityDays"), "15")
	eq(t, s(t, changed, "defaultWarrantyDays"), "30")
	// 15% is now within the limit; 25% still needs the approval
	a := stocked(api, o, "A", "100")
	body := saleBody(api, o, A{M{"productId": a, "quantity": "1"}})
	body["generalDiscountAmount"] = "15"
	api.create(seller, "/v1/sales-orders", body)
	body["generalDiscountAmount"] = "25"
	api.post("/v1/sales-orders", body, seller).Problem(403, "discount_requires_approval")
	// A new service order takes the company's warranty, unless it says its own
	c := customer(api, o)
	order := api.create(o, "/v1/service-orders", serviceOrder(api, o, c, A{}))
	eq(t, s(t, api.get("/v1/service-orders/"+order, o).Expect(200), "warrantyDays"), "30")
	own := serviceOrder(api, o, c, A{})
	own["warrantyDays"] = 180
	order = api.create(o, "/v1/service-orders", own)
	eq(t, s(t, api.get("/v1/service-orders/"+order, o).Expect(200), "warrantyDays"), "180")
}
