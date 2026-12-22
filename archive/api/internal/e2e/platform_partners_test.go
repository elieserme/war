package e2e_test

import (
	"testing"
	"time"

	"decisao/internal/core"
)

// partnerSession signs in a partner's account (its second factor set up)
func (a *API) partnerSession(op *Session, partner, address string) *Session {
	a.t.Helper()
	a.post("/v1/platform/accounts", M{"email": address, "name": "Contadora", "password": password, "role": "partner",
		"partnerId": partner}, op).Expect(201)
	first := a.post("/v1/platform/auth/signin", M{"email": address, "password": password}, nil).Expect(200)
	step := core.TOTPStep(time.Now())
	auth := a.post("/v1/platform/auth/verify", M{"challenge": s(a.t, first, "challenge"),
		"code": code(a.t, s(a.t, first, "secret"), step)}, nil).Expect(200)
	return &Session{Access: s(a.t, auth, "accessToken"), Email: address}
}

// openInvoice is the first invoice of the company, made 5 days before the trial ends
func (a *API) openInvoice(o *Session) string {
	a.t.Helper()
	end := instant(a.t, a.get("/v1/billing/subscription", o).Expect(200), "trialEndsAt")
	a.cycle(o.CompanyID, end.Add(-5*24*time.Hour+time.Hour))
	return s(a.t, a.get("/v1/billing/invoices", o).Expect(200), "[0].id")
}

// A partner refers a company by its code; its paid invoices earn the partner its share, a
// refund takes the share back, and a payout settles the balance (10 §3.5)
func TestAPartnerEarnsOnTheInvoicesOfItsCompanies(t *testing.T) {
	api := start(t)
	op, _ := api.operator()
	// The register: checked; the code made from the name when not given, unique
	api.post("/v1/platform/partners", M{"name": " ", "commissionPercent": "101"}, op).Invalid("name")
	api.post("/v1/platform/partners", M{"name": "X", "commissionPercent": "101"}, op).Invalid("commissionPercent")
	api.post("/v1/platform/partners", M{"name": "X", "document": "123"}, op).Invalid("document")
	api.post("/v1/platform/partners", M{"name": "X", "referralCode": "a b"}, op).Invalid("referralCode")
	made := api.post("/v1/platform/partners", M{"name": "Conta Certa Contabilidade", "kind": "accountant"}, op).Expect(201)
	truth(t, len(s(t, made, "referralCode")) == len("CONTA-0000"), "code ", s(t, made, "referralCode"))
	partner := api.post("/v1/platform/partners", M{"name": "Ana Contadora", "kind": "accountant", "referralCode": "ana-2026",
		"commissionPercent": "20", "commissionMonths": 12, "email": "Ana@Contas.com", "pixKey": "ana@contas.com",
		"notes": "Indicada pelo comercial"}, op).Expect(201)
	id := s(t, partner, "id")
	eq(t, s(t, partner, "referralCode"), "ANA-2026")
	eq(t, s(t, partner, "commissionPercent"), "20.00")
	eq(t, s(t, partner, "email"), "ana@contas.com")
	api.post("/v1/platform/partners", M{"name": "Outra", "referralCode": "ANA-2026"}, op).Problem(409, "referral_code_taken")
	// The signup with the code links the company; an unknown code is ignored
	address := email("indicada")
	auth := api.post("/v1/auth/signup", func() M {
		body := signupBody(address, cnpj(), "Loja Indicada")
		body["referralCode"] = " ana-2026 "
		return body
	}(), nil).Expect(201)
	o := sessionOf(t, auth, address)
	other := func() *Session {
		address := email("sem")
		body := signupBody(address, cnpj(), "Loja Sem Parceiro")
		body["referralCode"] = "NINGUEM"
		return sessionOf(t, api.post("/v1/auth/signup", body, nil).Expect(201), address)
	}()
	company := api.get("/v1/platform/companies/"+o.CompanyID, op).Expect(200)
	eq(t, s(t, company, "partner.name"), "Ana Contadora")
	eqJSON(t, at(api.get("/v1/platform/companies/"+other.CompanyID, op).Expect(200), "partner"), "null")
	eq(t, s(t, api.get("/v1/platform/companies?partnerId="+id, op).Expect(200), "[0].id"), o.CompanyID)
	// Paid: 20% of what was paid
	inv := api.openInvoice(o)
	total := s(t, api.get("/v1/billing/invoices/"+inv, o).Expect(200), "total")
	eq(t, total, "79.90")
	api.post("/v1/platform/invoices/"+inv+"/mark-paid", M{"note": "Pix"}, op).Expect(200)
	commissions := api.get("/v1/platform/partners/"+id+"/commissions", op).Expect(200)
	eq(t, len(arr(t, commissions)), 1)
	eq(t, s(t, commissions, "[0].amount"), "15.98")
	eq(t, s(t, commissions, "[0].base"), "79.90")
	eq(t, s(t, commissions, "[0].companyName"), "Loja Indicada")
	// A refund takes back the same share of it
	api.post("/v1/platform/invoices/"+inv+"/refund", M{"amount": "39.95", "reason": "Metade"}, op).Expect(200)
	commissions = api.get("/v1/platform/partners/"+id+"/commissions", op).Expect(200)
	eq(t, len(arr(t, commissions)), 2)
	eq(t, s(t, commissions, "[0].amount"), "-7.99")
	got := api.get("/v1/platform/partners/"+id, op).Expect(200)
	eq(t, s(t, got, "balance"), "7.99")
	eq(t, s(t, got, "companies"), "1")
	// Out of the term (commission_months from the link): nothing
	late := api.signup("Loja Antiga")
	api.put("/v1/platform/companies/"+late.CompanyID+"/partner", M{"partnerId": id}, op).Expect(204)
	exec(t, "", "update public.subscription set partner_since = now() - interval '13 months' where company_id = $1", late.CompanyID)
	lateInvoice := api.openInvoice(late)
	api.post("/v1/platform/invoices/"+lateInvoice+"/mark-paid", M{"note": "Pix"}, op).Expect(200)
	eq(t, len(arr(t, api.get("/v1/platform/partners/"+id+"/commissions", op).Expect(200))), 2)
	// The operator links, changes and takes off the partner (audited); only an active one
	api.put("/v1/platform/companies/"+other.CompanyID+"/partner", M{"partnerId": uuidV7()}, op).Invalid("partnerId")
	api.put("/v1/platform/companies/"+other.CompanyID+"/partner", M{"partnerId": id}, op).Expect(204)
	api.put("/v1/platform/companies/"+other.CompanyID+"/partner", M{"partnerId": nil}, op).Expect(204)
	eqJSON(t, at(api.get("/v1/platform/companies/"+other.CompanyID, op).Expect(200), "partner"), "null")
	truth(t, scalar[int64](t, "", "select count(*) from public.platform_audit where action = 'company.partner' and target_id = $1",
		other.CompanyID) == 2, "audited")
	// The partner's portal: its own, without the operator's notes; nothing of the operator's
	portal := api.partnerSession(op, id, email("ana"))
	me := api.get("/v1/platform/partner", portal).Expect(200)
	eq(t, s(t, me, "referralCode"), "ANA-2026")
	eqJSON(t, at(me, "notes"), "null")
	eq(t, len(arr(t, api.get("/v1/platform/partner/companies", portal).Expect(200))), 2)
	eq(t, s(t, api.get("/v1/platform/partner/commissions?unpaid=true", portal).Expect(200), "[0].amount"), "-7.99")
	api.get("/v1/platform/companies", portal).Problem(403, "forbidden")
	api.get("/v1/platform/partners", portal).Problem(403, "forbidden")
	api.get("/v1/platform/partner", op).Problem(403, "forbidden")
	api.post("/v1/platform/accounts", M{"email": email("x"), "name": "X", "password": password, "role": "partner"}, op).Invalid("partnerId")
	// The payout settles the whole balance; then nothing is left to pay
	api.post("/v1/platform/partners/"+id+"/payouts", M{"method": ""}, op).Invalid("method")
	payout := api.post("/v1/platform/partners/"+id+"/payouts", M{"method": "pix", "reference": "E123"}, op).Expect(201)
	eq(t, s(t, payout, "amount"), "7.99")
	eq(t, s(t, payout, "commissions"), "2")
	api.post("/v1/platform/partners/"+id+"/payouts", M{"method": "pix"}, op).Problem(409, "nothing_to_pay")
	eq(t, s(t, api.get("/v1/platform/partners/"+id, op).Expect(200), "balance"), "0.00")
	eq(t, len(arr(t, api.get("/v1/platform/partner/commissions?unpaid=true", portal).Expect(200))), 0)
	eq(t, s(t, api.get("/v1/platform/partner/payouts", portal).Expect(200), "[0].amount"), "7.99")
	// An inactive partner earns nothing more, and its code links no one
	changed := obj(t, clone(api.get("/v1/platform/partners/"+id, op).Expect(200)))
	changed["status"] = "inactive"
	api.put("/v1/platform/partners/"+id, changed, op).Expect(200)
	body := signupBody(email("tarde"), cnpj(), "Loja Tarde")
	body["referralCode"] = "ANA-2026"
	tarde := sessionOf(t, api.post("/v1/auth/signup", body, nil).Expect(201), s(t, body["user"], "email"))
	eqJSON(t, at(api.get("/v1/platform/companies/"+tarde.CompanyID, op).Expect(200), "partner"), "null")
}
