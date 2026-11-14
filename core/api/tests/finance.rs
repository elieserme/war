//! The finance (04 §10): accounts, the chart of accounts, titles split by installments or by
//! a term, settlements and their reversal, entries, the statement and transfers

mod common;

use common::TestApi;
use serde_json::{Value, json};

const A: &str = "11222333000181";

fn token(auth: &Value) -> String {
    auth["accessToken"].as_str().unwrap().to_string()
}

fn id(v: &Value) -> String {
    v["id"].as_str().unwrap().to_string()
}

#[tokio::test]
async fn titles_settlements_and_reversals() {
    let api = TestApi::start().await;
    let maria = token(&api.sign_up("Loja A", A, "maria@loja.com").await);
    let t = Some(maria.as_str());
    let purchases = id(&api.get("/v1/financial-categories?code=2.01", t).await.expect(200)[0]);
    let sales = id(&api.get("/v1/financial-categories?code=1.01", t).await.expect(200)[0]);
    let bank = api.post("/v1/financial-accounts", json!({ "name": "Banco", "kind": "checking", "openingBalance": "1000", "color": "#0af" }), t).await.expect(201);
    assert_eq!(bank["currentBalance"], "1000.00");
    let bank_id = id(&bank);

    // A title of its installments, in the order of their dates
    let wrong = api.post("/v1/financial-titles", json!({ "kind": "payable", "description": "Aluguel", "categoryId": purchases,
        "totalAmount": 300, "installments": [{ "dueDate": "2026-03-10", "amount": 100 }] }), t).await.expect(422);
    assert_eq!(wrong["errors"]["installments"], json!(["A soma das parcelas (100) deve ser igual ao total."]));
    let kind = api.post("/v1/financial-titles", json!({ "kind": "receivable", "description": "X", "categoryId": purchases, "totalAmount": 1 }), t).await.expect(422);
    assert_eq!(kind["errors"]["categoryId"], json!(["Informe uma categoria de receita."]));
    let title = api.post("/v1/financial-titles", json!({ "kind": "payable", "description": "Aluguel", "categoryId": purchases,
        "totalAmount": "300", "issueDate": "2026-01-05", "installments": [
            { "dueDate": "2026-03-10", "amount": 200 }, { "dueDate": "2026-02-10", "amount": 100 }
        ] }), t).await.expect(201);
    assert_eq!(title["code"], "TIT-000001");
    assert_eq!(title["status"], "open");
    assert_eq!(title["sourceType"], "manual");
    assert_eq!(title["competenceDate"], "2026-01-05");
    let first = &title["installments"][0];
    assert_eq!(first["dueDate"], "2026-02-10");
    assert_eq!(first["installmentNumber"], 1);
    assert_eq!(first["installmentsCount"], 2);
    assert_eq!(first["remaining"], "100.00");
    assert_eq!(first["overdue"], true);
    let installment = id(first);

    // By a term
    let terms = api.get("/v1/payment-terms?size=10", t).await.expect(200);
    let three = terms.as_array().unwrap().iter().find(|t| t["name"] == "30/60/90").unwrap()["id"].clone();
    let split = api.post("/v1/financial-titles", json!({ "kind": "receivable", "description": "Venda", "categoryId": sales,
        "totalAmount": 100, "paymentTermId": three, "firstDueDate": "2026-01-01" }), t).await.expect(201);
    let amounts: Vec<&str> = split["installments"].as_array().unwrap().iter().map(|i| i["amount"].as_str().unwrap()).collect();
    assert_eq!(amounts, ["33.34", "33.33", "33.33"]);
    assert_eq!(split["installments"][2]["dueDate"], "2026-04-01");

    // Settlements: part, then the rest
    let s = format!("/v1/financial-installments/{installment}/settle");
    let over = api.post(&s, json!({ "accountId": bank_id, "amount": 150 }), t).await.expect(422);
    assert_eq!(over["errors"]["amount"], json!(["O valor deve ser maior que zero e até 100."]));
    assert_eq!(api.post(&s, json!({ "amount": -1 }), t).await.expect(422)["errors"]["accountId"], json!(["não deve ser nulo"]));
    let part = api.post(&s, json!({ "accountId": bank_id, "amount": 50, "interest": 2 }), t).await.expect(200);
    assert_eq!(part["status"], "partial");
    assert_eq!(part["remaining"], "50.00");
    assert_eq!(api.get(&format!("/v1/financial-accounts/{bank_id}"), t).await.expect(200)["currentBalance"], "948.00");
    let now = api.get(&format!("/v1/financial-titles/{}", id(&title)), t).await.expect(200);
    assert_eq!(now["status"], "partial");
    assert_eq!(now["paidAmount"], "50.00");
    assert_eq!(now["installments"][0]["interestAmount"], "2.00");
    let rest = api.post(&s, json!({ "accountId": bank_id }), t).await.expect(200);
    assert_eq!(rest["status"], "paid");
    assert_eq!(api.post(&s, json!({ "accountId": bank_id }), t).await.expect(409)["detail"], "A parcela já está paga.");
    // A title with settlements is not changed nor cancelled
    let edit = api.put(&format!("/v1/financial-titles/{}", id(&title)), json!({ "kind": "payable", "description": "Aluguel",
        "categoryId": purchases, "totalAmount": 300 }), t).await.expect(409);
    assert_eq!(edit["code"], "invalid_status");
    let cancel = api.post(&format!("/v1/financial-titles/{}/cancel", id(&title)), json!({ "reason": "erro" }), t).await.expect(409);
    assert_eq!(cancel["code"], "title_has_settlements");

    // The reversal of a settlement reopens the installment
    let entries = api.get(&format!("/v1/financial-transactions?accountId={bank_id}&kind=settlement"), t).await.expect(200);
    assert_eq!(entries.as_array().unwrap().len(), 2);
    let last = entries[0].clone();
    assert_eq!(last["description"], "Aluguel (1/2)");
    assert_eq!(last["principalAmount"], "50.00");
    let reversed = api.post(&format!("/v1/financial-transactions/{}/reverse", id(&last)), json!({}), t).await.expect(200);
    assert_eq!(reversed["kind"], "reversal");
    assert_eq!(reversed["direction"], "credit");
    assert_eq!(reversed["balanceAfter"], "948.00");
    assert_eq!(api.post(&format!("/v1/financial-transactions/{}/reverse", id(&last)), json!({}), t).await.expect(409)["code"], "already_reversed");
    let reopened = api.get(&format!("/v1/financial-installments/{installment}"), t).await.expect(200);
    assert_eq!(reopened["status"], "partial");
    assert_eq!(reopened["paidAmount"], "50.00");

    // Batch: all or none
    let batch = api.post("/v1/financial-installments/settle-batch", json!({ "accountId": bank_id, "items": [
        { "installmentId": installment }, { "installmentId": uuid::Uuid::now_v7() }
    ] }), t).await.expect(422);
    assert_eq!(batch["errors"]["items[1].installmentId"], json!(["Parcela não encontrada."]));
    assert_eq!(api.get(&format!("/v1/financial-installments/{installment}"), t).await.expect(200)["status"], "partial");
    let second = id(&title["installments"][1]);
    let both = api.post("/v1/financial-installments/settle-batch", json!({ "accountId": bank_id, "paidAt": "2026-01-10", "items": [
        { "installmentId": installment }, { "installmentId": second, "discount": "10" }
    ] }), t).await.expect(200);
    assert_eq!(both[1]["status"], "paid");
    assert_eq!(api.get(&format!("/v1/financial-titles/{}", id(&title)), t).await.expect(200)["status"], "paid");

    // The agenda
    let agenda = api.get("/v1/financial-installments?kind=receivable&overdue=true", t).await;
    assert_eq!(agenda.header("x-total-count"), "3");
    assert_eq!(agenda.body[0]["titleCode"], "TIT-000002");
    assert_eq!(api.get("/v1/financial-titles?overdue=true", t).await.expect(200).as_array().unwrap().len(), 1);

    // A cancelled title; a manual one is deleted only while open
    let cancelled = api.post(&format!("/v1/financial-titles/{}/cancel", id(&split)), json!({ "reason": " desistiu " }), t).await.expect(200);
    assert_eq!(cancelled["status"], "cancelled");
    assert_eq!(cancelled["cancelReason"], "desistiu");
    assert_eq!(cancelled["installments"][0]["status"], "cancelled");
    assert_eq!(api.post(&format!("/v1/financial-titles/{}/cancel", id(&split)), json!({}), t).await.expect(422)["errors"]["reason"],
        json!(["não deve estar em branco"]));
}

#[tokio::test]
async fn accounts_entries_statement_and_transfers() {
    let api = TestApi::start().await;
    let maria = token(&api.sign_up("Loja A", A, "maria@loja.com").await);
    let t = Some(maria.as_str());
    let sales = id(&api.get("/v1/financial-categories?code=1.01", t).await.expect(200)[0]);
    let a = id(&api.post("/v1/financial-accounts", json!({ "name": "A", "kind": "checking", "openingBalance": 100 }), t).await.expect(201));
    let b = id(&api.post("/v1/financial-accounts", json!({ "name": "B", "kind": "savings" }), t).await.expect(201));

    // The chart of accounts
    let tree = api.get("/v1/financial-categories/tree", t).await.expect(200);
    assert_eq!(tree[0]["data"]["code"], "1");
    assert!(!tree[0]["children"].as_array().unwrap().is_empty());
    assert_eq!(api.delete(&format!("/v1/financial-categories/{sales}"), t).await.expect(409)["code"], "system_record");
    let expense = id(&api.get("/v1/financial-categories?code=2.01", t).await.expect(200)[0]);
    let mixed = api.post("/v1/financial-categories", json!({ "name": "Outra", "kind": "income", "parentId": expense }), t).await.expect(422);
    assert_eq!(mixed["errors"]["parentId"], json!(["A categoria pai deve ser do mesmo tipo."]));

    // An entry paid on the spot
    let bad = api.post("/v1/financial-transactions", json!({ "direction": "sideways", "amount": 0 }), t).await.expect(422);
    assert_eq!(bad["errors"]["amount"], json!(["deve ser maior que 0"]));
    assert_eq!(bad["errors"]["description"], json!(["não deve estar em branco"]));
    let entry = api.post("/v1/financial-transactions", json!({ "accountId": a, "direction": "credit", "amount": "25.5",
        "description": " Venda avulsa ", "categoryId": sales }), t).await;
    assert_eq!(entry.status, 201);
    assert!(entry.header("location").ends_with(&id(&entry.body)));
    assert_eq!(entry.body["balanceAfter"], "125.50");
    assert_eq!(entry.body["description"], "Venda avulsa");
    let debit = api.post("/v1/financial-transactions", json!({ "accountId": a, "direction": "debit", "amount": 1,
        "description": "x", "categoryId": sales }), t).await.expect(422);
    assert_eq!(debit["errors"]["categoryId"], json!(["Informe uma categoria de despesa."]));
    // The opening balance is fixed once the account has entries
    let opening = api.put(&format!("/v1/financial-accounts/{a}"), json!({ "name": "A", "kind": "checking", "openingBalance": 50 }), t).await.expect(422);
    assert_eq!(opening["errors"]["openingBalance"], json!(["A conta já tem lançamentos: o saldo inicial não pode mais mudar."]));

    // Transfers: created and reversed by a delete, never changed
    let same = api.post("/v1/financial-transfers", json!({ "fromAccountId": a, "toAccountId": a, "amount": 10 }), t).await.expect(422);
    assert_eq!(same["errors"]["toAccountId"], json!(["O destino deve ser outra conta."]));
    let transfer = api.post("/v1/financial-transfers", json!({ "fromAccountId": a, "toAccountId": b, "amount": 20 }), t).await.expect(201);
    assert_eq!(api.get(&format!("/v1/financial-accounts/{b}"), t).await.expect(200)["currentBalance"], "20.00");
    let tid = id(&transfer);
    assert_eq!(api.put(&format!("/v1/financial-transfers/{tid}"), json!({ "fromAccountId": a, "toAccountId": b, "amount": 5 }), t).await
        .expect(409)["code"], "immutable");
    let entries = api.get(&format!("/v1/financial-transactions?accountId={a}&kind=transfer"), t).await.expect(200);
    assert_eq!(api.post(&format!("/v1/financial-transactions/{}/reverse", id(&entries[0])), json!({}), t).await.expect(409)["detail"],
        "Exclua a transferência para estorná-la.");
    api.delete(&format!("/v1/financial-transfers/{tid}"), t).await.expect(204);
    assert_eq!(api.get(&format!("/v1/financial-accounts/{b}"), t).await.expect(200)["currentBalance"], "0.00");
    assert_eq!(api.get(&format!("/v1/financial-accounts/{a}"), t).await.expect(200)["currentBalance"], "125.50");

    // The statement
    let statement = api.get(&format!("/v1/financial-accounts/{a}/statement"), t).await.expect(200);
    assert_eq!(statement["openingBalance"], "100.00");
    assert_eq!(statement["credits"], "45.50");
    assert_eq!(statement["debits"], "20.00");
    assert_eq!(statement["closingBalance"], "125.50");
    assert_eq!(statement["transactions"].as_array().unwrap().len(), 3);
    let backwards = api.get(&format!("/v1/financial-accounts/{a}/statement?dateFrom=2026-12-01&dateTo=2026-01-01"), t).await.expect(422);
    assert_eq!(backwards["errors"]["dateFrom"], json!(["A data inicial deve ser até a final."]));

    // Cost centers
    let center = api.post("/v1/cost-centers", json!({ "code": "ADM", "name": "Administrativo" }), t).await.expect(201);
    assert_eq!(center["active"], true);
}
