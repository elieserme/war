package e2e_test

// Isolation generated from the routes of the OpenAPI document (09 §5.2): company A gets one
// record of every resource; company B calls every route with a path parameter with the ids
// of A and gets 404, every list of B has none of the ids of A, and the records of A come out
// as they went in. A route with a path parameter and neither a record of A nor an entry in
// notTenantScoped fails the test, so a new route is covered or excused on purpose.

import (
	"net/url"
	"slices"
	"sort"
	"strings"
	"testing"
	"time"

	"github.com/google/uuid"
)

// The routes with a path parameter that do not name a record of the company
var notTenantScoped = map[string]string{
	"/v1/auth/invitations/{token}":        "the token of the invitation is the key, without a session",
	"/v1/auth/invitations/{token}/accept": "the token of the invitation is the key, without a session",
	"/v1/auth/social/{provider}":          "google or apple: an account of the user, who is global",
	"/v1/reports/{id}":                    "the id of a report of the catalog, the same for every company",
	"/v1/utils/cep/{cep}":                 "a public lookup",
	"/v1/utils/cnpj/{cnpj}":               "a public lookup",
	"/v1/fiscal/cities/{ibge}":            "a municipality of the IBGE, the same for every company",
	"/v1/utils/service-codes/{code}":      "a code of the national service list, the same for every company",
}

// fixtures makes one record of each resource in the company and answers the id by the path
// of the resource ({id} of /v1/colors/{id} is fixtures["/v1/colors"]), plus the image of the
// gallery ("{imageId}")
func fixtures(t *testing.T, api *API, o *Session) map[string]string {
	t.Helper()
	ids := map[string]string{}
	add := func(path, id string) { ids[path] = id }
	// Before a second store, so the default warehouse of the stock is the one of the head office
	p := stocked(api, o, "PROD-A", "50")
	add("/v1/colors", api.create(o, "/v1/colors", M{"name": "Cor de A"}))
	add("/v1/support/tickets", api.create(o, "/v1/support/tickets", M{"subject": "Chamado de A", "category": "question", "body": "Mensagem de A"}))
	// One more in the trash of A
	gone := api.create(o, "/v1/colors", M{"name": "Cor excluída de A"})
	api.delete("/v1/colors/"+gone, o).Expect(204)
	ids["trash"] = gone
	add("/v1/brands", api.create(o, "/v1/brands", M{"name": "Marca de A", "models": A{M{"name": "Modelo de A"}}}))
	add("/v1/units", api.create(o, "/v1/units", M{"code": "DZA", "description": "Dúzia de A"}))
	store := api.create(o, "/v1/stores", M{"name": "Filial de A"})
	add("/v1/stores", store)
	add("/v1/warehouses", api.create(o, "/v1/warehouses", M{"storeId": store, "code": "DA", "name": "Depósito de A"}))
	add("/v1/cost-centers", api.create(o, "/v1/cost-centers", M{"code": "CCA", "name": "Centro de A"}))
	bank := api.create(o, "/v1/financial-accounts", M{"name": "Banco de A", "kind": "checking", "openingBalance": "1000"})
	add("/v1/financial-accounts", bank)
	income := s(t, api.get("/v1/financial-categories?code=1", o).Expect(200), "[0].id")
	add("/v1/financial-categories", api.create(o, "/v1/financial-categories", M{"code": "1.98", "name": "Receita de A", "kind": "income", "parentId": income}))
	add("/v1/payment-methods", api.create(o, "/v1/payment-methods", M{"name": "Vale de A", "kind": "voucher", "financialAccountId": bank}))
	add("/v1/payment-terms", api.create(o, "/v1/payment-terms", M{"name": "15 dias de A", "installments": A{M{"days": 15, "percent": "100"}}}))
	add("/v1/service-order-questions", api.create(o, "/v1/service-order-questions", M{"question": "Pergunta de A"}))
	add("/v1/contract-templates", api.create(o, "/v1/contract-templates", M{"kind": "sale", "name": "Contrato de A", "body": "Texto de A"}))
	productCategory := api.create(o, "/v1/product-categories", M{"name": "Categoria de A"})
	api.send("PUT", "/v1/product-categories/"+productCategory+"/image", upload("c.png"), o.Access).Expect(200)
	add("/v1/product-categories", productCategory)
	api.send("PUT", "/v1/products/"+p+"/image", upload("p.png"), o.Access).Expect(200)
	ids["{imageId}"] = s(t, api.send("POST", "/v1/products/"+p+"/images", upload("g.png"), o.Access).Expect(201), "id")
	add("/v1/products", p)
	partner := customer(api, o)
	add("/v1/partners", partner)
	add("/v1/roles", s(t, api.post("/v1/roles", M{"code": "papel_de_a", "name": "Papel de A", "permissionCodes": A{"colors.read"}}, o).Expect(201), "id"))
	seller := api.member(o, "seller")
	add("/v1/users", api.memberID(o, seller.Email))
	api.invite(o, email("convidado"), "seller")
	add("/v1/users/invitations", s(t, api.get("/v1/users/invitations?status=pending", o).Expect(200), "[0].id"))
	add("/v1/auth/sessions", s(t, api.get("/v1/auth/sessions", o).Expect(200), "[0].familyId"))
	sup := supplier(api, o)
	warehouse := s(t, api.get("/v1/warehouses?isDefault=true&storeId="+api.store(o), o).Expect(200), "[0].id")
	add("/v1/purchase-orders", api.create(o, "/v1/purchase-orders", purchaseOrder(sup, api.store(o),
		A{M{"productId": p, "quantity": "1", "unitCost": "10"}})))
	add("/v1/purchase-receipts", api.create(o, "/v1/purchase-receipts", M{"supplierId": sup, "warehouseId": warehouse,
		"items": A{M{"productId": p, "quantity": "1", "unitCost": "10"}}}))
	add("/v1/sales-orders", api.create(o, "/v1/sales-orders", saleBody(api, o, A{M{"productId": p, "quantity": "1"}})))
	add("/v1/service-orders", api.create(o, "/v1/service-orders", serviceOrder(api, o, partner, A{})))
	// An NFS-e of the order, as the issue leaves it (the ACBr API is not in this test)
	document := uuid.NewString()
	exec(t, o.CompanyID, `insert into fiscal_document (tenant_id, id, kind, environment, source_type, source_id, source_code,
		status, amount, request, created_at) values (@tenant, $1, 'nfse', 'homologacao', 'service_order', $2, 'OS-1',
		'authorized', 10, '{}', now())`, document, ids["/v1/service-orders"])
	add("/v1/fiscal-documents", document)
	event := uuid.NewString()
	exec(t, o.CompanyID, `insert into fiscal_event (tenant_id, id, kind, environment, series, number_start, number_end, year, text,
		status, acbr_id, created_at) values (@tenant, $1, 'inutilization', 'homologacao', 1, 1, 1, 2026, 'Número pulado na emissão',
		'registered', 'inut-1', now())`, event)
	add("/v1/fiscal-events", event)
	title := api.create(o, "/v1/financial-titles", M{"kind": "payable", "description": "Conta de A",
		"categoryId": category(api, o, "2.05"), "totalAmount": "100"})
	add("/v1/financial-titles", title)
	add("/v1/financial-installments", s(t, api.get("/v1/financial-titles/"+title, o).Expect(200), "installments[0].id"))
	add("/v1/financial-transactions", s(t, api.post("/v1/financial-transactions", M{"accountId": bank, "direction": "debit",
		"amount": "10", "description": "Lançamento de A", "categoryId": category(api, o, "2.06")}, o).Expect(201), "id"))
	other := api.create(o, "/v1/financial-accounts", M{"name": "Poupança de A", "kind": "savings"})
	add("/v1/financial-transfers", api.create(o, "/v1/financial-transfers", M{"fromAccountId": bank, "toAccountId": other, "amount": "1"}))
	add("/v1/inventory-counts", api.create(o, "/v1/inventory-counts", M{"warehouseId": warehouse, "scope": "full"}))
	to := api.create(o, "/v1/warehouses", M{"storeId": api.store(o), "code": "DB", "name": "Vitrine de A"})
	add("/v1/stock/transfers", api.create(o, "/v1/stock/transfers", M{"fromWarehouseId": warehouse, "toWarehouseId": to,
		"items": A{M{"productId": p, "quantity": "1"}}}))
	add("/v1/stock/movements", s(t, api.get("/v1/stock/movements?productId="+p, o).Expect(200), "[0].id"))
	tracked := trackedProduct(api, o, "LOTE-A", "lot")
	api.post("/v1/stock/adjustments", M{"warehouseId": warehouse, "reason": "initial", "items": A{M{"productId": tracked,
		"quantity": "1", "unitCost": "1", "lots": A{M{"code": "LA1"}}}}}, o).Expect(201)
	add("/v1/stock/lots", s(t, api.get("/v1/stock/lots?productId="+tracked, o).Expect(200), "[0].id"))
	add("/v1/cash-sessions", openCash(api, o, "10"))
	add("/v1/sync/devices", s(t, api.put("/v1/sync/devices/"+uuidV7(), M{"platform": "android", "pending": 1}, o).Expect(201), "id"))
	add("/v1/fiscal/nfce-stations", s(t, api.put("/v1/fiscal/nfce-stations/"+uuidV7(), M{"name": "Caixa de A"}, o).Expect(201), "id"))
	// An invoice of A: its trial near the end
	exec(t, "", "update public.subscription set trial_ends_at = now() + interval '1 day' where company_id = $1", o.CompanyID)
	api.cycle(o.CompanyID, time.Now())
	add("/v1/billing/invoices", s(t, api.get("/v1/billing/invoices", o).Expect(200), "[0].id"))
	return ids
}

// bodyFor is a body that passes the validation of the route, so the answer is about the record
func bodyFor(method, path string) any {
	last := path[strings.LastIndex(path, "/")+1:]
	switch {
	case method == "GET" || method == "DELETE":
		return nil
	case last == "signature":
		return fileForm(pngImage(), "s.png", "image/png", "kind", "technician")
	case strings.HasSuffix(path, "/image") || last == "images" || last == "attachments":
		return upload("x.png")
	case strings.HasPrefix(path, "/v1/inventory-counts/") && last == "items":
		return M{"items": A{M{"productId": uuidV7(), "countedQuantity": "1"}}}
	}
	switch last {
	case "cancel":
		return M{"reason": "Isolamento"}
	case "status":
		return M{"status": "diagnosing"}
	case "approval":
		return M{"approved": true}
	case "assign":
		return M{"technicianId": uuidV7()}
	case "items", "equipments":
		return M{"items": A{}, "equipments": A{}}
	case "order":
		return M{"imageIds": A{}}
	case "close":
		return M{"closingAmountDeclared": "0"}
	case "supply", "withdrawal":
		return M{"amount": "1"}
	case "settle":
		return M{"accountId": uuidV7()}
	case "messages":
		return M{"body": "Isolamento"}
	case "discards":
		return M{"environment": "homologacao", "number": 1}
	case "complete", "deliver":
		return M{"solution": "Isolamento", "payments": A{}}
	}
	return rawJSON("null")
}

func TestIsolationOfEveryRouteOfTheOpenAPI(t *testing.T) {
	api := start(t)
	a := api.signup("Loja A")
	ids := fixtures(t, api, a)
	b := api.signup("Loja B")
	var idsOfA []string
	for key, id := range ids {
		if key != "{imageId}" || id != "" {
			idsOfA = append(idsOfA, id)
		}
	}
	leaks := func(text string) string {
		for _, id := range idsOfA {
			if strings.Contains(text, id) {
				return id
			}
		}
		return ""
	}
	// What A has before B calls anything
	snapshot := map[string]string{}
	for base, id := range ids {
		if strings.HasPrefix(base, "/v1/") {
			if reply := api.get(base+"/"+id, a); reply.Status == 200 {
				snapshot[base+"/"+id] = reply.Text()
			}
		}
	}
	doc := api.get("/openapi/v1.json", nil).Expect(200)
	paths := obj(t, at(doc, "paths"))
	routes := make([]string, 0, len(paths))
	for path := range paths {
		routes = append(routes, path)
	}
	sort.Strings(routes)

	// 1. The lists of B: none has an id of A (whatever the status of a list that wants a filter)
	for _, path := range routes {
		if strings.Contains(path, "{") || !strings.HasPrefix(path, "/v1/") || obj(t, paths[path])["get"] == nil {
			continue
		}
		// A stream (the events of the sync) answers until the token expires: its isolation is
		// TestTheEventsTellWhatChangedOnEveryReplica
		if at(paths[path], "get.responses.200.content.text/event-stream") != nil {
			continue
		}
		reply := api.get(path, b)
		truth(t, reply.Status < 500, path, ": ", reply.Status)
		if id := leaks(reply.Text()); id != "" {
			t.Errorf("GET %s with the token of B shows %s of A", path, id)
		}
	}
	// The lookups by the codes of A
	document := s(t, api.get("/v1/partners/"+ids["/v1/partners"], a).Expect(200), "name")
	api.get("/v1/partners?q="+url.QueryEscape(document), b).Expect(200)
	api.get("/v1/products/lookup?code=PROD-A", b).Expect(404)
	api.get("/v1/cash-sessions/current?storeId="+api.store(a), b).Expect(404)

	// 2. Every route with a path parameter, with the ids of A: 404; the PUT of a record last,
	// as it is an upsert that makes B a record of its own with the same id
	var puts []string
	covered := 0
	for _, path := range routes {
		if !strings.Contains(path, "{") {
			continue
		}
		if _, ok := notTenantScoped[path]; ok {
			continue
		}
		// The platform takes no token of a company at all (TestAnOperatorSignsInWithTOTP)
		if strings.HasPrefix(path, "/v1/platform/") {
			continue
		}
		open := strings.Index(path, "/{")
		base := path[:open]
		id, ok := ids[base]
		if !ok {
			t.Errorf("%s: no record of A for %s; add it to fixtures or to notTenantScoped", path, base)
			continue
		}
		concrete := strings.Replace(strings.Replace(path, path[open+1:strings.Index(path, "}")+1], id, 1), "{imageId}", ids["{imageId}"], 1)
		// An attachment of no one: the order of A is what B must not reach
		concrete = strings.Replace(concrete, "{attachmentId}", uuidV7(), 1)
		for _, method := range []string{"get", "post", "put", "patch", "delete"} {
			if obj(t, paths[path])[method] == nil {
				continue
			}
			upper := strings.ToUpper(method)
			if upper == "PUT" && strings.HasSuffix(path, "/{id}") {
				puts = append(puts, concrete)
				continue
			}
			covered++
			reply := api.send(upper, concrete, bodyFor(upper, path), b.Access)
			if reply.Status != 404 {
				t.Errorf("%s %s with the token of B: %d, want 404: %s", upper, path, reply.Status, reply.Text())
			} else if id := leaks(reply.Text()); id != "" {
				t.Errorf("%s %s with the token of B shows %s of A", upper, path, id)
			}
		}
	}
	t.Logf("%d calls of B on the records of A, %d PUTs", covered, len(puts))
	// The body is the record of A itself: where it names no other record of A, B gets a record
	// of its own with the same id (201); where it does, those are not found in B (422)
	statuses := map[int]int{}
	for _, path := range puts {
		body := rawJSON(snapshot[path])
		if snapshot[path] == "" {
			body = rawJSON("{}")
		}
		reply := api.send("PUT", path, body, b.Access)
		statuses[reply.Status]++
		switch reply.Status {
		case 201:
			api.get(path, b).Expect(200)
		case 404, 409, 422:
			if id := leaks(reply.Text()); id != "" {
				t.Errorf("PUT %s with the token of B shows %s of A", path, id)
			}
		default:
			t.Errorf("PUT %s with the token of B: %d: %s", path, reply.Status, reply.Text())
		}
	}

	t.Logf("the PUTs of B on the ids of A answered %v", statuses)

	// 3. The records of A are as they were
	for path, before := range snapshot {
		after := api.get(path, a).Expect(200)
		eqJSON(t, after, before, path)
	}
	api.get("/v1/colors/"+ids["trash"]+"/revisions", a).Expect(200)
	truth(t, slices.Contains(all(t, api.get("/v1/colors/trash", a).Expect(200), "data.id"), ids["trash"]), "the trash of A")
}
