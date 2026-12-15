package e2e_test

// The import of the NF-e of the supplier into a receipt (04 §7): the XML, or its key through
// the distribution of the DF-e of the ACBr API

import (
	"encoding/json"
	"fmt"
	"net/http"
	"strings"
	"testing"
	"time"

	"decisao/internal/fiscal"
)

// distributionRoutes: a request of distribution is processing at first; the SEFAZ gives the
// summary of a note until it is manifested, then the whole note
func (f *fakeACBr) distributionRoutes(mux *http.ServeMux, authorized func(http.HandlerFunc) http.HandlerFunc,
	read func(*http.Request) map[string]any) {
	results := map[string]string{}
	mux.HandleFunc("GET /distribuicao/nfe/documentos", authorized(func(w http.ResponseWriter, r *http.Request) {
		writeJSON(w, 200, `{"data": []}`)
	}))
	mux.HandleFunc("POST /distribuicao/nfe", authorized(func(w http.ResponseWriter, r *http.Request) {
		body := read(r)
		key, _ := body["cons_chave"].(string)
		f.mu.Lock()
		defer f.mu.Unlock()
		if body["tipo_consulta"] != "cons-chave" || body["ambiente"] != "producao" {
			writeJSON(w, 400, `{"error": {"code": "ValidationFailed", "message": "consulta inválida"}}`)
			return
		}
		id := fmt.Sprintf("dist-%d", len(results)+1)
		var result map[string]any
		switch _, known := f.distXML[key]; {
		case !known:
			result = map[string]any{"id": id, "status": "concluido", "codigo_status": 137, "motivo_status": "Nenhum documento localizado", "documentos": []any{}}
		case f.manifested[key]:
			result = map[string]any{"id": id, "status": "concluido", "codigo_status": 138, "documentos": []any{
				map[string]any{"id": "doc-" + key, "schema": "procNFe_v4.00.xsd", "tipo_documento": "nota", "chave_acesso": key, "resumo": false}}}
		default:
			result = map[string]any{"id": id, "status": "concluido", "codigo_status": 138, "documentos": []any{
				map[string]any{"id": "res-" + key, "schema": "resNFe_v1.01.xsd", "tipo_documento": "nota", "chave_acesso": key, "resumo": true}}}
		}
		data, _ := json.Marshal(result)
		results[id] = string(data)
		writeJSON(w, 200, `{"id": "`+id+`", "status": "processando", "codigo_status": null, "documentos": []}`)
	}))
	mux.HandleFunc("GET /distribuicao/nfe/{id}", authorized(func(w http.ResponseWriter, r *http.Request) {
		f.mu.Lock()
		defer f.mu.Unlock()
		writeJSON(w, 200, results[r.PathValue("id")])
	}))
	mux.HandleFunc("GET /distribuicao/nfe/documentos/{id}/xml", authorized(func(w http.ResponseWriter, r *http.Request) {
		f.mu.Lock()
		defer f.mu.Unlock()
		w.Header().Set("Content-Type", "application/xml")
		w.Write([]byte(f.distXML[strings.TrimPrefix(r.PathValue("id"), "doc-")]))
	}))
	mux.HandleFunc("POST /distribuicao/nfe/manifestacoes", authorized(func(w http.ResponseWriter, r *http.Request) {
		body := read(r)
		f.mu.Lock()
		defer f.mu.Unlock()
		if body["tipo_evento"] != "210210" {
			writeJSON(w, 400, `{"error": {"code": "ValidationFailed", "message": "evento inválido"}}`)
			return
		}
		f.manifested[body["chave_acesso"].(string)] = true
		writeJSON(w, 200, `{"id": "man-1", "status": "pendente"}`)
	}))
}

// accessKey is a key of the NF-e with its check digit
func accessKey(cnpj string, number int) string {
	base := fmt.Sprintf("35%s%s55001%09d1%08d", "2612", cnpj, number, number)
	sum, weight := 0, 2
	for i := len(base) - 1; i >= 0; i-- {
		sum += int(base[i]-'0') * weight
		if weight++; weight > 9 {
			weight = 2
		}
	}
	digit := 11 - sum%11
	if digit >= 10 {
		digit = 0
	}
	return base + fmt.Sprint(digit)
}

// supplierNote is an authorized NF-e of the supplier to the company: 10 × 2.50 with 1.00 off
// (a GTIN) and 2 × 15.00 (no GTIN), freight 5.00 and IPI 3.00 → 62.00
func supplierNote(key, supplier, recipient string) string {
	return `<?xml version="1.0" encoding="UTF-8"?>
<nfeProc xmlns="http://www.portalfiscal.inf.br/nfe" versao="4.00"><NFe><infNFe Id="NFe` + key + `" versao="4.00">
<ide><cUF>35</cUF><mod>55</mod><serie>1</serie><nNF>1234</nNF><dhEmi>2026-12-10T09:30:00-03:00</dhEmi><tpNF>1</tpNF></ide>
<emit><CNPJ>` + supplier + `</CNPJ><xNome>Distribuidora Boa Ltda</xNome><xFant>Boa</xFant>
<enderEmit><xLgr>Rua das Flores</xLgr><nro>100</nro><xBairro>Centro</xBairro><cMun>3550308</cMun><xMun>São Paulo</xMun>
<UF>SP</UF><CEP>01001000</CEP><fone>1133334444</fone></enderEmit><IE>110042490114</IE><CRT>3</CRT></emit>
<dest><CNPJ>` + recipient + `</CNPJ><xNome>Loja A</xNome></dest>
<det nItem="1"><prod><cProd>AB-01</cProd><cEAN>7894900011517</cEAN><xProd>Refrigerante Lata 350ml</xProd><NCM>22021000</NCM>
<CEST>0300700</CEST><CFOP>5102</CFOP><uCom>UN</uCom><qCom>10.0000</qCom><vUnCom>2.5000000000</vUnCom><vProd>25.00</vProd>
<cEANTrib>7894900011517</cEANTrib><uTrib>UN</uTrib><qTrib>10.0000</qTrib><vUnTrib>2.5000000000</vUnTrib><vDesc>1.00</vDesc><indTot>1</indTot></prod></det>
<det nItem="2"><prod><cProd>XY-99</cProd><cEAN>SEM GTIN</cEAN><xProd>Copo Descartável 200ml CX</xProd><NCM>39241000</NCM>
<CFOP>5102</CFOP><uCom>CX</uCom><qCom>2.0000</qCom><vUnCom>15.0000000000</vUnCom><vProd>30.00</vProd>
<cEANTrib>SEM GTIN</cEANTrib><uTrib>CX</uTrib><qTrib>2.0000</qTrib><vUnTrib>15.0000000000</vUnTrib><indTot>1</indTot></prod></det>
<total><ICMSTot><vBC>0.00</vBC><vICMS>0.00</vICMS><vProd>55.00</vProd><vFrete>5.00</vFrete><vSeg>0.00</vSeg><vDesc>1.00</vDesc>
<vIPI>3.00</vIPI><vOutro>0.00</vOutro><vNF>62.00</vNF></ICMSTot></total></infNFe></NFe>
<protNFe versao="4.00"><infProt><chNFe>` + key + `</chNFe><cStat>100</cStat><xMotivo>Autorizado o uso da NF-e</xMotivo></infProt></protNFe></nfeProc>`
}

func TestTheNoteOfTheSupplierBecomesAReceipt(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	cnpj := numericCNPJ()
	key := accessKey(cnpj, 1234)
	xml := supplierNote(key, cnpj, o.CompanyID)
	soda := api.create(o, "/v1/products", M{"sku": "REFRI", "name": "Refrigerante", "barcode": "7894900011517",
		"unitId": api.unitID(o, "UN"), "salePrice": "5"})
	// The preview: the supplier is new, the soda is found by its barcode, the cups are not
	p := api.post("/v1/purchase-receipts/parse-nfe-xml", M{"xml": xml}, o).Expect(200)
	eq(t, s(t, p, "key"), key)
	eq(t, s(t, p, "number"), "1234")
	eq(t, s(t, p, "issueDate"), "2026-12-10")
	eqJSON(t, at(p, "forThisCompany"), `true`)
	eqJSON(t, at(p, "supplier.partnerId"), `null`)
	eq(t, s(t, p, "supplier.name"), "Distribuidora Boa Ltda")
	eq(t, s(t, p, "freightAmount"), "5.00")
	eq(t, s(t, p, "otherCosts"), "3.00")
	eq(t, s(t, p, "total"), "62.00")
	eq(t, s(t, p, "items[0].product.id"), soda)
	eq(t, s(t, p, "items[0].match"), "barcode")
	eq(t, s(t, p, "items[0].unitCost"), "2.5000")
	eq(t, s(t, p, "items[0].discountAmount"), "1.00")
	eqJSON(t, at(p, "items[1].product"), `null`)
	eqJSON(t, at(p, "items[1].barcode"), `null`)
	eq(t, s(t, p, "items[1].code"), "XY-99")
	eq(t, s(t, p, "items[1].unit"), "CX")
	eqJSON(t, at(p, "receipt"), `null`)
	// Every item needs a product
	warehouse := firstWarehouse(api, o)
	api.post("/v1/purchase-receipts/import-nfe", M{"xml": xml, "warehouseId": warehouse,
		"items": A{M{"number": 1, "productId": soda}}}, o).Invalid("items")
	api.post("/v1/purchase-receipts/import-nfe", M{"xml": xml, "warehouseId": warehouse,
		"items": A{M{"number": 1, "productId": soda}, M{"number": 2}}}, o).Invalid("items[1].productId")
	// The cups are bought by the box of 50: 100 units at 0.30
	receipt := api.post("/v1/purchase-receipts/import-nfe", M{"xml": xml, "warehouseId": warehouse, "items": A{
		M{"number": 1, "productId": soda, "newSalePrice": "5.50"},
		M{"number": 2, "newProduct": M{"name": "Copo 200ml", "unitId": api.unitID(o, "UN"), "salePrice": "0.50"}, "quantity": "100"},
	}}, o).Expect(201)
	eq(t, s(t, receipt, "status"), "draft")
	eq(t, s(t, receipt, "invoiceKey"), key)
	eq(t, s(t, receipt, "invoiceNumber"), "1234")
	eq(t, s(t, receipt, "invoiceSeries"), "1")
	eq(t, s(t, receipt, "invoiceDate"), "2026-12-10")
	eq(t, s(t, receipt, "total"), "62.00")
	eq(t, s(t, receipt, "items[0].description"), "Refrigerante Lata 350ml")
	eq(t, s(t, receipt, "items[0].total"), "24.00")
	eqJSON(t, at(receipt, "items[0].updateSalePrice"), `true`)
	eq(t, s(t, receipt, "items[1].quantity"), "100.0000")
	eq(t, s(t, receipt, "items[1].unitCost"), "0.3000")
	// The supplier and the product made from the note
	supplierID := s(t, receipt, "supplierId")
	partner := api.get("/v1/partners/"+supplierID, o).Expect(200)
	eq(t, s(t, partner, "document"), cnpj)
	eqJSON(t, at(partner, "isSupplier"), `true`)
	eq(t, s(t, partner, "addresses[0].city"), "São Paulo")
	cup := api.get("/v1/products/"+s(t, receipt, "items[1].productId"), o).Expect(200)
	eq(t, s(t, cup, "sku"), "XY-99")
	eq(t, s(t, cup, "name"), "Copo 200ml")
	eq(t, s(t, cup, "ncm"), "39241000")
	eq(t, s(t, cup, "salePrice"), "0.50")
	// The same note again: already received
	api.post("/v1/purchase-receipts/import-nfe", M{"xml": xml, "warehouseId": warehouse, "items": A{
		M{"number": 1, "productId": soda}, M{"number": 2, "productId": soda}}}, o).Problem(409, "nfe_already_received")
	// The next note of the supplier finds both: the cups by the description of the last receipt
	again := api.post("/v1/purchase-receipts/parse-nfe-xml", M{"xml": xml}, o).Expect(200)
	eq(t, s(t, again, "supplier.partnerId"), supplierID)
	eq(t, s(t, again, "receipt.id"), s(t, receipt, "id"))
	eq(t, s(t, again, "items[1].product.id"), s(t, cup, "id"))
	eq(t, s(t, again, "items[1].match"), "history")
	// A note of another company is told; what is not an NF-e is refused
	other := api.post("/v1/purchase-receipts/parse-nfe-xml", M{"xml": supplierNote(key, cnpj, numericCNPJ())}, o).Expect(200)
	eqJSON(t, at(other, "forThisCompany"), `false`)
	api.post("/v1/purchase-receipts/parse-nfe-xml", M{"xml": "<nota/>"}, o).Invalid("xml")
	api.post("/v1/purchase-receipts/parse-nfe-xml", M{"xml": "não é xml"}, o).Invalid("xml")
	api.post("/v1/purchase-receipts/parse-nfe-xml", M{"xml": strings.Replace(xml, "<cStat>100", "<cStat>101", 1)}, o).Invalid("xml")
	// The seller does not receive; the stock keeper does, but registers no supplier
	api.post("/v1/purchase-receipts/parse-nfe-xml", M{"xml": xml}, api.member(o, "seller")).Expect(403)
	keeper := api.member(o, "stock_keeper")
	otherKey := accessKey(cnpj, 1235)
	api.post("/v1/purchase-receipts/import-nfe", M{"xml": supplierNote(otherKey, numericCNPJ(), o.CompanyID), "warehouseId": warehouse,
		"items": A{M{"number": 1, "productId": soda}, M{"number": 2, "productId": soda}}}, keeper).Expect(403)
	api.post("/v1/purchase-receipts/import-nfe", M{"xml": supplierNote(otherKey, cnpj, o.CompanyID), "warehouseId": warehouse,
		"items": A{M{"number": 1, "productId": soda}, M{"number": 2, "productId": soda}}}, keeper).Expect(201)
}

func TestTheNoteIsFetchedByItsKey(t *testing.T) {
	fiscal.DistributionPoll = 10 * time.Millisecond
	api, acbr := fiscalAPI(t)
	o := api.signup("Loja A")
	cnpj := numericCNPJ()
	key := accessKey(cnpj, 77)
	// A key that is not one, and no certificate yet
	api.post("/v1/purchase-receipts/nfe-by-key", M{"key": "123"}, o).Invalid("key")
	api.post("/v1/purchase-receipts/nfe-by-key", M{"key": key[:43] + fmt.Sprint((int(key[43]-'0')+1)%10)}, o).Invalid("key")
	api.post("/v1/purchase-receipts/nfe-by-key", M{"key": key}, o).Problem(422, "fiscal_not_ready")
	api.fiscalCompany(o, "São Paulo", "3550308", "SP")
	api.send("PUT", "/v1/fiscal/certificate", fileForm(pfx, "a1.pfx", "application/x-pkcs12", "password", "senha"), o.Access).Expect(200)
	// The SEFAZ has nothing
	api.post("/v1/purchase-receipts/nfe-by-key", M{"key": key}, o).Problem(422, "nfe_not_found")
	// Only the summary: the ciência is registered, the XML comes after
	acbr.mu.Lock()
	acbr.distXML[key] = supplierNote(key, cnpj, o.CompanyID)
	acbr.mu.Unlock()
	api.post("/v1/purchase-receipts/nfe-by-key", M{"key": key}, o).Problem(409, "nfe_awaiting_manifest")
	p := api.post("/v1/purchase-receipts/nfe-by-key", M{"key": "3526 " + key[4:]}, o).Expect(200)
	eq(t, s(t, p, "key"), key)
	eq(t, s(t, p, "total"), "62.00")
	truth(t, strings.Contains(s(t, p, "xml"), "<infNFe"), "the XML comes with the preview")
}
