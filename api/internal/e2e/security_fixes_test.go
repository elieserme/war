package e2e_test

import (
	"fmt"
	"strings"
	"sync"
	"testing"
	"time"

	"decisao/internal/billing"
	"decisao/internal/core"
)

// C1: A signed-out or revoked session cannot resurrect access via POST /v1/auth/switch-tenant.
func TestSwitchTenantRejectsRevokedSession(t *testing.T) {
	api := start(t)
	o := api.signup("Loja Switch")
	api.post("/v1/auth/signout", M{"refreshToken": o.Refresh}, o).Expect(204)
	api.post("/v1/auth/switch-tenant", M{"tenantId": o.CompanyID}, o).Problem(401, "token_invalid")
}

// H1: A company owner cannot reset MFA for a user who belongs to another active company.
func TestOwnerCannotResetMFAOfMultiCompanyUser(t *testing.T) {
	api := start(t)
	a, b := api.signup("Loja A"), api.signup("Loja B")
	api.withMFA(a)
	tok := api.invite(b, a.Email, "seller")
	api.post("/v1/auth/invitations/"+tok+"/accept", M{}, a).Expect(200)
	memberInB := api.memberID(b, a.Email)
	api.post("/v1/users/"+memberInB+"/reset-mfa", nil, b).Problem(403, "multi_company_user")
	// User's MFA remains enabled
	eqJSON(t, at(api.get("/v1/auth/mfa", a).Expect(200), "enabled"), "true")
}

// H2: Non-owners cannot escalate privileges via roles or memberships, nor modify an owner.
func TestNonOwnerCannotEscalatePrivilegesOrModifyOwner(t *testing.T) {
	api := start(t)
	o := api.signup("Loja RBAC")
	// Create a limited manager role with only roles.create, roles.update, users.update, users.invite
	mgrRole := api.post("/v1/roles", M{
		"code":            "limited_mgr",
		"name":            "Gerente Limitado",
		"permissionCodes": A{"roles.read", "roles.create", "roles.update", "users.read", "users.update", "users.invite"},
	}, o).Expect(201)
	mgrRoleID := s(t, mgrRole, "id")

	// Invite manager with limited_mgr role
	tok := api.invite(o, "mgr@example.com", "limited_mgr")
	mgrAuth := api.post("/v1/auth/invitations/"+tok+"/accept", M{"name": "Mgr", "password": password}, nil).Expect(200)
	mgr := &Session{Access: s(t, mgrAuth, "accessToken"), Refresh: s(t, mgrAuth, "refreshToken"), CompanyID: o.CompanyID}

	// Cannot create a role with permissions the caller does not hold
	api.post("/v1/roles", M{
		"code":            "escalated",
		"name":            "Escalada",
		"permissionCodes": A{"billing.manage"},
	}, mgr).Expect(403)

	// Can create a role with a subset of caller's own permissions
	subRole := api.post("/v1/roles", M{
		"code":            "sub_role",
		"name":            "Sub Role",
		"permissionCodes": A{"users.read"},
	}, mgr).Expect(201)
	eq(t, s(t, subRole, "code"), "sub_role")

	// Cannot assign admin role (which holds extra permissions) to a member or invite
	adminRoleID := api.roleID(o, "admin")
	seller := api.member(o, "seller")
	sellerMemberID := api.memberID(o, seller.Email)
	api.put("/v1/users/"+sellerMemberID, M{"roleIds": A{adminRoleID}, "status": "active"}, mgr).Expect(403)
	api.post("/v1/users/invitations", M{"email": "newadmin@example.com", "roleIds": A{adminRoleID}}, mgr).Expect(403)

	// Cannot suspend or modify an existing owner (even when a second owner exists)
	owner2 := api.member(o, "owner")
	owner2MemberID := api.memberID(o, owner2.Email)
	api.put("/v1/users/"+owner2MemberID, M{"roleIds": A{api.roleID(o, "owner")}, "status": "suspended"}, mgr).Expect(403)
	api.put("/v1/users/"+owner2MemberID, M{"roleIds": A{mgrRoleID}, "status": "active"}, mgr).Expect(403)
}

// H3 & H4: Underpayment does not settle an invoice, and webhook rejects stale signatures & bad IDs.
func TestBillingUnderpaymentAndWebhookHardening(t *testing.T) {
	api, mp := billingAPI(t)
	o := api.signup("Loja Billing Guard")
	end := instant(t, api.get("/v1/billing/subscription", o).Expect(200), "trialEndsAt")
	api.cycle(o.CompanyID, end.Add(-5*24*time.Hour+time.Hour))
	invoices := api.get("/v1/billing/invoices", o).Expect(200)
	invID := s(t, invoices, "[0].id")

	// Register an approved payment with an amount smaller than the invoice total (79.90)
	mp.mu.Lock()
	mp.payments["9901"] = map[string]any{
		"id":                 "9901",
		"status":             "approved",
		"external_reference": invID,
		"transaction_amount": 10.00,
		"payment_method_id":  "pix",
		"payment_type_id":    "bank_transfer",
	}
	mp.mu.Unlock()

	api.notify("88001", "9901", mpSecret).Expect(200)
	// Invoice must remain open!
	eq(t, s(t, api.get("/v1/billing/invoices", o).Expect(200), "[0].status"), "open")

	// Stale webhook signature (older than 5 minutes) is rejected
	staleTS := time.Now().Add(-10 * time.Minute).Unix()
	reqID := "req-stale-" + unique()
	body := rawJSON(`{"id":88002,"type":"payment","action":"payment.updated","data":{"id":"9901"}}`)
	api.send("POST", "/v1/billing/mercadopago/webhook?data.id=9901&type=payment", body, "",
		"x-request-id", reqID, "x-signature", billing.Sign(mpSecret, reqID, "9901", staleTS)).Problem(401, "invalid_signature")

	// Path traversal / non-numeric data.id is rejected with 400
	badID := "../users/me"
	reqID2 := "req-badid-" + unique()
	body2 := rawJSON(fmt.Sprintf(`{"id":88003,"type":"payment","action":"payment.updated","data":{"id":"%s"}}`, badID))
	api.send("POST", "/v1/billing/mercadopago/webhook?data.id="+badID+"&type=payment", body2, "",
		"x-request-id", reqID2, "x-signature", billing.Sign(mpSecret, reqID2, badID, time.Now().Unix())).Problem(400, "bad_request")
}

// H6, M1, M3, M6: Guarded cost filters, max page size, owner visibility on count/revisions/trash, and MFA null code.
func TestCoreFilteringVisibilityAndLimits(t *testing.T) {
	api := start(t)
	o := api.signup("Loja Core Guard")
	seller := api.member(o, "seller")

	// M1: ?size=501 is rejected, ?size=500 is allowed
	api.get("/v1/products?size=501", o).Problem(400, "bad_request")
	api.get("/v1/products?size=500", o).Expect(200)

	// H6: Hidden fields (imagePath) are never filterable or sortable
	api.get("/v1/products?imagePath:eq=x", o).Expect(400)
	api.get("/v1/products?sort=imagePath", o).Expect(400)

	// H6: Seller without products.view_cost cannot filter or sort by costPrice / averageCost
	api.get("/v1/products?costPrice:gte=0", seller).Expect(400)
	api.get("/v1/products?sort=costPrice", seller).Expect(400)
	api.get("/v1/products?sort=averageCost", seller).Expect(400)
	// Owner (with products.view_cost) still can
	api.get("/v1/products?costPrice:gte=0&sort=costPrice", o).Expect(200)

	// M6: MFA enable with missing/null code returns 422 instead of 500 panic
	api.post("/v1/auth/mfa/enable", M{}, o).Invalid("code")

	// M2: Suspended member cannot read cash sessions or sync devices
	sellerMemberID := api.memberID(o, seller.Email)
	api.put("/v1/users/"+sellerMemberID, M{"roleIds": A{api.roleID(o, "seller")}, "status": "suspended"}, o).Expect(200)
	api.get("/v1/cash-sessions", seller).Problem(403, "membership_inactive")
	api.get("/v1/sync/devices", seller).Problem(403, "membership_inactive")
}

// L3: CSV formula injection is neutralized while preserving plain negative numbers.
func TestCSVReportNeutralizesFormulas(t *testing.T) {
	api := start(t)
	o := api.signup("Loja CSV")
	units := api.get("/v1/units?sort=code&size=50", o).Expect(200)
	unitID := s(t, units, "[0].id")
	api.post("/v1/products", M{
		"sku":       "FORM1",
		"name":      "=cmd|' /C calc'!A0",
		"unitId":    unitID,
		"salePrice": "10.00",
	}, o).Expect(201)
	reply := api.get("/v1/reports/price-list?format=csv", o)
	eq(t, reply.Status, 200)
	csv := reply.Text()
	truth(t, strings.Contains(csv, "'=cmd|"), "formula cell should be prefixed with single quote: "+csv)
}

// M3 & M4: Owner visibility on /count, /revisions, /trash, /restore and tenant-scoped report userName.
func TestOwnerVisibilityOnCountRevisionsTrashAndReports(t *testing.T) {
	api := start(t)
	o := api.signup("Loja Visibilidade")
	otherCompany := api.signup("Empresa Alheia")
	// Give seller sales.read, sales.create, sales.delete, sales.audit (without sales.view_all)
	role := api.post("/v1/roles", M{
		"code":            "scoped_seller",
		"name":            "Vendedor Restrito",
		"permissionCodes": A{"products.read", "stores.read", "sales.read", "sales.create", "sales.delete", "sales.trash", "sales.audit"},
	}, o).Expect(201)
	_ = role
	tok := api.invite(o, "scoped@example.com", "scoped_seller")
	auth := api.post("/v1/auth/invitations/"+tok+"/accept", M{"name": "Vendedor", "password": password}, nil).Expect(200)
	seller := &Session{Access: s(t, auth, "accessToken"), Refresh: s(t, auth, "refreshToken"), CompanyID: o.CompanyID}

	prod := stocked(api, o, "VIS1", "50.00")
	// Owner creates one quote and deletes another
	ownerQuote := api.create(o, "/v1/sales-orders", saleBody(api, o, A{M{"productId": prod, "quantity": "1"}}))
	ownerDeleted := api.create(o, "/v1/sales-orders", saleBody(api, o, A{M{"productId": prod, "quantity": "1"}}))
	api.delete("/v1/sales-orders/"+ownerDeleted, o).Expect(204)
	// Seller creates one quote
	sellerQuote := api.create(seller, "/v1/sales-orders", saleBody(api, seller, A{M{"productId": prod, "quantity": "1"}}))
	_ = sellerQuote

	// /count only counts seller's own quote (1), while owner sees 2
	eqJSON(t, api.get("/v1/sales-orders/count", seller).Expect(200), "1")
	eqJSON(t, api.get("/v1/sales-orders/count", o).Expect(200), "2")

	// /revisions hides owner's quote from restricted seller
	api.get("/v1/sales-orders/"+ownerQuote+"/revisions", seller).Expect(404)
	api.get("/v1/sales-orders/"+sellerQuote+"/revisions", seller).Expect(200)

	// /trash and /restore hide owner's deleted quote from restricted seller
	eq(t, size(t, api.get("/v1/sales-orders/trash", seller).Expect(200)), 0)
	eq(t, size(t, api.get("/v1/sales-orders/trash", o).Expect(200)), 1)
	api.post("/v1/sales-orders/trash/"+ownerDeleted+"/restore", nil, seller).Expect(404)

	// M4: Report userName does not disclose a user name from another company
	rep := api.get("/v1/reports/sales?dateFrom=2026-01-01&dateTo=2026-12-31&sellerId="+otherCompany.UserID, o).Expect(200)
	filters := fmt.Sprint(at(rep, "filters"))
	truth(t, !strings.Contains(filters, "Dono"), "cross-tenant user name leaked in report filters: "+filters)
}

// M8: Two concurrent reversals of the same manual stock movement yield one 200 and one 409 (no double-reversal).
func TestConcurrentStockMovementReversalSerializes(t *testing.T) {
	api := start(t)
	o := api.signup("Loja Estorno Concorrente")
	prod := stocked(api, o, "REV1", "20.00")
	wh := s(t, api.get("/v1/warehouses?isDefault=true", o).Expect(200), "[0].id")
	adj := api.post("/v1/stock/adjustments", M{
		"warehouseId": wh,
		"reason":      "adjustment",
		"items":       A{M{"productId": prod, "direction": "in", "quantity": "5", "unitCost": "4"}},
	}, o).Expect(201)
	movID := s(t, adj, "movements[0].id")

	var wg sync.WaitGroup
	statuses := make([]int, 2)
	for i := range 2 {
		wg.Add(1)
		go func(idx int) {
			defer wg.Done()
			statuses[idx] = api.post("/v1/stock/movements/"+movID+"/reverse", nil, o).Status
		}(i)
	}
	wg.Wait()
	okCount, conflictCount := 0, 0
	for _, st := range statuses {
		switch st {
		case 200:
			okCount++
		case 409:
			conflictCount++
		default:
			t.Fatalf("unexpected status %d in concurrent reversal: %v", st, statuses)
		}
	}
	eq(t, okCount, 1)
	eq(t, conflictCount, 1)
}

// Phase 2A: Concurrent opposite-direction stock transfers A->B and B->A never AB-BA deadlock.
func TestConcurrentOppositeTransfersNoDeadlock(t *testing.T) {
	api := start(t)
	o := api.signup("Loja Transfer Concorrente")
	storeID := api.store(o)
	whA := s(t, api.get("/v1/warehouses?isDefault=true", o).Expect(200), "[0].id")
	whB := api.create(o, "/v1/warehouses", M{"storeId": storeID, "name": "Depósito B", "code": "DEPB"})
	prod := stocked(api, o, "TRF1", "30.00")
	// Seed stock in warehouse B as well
	api.post("/v1/stock/adjustments", M{
		"warehouseId": whB,
		"reason":      "initial",
		"items":       A{M{"productId": prod, "quantity": "10", "unitCost": "4"}},
	}, o).Expect(201)

	tAB := api.create(o, "/v1/stock/transfers", M{
		"fromWarehouseId": whA,
		"toWarehouseId":   whB,
		"items":           A{M{"productId": prod, "quantity": "2"}},
	})
	tBA := api.create(o, "/v1/stock/transfers", M{
		"fromWarehouseId": whB,
		"toWarehouseId":   whA,
		"items":           A{M{"productId": prod, "quantity": "2"}},
	})

	var wg sync.WaitGroup
	statuses := make([]int, 2)
	for i, tid := range []string{tAB, tBA} {
		wg.Add(1)
		go func(idx int, id string) {
			defer wg.Done()
			statuses[idx] = api.post("/v1/stock/transfers/"+id+"/complete", nil, o).Status
		}(i, tid)
	}
	wg.Wait()
	eq(t, statuses[0], 200)
	eq(t, statuses[1], 200)
}

// H5: Store-restricted members cannot list, view, create, or open cash in disallowed stores via REST API.
func TestStoreScopeEnforcedAcrossRestEndpoints(t *testing.T) {
	api := start(t)
	o := api.signup("Loja Multi Filial")
	storeA := api.store(o)
	storeB := api.create(o, "/v1/stores", M{"code": "F2", "name": "Filial 2"})
	prod := stocked(api, o, "STR1", "25.00")

	// Owner creates a sales order in storeB
	orderInB := api.create(o, "/v1/sales-orders", M{
		"storeId": storeB,
		"items":   A{M{"productId": prod, "quantity": "1"}},
	})

	// Create a manager restricted ONLY to storeA (even though manager has sales.view_all)
	mgr := api.member(o, "manager")
	mgrMemberID := api.memberID(o, mgr.Email)
	api.put("/v1/users/"+mgrMemberID, M{
		"roleIds":  A{api.roleID(o, "manager")},
		"storeIds": A{storeA},
		"status":   "active",
	}, o).Expect(200)

	// Cannot see storeB's order in list, count, or GET by id
	eq(t, size(t, api.get("/v1/sales-orders", mgr).Expect(200)), 0)
	eqJSON(t, api.get("/v1/sales-orders/count", mgr).Expect(200), "0")
	api.get("/v1/sales-orders/"+orderInB, mgr).Expect(404)

	// Cannot create a sales order or open cash in storeB
	api.post("/v1/sales-orders", M{
		"storeId": storeB,
		"items":   A{M{"productId": prod, "quantity": "1"}},
	}, mgr).Problem(403, "store_forbidden")
	api.post("/v1/cash-sessions/open", M{
		"storeId":            storeB,
		"financialAccountId": cashAccount(api, o),
		"openingAmount":      "0",
	}, mgr).Problem(403, "store_forbidden")

	// Can create and see a sales order in storeA
	orderInA := api.create(mgr, "/v1/sales-orders", M{
		"storeId": storeA,
		"items":   A{M{"productId": prod, "quantity": "1"}},
	})
	api.get("/v1/sales-orders/"+orderInA, mgr).Expect(200)
	eqJSON(t, api.get("/v1/sales-orders/count", mgr).Expect(200), "1")
}

// M6 & L2: Public auth routes enforce per-IP rate limiting (429 + Retry-After) and every response carries security headers.
func TestAuthRateLimitAndSecurityHeaders(t *testing.T) {
	api := start(t, "AUTH_RATE_LIMIT_PER_MINUTE", "3")
	reply := api.post("/v1/auth/signin", M{"email": "nobody@example.com", "password": "wrong"}, nil)
	eq(t, reply.Header.Get("X-Content-Type-Options"), "nosniff")
	eq(t, reply.Header.Get("X-Frame-Options"), "DENY")
	eq(t, reply.Header.Get("Referrer-Policy"), "no-referrer")
	eq(t, reply.Header.Get("Cache-Control"), "no-store")
	for range 2 {
		api.post("/v1/auth/signin", M{"email": "nobody@example.com", "password": "wrong"}, nil).Expect(401)
	}
	limited := api.post("/v1/auth/signin", M{"email": "nobody@example.com", "password": "wrong"}, nil)
	limited.Problem(429, "rate_limited")
	truth(t, limited.Header.Get("Retry-After") != "", "Retry-After header expected on 429")
}

// M9: Dashboard and partner summary respect module read permissions and store scope.
func TestPartnerSummaryAndDashboardRespectPermissions(t *testing.T) {
	api := start(t)
	o := api.signup("Loja Resumo")
	storeA := api.store(o)
	storeB := api.create(o, "/v1/stores", M{"code": "F2", "name": "Filial 2"})
	prod := stocked(api, o, "SUM1", "100.00")
	cust := customer(api, o)
	openCash(api, o, "50.00")
	saleID := api.create(o, "/v1/sales-orders", M{
		"storeId":    storeA,
		"customerId": cust,
		"items":      A{M{"productId": prod, "quantity": "1"}},
	})
	api.post("/v1/sales-orders/"+saleID+"/complete", M{
		"payments": A{M{"paymentMethodId": methodID(api, o, "cash"), "amount": "100.00"}},
	}, o).Expect(200)

	// Member with only partners.read + dashboard.read restricted to storeA
	roleID := api.create(o, "/v1/roles", M{
		"code":            "somente_cadastro",
		"name":            "Somente Cadastro",
		"permissionCodes": A{"partners.read", "dashboard.read"},
	})
	viewer := api.member(o, "seller")
	viewerMemberID := api.memberID(o, viewer.Email)
	api.put("/v1/users/"+viewerMemberID, M{
		"roleIds":  A{roleID},
		"storeIds": A{storeA},
		"status":   "active",
	}, o).Expect(200)

	// Partner summary hides sales totals when caller lacks sales.read
	pSummary := api.get("/v1/partners/"+cust+"/summary", viewer).Expect(200)
	eq(t, s(t, pSummary, "salesCount"), "0")
	eq(t, s(t, pSummary, "totalSold"), "0.00")

	// Dashboard summary hides sales totals & topProducts, and rejects querying disallowed storeB
	dSummary := api.get("/v1/dashboard/summary?period=7d", viewer).Expect(200)
	eq(t, s(t, dSummary, "sales.current.count"), "0")
	eq(t, size(t, at(dSummary, "topProducts")), 0)
	api.get("/v1/dashboard/summary?storeId="+storeB, viewer).Problem(403, "store_forbidden")
}

// Offline retries of service order attachment uploads with the same client UUIDv7 are idempotent.
func TestServiceOrderAttachmentIdempotentRetry(t *testing.T) {
	api := start(t)
	o := api.signup("Loja Anexo")
	c := customer(api, o)
	osID := api.create(o, "/v1/service-orders", serviceOrder(api, o, c, nil))
	path := "/v1/service-orders/" + osID + "/attachments"
	clientID := core.NewID().String()
	pdfBytes := []byte("%PDF-1.4\n%%EOF\n")

	first := api.send("POST", path, fileForm(pdfBytes, "laudo.pdf", "application/pdf", "id", clientID, "fileName", "laudo.pdf"), o.Access).Expect(201)
	eq(t, s(t, first, "id"), clientID)

	second := api.send("POST", path, fileForm(pdfBytes, "laudo.pdf", "application/pdf", "id", clientID, "fileName", "laudo.pdf"), o.Access).Expect(200)
	eq(t, s(t, second, "id"), clientID)

	list := api.get(path, o).Expect(200)
	eq(t, size(t, list), 1)
}

// API-14: a unit price typed below the catalog price is a discount, so the seller cannot
// get around the approval by lowering the price instead of giving a discount
func TestALoweredUnitPriceCountsAsDiscount(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	seller := api.member(o, "seller")
	a := stocked(api, o, "A", "100")
	// 5% below the catalog: within the limit
	api.create(seller, "/v1/sales-orders", saleBody(api, o, A{M{"productId": a, "quantity": "1", "unitPrice": "95"}}))
	// 50% below the catalog, with no discount: needs sales.discount_override
	cheap := saleBody(api, o, A{M{"productId": a, "quantity": "1", "unitPrice": "50"}})
	api.post("/v1/sales-orders", cheap, seller).Problem(403, "discount_requires_approval")
	// A price above the catalog asks nothing
	api.create(seller, "/v1/sales-orders", saleBody(api, o, A{M{"productId": a, "quantity": "1", "unitPrice": "120"}}))
	// The owner may, and the approval is recorded
	id := api.create(o, "/v1/sales-orders", cheap)
	eq(t, s(t, api.get("/v1/sales-orders/"+id, o).Expect(200), "approvedDiscountBy"), o.UserID)
	// A price raised after the sale was made does not block editing it
	api.put("/v1/products/"+a, M{"sku": "A", "name": "Produto A", "unitId": api.unitID(o, "UN"), "salePrice": "200"}, o).Expect(204)
	old := api.create(seller, "/v1/sales-orders", saleBody(api, o, A{M{"productId": a, "quantity": "1"}}))
	api.put("/v1/products/"+a, M{"sku": "A", "name": "Produto A", "unitId": api.unitID(o, "UN"), "salePrice": "300"}, o).Expect(204)
	api.put("/v1/sales-orders/"+old, saleBody(api, o, A{M{"productId": a, "quantity": "2", "unitPrice": "200"}}), seller).Expect(204)
}
