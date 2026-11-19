"""Titles, installments, settlements, entries, transfers and statements (docs/04 §10, §11.6), from
e2e/finance_test.go"""

from datetime import timedelta

from core.text import sao_paulo_today
from tests.conftest import all_of, at, s, uuid_v7


def category(api, session, code: str) -> str:
    return s(api.get("/v1/financial-categories?code=" + code, session).expect(200), "[0].id")


def bank_account(api, session, name: str) -> str:
    return api.create(session, "/v1/financial-accounts", {"name": name, "kind": "checking", "openingBalance": "1000"})


def account_balance(api, session, account: str) -> str:
    return s(api.get("/v1/financial-accounts/" + account, session).expect(200), "currentBalance")


def day(days: int) -> str:
    """Today in Brasília plus the days, as YYYY-MM-DD"""
    return (sao_paulo_today() + timedelta(days=days)).isoformat()


T = "/v1/financial-titles"


def test_a_title_is_split_by_the_term_with_the_cents_in_the_first(api):
    o = api.signup("Loja A")
    term = s(api.get("/v1/payment-terms?name=30/60/90", o).expect(200), "[0].id")
    body = {
        "kind": "payable",
        "description": "Aluguel",
        "categoryId": category(api, o, "2.05"),
        "totalAmount": "100",
        "paymentTermId": term,
        "firstDueDate": "2026-11-01",
    }
    id_ = api.create(o, T, body)
    title = api.get(f"{T}/{id_}", o).expect(200)
    assert s(title, "code") == "TIT-000001"
    assert s(title, "status") == "open"
    assert s(title, "sourceType") == "manual"
    assert s(title, "competenceDate") == s(title, "issueDate")
    assert "paymentTermId" not in title
    assert all_of(at(title, "installments"), "amount") == ["33.34", "33.33", "33.33"]
    assert all_of(at(title, "installments"), "dueDate") == ["2026-12-01", "2026-12-31", "2027-01-30"]
    assert at(title, "installments[0].installmentsCount") == 3
    assert s(title, "installments[2].remaining") == "33.33"
    # A PUT with the installments in another order numbers them by due date
    changed = dict(title)
    changed["installments"] = list(reversed(title["installments"]))
    changed["installments"][0] = changed["installments"][0] | {"dueDate": "2026-11-15"}
    api.put(f"{T}/{id_}", changed, o).expect(204)
    title = api.get(f"{T}/{id_}", o).expect(200)
    assert all_of(at(title, "installments"), "dueDate") == ["2026-11-15", "2026-12-01", "2026-12-31"]
    assert all_of(at(title, "installments"), "installmentNumber") == ["1", "2", "3"]
    assert all_of(at(title, "installments"), "amount") == ["33.33", "33.34", "33.33"]
    # The installments given must add up to the total; the category must be of the kind
    luz = category(api, o, "2.06")
    base = {"kind": "payable", "description": "Luz", "categoryId": luz, "totalAmount": "100"}
    api.post(T, base | {"installments": [{"dueDate": "2026-11-10", "amount": "90"}]}, o).invalid("installments")
    api.post(T, base | {"kind": "receivable"}, o).invalid("categoryId")
    api.post(T, base | {"paymentTermId": uuid_v7()}, o).invalid("paymentTermId")
    api.post(T, base | {"paymentTermId": "x"}, o).problem(400, "bad_request")
    api.post(T, base | {"partnerId": uuid_v7()}, o).invalid("partnerId")
    assert all_of(api.get(f"{T}?dueFrom=2026-12-31&dueTo=2026-12-31", o).expect(200), "id") == [id_]
    assert api.get(f"{T}?dueFrom=2030-01-01", o).expect(200) == []


def test_settlements_pay_the_installments_and_move_the_account(api):
    o = api.signup("Loja A")
    bank = bank_account(api, o, "Banco")
    past, future = day(-10), day(30)
    id_ = api.create(
        o,
        T,
        {
            "kind": "receivable",
            "description": "Serviço",
            "categoryId": category(api, o, "1.02"),
            "totalAmount": "300",
            "installments": [{"dueDate": past, "amount": "100"}, {"dueDate": future, "amount": "200"}],
        },
    )
    installments = all_of(at(api.get(f"{T}/{id_}", o).expect(200), "installments"), "id")
    # A past due installment is overdue; a part of it is settled with interest
    overdue = api.get("/v1/financial-installments?overdue=true", o).expect(200)
    assert all_of(overdue, "id") == [installments[0]]
    assert at(overdue, "[0].overdue") is True
    assert s(overdue, "[0].titleCode") == "TIT-000001"
    assert len(api.get(f"{T}?overdue=true", o).expect(200)) == 1
    path = f"/v1/financial-installments/{installments[0]}/settle"
    partial = api.post(path, {"accountId": bank, "amount": "40", "interest": "2"}, o).expect(200)
    assert s(partial, "status") == "partial"
    assert s(partial, "remaining") == "60.00"
    assert account_balance(api, o, bank) == "1042.00"
    assert s(api.get(f"{T}/{id_}", o).expect(200), "status") == "partial"
    # More than what is left is refused; the rest, with a discount, pays it
    problem = api.post(path, {"accountId": bank, "amount": "61"}, o).expect(422)
    assert problem["errors"]["amount"] == ["O valor deve ser maior que zero e até 60."]
    api.post(path, {"accountId": bank, "paidAt": future}, o).invalid("paidAt")
    api.post(path, {"amount": "1"}, o).invalid("accountId")
    batch = {
        "accountId": bank,
        "items": [{"installmentId": installments[0], "discount": "5"}, {"installmentId": installments[1]}],
    }
    settled = api.post("/v1/financial-installments/settle-batch", batch, o).expect(200)
    assert all_of(settled, "status") == ["paid", "paid"]
    assert account_balance(api, o, bank) == "1297.00"
    title = api.get(f"{T}/{id_}", o).expect(200)
    assert s(title, "status") == "paid"
    assert s(title, "paidAmount") == "300.00"
    assert s(title, "installments[0].discountAmount") == "5.00"
    api.post(path, {"accountId": bank}, o).problem(409, "invalid_status")
    # Reversing a settlement reopens its installment
    settlements = api.get(f"/v1/financial-transactions?accountId={bank}&kind=settlement", o).expect(200)
    assert len(settlements) == 3
    settlement = s(settlements, "[0].id")
    reversal = api.action(f"/v1/financial-transactions/{settlement}/reverse", o).expect(200)
    assert s(reversal, "kind") == "reversal"
    assert s(reversal, "reversalOf") == settlement
    api.action(f"/v1/financial-transactions/{settlement}/reverse", o).problem(409, "already_reversed")
    api.action(f"/v1/financial-transactions/{s(reversal, 'id')}/reverse", o).problem(409, "not_reversible")
    assert s(api.get(f"{T}/{id_}", o).expect(200), "status") == "partial"
    # A title with settlements is neither cancelled nor changed
    api.post(f"{T}/{id_}/cancel", {"reason": "Erro"}, o).problem(409, "title_has_settlements")
    api.delete(f"{T}/{id_}", o).problem(409, "invalid_status")
    # The history of the title has each settlement and the reversal (the batch is one revision)
    revisions = all_of(api.get(f"{T}/{id_}/revisions", o).expect(200), "type")
    assert revisions == ["create", "update", "update", "update"]
    bad = {"accountId": bank, "items": [{"installmentId": uuid_v7()}]}
    api.post("/v1/financial-installments/settle-batch", bad, o).invalid("items[0].installmentId")
    api.post(f"/v1/financial-installments/{uuid_v7()}/settle", {"accountId": bank}, o).expect(404)


def test_entries_and_transfers_make_the_statement(api):
    o = api.signup("Loja A")
    bank, other = bank_account(api, o, "Banco"), bank_account(api, o, "Poupança")
    today = day(0)
    energy = category(api, o, "2.06")
    entry = {"accountId": bank, "direction": "debit", "amount": "150.5", "description": "Conta de luz"}
    created = api.post("/v1/financial-transactions", entry | {"categoryId": energy}, o)
    assert "/v1/financial-transactions/" in created.headers.get("Location", "")
    assert s(created.expect(201), "balanceAfter") == "849.50"
    wrong = {"accountId": bank, "direction": "credit", "amount": "1", "description": "X", "categoryId": energy}
    api.post("/v1/financial-transactions", wrong, o).invalid("categoryId")
    transfer = api.create(o, "/v1/financial-transfers", {"fromAccountId": bank, "toAccountId": other, "amount": "49.5"})
    assert account_balance(api, o, bank) == "800.00"
    assert account_balance(api, o, other) == "1049.50"
    statement = api.get(f"/v1/financial-accounts/{bank}/statement?dateFrom={today}&dateTo={today}", o).expect(200)
    assert s(statement, "openingBalance") == "1000.00"
    assert s(statement, "debits") == "200.00"
    assert s(statement, "closingBalance") == "800.00"
    assert all_of(at(statement, "transactions"), "kind") == ["manual", "transfer"]
    api.get(f"/v1/financial-accounts/{bank}/statement?dateFrom=2026-02-01&dateTo=2026-01-01", o).invalid("dateFrom")
    # A transfer is not changed; deleting it reverses both sides
    api.put(
        "/v1/financial-transfers/" + transfer, {"fromAccountId": bank, "toAccountId": other, "amount": "1"}, o
    ).expect(409)
    api.post("/v1/financial-transfers", {"fromAccountId": bank, "toAccountId": bank, "amount": "1"}, o).invalid(
        "toAccountId"
    )
    api.delete("/v1/financial-transfers/" + transfer, o).expect(204)
    assert account_balance(api, o, bank) == "849.50"
    assert account_balance(api, o, other) == "1000.00"
    transfers = api.get(f"/v1/financial-transactions?accountId={bank}&kind=transfer", o).expect(200)
    api.action(f"/v1/financial-transactions/{s(transfers, '[0].id')}/reverse", o).problem(409, "not_reversible")
    # With entries, the opening balance no longer changes; other fields do
    accounts = "/v1/financial-accounts/"
    api.put(accounts + bank, {"name": "Banco", "kind": "checking", "openingBalance": "10"}, o).invalid("openingBalance")
    renamed = {"name": "Banco do Brasil", "kind": "checking", "openingBalance": "1000", "currentBalance": "1"}
    api.put(accounts + bank, renamed, o).expect(204)
    assert account_balance(api, o, bank) == "849.50"
    # A new account changes its opening balance freely
    fresh = bank_account(api, o, "Nova")
    api.put(accounts + fresh, {"name": "Nova", "kind": "checking", "openingBalance": "10"}, o).expect(204)
    assert account_balance(api, o, fresh) == "10.00"


def test_a_title_without_settlements_is_cancelled(api):
    o = api.signup("Loja A")
    body = {"kind": "payable", "description": "Internet", "categoryId": category(api, o, "2.08"), "totalAmount": "99.9"}
    id_ = api.create(o, T, body)
    api.post(f"{T}/{id_}/cancel", {}, o).invalid("reason")
    cancelled = api.post(f"{T}/{id_}/cancel", {"reason": "Lançado em dobro"}, o).expect(200)
    assert s(cancelled, "status") == "cancelled"
    assert s(cancelled, "installments[0].status") == "cancelled"
    assert s(cancelled, "cancelReason") == "Lançado em dobro"
    bank = bank_account(api, o, "Banco")
    installment = s(cancelled, "installments[0].id")
    api.post(f"/v1/financial-installments/{installment}/settle", {"accountId": bank}, o).problem(409, "invalid_status")
    api.post(f"{T}/{id_}/cancel", {"reason": "De novo"}, o).problem(409, "invalid_status")


def test_the_chart_of_accounts_is_a_tree(api):
    o = api.signup("Loja A")
    tree = api.get("/v1/financial-categories/tree", o).expect(200)
    assert [node["data"]["code"] for node in tree] == ["1", "2"]
    assert s(tree, "[0].children[0].data.code") == "1.01"
    income, expense = s(tree, "[0].data.id"), s(tree, "[1].data.id")
    c = "/v1/financial-categories"
    api.delete(f"{c}/{income}", o).problem(409, "system_record")
    api.post(c, {"name": "Aluguel recebido", "kind": "income", "parentId": expense}, o).invalid("parentId")
    id_ = api.create(o, c, {"code": "1.99", "name": "Outras", "kind": "income", "parentId": income})
    assert at(api.get(f"{c}/{id_}", o).expect(200), "isSystem") is False
    root = api.get(f"{c}/{income}", o).expect(200)
    root["parentId"] = id_
    api.put(f"{c}/{income}", root, o).invalid("parentId")
    api.delete(f"{c}/{id_}", o).expect(204)
    center = api.create(o, "/v1/cost-centers", {"code": "ADM", "name": "Administrativo"})
    assert all_of(api.get("/v1/cost-centers?q=adm", o).expect(200), "id") == [center]


def test_finance_needs_its_permissions(api):
    o = api.signup("Loja A")
    seller = api.member(o, "seller")
    finance = api.member(o, "finance")
    api.get(T, seller).expect(403)
    api.get("/v1/financial-installments", seller).expect(403)
    api.get("/v1/financial-transactions", seller).expect(403)
    api.get("/v1/financial-installments", finance).expect(200)
    body = {"kind": "payable", "description": "Água", "categoryId": category(api, o, "2.07"), "totalAmount": "10"}
    id_ = api.create(finance, T, body)
    assert s(api.get(f"{T}/{id_}", finance).expect(200), "totalAmount") == "10.00"
