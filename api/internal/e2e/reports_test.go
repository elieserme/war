package e2e_test

// Reports in JSON, CSV and PDF from the same query (04 §12.2, 02 §17)

import (
	"bytes"
	"compress/zlib"
	"io"
	"net/url"
	"slices"
	"strings"
	"testing"
)

// winAnsi is 0x80..=0x9F of WinAnsi; the rest of 0x20..=0xFF is Latin-1
var winAnsi = map[byte]rune{0x80: '€', 0x85: '…', 0x91: '‘', 0x92: '’', 0x93: '“', 0x94: '”', 0x95: '•', 0x96: '–', 0x97: '—'}

// pdfText is the text the content streams of the PDF draw (the strings of their Tj), as a
// reader would show it: the runs on the same baseline joined, one line per baseline
func pdfText(t *testing.T, data []byte) string {
	t.Helper()
	var out strings.Builder
	marker := []byte("/FlateDecode >>\nstream\n")
	for rest := data; ; {
		i := bytes.Index(rest, marker)
		if i < 0 {
			break
		}
		rest = rest[i+len(marker):]
		end := bytes.Index(rest, []byte("\nendstream"))
		if end < 0 {
			t.Fatal("a stream without its end")
		}
		reader, err := zlib.NewReader(bytes.NewReader(rest[:end]))
		if err != nil {
			t.Fatal(err)
		}
		content, err := io.ReadAll(reader)
		if err != nil {
			t.Fatal(err)
		}
		rest = rest[end:]
		lastY := ""
		for _, line := range bytes.Split(content, []byte("\n")) {
			// BT <gray> g /<font> <size> Tf <x> <y> Td (<text>) Tj ET
			open := bytes.Index(line, []byte(" Td ("))
			if open < 0 || !bytes.HasSuffix(line, []byte(") Tj ET")) {
				continue
			}
			position := bytes.Fields(line[:open])
			y := string(position[len(position)-1])
			if lastY != "" && y != lastY {
				out.WriteByte('\n')
			}
			lastY = y
			out.WriteString(pdfString(line[open+5 : len(line)-len(") Tj ET")]))
		}
		out.WriteByte('\n')
	}
	return out.String()
}

// pdfString decodes the escapes of a PDF string and its WinAnsi bytes
func pdfString(raw []byte) string {
	var text []rune
	for k := 0; k < len(raw); k++ {
		b := raw[k]
		if b == '\\' && k+1 < len(raw) {
			k++
			if raw[k] >= '0' && raw[k] <= '7' && k+2 < len(raw) {
				b = (raw[k]-'0')<<6 | (raw[k+1]-'0')<<3 | (raw[k+2] - '0')
				k += 2
			} else {
				b = raw[k]
			}
		}
		if r, ok := winAnsi[b]; ok {
			text = append(text, r)
		} else {
			text = append(text, rune(b))
		}
	}
	return string(text)
}

// pdf downloads the report as a PDF and answers its text
func pdf(api *API, session *Session, path string) string {
	api.t.Helper()
	reply := api.get(path, session)
	eq(api.t, reply.Status, 200, reply.Text())
	eq(api.t, reply.Header.Get("Content-Type"), "application/pdf")
	eq(api.t, reply.Header.Get("Cache-Control"), "no-store")
	truth(api.t, bytes.HasPrefix(reply.Body, []byte("%PDF-")), "a PDF")
	return pdfText(api.t, reply.Body)
}

func has(t *testing.T, text, part string) {
	t.Helper()
	truth(t, strings.Contains(text, part), "no \""+part+"\" in:\n"+text)
}

// reportStocked is a product with 10 in the default warehouse at cost 4, minimum 20
func reportStocked(api *API, owner *Session, sku, price string) string {
	api.t.Helper()
	id := api.create(owner, "/v1/products", M{"sku": sku, "name": "Produto " + sku, "unitId": api.unitID(owner, "UN"),
		"salePrice": price, "minStock": "20"})
	api.post("/v1/stock/adjustments", M{"warehouseId": defaultWarehouse(api.t, api, owner), "reason": "initial",
		"items": A{M{"productId": id, "quantity": "10", "unitCost": "4"}}}, owner).Expect(201)
	return id
}

// sold is a completed sale paid by pix
func sold(api *API, session *Session, product, quantity, amount string) string {
	api.t.Helper()
	return api.create(session, "/v1/sales-orders", M{"storeId": api.store(session), "complete": true,
		"items":    A{M{"productId": product, "quantity": quantity}},
		"payments": A{M{"paymentMethodId": methodID(api, session, "pix"), "amount": amount}}})
}

func report(api *API, session *Session, path string) any {
	api.t.Helper()
	return api.get(path, session).Expect(200)
}

func TestThePriceListInTheThreeFormats(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	cat := api.create(o, "/v1/product-categories", M{"name": "Acessórios"})
	unit := api.unitID(o, "UN")
	api.create(o, "/v1/products", M{"sku": "CAPA", "name": "Capa de silicone", "unitId": unit, "categoryId": cat,
		"salePrice": "1234.5", "costPrice": "10"})
	api.create(o, "/v1/products", M{"sku": "PEL", "name": "Película", "unitId": unit, "salePrice": "20"})
	catalog := report(api, o, "/v1/reports")
	truth(t, slices.Contains(all(t, catalog, "id"), "price-list"), "price-list in the catalog")
	truth(t, slices.Contains(all(t, at(find(t, catalog, "id", "price-list"), "params"), "name"), "categoryId"), "categoryId")
	list := report(api, o, "/v1/reports/price-list")
	eqList(t, all(t, at(list, "rows"), "name"), "Capa de silicone", "Película")
	eqList(t, all(t, at(list, "rows"), "group"), "Acessórios", "Sem categoria")
	eq(t, s(t, list, "rows[0].salePrice"), "1234.50")
	truth(t, !slices.Contains(all(t, at(list, "columns"), "key"), "cost"), "no cost")
	eq(t, s(t, list, "totals.count"), "2")
	truth(t, slices.Contains(all(t, at(report(api, o, "/v1/reports/price-list?withCost=true"), "columns"), "key"), "margin"), "the margin")
	csv := api.get("/v1/reports/price-list?format=csv", o)
	eq(t, csv.Status, 200)
	disposition := csv.Header.Get("Content-Disposition")
	truth(t, strings.HasPrefix(disposition, `attachment; filename="lista-de-precos-`), disposition)
	truth(t, strings.HasPrefix(csv.Text(), "\xEF\xBB\xBFCategoria;SKU;"), csv.Text())
	truth(t, strings.Contains(csv.Text(), "Acessórios;CAPA;;Capa de silicone;UN;1234,50;"), csv.Text())
	text := pdf(api, o, "/v1/reports/price-list?format=pdf&categoryId="+cat)
	has(t, text, "Lista de preços")
	has(t, text, "Categoria: Acessórios")
	has(t, text, "Capa de silicone")
	has(t, text, "R$ 1.234,50")
	has(t, text, "Página 1 de 1")
	truth(t, !strings.Contains(text, "Película"), text)
}

func TestTheCSVStartsWithTheByteOrderMark(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	reply := api.get("/v1/reports/price-list?format=csv", o)
	eq(t, reply.Status, 200)
	truth(t, bytes.HasPrefix(reply.Body, []byte{0xEF, 0xBB, 0xBF}), "the BOM")
	truth(t, strings.HasPrefix(reply.Header.Get("Content-Type"), "text/csv"), reply.Header)
}

func TestAnEmptyReportIsAPDFWithTheMessage(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	has(t, pdf(api, o, "/v1/reports/price-list?format=pdf&kind=service"), "Nenhum registro encontrado para os filtros informados.")
}

func TestTheParametersAreChecked(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	wrong := api.get("/v1/reports/price-list?kind=nada", o).Expect(422)
	_, ok := obj(t, at(wrong, "errors"))["kind"].([]any)
	truth(t, ok, jsonOf(wrong))
	for _, path := range []string{"/v1/reports/price-list?categoryId=x", "/v1/reports/price-list?format=xls"} {
		api.get(path, o).Expect(422)
	}
	api.get("/v1/reports/nada", o).Expect(404)
	technician := api.member(o, "technician")
	truth(t, !slices.Contains(all(t, report(api, technician, "/v1/reports"), "id"), "stock-position"), "stock-position for a technician")
}

func TestEveryReportRunsInTheThreeFormats(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	a, b := reportStocked(api, o, "A", "50"), reportStocked(api, o, "B", "20")
	session := openCash(api, o, "50")
	sold(api, o, a, "2", "100")
	sold(api, o, b, "1", "20")
	count := api.create(o, "/v1/inventory-counts", M{"warehouseId": defaultWarehouse(t, api, o), "scope": "full"})
	api.action("/v1/inventory-counts/"+count+"/start", o).Expect(200)
	today := day(0)
	values := map[string]string{"dateFrom": today, "dateTo": today, "kind": "receivable",
		"sessionId": session, "countId": count, "month": today[:7]}
	catalog := arr(t, report(api, o, "/v1/reports"))
	eq(t, len(catalog), 16)
	for _, entry := range catalog {
		id := s(t, entry, "id")
		query := "/v1/reports/" + id + "?"
		for _, param := range arr(t, at(entry, "params")) {
			name := s(t, param, "name")
			if value, ok := values[name]; ok && (at(param, "required") == true || id == "dre") {
				query += name + "=" + url.QueryEscape(value) + "&"
			}
		}
		eq(t, s(t, report(api, o, query+"format=json"), "report"), id)
		csv := api.get(query+"format=csv", o)
		eq(t, csv.Status, 200, id, ": ", csv.Text())
		has(t, pdf(api, o, query+"format=pdf"), "Loja A")
	}
	// The stock at cost: 8 × 4 + 9 × 4
	eq(t, s(t, report(api, o, "/v1/reports/stock-valuation"), "totals.total"), "68.00")
	has(t, pdf(api, o, "/v1/reports/stock-valuation?format=pdf"), "R$ 68,00")
	// A takes 83,33% (A, the first is always A); B closes the 100,00% (C, after 95%)
	period := "dateFrom=" + today + "&dateTo=" + today
	abc := report(api, o, "/v1/reports/abc-curve?"+period)
	eqList(t, all(t, at(abc, "rows"), "sku"), "A", "B")
	eqList(t, all(t, at(abc, "rows"), "percent"), "83.33", "16.67")
	eqList(t, all(t, at(abc, "rows"), "cumulative"), "83.33", "100.00")
	eqList(t, all(t, at(abc, "rows"), "abcClass"), "A", "C")
	eq(t, s(t, abc, "notes[0]"), "Classe A: 1 produto (50,00% dos itens, 83,33% do valor)")
	text := pdf(api, o, "/v1/reports/abc-curve?format=pdf&"+period)
	has(t, text, "83,33%")
	has(t, text, "100,00%")
	has(t, text, "Critério: faturamento")
	sales := report(api, o, "/v1/reports/sales?groupBy=payment_method&"+period)
	eq(t, s(t, sales, "rows[0].label"), "PIX")
	eq(t, s(t, sales, "rows[0].total"), "120.00")
	low := report(api, o, "/v1/reports/low-stock")
	eqList(t, all(t, at(low, "rows"), "sku"), "A", "B")
	eqList(t, all(t, at(low, "rows"), "suggestion"), "12.0000", "11.0000")
	eq(t, s(t, report(api, o, "/v1/reports/cash-session?sessionId="+session), "notes[0]"), "Abertura: R$ 50,00")
}

func TestACompanySeesOnlyItsData(t *testing.T) {
	api := start(t)
	first := api.signup("Loja A")
	api.create(first, "/v1/products", M{"sku": "SEGREDO", "name": "Produto secreto", "unitId": api.unitID(first, "UN"), "salePrice": "10"})
	count := api.create(first, "/v1/inventory-counts", M{"warehouseId": defaultWarehouse(t, api, first), "scope": "full"})
	session := openCash(api, first, "10")
	second := api.signup("Loja B")
	text := pdf(api, second, "/v1/reports/price-list?format=pdf")
	has(t, text, "Loja B")
	truth(t, !strings.Contains(text, "Produto secreto") && !strings.Contains(text, "Loja A"), text)
	// The reports of a document of another company do not find it
	api.get("/v1/reports/cash-session?sessionId="+session, second).Expect(404)
	api.get("/v1/reports/inventory-count-sheet?countId="+count, second).Expect(404)
}

func TestThePeriodIsLimited(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	for _, path := range []string{"/v1/reports/sales?dateFrom=2026-01-01", "/v1/reports/sales?dateFrom=2025-01-01&dateTo=2026-01-02"} {
		wrong := api.get(path, o).Expect(422)
		_, ok := obj(t, at(wrong, "errors"))["dateTo"].([]any)
		truth(t, ok, path, ": ", jsonOf(wrong))
	}
	api.get("/v1/reports/sales?dateFrom=2026-02-01&dateTo=2026-01-01", o).Expect(422)
	wrong := api.get("/v1/reports/dre", o).Expect(422)
	_, ok := obj(t, at(wrong, "errors"))["month"].([]any)
	truth(t, ok, jsonOf(wrong))
	eq(t, s(t, report(api, o, "/v1/reports/sales?dateFrom=2026-01-01&dateTo=2026-01-31"), "filters[0]"), "Período: 01/01/2026 a 31/01/2026")
}

func TestASellerSeesOnlyTheirSalesInTheReports(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	a := reportStocked(api, o, "A", "50")
	seller := api.member(o, "seller")
	openCash(api, o, "50")
	openCash(api, seller, "50")
	sold(api, o, a, "1", "50")
	sold(api, seller, a, "2", "100")
	period := "dateFrom=" + day(0) + "&dateTo=" + day(0)
	path := "/v1/reports/sales-orders?" + period
	eq(t, s(t, report(api, o, path), "totals.total"), "150.00")
	eq(t, s(t, report(api, seller, path), "totals.total"), "100.00")
	// Without products.view_cost, no cost columns
	truth(t, !slices.Contains(all(t, at(report(api, seller, "/v1/reports/sales?"+period), "columns"), "key"), "margin"), "no margin")
	api.get("/v1/reports/stock-position", seller).Expect(403)
}

func TestTheDashboardSumsThePeriod(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	a := reportStocked(api, o, "A", "50")
	openCash(api, o, "50")
	sold(api, o, a, "2", "100")
	sold(api, o, a, "1", "50")
	summary := report(api, o, "/v1/dashboard/summary?period=7d")
	eq(t, s(t, summary, "sales.current.count"), "2")
	eq(t, s(t, summary, "sales.current.total"), "150.00")
	eq(t, s(t, summary, "sales.current.averageTicket"), "75.00")
	eq(t, s(t, summary, "sales.previous.count"), "0")
	eq(t, s(t, summary, "serviceOrders[0].status"), "open")
	eq(t, s(t, summary, "receivable.overdue"), "0.00")
	truth(t, slices.Contains(all(t, at(summary, "accounts"), "name"), "Conta bancária"), "the accounts")
	eq(t, s(t, summary, "lowStock"), "1")
	eq(t, s(t, summary, "topProducts[0].sku"), "A")
	eq(t, s(t, summary, "topProducts[0].quantity"), "3.0000")
	chart := report(api, o, "/v1/dashboard/sales-chart?period=7d")
	eq(t, size(t, chart), 7)
	eq(t, s(t, chart, "[6].total"), "150.00")
	eq(t, size(t, report(api, o, "/v1/dashboard/sales-chart?period=month&groupBy=month")), 1)
	api.get("/v1/dashboard/summary?period=custom&dateFrom=2026-01-01", o).Expect(422)
	// A technician sees the dashboard, but not the money
	technician := api.member(o, "technician")
	limited := report(api, technician, "/v1/dashboard/summary")
	eq(t, s(t, limited, "sales.current.count"), "0")
	truth(t, at(limited, "accounts") == nil, "accounts for a technician")
}
