package e2e_test

// Titles, installments, settlements, entries, transfers and statements (04 §10, §11.6)

import (
	"slices"
	"strings"
	"testing"
	"time"
)

func category(api *API, session *Session, code string) string {
	return s(api.t, api.get("/v1/financial-categories?code="+code, session).Expect(200), "[0].id")
}

func bankAccount(api *API, session *Session, name string) string {
	return api.create(session, "/v1/financial-accounts", M{"name": name, "kind": "checking", "openingBalance": "1000"})
}

// day is today in Brasília plus the days, as YYYY-MM-DD
func day(days int) string {
	return time.Now().UTC().Add(-3*time.Hour).AddDate(0, 0, days).Format("2006-01-02")
}

func TestATitleIsSplitByTheTermWithTheCentsInTheFirst(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	term := s(t, api.get("/v1/payment-terms?name=30/60/90", o).Expect(200), "[0].id")
	id := api.create(o, "/v1/financial-titles", M{"kind": "payable", "description": "Aluguel",
		"categoryId": category(api, o, "2.05"), "totalAmount": "100", "paymentTermId": term, "firstDueDate": "2026-11-01"})
	title := api.get("/v1/financial-titles/"+id, o).Expect(200)
	eq(t, s(t, title, "code"), "TIT-000001")
	eq(t, s(t, title, "status"), "open")
	eq(t, s(t, title, "sourceType"), "manual")
	eq(t, s(t, title, "competenceDate"), s(t, title, "issueDate"))
	_, has := obj(t, title)["paymentTermId"]
	truth(t, !has, "paymentTermId in the answer")
	eqList(t, all(t, at(title, "installments"), "amount"), "33.34", "33.33", "33.33")
	eqList(t, all(t, at(title, "installments"), "dueDate"), "2026-12-01", "2026-12-31", "2027-01-30")
	eq(t, s(t, title, "installments[0].installmentsCount"), "3")
	eq(t, s(t, title, "installments[2].remaining"), "33.33")
	// A PUT with the installments in another order numbers them by due date
	changed := obj(t, clone(title))
	installments := arr(t, changed["installments"])
	slices.Reverse(installments)
	obj(t, installments[0])["dueDate"] = "2026-11-15"
	api.put("/v1/financial-titles/"+id, changed, o).Expect(204)
	title = api.get("/v1/financial-titles/"+id, o).Expect(200)
	eqList(t, all(t, at(title, "installments"), "dueDate"), "2026-11-15", "2026-12-01", "2026-12-31")
	eqList(t, all(t, at(title, "installments"), "installmentNumber"), "1", "2", "3")
	eqList(t, all(t, at(title, "installments"), "amount"), "33.33", "33.34", "33.33")
	// The installments given must add up to the total; the category must be of the kind
	luz := category(api, o, "2.06")
	api.post("/v1/financial-titles", M{"kind": "payable", "description": "Luz", "categoryId": luz, "totalAmount": "100",
		"installments": A{M{"dueDate": "2026-11-10", "amount": "90"}}}, o).Invalid("installments")
	api.post("/v1/financial-titles", M{"kind": "receivable", "description": "Luz", "categoryId": luz, "totalAmount": "100"}, o).Invalid("categoryId")
	api.post("/v1/financial-titles", M{"kind": "payable", "description": "Luz", "categoryId": luz, "totalAmount": "100", "paymentTermId": uuidV7()}, o).Invalid("paymentTermId")
	api.post("/v1/financial-titles", M{"kind": "payable", "description": "Luz", "categoryId": luz, "totalAmount": "100", "paymentTermId": "x"}, o).Problem(400, "bad_request")
	api.post("/v1/financial-titles", M{"kind": "payable", "description": "Luz", "categoryId": luz, "totalAmount": "100", "partnerId": uuidV7()}, o).Invalid("partnerId")
	eqList(t, all(t, api.get("/v1/financial-titles?dueFrom=2026-12-31&dueTo=2026-12-31", o).Expect(200), "id"), id)
	eqJSON(t, api.get("/v1/financial-titles?dueFrom=2030-01-01", o).Expect(200), `[]`)
}

func TestSettlementsPayTheInstallmentsAndMoveTheAccount(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	bank := bankAccount(api, o, "Banco")
	past, future := day(-10), day(30)
	id := api.create(o, "/v1/financial-titles", M{"kind": "receivable", "description": "Serviço",
		"categoryId": category(api, o, "1.02"), "totalAmount": "300",
		"installments": A{M{"dueDate": past, "amount": "100"}, M{"dueDate": future, "amount": "200"}}})
	installments := all(t, at(api.get("/v1/financial-titles/"+id, o).Expect(200), "installments"), "id")
	// A past due installment is overdue; a part of it is settled with interest
	overdue := api.get("/v1/financial-installments?overdue=true", o).Expect(200)
	eqList(t, all(t, overdue, "id"), installments[0])
	eqJSON(t, at(overdue, "[0].overdue"), `true`)
	eq(t, s(t, overdue, "[0].titleCode"), "TIT-000001")
	eq(t, size(t, api.get("/v1/financial-titles?overdue=true", o).Expect(200)), 1)
	path := "/v1/financial-installments/" + installments[0] + "/settle"
	partial := api.post(path, M{"accountId": bank, "amount": "40", "interest": "2"}, o).Expect(200)
	eq(t, s(t, partial, "status"), "partial")
	eq(t, s(t, partial, "remaining"), "60.00")
	eq(t, accountBalance(api, o, bank), "1042.00")
	eq(t, s(t, api.get("/v1/financial-titles/"+id, o).Expect(200), "status"), "partial")
	// More than what is left is refused; the rest, with a discount, pays it
	problem := api.post(path, M{"accountId": bank, "amount": "61"}, o).Expect(422)
	eqJSON(t, obj(t, at(problem, "errors"))["amount"], `["O valor deve ser maior que zero e até 60."]`)
	api.post(path, M{"accountId": bank, "paidAt": future}, o).Invalid("paidAt")
	api.post(path, M{"amount": "1"}, o).Invalid("accountId")
	settled := api.post("/v1/financial-installments/settle-batch", M{"accountId": bank, "items": A{
		M{"installmentId": installments[0], "discount": "5"}, M{"installmentId": installments[1]}}}, o).Expect(200)
	eqList(t, all(t, settled, "status"), "paid", "paid")
	eq(t, accountBalance(api, o, bank), "1297.00")
	title := api.get("/v1/financial-titles/"+id, o).Expect(200)
	eq(t, s(t, title, "status"), "paid")
	eq(t, s(t, title, "paidAmount"), "300.00")
	eq(t, s(t, title, "installments[0].discountAmount"), "5.00")
	api.post(path, M{"accountId": bank}, o).Problem(409, "invalid_status")
	// Reversing a settlement reopens its installment
	settlements := api.get("/v1/financial-transactions?accountId="+bank+"&kind=settlement", o).Expect(200)
	eq(t, size(t, settlements), 3)
	settlement := s(t, settlements, "[0].id")
	reversal := api.action("/v1/financial-transactions/"+settlement+"/reverse", o).Expect(200)
	eq(t, s(t, reversal, "kind"), "reversal")
	eq(t, s(t, reversal, "reversalOf"), settlement)
	api.action("/v1/financial-transactions/"+settlement+"/reverse", o).Problem(409, "already_reversed")
	api.action("/v1/financial-transactions/"+s(t, reversal, "id")+"/reverse", o).Problem(409, "not_reversible")
	eq(t, s(t, api.get("/v1/financial-titles/"+id, o).Expect(200), "status"), "partial")
	// A title with settlements is neither cancelled nor changed
	api.post("/v1/financial-titles/"+id+"/cancel", M{"reason": "Erro"}, o).Problem(409, "title_has_settlements")
	api.delete("/v1/financial-titles/"+id, o).Problem(409, "invalid_status")
	// The history of the title has each settlement and the reversal (the batch is one revision)
	eqList(t, all(t, api.get("/v1/financial-titles/"+id+"/revisions", o).Expect(200), "type"), "create", "update", "update", "update")
	api.post("/v1/financial-installments/settle-batch", M{"accountId": bank, "items": A{M{"installmentId": uuidV7()}}}, o).Invalid("items[0].installmentId")
	api.post("/v1/financial-installments/"+uuidV7()+"/settle", M{"accountId": bank}, o).Expect(404)
}

func TestEntriesAndTransfersMakeTheStatement(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	bank, other := bankAccount(api, o, "Banco"), bankAccount(api, o, "Poupança")
	today := day(0)
	created := api.post("/v1/financial-transactions", M{"accountId": bank, "direction": "debit", "amount": "150.5",
		"description": "Conta de luz", "categoryId": category(api, o, "2.06")}, o)
	truth(t, strings.Contains(created.Header.Get("Location"), "/v1/financial-transactions/"), created.Header)
	eq(t, s(t, created.Expect(201), "balanceAfter"), "849.50")
	api.post("/v1/financial-transactions", M{"accountId": bank, "direction": "credit", "amount": "1", "description": "X",
		"categoryId": category(api, o, "2.06")}, o).Invalid("categoryId")
	transfer := api.create(o, "/v1/financial-transfers", M{"fromAccountId": bank, "toAccountId": other, "amount": "49.5"})
	eq(t, accountBalance(api, o, bank), "800.00")
	eq(t, accountBalance(api, o, other), "1049.50")
	statement := api.get("/v1/financial-accounts/"+bank+"/statement?dateFrom="+today+"&dateTo="+today, o).Expect(200)
	eq(t, s(t, statement, "openingBalance"), "1000.00")
	eq(t, s(t, statement, "debits"), "200.00")
	eq(t, s(t, statement, "closingBalance"), "800.00")
	eqList(t, all(t, at(statement, "transactions"), "kind"), "manual", "transfer")
	api.get("/v1/financial-accounts/"+bank+"/statement?dateFrom=2026-02-01&dateTo=2026-01-01", o).Invalid("dateFrom")
	// A transfer is not changed; deleting it reverses both sides
	api.put("/v1/financial-transfers/"+transfer, M{"fromAccountId": bank, "toAccountId": other, "amount": "1"}, o).Expect(409)
	api.post("/v1/financial-transfers", M{"fromAccountId": bank, "toAccountId": bank, "amount": "1"}, o).Invalid("toAccountId")
	api.delete("/v1/financial-transfers/"+transfer, o).Expect(204)
	eq(t, accountBalance(api, o, bank), "849.50")
	eq(t, accountBalance(api, o, other), "1000.00")
	transfers := api.get("/v1/financial-transactions?accountId="+bank+"&kind=transfer", o).Expect(200)
	api.action("/v1/financial-transactions/"+s(t, transfers, "[0].id")+"/reverse", o).Problem(409, "not_reversible")
	// With entries, the opening balance no longer changes; other fields do
	api.put("/v1/financial-accounts/"+bank, M{"name": "Banco", "kind": "checking", "openingBalance": "10"}, o).Invalid("openingBalance")
	api.put("/v1/financial-accounts/"+bank, M{"name": "Banco do Brasil", "kind": "checking", "openingBalance": "1000", "currentBalance": "1"}, o).Expect(204)
	eq(t, accountBalance(api, o, bank), "849.50")
	// A new account changes its opening balance freely
	fresh := bankAccount(api, o, "Nova")
	api.put("/v1/financial-accounts/"+fresh, M{"name": "Nova", "kind": "checking", "openingBalance": "10"}, o).Expect(204)
	eq(t, accountBalance(api, o, fresh), "10.00")
}

func TestATitleWithoutSettlementsIsCancelled(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	id := api.create(o, "/v1/financial-titles", M{"kind": "payable", "description": "Internet",
		"categoryId": category(api, o, "2.08"), "totalAmount": "99.9"})
	api.post("/v1/financial-titles/"+id+"/cancel", M{}, o).Invalid("reason")
	cancelled := api.post("/v1/financial-titles/"+id+"/cancel", M{"reason": "Lançado em dobro"}, o).Expect(200)
	eq(t, s(t, cancelled, "status"), "cancelled")
	eq(t, s(t, cancelled, "installments[0].status"), "cancelled")
	eq(t, s(t, cancelled, "cancelReason"), "Lançado em dobro")
	bank := bankAccount(api, o, "Banco")
	api.post("/v1/financial-installments/"+s(t, cancelled, "installments[0].id")+"/settle", M{"accountId": bank}, o).Problem(409, "invalid_status")
	api.post("/v1/financial-titles/"+id+"/cancel", M{"reason": "De novo"}, o).Problem(409, "invalid_status")
}

func TestTheChartOfAccountsIsATree(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	tree := api.get("/v1/financial-categories/tree", o).Expect(200)
	eqList(t, all(t, tree, "data.code"), "1", "2")
	eq(t, s(t, tree, "[0].children[0].data.code"), "1.01")
	income, expense := s(t, tree, "[0].data.id"), s(t, tree, "[1].data.id")
	api.delete("/v1/financial-categories/"+income, o).Problem(409, "system_record")
	api.post("/v1/financial-categories", M{"name": "Aluguel recebido", "kind": "income", "parentId": expense}, o).Invalid("parentId")
	id := api.create(o, "/v1/financial-categories", M{"code": "1.99", "name": "Outras", "kind": "income", "parentId": income})
	eqJSON(t, at(api.get("/v1/financial-categories/"+id, o).Expect(200), "isSystem"), `false`)
	root := obj(t, api.get("/v1/financial-categories/"+income, o).Expect(200))
	root["parentId"] = id
	api.put("/v1/financial-categories/"+income, root, o).Invalid("parentId")
	api.delete("/v1/financial-categories/"+id, o).Expect(204)
	center := api.create(o, "/v1/cost-centers", M{"code": "ADM", "name": "Administrativo"})
	eqList(t, all(t, api.get("/v1/cost-centers?q=adm", o).Expect(200), "id"), center)
}

func TestFinanceNeedsItsPermissions(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	seller := api.member(o, "seller")
	finance := api.member(o, "finance")
	api.get("/v1/financial-titles", seller).Expect(403)
	api.get("/v1/financial-installments", seller).Expect(403)
	api.get("/v1/financial-transactions", seller).Expect(403)
	api.get("/v1/financial-installments", finance).Expect(200)
	id := api.create(finance, "/v1/financial-titles", M{"kind": "payable", "description": "Água",
		"categoryId": category(api, o, "2.07"), "totalAmount": "10"})
	eq(t, s(t, api.get("/v1/financial-titles/"+id, finance).Expect(200), "totalAmount"), "10.00")
}

func TestARepeatedTitleCreatesItsSeries(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	rent := M{"kind": "payable", "description": "Aluguel", "categoryId": category(api, o, "2.05"), "totalAmount": "1500",
		"issueDate": "2027-01-31", "installments": A{M{"dueDate": "2027-01-31", "amount": "1500"}}}
	// The repeat is checked
	for field, repeat := range map[string]M{"repeat.frequency": {"frequency": "daily", "count": 3},
		"repeat.count": {"frequency": "monthly", "count": 1}, "repeat": nil} {
		body := obj(t, clone(rent))
		body["repeat"] = repeat
		if repeat == nil {
			body["repeat"] = "mensal"
		}
		api.post("/v1/financial-titles", body, o).Invalid(field)
	}
	body := obj(t, clone(rent))
	body["repeat"] = M{"frequency": "monthly", "count": 3}
	first := api.create(o, "/v1/financial-titles", body)
	series := func(search string) map[string]any {
		list := api.get("/v1/financial-titles?q="+search, o).Expect(200)
		byNumber := map[string]any{}
		for _, id := range all(t, list, "id") {
			title := api.get("/v1/financial-titles/"+id, o).Expect(200)
			byNumber[s(t, title, "recurrence.number")] = title
		}
		return byNumber
	}
	byNumber := series("Aluguel")
	eq(t, len(byNumber), 3)
	eq(t, s(t, byNumber["1"], "id"), first)
	eq(t, s(t, byNumber["1"], "code"), "TIT-000001")
	eq(t, s(t, byNumber["3"], "code"), "TIT-000003")
	// Each one is a month after the other (the 31st falls on the last day of a shorter month)
	eq(t, s(t, byNumber["2"], "installments[0].dueDate"), "2027-02-28")
	eq(t, s(t, byNumber["3"], "installments[0].dueDate"), "2027-03-31")
	eq(t, s(t, byNumber["3"], "issueDate"), "2027-03-31")
	eq(t, s(t, byNumber["3"], "competenceDate"), "2027-03-31")
	for _, n := range []string{"1", "2", "3"} {
		eq(t, s(t, byNumber[n], "recurrence.firstTitleId"), first)
		eq(t, s(t, byNumber[n], "recurrence.count"), "3")
		eq(t, s(t, byNumber[n], "sourceType"), "manual")
		eq(t, s(t, byNumber[n], "totalAmount"), "1500.00")
	}
	// Each one changes and is cancelled on its own; a PUT does not repeat it again
	third := s(t, byNumber["3"], "id")
	api.post("/v1/financial-titles/"+third+"/cancel", M{"reason": "Mudou de imóvel"}, o).Expect(200)
	eq(t, s(t, api.get("/v1/financial-titles/"+s(t, byNumber["2"], "id"), o).Expect(200), "status"), "open")
	changed := obj(t, clone(api.get("/v1/financial-titles/"+first, o).Expect(200)))
	changed["description"] = "Aluguel da loja"
	changed["repeat"] = M{"frequency": "monthly", "count": 5}
	api.put("/v1/financial-titles/"+first, changed, o).Expect(204)
	eq(t, len(arr(t, api.get("/v1/financial-titles?q=Aluguel", o).Expect(200))), 3)
	// Weekly and yearly
	body["repeat"] = M{"frequency": "weekly", "count": 2}
	body["description"] = "Faxina"
	api.create(o, "/v1/financial-titles", body)
	eq(t, s(t, series("Faxina")["2"], "installments[0].dueDate"), "2027-02-07")
	body["repeat"] = M{"frequency": "yearly", "count": 2}
	body["description"] = "IPTU"
	api.create(o, "/v1/financial-titles", body)
	eq(t, s(t, series("IPTU")["2"], "installments[0].dueDate"), "2028-01-31")
}
