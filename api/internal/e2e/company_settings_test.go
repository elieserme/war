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

// A manager approves a seller's discount with their e-mail and password (04 §11.1): the token
// is for that seller in that company, and the sale records the manager
func TestAManagerApprovesTheDiscount(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	seller := api.member(o, "seller")
	manager := api.member(o, "manager")
	other := api.member(o, "stock_keeper")
	a := stocked(api, o, "A", "100")
	body := saleBody(api, o, A{M{"productId": a, "quantity": "1"}})
	body["generalDiscountAmount"] = "30"
	api.post("/v1/sales-orders", body, seller).Problem(403, "discount_requires_approval")
	// A wrong password, an unknown e-mail or someone without the permission: denied, not a 401
	api.post("/v1/auth/verify-approval", M{"email": manager.Email, "password": "errada-123"}, seller).Problem(403, "approval_denied")
	api.post("/v1/auth/verify-approval", M{"email": "ninguem@example.com", "password": password}, seller).Problem(403, "approval_denied")
	api.post("/v1/auth/verify-approval", M{"email": other.Email, "password": password}, seller).Problem(403, "approval_denied")
	approved := api.post("/v1/auth/verify-approval", M{"email": manager.Email, "password": password}, seller).Expect(200)
	eq(t, s(t, approved, "approvedBy"), manager.UserID)
	body["approvalToken"] = s(t, approved, "approvalToken")
	id := api.create(seller, "/v1/sales-orders", body)
	eq(t, s(t, api.get("/v1/sales-orders/"+id, o).Expect(200), "approvedDiscountBy"), manager.UserID)
	// The token is the seller's: another member cannot use it
	api.post("/v1/sales-orders", body, other).Expect(403)
	body["approvalToken"] = "garbage"
	api.post("/v1/sales-orders", body, seller).Problem(403, "approval_invalid")
}
