package e2e_test

import (
	"testing"
	"time"
)

// plan makes a public plan through the platform: its id
func (a *API) plan(op *Session, name, price string, users, stores any) string {
	a.t.Helper()
	return s(a.t, a.post("/v1/platform/plans", M{"code": "e2e-" + unique(), "name": name, "price": price, "maxUsers": users,
		"maxStores": stores}, op).Expect(201), "id")
}

// The signup starts the trial of the default plan; every member reads it, the owner changes it
func TestASignupStartsATrial(t *testing.T) {
	api := start(t)
	o := api.signup("Loja Teste")
	sub := api.get("/v1/billing/subscription", o).Expect(200)
	eq(t, s(t, sub, "status"), "trialing")
	eqJSON(t, at(sub, "readOnly"), "false")
	eqJSON(t, at(sub, "plan.isDefault"), "true")
	eqJSON(t, at(sub, "usage"), `{"users":1,"stores":1,"fiscalDocuments":0}`)
	ends, err := time.Parse(time.RFC3339, s(t, sub, "trialEndsAt"))
	truth(t, err == nil && ends.Sub(time.Now()) > 13*24*time.Hour && ends.Sub(time.Now()) < 15*24*time.Hour, "trial end", ends)
	plans := api.get("/v1/billing/plans", o).Expect(200)
	// Essencial and Empresarial; Enterprise is assigned by the operator and Profissional left the list
	truth(t, size(t, plans) >= 2, "plans")
	seller := api.member(o, "seller")
	api.get("/v1/billing/subscription", seller).Expect(200)
	api.put("/v1/billing/subscription/plan", M{"planId": s(t, plans, "[1].id")}, seller).Problem(403, "forbidden")
	api.put("/v1/billing/subscription/plan", M{"planId": uuidV7()}, o).Problem(422, "invalid_reference")
}

// The limits of the plan: users (with the pending invitations) and stores; a plan up now, one
// down at the end of the period, and only when the company fits it
func TestThePlanLimitsUsersAndStores(t *testing.T) {
	api := start(t)
	op, _ := api.operator()
	small := api.plan(op, "Pequeno", "10.00", 2, 1)
	big := api.plan(op, "Grande", "100.00", nil, nil)
	middle := api.plan(op, "Médio", "50.00", 5, 3)
	o := api.signup("Loja Limite")
	api.post("/v1/platform/companies/"+o.CompanyID+"/subscription/plan", M{"planId": small}, op).Expect(200)
	seller := api.roleID(o, "seller")
	api.post("/v1/users/invitations", M{"email": email("um"), "roleIds": A{seller}}, o).Expect(201)
	api.post("/v1/users/invitations", M{"email": email("dois"), "roleIds": A{seller}}, o).Problem(409, "plan_limit")
	api.post("/v1/stores", M{"name": "Filial"}, o).Problem(409, "plan_limit")
	// Up, in the trial: now
	up := api.put("/v1/billing/subscription/plan", M{"planId": big}, o).Expect(200)
	eq(t, s(t, up, "plan.id"), big)
	api.post("/v1/stores", M{"name": "Filial"}, o).Expect(201)
	api.post("/v1/users/invitations", M{"email": email("dois"), "roleIds": A{seller}}, o).Expect(201)
	// Down to a plan the company does not fit
	api.put("/v1/billing/subscription/plan", M{"planId": small}, o).Problem(409, "plan_limit")
	// Paying: down waits for the end of the period; the current plan again drops it
	exec(t, "", "update public.subscription set status = 'active' where company_id = $1", o.CompanyID)
	down := api.put("/v1/billing/subscription/plan", M{"planId": middle}, o).Expect(200)
	eq(t, s(t, down, "plan.id"), big)
	eq(t, s(t, down, "nextPlan.id"), middle)
	eqJSON(t, at(api.put("/v1/billing/subscription/plan", M{"planId": big}, o).Expect(200), "nextPlan"), "null")
	// The operator sees it on the company
	detail := api.get("/v1/platform/companies/"+o.CompanyID, op).Expect(200)
	eq(t, s(t, detail, "subscription.plan.name"), "Grande")
	eqJSON(t, at(detail, "subscription.usage"), `{"users":3,"stores":2,"fiscalDocuments":0}`)
	eq(t, s(t, api.get("/v1/platform/companies?q="+o.CompanyID, op).Expect(200), "[0].plan"), "Grande")
}

// A company read only sees and changes its plan, but writes nothing else; a trial extended by
// the operator gives the writes back
func TestAReadOnlyCompanyOnlyReads(t *testing.T) {
	api := start(t)
	op, _ := api.operator()
	o := api.signup("Loja Pendente")
	api.post("/v1/colors", M{"name": "Azul"}, o).Expect(201)
	exec(t, "", "update public.subscription set status = 'read_only' where company_id = $1", o.CompanyID)
	api.app.Accesses.Invalidate()
	api.post("/v1/colors", M{"name": "Verde"}, o).Problem(402, "subscription_read_only")
	api.get("/v1/colors", o).Expect(200)
	eqJSON(t, at(api.get("/v1/billing/subscription", o).Expect(200), "readOnly"), "true")
	plan := s(t, api.get("/v1/billing/subscription", o).Expect(200), "plan.id")
	api.put("/v1/billing/subscription/plan", M{"planId": plan}, o).Expect(200)
	api.put("/v1/auth/me", M{"name": "Dona Nova", "phone": "11999998888"}, o).Expect(200)
	// The operator extends the trial: writes again
	api.post("/v1/platform/companies/"+o.CompanyID+"/subscription/trial", M{"trialEndsAt": "2020-01-01T00:00:00Z"}, op).Invalid("trialEndsAt")
	future := time.Now().Add(10 * 24 * time.Hour).UTC().Format(time.RFC3339)
	extended := api.post("/v1/platform/companies/"+o.CompanyID+"/subscription/trial", M{"trialEndsAt": future}, op).Expect(200)
	eq(t, s(t, extended, "subscription.status"), "trialing")
	api.post("/v1/colors", M{"name": "Verde"}, o).Expect(201)
	eq(t, s(t, api.get("/v1/platform/audit?targetType=company&targetId="+o.CompanyID, op).Expect(200), "[0].action"),
		"subscription.trial_extended")
}

// The operators keep the plans: a code once, one default always
func TestOperatorsKeepThePlans(t *testing.T) {
	api := start(t)
	op, _ := api.operator()
	code := "e2e-" + unique()
	body := M{"code": code, "name": "Plano", "price": "19.90", "maxUsers": 2, "maxStores": nil}
	id := s(t, api.post("/v1/platform/plans", body, op).Expect(201), "id")
	api.post("/v1/platform/plans", body, op).Problem(409, "duplicate")
	for field, bad := range map[string]M{
		"code":      {"code": "Com Espaço", "name": "X", "price": "1"},
		"price":     {"code": "x" + unique(), "name": "X", "price": "-1"},
		"maxUsers":  {"code": "x" + unique(), "name": "X", "price": "1", "maxUsers": 0},
		"isDefault": {"code": "x" + unique(), "name": "X", "price": "1", "isDefault": true, "public": false},
	} {
		api.post("/v1/platform/plans", bad, op).Invalid(field)
	}
	edited := api.put("/v1/platform/plans/"+id, M{"code": code, "name": "Plano Novo", "price": "29.90", "maxUsers": nil,
		"active": false, "public": false}, op).Expect(200)
	eq(t, s(t, edited, "price"), "29.90")
	eqJSON(t, at(edited, "maxUsers"), "null")
	eqJSON(t, at(edited, "active"), "false")
	// An inactive plan is not offered to the companies
	o := api.signup("Loja Planos")
	for _, p := range arr(t, api.get("/v1/billing/plans", o).Expect(200)) {
		truth(t, s(t, p, "id") != id, "an inactive plan offered")
	}
	// The default is never unmarked but by marking another
	plans := api.get("/v1/platform/plans", op).Expect(200)
	def := find(t, plans, "isDefault", "true")
	api.put("/v1/platform/plans/"+s(t, def, "id"), M{"code": s(t, def, "code"), "name": s(t, def, "name"), "price": s(t, def, "price"),
		"isDefault": false}, op).Invalid("isDefault")
}
