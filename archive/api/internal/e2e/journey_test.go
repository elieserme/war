package e2e_test

// The main journey of 09 §4, in order and in one test: signup, signin, products, purchases,
// cash, sales, the closing of the cash, the check of the stock, revisions and trash, the
// isolation from a second company and the signout. The values are compared as exact
// decimal strings.

import (
	"bytes"
	"image"
	"image/color"
	"image/png"
	"slices"
	"strings"
	"testing"

	"github.com/shopspring/decimal"
)

func step(t *testing.T, name string) { t.Helper(); t.Log("— " + name) }

// stockOf is the line of the warehouse in GET /products/{id}/stock
func stockOf(t *testing.T, api *API, session *Session, product string) any {
	t.Helper()
	return at(api.get("/v1/products/"+product+"/stock", session).Expect(200), "[0]")
}

func TestTheMainJourney(t *testing.T) {
	api := start(t, "CORS_ENABLED", "false", "WEB_URL", "https://app.decisao.test")
	const barcode = "7891000315507"
	today := day(0)

	step(t, "Passo 0 — Saúde")
	api.get("/health/live", nil).Expect(200)
	api.get("/health/ready", nil).Expect(200)
	doc := api.get("/openapi/v1.json", nil).Expect(200)
	truth(t, at(doc, "paths./v1/products") != nil, "the document has the routes")
	page := api.get("/docs", nil)
	eq(t, page.Status, 200)
	truth(t, strings.HasPrefix(page.Header.Get("Content-Type"), "text/html"), page.Header)
	eq(t, api.send("GET", "/openapi/v1.json", nil, "", "Accept-Encoding", "gzip").Header.Get("Content-Encoding"), "gzip")
	preflight := api.send("OPTIONS", "/v1/products", nil, "", "Origin", "https://app.decisao.test",
		"Access-Control-Request-Method", "GET")
	for name := range preflight.Header {
		truth(t, !strings.HasPrefix(name, "Access-Control-"), "a CORS header without CORS: ", name)
	}

	step(t, "Passo 1 — Signup")
	ownerEmail, companyID := email("owner"), cnpj()
	body := signupBody(ownerEmail, companyID, "Loja Jornada")
	auth := api.post("/v1/auth/signup", body, nil).Expect(201)
	truth(t, isText(auth, "accessToken") && isText(auth, "refreshToken"), "the tokens")
	eq(t, s(t, auth, "company.cnpj"), companyID)
	eqJSON(t, at(auth, "roles"), `["owner"]`)
	api.post("/v1/auth/signup", body, nil).Problem(409, "company_already_registered")
	invalid := signupBody(email("outra"), "11111111111111", "Inválida")
	api.post("/v1/auth/signup", invalid, nil).Invalid("company.cnpj")
	o := sessionOf(t, auth, ownerEmail)
	stores := api.get("/v1/stores", o).Expect(200)
	eq(t, size(t, stores), 1)
	eq(t, s(t, stores, "[0].name"), "MATRIZ")
	storeID := s(t, stores, "[0].id")
	warehouses := api.get("/v1/warehouses", o).Expect(200)
	eq(t, size(t, warehouses), 1)
	eq(t, s(t, warehouses, "[0].name"), "Principal")
	eqJSON(t, at(warehouses, "[0].isDefault"), `true`)
	warehouseID := s(t, warehouses, "[0].id")
	units := api.get("/v1/units?code=UN", o).Expect(200)
	eq(t, size(t, units), 1)
	unitID := s(t, units, "[0].id")
	methods := api.get("/v1/payment-methods?size=50", o).Expect(200)
	cash := s(t, find(t, methods, "kind", "cash"), "id")
	eq(t, s(t, find(t, methods, "kind", "cash"), "name"), "Dinheiro")
	pix := s(t, find(t, methods, "kind", "pix"), "id")
	termID := s(t, find(t, api.get("/v1/payment-terms", o).Expect(200), "name", "30 dias"), "id")
	cashAccountID := s(t, find(t, api.get("/v1/financial-accounts", o).Expect(200), "name", "Caixa da loja"), "id")
	eq(t, s(t, find(t, api.get("/v1/financial-accounts", o).Expect(200), "name", "Caixa da loja"), "kind"), "cash")
	eq(t, scalar[int64](t, o.CompanyID, `select count(*) filter (where uuid_extract_version(id) <> 7) from
		(select id from public.custom_user where email = $1 union all select id from store where tenant_id = @tenant) ids`, ownerEmail), int64(0))

	step(t, "Passo 2 — Signin e sessão")
	api.post("/v1/auth/signin", M{"email": ownerEmail, "password": "Errada@2026"}, nil).Problem(401, "invalid_credentials")
	o = api.signin(ownerEmail, password)
	me := api.get("/v1/auth/me", o).Expect(200)
	truth(t, slices.Contains(all(t, at(me, "roles"), ""), "owner"), "owner in the roles")
	eq(t, s(t, me, "company.cnpj"), companyID)
	api.get("/v1/products", nil).Expect(401)
	rotated := s(t, api.post("/v1/auth/refresh", M{"refreshToken": o.Refresh}, nil).Expect(200), "refreshToken")
	truth(t, rotated != o.Refresh, "a new refresh token")
	api.post("/v1/auth/refresh", M{"refreshToken": o.Refresh}, nil).Expect(401)
	api.post("/v1/auth/refresh", M{"refreshToken": rotated}, nil).Expect(401)
	o = api.signin(ownerEmail, password)

	step(t, "Passo 3 — Cadastro de produtos")
	categoryID := api.create(o, "/v1/product-categories", M{"name": "Acessórios"})
	category := api.send("PUT", "/v1/product-categories/"+categoryID+"/image", fileForm(photo(800, 600), "c.png", "image/png"), o.Access).Expect(200)
	imageURL, _, _ := strings.Cut(s(t, category, "imageUrl"), "?")
	truth(t, strings.Contains(imageURL, o.CompanyID+"/categories/"+categoryID+"/") && strings.HasSuffix(imageURL, ".jpg"), imageURL)
	api.create(o, "/v1/brands", M{"name": "Genérica"})
	productA := api.create(o, "/v1/products", M{"sku": "CABO-001", "name": "Cabo USB-C", "barcode": barcode, "unitId": unitID,
		"categoryId": categoryID, "salePrice": "29.90", "controlsStock": true})
	productB := api.create(o, "/v1/products", M{"sku": "CARR-001", "name": "Carregador 20W", "unitId": unitID,
		"categoryId": categoryID, "salePrice": "89.90"})
	serviceC := api.create(o, "/v1/products", M{"kind": "service", "sku": "SERV-001", "name": "Instalação", "unitId": unitID,
		"salePrice": "50.00", "controlsStock": false})
	duplicate := api.post("/v1/products", M{"sku": "CABO-001", "name": "Outro", "unitId": unitID, "salePrice": "1"}, o)
	duplicate.Expect(409)
	eq(t, len(duplicate.Body), 0)
	productImage := api.send("PUT", "/v1/products/"+productA+"/image", upload("a.png"), o.Access).Expect(200)
	truth(t, isText(productImage, "imageUrl"), "the image of A")
	eq(t, s(t, api.get("/v1/products/lookup?code="+barcode, o).Expect(200), "id"), productA)
	contains := api.get("/v1/products?name:contains=cabo", o)
	eqList(t, all(t, contains.Expect(200), "id"), productA)
	eq(t, contains.Header.Get("X-Total-Count"), "1")
	// No balance yet: the line of the warehouse comes with the first movement
	eqJSON(t, api.get("/v1/products/"+productA+"/stock", o).Expect(200), `[]`)

	step(t, "Passo 4 — Compra e entrada no estoque")
	supplierID := api.create(o, "/v1/partners", M{"personType": "company", "document": numericCNPJ(), "name": "Distribuidora Teste",
		"isCustomer": false, "isSupplier": true})
	order := func(items A, freight string) any {
		t.Helper()
		return api.post("/v1/purchase-orders", M{"supplierId": supplierID, "storeId": storeID, "warehouseId": warehouseID,
			"paymentTermId": termID, "freightAmount": freight, "items": items}, o).Expect(201)
	}
	// send → receive → the invoice on the receipt → confirm
	receive := func(orderID string) string {
		t.Helper()
		eq(t, s(t, api.action("/v1/purchase-orders/"+orderID+"/send", o).Expect(200), "status"), "sent")
		receipt := api.action("/v1/purchase-orders/"+orderID+"/receive", o).Expect(201)
		eq(t, s(t, receipt, "status"), "draft")
		receiptID := s(t, receipt, "id")
		changed := obj(t, clone(receipt))
		changed["invoiceNumber"], changed["invoiceDate"] = "1234", "2026-10-20"
		api.put("/v1/purchase-receipts/"+receiptID, changed, o).Expect(204)
		eq(t, s(t, api.action("/v1/purchase-receipts/"+receiptID+"/confirm", o).Expect(200), "status"), "confirmed")
		return receiptID
	}
	order1 := order(A{
		M{"productId": productA, "quantity": "10", "unitCost": "10.00"},
		M{"productId": productB, "quantity": "5", "unitCost": "40.00"}}, "10.00")
	eq(t, s(t, order1, "status"), "draft")
	eq(t, s(t, order1, "subtotal"), "300.00")
	eq(t, s(t, order1, "total"), "310.00")
	eq(t, s(t, order1, "code"), "PC-000001")
	orderID := s(t, order1, "id")
	receiptID := receive(orderID)
	received := api.get("/v1/purchase-orders/"+orderID, o).Expect(200)
	eq(t, s(t, received, "status"), "received")
	eqList(t, all(t, at(received, "items"), "receivedQuantity"), "10.0000", "5.0000")
	a := stockOf(t, api, o, productA)
	eq(t, s(t, a, "quantity"), "10.0000")
	eq(t, s(t, a, "averageCost"), "10.3330")
	b := stockOf(t, api, o, productB)
	eq(t, s(t, b, "quantity"), "5.0000")
	eq(t, s(t, b, "averageCost"), "41.3340")
	payables := api.get("/v1/financial-titles?kind=payable&sourceType=purchase_receipt&sourceId="+receiptID, o).Expect(200)
	eq(t, size(t, payables), 1)
	eq(t, s(t, payables, "[0].totalAmount"), "310.00")
	eq(t, s(t, payables, "[0].status"), "open")
	eqList(t, all(t, at(payables, "[0].installments"), "dueDate"), "2026-11-19")
	receive(s(t, order(A{M{"productId": productA, "quantity": "10", "unitCost": "12.00"}}, "0"), "id"))
	a = stockOf(t, api, o, productA)
	eq(t, s(t, a, "quantity"), "20.0000")
	eq(t, s(t, a, "averageCost"), "11.1665")
	productAFound := api.get("/v1/products/"+productA, o).Expect(200)
	eq(t, s(t, productAFound, "costPrice"), "12.0000")
	eq(t, s(t, productAFound, "averageCost"), "11.1665")

	step(t, "Passo 5 — Caixa")
	sale := func(items A, payments A) M {
		return M{"channel": "pos", "storeId": storeID, "customerId": nil, "complete": true, "items": items, "payments": payments}
	}
	sale1 := sale(A{
		M{"productId": productA, "quantity": "3", "unitPrice": "29.90"},
		M{"productId": productB, "quantity": "1", "unitPrice": "89.90", "discountPercent": "5"},
	}, A{
		M{"paymentMethodId": pix, "amount": "100.00"},
		M{"paymentMethodId": cash, "amount": "75.10", "receivedAmount": "80.00"},
	})
	api.post("/v1/sales-orders", sale1, o).Problem(409, "cash_session_required")
	opened := api.post("/v1/cash-sessions/open", M{"storeId": storeID, "financialAccountId": cashAccountID, "openingAmount": "100.00"}, o).Expect(201)
	eq(t, s(t, opened, "status"), "open")
	sessionID := s(t, opened, "id")
	eq(t, s(t, api.get("/v1/cash-sessions/current?storeId="+storeID, o).Expect(200), "id"), sessionID)

	step(t, "Passo 6 — Venda (PDV)")
	// The payments add up to 170.00, not 175.10: refused, and the stock stays
	wrong := obj(t, clone(sale1))
	obj(t, arr(t, wrong["payments"])[1])["amount"] = "70.00"
	api.post("/v1/sales-orders", wrong, o).Invalid("payments")
	eq(t, s(t, stockOf(t, api, o, productA), "quantity"), "20.0000")
	created := api.post("/v1/sales-orders", sale1, o).Expect(201)
	sale1ID := s(t, created, "id")
	eq(t, s(t, created, "status"), "completed")
	eq(t, s(t, created, "subtotal"), "179.60")
	eq(t, s(t, created, "discountAmount"), "4.50")
	eq(t, s(t, created, "total"), "175.10")
	eq(t, s(t, created, "changeAmount"), "4.90")
	eq(t, s(t, created, "totalCost"), "74.83")
	eq(t, s(t, created, "code"), "PV-000001")
	eq(t, s(t, find(t, at(created, "items"), "productId", productA), "total"), "89.70")
	eq(t, s(t, find(t, at(created, "items"), "productId", productA), "unitCost"), "11.1665")
	eq(t, s(t, find(t, at(created, "items"), "productId", productB), "total"), "85.40")
	eq(t, s(t, find(t, at(created, "items"), "productId", productB), "unitCost"), "41.3340")
	a = stockOf(t, api, o, productA)
	eq(t, s(t, a, "quantity"), "17.0000")
	eq(t, s(t, a, "averageCost"), "11.1665")
	eq(t, s(t, stockOf(t, api, o, productB), "quantity"), "4.0000")
	receivables := api.get("/v1/financial-titles?kind=receivable&sourceType=sales_order&sourceId="+sale1ID, o).Expect(200)
	total := decimal.Zero
	for _, title := range arr(t, receivables) {
		eq(t, s(t, title, "status"), "paid")
		total = total.Add(number(t, s(t, title, "totalAmount")))
	}
	eq(t, money(total), "175.10")
	movementsBefore := size(t, api.get("/v1/stock/movements?productId="+productA, o).Expect(200))
	short := api.post("/v1/sales-orders", sale(A{M{"productId": productA, "quantity": "18"}}, A{M{"paymentMethodId": pix, "amount": "538.20"}}), o).
		Problem(409, "insufficient_stock")
	truth(t, strings.Contains(jsonOf(short), "17"), jsonOf(short))
	eq(t, s(t, stockOf(t, api, o, productA), "quantity"), "17.0000")
	eq(t, size(t, api.get("/v1/stock/movements?productId="+productA, o).Expect(200)), movementsBefore)
	quote := api.post("/v1/sales-orders", M{"storeId": storeID, "status": "quote",
		"items": A{M{"productId": productB, "quantity": "2", "unitPrice": "89.90"}}}, o).Expect(201)
	eq(t, s(t, quote, "status"), "quote")
	eq(t, s(t, quote, "code"), "PV-000002")
	quoteID := s(t, quote, "id")
	eq(t, s(t, api.action("/v1/sales-orders/"+quoteID+"/confirm", o).Expect(200), "status"), "confirmed")
	b = stockOf(t, api, o, productB)
	eq(t, s(t, b, "quantity"), "4.0000")
	eq(t, s(t, b, "reserved"), "2.0000")
	eq(t, s(t, b, "available"), "2.0000")
	api.post("/v1/sales-orders", sale(A{M{"productId": productB, "quantity": "3"}}, A{M{"paymentMethodId": pix, "amount": "269.70"}}), o).
		Problem(409, "insufficient_stock")
	api.post("/v1/sales-orders/"+quoteID+"/cancel", M{"reason": "Cliente desistiu"}, o).Expect(200)
	b = stockOf(t, api, o, productB)
	eq(t, s(t, b, "reserved"), "0.0000")
	eq(t, s(t, b, "available"), "4.0000")
	sale2 := api.post("/v1/sales-orders", sale(A{M{"productId": productA, "quantity": "1", "unitPrice": "29.90"}},
		A{M{"paymentMethodId": cash, "amount": "29.90"}}), o).Expect(201)
	sale2ID := s(t, sale2, "id")
	eq(t, s(t, stockOf(t, api, o, productA), "quantity"), "16.0000")
	eq(t, s(t, api.post("/v1/sales-orders/"+sale2ID+"/cancel", M{"reason": "Erro de digitação"}, o).Expect(200), "status"), "cancelled")
	eq(t, s(t, stockOf(t, api, o, productA), "quantity"), "17.0000")
	eqList(t, all(t, api.get("/v1/financial-titles?sourceType=sales_order&sourceId="+sale2ID, o).Expect(200), "status"), "cancelled")
	truth(t, slices.Contains(all(t, api.get("/v1/financial-transactions?accountId="+cashAccountID, o).Expect(200), "kind"), "reversal"),
		"a reversal in the cash")

	step(t, "Passo 7 — Fechamento de caixa")
	summary := api.get("/v1/cash-sessions/"+sessionID+"/summary", o).Expect(200)
	eq(t, s(t, summary, "cashSales"), "75.10")
	eq(t, s(t, find(t, at(summary, "methods"), "kind", "pix"), "amount"), "100.00")
	eq(t, s(t, summary, "expected"), "175.10")
	closed := api.post("/v1/cash-sessions/"+sessionID+"/close", M{"closingAmountDeclared": "175.10"}, o).Expect(200)
	eq(t, s(t, closed, "status"), "closed")
	eq(t, s(t, closed, "difference"), "0.00")

	step(t, "Passo 8 — Conferência do estoque")
	balances := api.get("/v1/stock/balances?warehouseId="+warehouseID+"&nonZero=true&sort=sku", o).Expect(200)
	eqList(t, all(t, balances, "productId"), productA, productB)
	eqList(t, all(t, balances, "quantity"), "17.0000", "4.0000")
	movements := func(product string) []string {
		var out []string
		list := arr(t, api.get("/v1/products/"+product+"/movements?size=50", o).Expect(200))
		slices.Reverse(list)
		for _, m := range list {
			out = append(out, s(t, m, "reason")+" "+s(t, m, "direction")+" "+s(t, m, "quantity")+" → "+s(t, m, "balanceAfter"))
		}
		return out
	}
	eqList(t, movements(productA),
		"purchase in 10.0000 → 10.0000", "purchase in 10.0000 → 20.0000", "sale out 3.0000 → 17.0000",
		"sale out 1.0000 → 16.0000", "sale_return in 1.0000 → 17.0000")
	eqList(t, movements(productB), "purchase in 5.0000 → 5.0000", "sale out 1.0000 → 4.0000")
	valuation := report(api, o, "/v1/reports/stock-valuation?warehouseId="+warehouseID)
	eq(t, s(t, find(t, at(valuation, "rows"), "sku", "CABO-001"), "total"), "189.83")
	eq(t, s(t, find(t, at(valuation, "rows"), "sku", "CARR-001"), "total"), "165.34")
	eq(t, s(t, valuation, "totals.total"), "355.17")
	valuationPDF := api.get("/v1/reports/stock-valuation?warehouseId="+warehouseID+"&format=pdf", o)
	disposition := valuationPDF.Header.Get("Content-Disposition")
	truth(t, strings.HasPrefix(disposition, `attachment; filename="valorizacao-do-estoque-`) && strings.HasSuffix(disposition, `.pdf"`), disposition)
	text := pdf(api, o, "/v1/reports/stock-valuation?warehouseId="+warehouseID+"&format=pdf")
	for _, part := range []string{"Loja Jornada", "R$ 189,83", "R$ 165,34", "R$ 355,17"} {
		has(t, text, part)
	}
	period := "dateFrom=" + today + "&dateTo=" + today
	abc := report(api, o, "/v1/reports/abc-curve?criterion=revenue&"+period)
	eqList(t, all(t, at(abc, "rows"), "sku"), "CABO-001", "CARR-001")
	eqList(t, all(t, at(abc, "rows"), "revenue"), "89.70", "85.40")
	eqList(t, all(t, at(abc, "rows"), "percent"), "51.23", "48.77")
	eqList(t, all(t, at(abc, "rows"), "cumulative"), "51.23", "100.00")
	eqList(t, all(t, at(abc, "rows"), "abcClass"), "A", "C")
	text = pdf(api, o, "/v1/reports/abc-curve?format=pdf&criterion=revenue&"+period)
	for _, part := range []string{"Curva ABC", "51,23%", "100,00%"} {
		has(t, text, part)
	}
	text = pdf(api, o, "/v1/reports/price-list?format=pdf")
	has(t, text, "CABO-001")
	has(t, text, "R$ 29,90")
	truth(t, !strings.Contains(text, "Custo"), "no cost column: ", text)
	api.get("/v1/reports/sales?dateFrom=2026-01-01&dateTo=2027-06-30", o).Invalid("dateTo")
	eqJSON(t, at(report(api, o, "/v1/reports/low-stock"), "rows"), `[]`)
	full := obj(t, api.get("/v1/products/"+productA, o).Expect(200))
	full["minStock"] = "20"
	api.put("/v1/products/"+productA, full, o).Expect(204)
	eqList(t, all(t, at(report(api, o, "/v1/reports/low-stock"), "rows"), "sku"), "CABO-001")
	eq(t, scalar[int64](t, o.CompanyID, `select count(*) from stock_balance b where b.tenant_id = @tenant and b.quantity <> (select
		coalesce(sum(case when m.direction = 'in' then m.quantity else -m.quantity end), 0) from stock_movement m
		where m.tenant_id = b.tenant_id and m.product_id = b.product_id and m.warehouse_id = b.warehouse_id)`), int64(0))
	open := decimal.Zero
	for _, title := range arr(t, api.get("/v1/financial-titles?kind=payable&status=open", o).Expect(200)) {
		open = open.Add(number(t, s(t, title, "totalAmount")))
	}
	eq(t, money(open), "430.00")

	step(t, "Passo 9 — Revisões, exclusão e restauração")
	full = obj(t, api.get("/v1/products/"+productA, o).Expect(200))
	full["salePrice"] = "31.90"
	api.put("/v1/products/"+productA, full, o).Expect(204)
	revisions := arr(t, api.get("/v1/products/"+productA+"/revisions", o).Expect(200))
	first, last := revisions[0], revisions[len(revisions)-1]
	eq(t, s(t, first, "type"), "create")
	eq(t, s(t, first, "data.salePrice"), "29.90")
	eq(t, s(t, last, "type"), "update")
	eq(t, s(t, last, "data.salePrice"), "31.90")
	eq(t, s(t, first, "userId"), o.UserID)
	eq(t, s(t, last, "userId"), o.UserID)
	// The balance refers to A: a conflict of the database, without a body
	inUse := api.delete("/v1/products/"+productA, o)
	inUse.Expect(409)
	eq(t, len(inUse.Body), 0)
	api.delete("/v1/products/"+serviceC, o).Expect(204)
	truth(t, !slices.Contains(all(t, api.get("/v1/products?size=50", o).Expect(200), "id"), serviceC), "C left the list")
	trashed := find(t, api.get("/v1/products/trash", o).Expect(200), "data.id", serviceC)
	eq(t, s(t, trashed, "type"), "delete")
	eq(t, s(t, trashed, "userId"), o.UserID)
	eq(t, s(t, trashed, "data.sku"), "SERV-001")
	record := query(t, o.CompanyID, `select r.rev_type, r.data->>'sku' as sku, v.user_id::text as user_id from audit_record r
		join audit_revision v on v.tenant_id = r.tenant_id and v.id = r.revision_id
		where r.tenant_id = @tenant and r.entity_type = 'Product' and r.entity_id = $1
		order by r.revision_id desc limit 1`, serviceC)[0]
	eq(t, jsonOf(record["rev_type"]), "2")
	eq(t, record["sku"], any("SERV-001"))
	eq(t, record["user_id"], any(o.UserID))
	newC := api.create(o, "/v1/products", M{"kind": "service", "sku": "SERV-001", "name": "Instalação nova", "unitId": unitID, "salePrice": "60.00"})
	// The SKU is taken by the new product: a conflict without a body
	taken := api.action("/v1/products/"+serviceC+"/restore", o)
	taken.Expect(409)
	eq(t, len(taken.Body), 0)
	api.delete("/v1/products/"+newC, o).Expect(204)
	eq(t, s(t, api.action("/v1/products/"+serviceC+"/restore", o).Expect(200), "id"), serviceC)
	types := all(t, api.get("/v1/products/"+serviceC+"/revisions", o).Expect(200), "type")
	eqList(t, types[len(types)-2:], "delete", "create")
	truth(t, !slices.Contains(all(t, api.get("/v1/products/trash", o).Expect(200), "data.id"), serviceC), "C left the trash")

	step(t, "Passo 10 — Isolamento entre tenants")
	other := api.signup("Loja Outra")
	eq(t, api.get("/v1/products/count", other).Text(), "0")
	list := api.get("/v1/products", other)
	eqJSON(t, list.Expect(200), `[]`)
	eq(t, list.Header.Get("X-Total-Count"), "0")
	api.get("/v1/products/"+productA, other).Expect(404)
	api.get("/v1/products/"+productA+"/stock", other).Expect(404)
	api.get("/v1/sales-orders/"+sale1ID, other).Expect(404)
	api.delete("/v1/products/"+productA, other).Expect(404)
	before := api.get("/v1/products/"+productA, o).Expect(200)
	api.put("/v1/products/"+productA, M{"sku": "INTRUSO", "name": "Intruso", "unitId": api.unitID(other, "UN"), "salePrice": "1"}, other).Expect(201)
	eqJSON(t, api.get("/v1/products/"+productA, o).Expect(200), jsonOf(before))
	otherStore := api.store(other)
	otherPix := methodID(api, other, "pix")
	api.post("/v1/sales-orders", M{"storeId": otherStore, "complete": true,
		"items":    A{M{"productId": productB, "quantity": "1"}},
		"payments": A{M{"paymentMethodId": otherPix, "amount": "89.90"}}}, other).Invalid("items[0].productId")
	api.get("/v1/products/lookup?code="+barcode, other).Expect(404)
	eqJSON(t, api.get("/v1/products/trash", other).Expect(200), `[]`)
	api.get("/v1/products/"+serviceC+"/revisions", other).Expect(404)
	api.action("/v1/products/"+serviceC+"/restore", other).Expect(404)
	values := map[string]string{"dateFrom": today, "dateTo": today, "kind": "receivable", "month": today[:7]}
	for _, entry := range arr(t, report(api, other, "/v1/reports")) {
		id := s(t, entry, "id")
		if id == "cash-session" || id == "inventory-count-sheet" {
			continue
		}
		query := ""
		for _, param := range arr(t, at(entry, "params")) {
			if value, ok := values[s(t, param, "name")]; ok && (at(param, "required") == true || id == "dre") {
				query += "&" + s(t, param, "name") + "=" + value
			}
		}
		answer := api.get("/v1/reports/"+id+"?format=json"+query, other)
		truth(t, answer.Status == 200 && !strings.Contains(answer.Text(), "CABO-001") && !strings.Contains(answer.Text(), "CARR-001"), id, ": ", answer.Text())
	}
	api.get("/v1/reports/cash-session?sessionId="+sessionID, other).Expect(404)
	intruder := api.get("/v1/products/lookup?code=INTRUSO", other).Expect(200)
	eq(t, s(t, intruder, "id"), productA)
	warehouseB := defaultWarehouse(t, api, other)
	api.post("/v1/stock/adjustments", M{"warehouseId": warehouseB, "reason": "initial",
		"items": A{M{"productId": productA, "quantity": "1", "unitCost": "1"}}}, other).Expect(201)
	firstOther := api.post("/v1/sales-orders", M{"storeId": otherStore, "complete": true,
		"items":    A{M{"productId": productA, "quantity": "1"}},
		"payments": A{M{"paymentMethodId": otherPix, "amount": "1.00"}}}, other).Expect(201)
	eq(t, s(t, firstOther, "code"), "PV-000001")
	eq(t, scalar[int64](t, o.CompanyID, "select count(*) from product where tenant_id = @tenant and id in ($1, $2)", productA, productB), int64(2))
	eq(t, scalar[int64](t, other.CompanyID, "select count(*) from product where tenant_id = @tenant and id in ($1, $2)", productA, productB), int64(1))

	step(t, "Passo 11 — Signout")
	api.post("/v1/auth/signout", M{"refreshToken": o.Refresh}, o).Expect(204)
	api.post("/v1/auth/refresh", M{"refreshToken": o.Refresh}, nil).Expect(401)
}

// photo is a PNG of the size without transparency (it becomes a JPEG)
func photo(width, height int) []byte {
	img := image.NewRGBA(image.Rect(0, 0, width, height))
	for y := range height {
		for x := range width {
			img.Set(x, y, color.RGBA{uint8(x), uint8(y), 120, 255})
		}
	}
	var buf bytes.Buffer
	png.Encode(&buf, img)
	return buf.Bytes()
}

// number is the decimal text as a decimal
func number(t *testing.T, text string) decimal.Decimal {
	t.Helper()
	d, err := decimal.NewFromString(text)
	if err != nil {
		t.Fatal(err)
	}
	return d
}

func money(d decimal.Decimal) string { return d.StringFixed(2) }
