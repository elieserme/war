package e2e_test

// The NFS-e of the subscriptions (11 §8): decisao.net, its settings and certificate kept by the
// operators, issues the NFS-e of a paid invoice to the company

import (
	"context"
	"testing"
	"time"

	"decisao/internal/fiscal"
)

// decisaoCNPJ is the issuer of the tests (another root than the "outro" certificate of the fake)
const decisaoCNPJ = "11444777000161"

func TestThePlatformIssuesTheNFSeOfAPaidInvoice(t *testing.T) {
	api, acbr := fiscalAPI(t)
	// The issuer is one global row: gone after the test, with its documents
	t.Cleanup(func() {
		for _, sql := range []string{"delete from public.platform_fiscal_document", "delete from public.platform_fiscal_settings"} {
			if _, err := shared.admin.Exec(context.Background(), sql); err != nil {
				t.Error(err)
			}
		}
	})
	op, _ := api.operator()
	o := api.signup("Loja Assinante")
	api.fiscalCompany(o, "São Paulo", "3550308", "SP")
	end := instant(t, api.get("/v1/billing/subscription", o).Expect(200), "trialEndsAt")
	api.cycle(o.CompanyID, end.Add(-5*24*time.Hour+time.Hour))
	invoices := api.get("/v1/billing/invoices", o).Expect(200)
	first := s(t, invoices, "[0].id")
	eqJSON(t, at(invoices, "[0].nfse"), "null")

	// Admin › Fiscal: only operators; what the issuer lacks
	api.get("/v1/platform/fiscal/settings", o).Problem(401, "token_invalid")
	settings := api.get("/v1/platform/fiscal/settings", op).Expect(200)
	eqJSON(t, at(settings, "missing"), `["cnpj", "legalName", "email", "address", "municipalRegistration", "nationalCode", "certificate"]`)
	eq(t, s(t, settings, "nfse.description"), "Licença de uso do software decisao.net (SaaS)")
	api.put("/v1/platform/fiscal/settings", M{"cnpj": "11444777000100"}, op).Invalid("cnpj")
	// Paid before the emission is on: no NFS-e (the operator issues it later)
	api.post("/v1/platform/invoices/"+first+"/mark-paid", M{"note": "Pix na conta"}, op).Expect(200)
	eqJSON(t, at(api.get("/v1/billing/invoices/"+first, o).Expect(200), "nfse"), "null")
	api.post("/v1/platform/invoices/"+first+"/nfse", M{}, op).Problem(422, "fiscal_not_ready")
	issuer := M{"cnpj": "11.444.777/0001-61", "legalName": "Decisão Sistemas Ltda", "tradeName": "decisao.net",
		"municipalRegistration": "99887", "taxRegime": "simples_nacional", "email": "fiscal@decisao.net",
		"address": M{"zipCode": "01310-100", "street": "Avenida Paulista", "number": "1000", "district": "Bela Vista",
			"city": "São Paulo", "cityIbgeCode": "3550308", "state": "SP"},
		"nfse": M{"enabled": true, "nationalCode": "01.05.01", "issRate": "2"}}
	settings = api.put("/v1/platform/fiscal/settings", issuer, op).Expect(200)
	eq(t, s(t, settings, "cnpj"), decisaoCNPJ)
	eqJSON(t, at(settings, "missing"), `["certificate"]`)
	truth(t, at(settings, "syncedAt") != nil, "synced")
	eq(t, at(acbr.get(acbr.empresas, decisaoCNPJ), "nome_razao_social").(string), "Decisão Sistemas Ltda")
	eqJSON(t, at(acbr.get(acbr.nfse, decisaoCNPJ), "regTrib"), `{"opSimpNac": 3, "regApTribSN": 1, "regEspTrib": 0}`)
	api.put("/v1/platform/fiscal/settings", M{"nfse": M{"environment": "producao"}}, op).Invalid("confirmProduction")
	// The certificate of decisao.net: another CNPJ is refused, its own kept
	api.send("PUT", "/v1/platform/fiscal/certificate", fileForm(pfx, "a1.pfx", "application/x-pkcs12", "password", "outro"), op.Access).Invalid("file")
	cert := api.send("PUT", "/v1/platform/fiscal/certificate", fileForm(pfx, "a1.pfx", "application/x-pkcs12", "password", "senha"), op.Access).Expect(200)
	eq(t, s(t, cert, "certificate.cnpj"), decisaoCNPJ)
	eqJSON(t, at(cert, "missing"), `[]`)
	truth(t, acbr.hasCertificate(decisaoCNPJ), "certificate at the ACBr")
	// With the certificate, the CNPJ stays
	api.put("/v1/platform/fiscal/settings", M{"cnpj": "11222333000181"}, op).Invalid("cnpj")

	// The invoice paid before: issued by the operator, sent at once
	doc := api.post("/v1/platform/invoices/"+first+"/nfse", M{}, op).Expect(202)
	eq(t, s(t, doc, "status"), "pending")
	eq(t, s(t, doc, "sourceType"), "invoice")
	eq(t, s(t, doc, "companyId"), o.CompanyID)
	eq(t, s(t, doc, "amount"), "79.90")
	dps := acbr.lastDPS()
	eq(t, at(dps, "infDPS.prest.CNPJ").(string), decisaoCNPJ)
	eq(t, at(dps, "infDPS.toma.CNPJ").(string), o.CompanyID)
	eq(t, at(dps, "infDPS.toma.email").(string), "fiscal@loja.com.br")
	eq(t, at(dps, "infDPS.toma.end.endNac.cMun").(string), "3550308")
	eq(t, at(dps, "infDPS.serv.cServ.cTribNac").(string), "010501")
	eqJSON(t, at(dps, "infDPS.valores.vServPrest.vServ"), "79.9")
	api.post("/v1/platform/invoices/"+first+"/nfse", M{}, op).Problem(409, "fiscal_document_exists")
	if _, err := fiscal.Poll(t.Context(), api.app, time.Now().Add(time.Minute)); err != nil {
		t.Fatal(err)
	}
	documents := api.get("/v1/platform/fiscal-documents?invoiceId="+first, op).Expect(200)
	truth(t, size(t, documents) == 1, "one document")
	eq(t, s(t, documents, "[0].status"), "authorized")
	eq(t, s(t, documents, "[0].number"), "101")

	// The company sees it on the invoice and downloads it; another company does not
	inv := api.get("/v1/billing/invoices/"+first, o).Expect(200)
	eq(t, s(t, inv, "nfse.status"), "authorized")
	eq(t, s(t, inv, "nfse.number"), "101")
	eq(t, s(t, api.get("/v1/billing/invoices/"+first+"/nfse/pdf", o).Expect(200), "fileName"), "nfse-101.pdf")
	other := api.signup("Loja Outra")
	api.get("/v1/billing/invoices/"+first+"/nfse/pdf", other).Problem(404, "not_found")

	// The next invoice: its NFS-e is pending once it is paid, the job sends it
	api.cycle(o.CompanyID, end.Add(time.Hour))
	next := instant(t, api.get("/v1/billing/subscription", o).Expect(200), "periodEnd")
	api.cycle(o.CompanyID, next.Add(-5*24*time.Hour+time.Hour))
	invoices = api.get("/v1/billing/invoices", o).Expect(200)
	second := s(t, invoices, "[0].id")
	truth(t, second != first, "a new invoice")
	paid := api.post("/v1/platform/invoices/"+second+"/mark-paid", M{"note": "Boleto"}, op).Expect(200)
	eq(t, s(t, paid, "status"), "paid")
	eq(t, s(t, api.get("/v1/billing/invoices/"+second, o).Expect(200), "nfse.status"), "pending")
	sent := len(acbr.sent)
	for _, after := range []time.Duration{time.Minute, 2 * time.Minute} {
		if _, err := fiscal.Poll(t.Context(), api.app, time.Now().Add(after)); err != nil {
			t.Fatal(err)
		}
	}
	truth(t, len(acbr.sent) == sent+1, "sent once")
	eq(t, s(t, api.get("/v1/billing/invoices/"+second, o).Expect(200), "nfse.status"), "authorized")

	// A refunded invoice: the operator cancels its NFS-e and may issue it again
	id := s(t, documents, "[0].id")
	cancel := "/v1/platform/fiscal-documents/" + id + "/cancel"
	api.post(cancel, M{"reason": "curto"}, op).Invalid("reason")
	api.post(cancel, M{"reason": "Pode recusar o cancelamento"}, op).Problem(422, "fiscal_rejected")
	eq(t, s(t, api.post(cancel, M{"reason": "Fatura estornada ao cliente"}, op).Expect(200), "status"), "cancelling")
	eq(t, s(t, api.post("/v1/platform/fiscal-documents/"+id+"/refresh", M{}, op).Expect(200), "status"), "cancelled")
	eq(t, s(t, api.post("/v1/platform/invoices/"+first+"/nfse", M{}, op).Expect(202), "status"), "pending")
	truth(t, size(t, api.get("/v1/platform/fiscal-documents?companyId="+o.CompanyID, op).Expect(200)) == 3, "three documents")
	// The certificate removed: nothing more is issued
	api.send("DELETE", "/v1/platform/fiscal/certificate", nil, op.Access).Expect(204)
	eqJSON(t, at(api.get("/v1/platform/fiscal/settings", op).Expect(200), "missing"), `["certificate"]`)
}
