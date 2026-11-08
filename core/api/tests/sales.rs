//! The sales (04 §8, §11.1, §11.3): the totals and the discount approval, quote, confirm (the
//! reservation), complete (the stock out, the money in the cash session, the card fee, the
//! receivables), cancel (everything undone), the cash session and its closing, and a seller
//! who sees only their own sales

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

struct Setup {
    api: TestApi,
    token: String,
    store: Value,
    p1: String,
    p2: String,
    customer: String,
    methods: Value,
    accounts: Value,
}

impl Setup {
    fn method(&self, name: &str) -> String {
        id(self.methods.as_array().unwrap().iter().find(|m| m["name"] == name).unwrap())
    }
    fn account(&self, kind: &str) -> String {
        id(self.accounts.as_array().unwrap().iter().find(|a| a["kind"] == kind).unwrap())
    }
}

async fn setup() -> Setup {
    let api = TestApi::start().await;
    let token = token(&api.sign_up("Loja A", A, "maria@loja.com").await);
    let t = Some(token.as_str());
    let warehouses = api.get("/v1/warehouses", t).await.expect(200);
    let warehouse = id(&warehouses[0]);
    let store = warehouses[0]["storeId"].clone();
    let unit = id(&api.get("/v1/units?code=UN", t).await.expect(200)[0]);
    let p1 = id(&api.post("/v1/products", json!({ "sku": "p1", "name": "Parafuso", "unitId": unit, "salePrice": 10 }), t).await.expect(201));
    let p2 = id(&api.post("/v1/products", json!({ "sku": "p2", "name": "Arruela", "unitId": unit, "salePrice": "2.5" }), t).await.expect(201));
    api.post("/v1/stock/adjustments", json!({ "warehouseId": warehouse, "reason": "initial", "items": [
        { "productId": p1, "quantity": 10, "unitCost": 4 }, { "productId": p2, "quantity": 100, "unitCost": 1 }
    ] }), t).await.expect(201);
    let customer = id(&api.post("/v1/partners", json!({ "personType": "individual", "name": "Ana", "document": "52998224725" }), t).await.expect(201));
    let methods = api.get("/v1/payment-methods?size=20", t).await.expect(200);
    let accounts = api.get("/v1/financial-accounts", t).await.expect(200);
    Setup { api, token, store, p1, p2, customer, methods, accounts }
}

async fn balance(api: &TestApi, t: Option<&str>, product: &str) -> (String, String) {
    let b = api.get(&format!("/v1/stock/balances?productId={product}"), t).await.expect(200);
    (b[0]["quantity"].as_str().unwrap().into(), b[0]["reserved"].as_str().unwrap().into())
}

#[tokio::test]
async fn a_sale_from_the_cart_to_the_cancel() {
    let s = setup().await;
    let (api, t) = (&s.api, Some(s.token.as_str()));
    let me = api.get("/v1/auth/me", t).await.expect(200);
    let me = me["user"]["id"].clone();

    // The cart: the totals, nothing saved
    let cart = json!({ "storeId": s.store, "generalDiscountAmount": "2.9", "items": [
        { "productId": s.p1, "quantity": 2 }, { "productId": s.p2, "quantity": 4, "discountPercent": 10 }
    ] });
    let calc = api.post("/v1/sales-orders/calculate", cart.clone(), t).await.expect(200);
    assert_eq!(calc["id"], Value::Null);
    assert_eq!(calc["items"][0]["unitPrice"], "10.00");
    assert_eq!(calc["items"][0]["description"], "Parafuso");
    assert_eq!(calc["items"][0]["unitCode"], "UN");
    assert_eq!(calc["items"][1]["discountAmount"], "1.00");
    assert_eq!(calc["items"][0]["apportionedDiscount"], "2.00");
    assert_eq!(calc["items"][1]["apportionedDiscount"], "0.90");
    assert_eq!(calc["subtotal"], "30.00");
    assert_eq!(calc["discountAmount"], "3.90");
    assert_eq!(calc["total"], "26.10");
    assert_eq!(api.get("/v1/sales-orders/count", t).await.expect(200), json!(0));
    let fraction = api.post("/v1/sales-orders/calculate", json!({ "storeId": s.store, "items": [{ "productId": s.p1, "quantity": "1.5" }] }), t)
        .await.expect(422);
    assert_eq!(fraction["errors"]["items[0].quantity"], json!(["P1 não é vendido fracionado."]));

    // A draft: the discount above 10% approved by who may
    let sale = api.post("/v1/sales-orders", cart, t).await.expect(201);
    assert_eq!(sale["code"], "PV-000001");
    assert_eq!(sale["status"], "draft");
    assert_eq!(sale["channel"], "counter");
    assert_eq!(sale["sellerId"], me);
    assert_eq!(sale["approvedDiscountBy"], me);
    assert_eq!(sale["totalCost"], "0.00");
    let sid = id(&sale);
    let quoted = api.post(&format!("/v1/sales-orders/{sid}/quote"), json!({}), t).await.expect(200);
    assert_eq!(quoted["status"], "quote");
    assert!(quoted["validUntil"].is_string());

    // Confirmed: the stock reserved, and moved with the items
    assert_eq!(api.post(&format!("/v1/sales-orders/{sid}/confirm"), json!({}), t).await.expect(200)["status"], "confirmed");
    assert_eq!(balance(api, t, &s.p1).await, ("10.0000".into(), "2.0000".into()));
    api.put(&format!("/v1/sales-orders/{sid}"), json!({ "storeId": s.store, "customerId": s.customer,
        "items": [{ "productId": s.p1, "quantity": 3 }] }), t).await.expect(204);
    assert_eq!(balance(api, t, &s.p1).await, ("10.0000".into(), "3.0000".into()));
    let now = api.get(&format!("/v1/sales-orders/{sid}"), t).await.expect(200);
    assert_eq!(now["status"], "confirmed");
    assert_eq!(now["total"], "30.00");
    assert_eq!(now["customerName"], "Ana");
    assert_eq!(now["customerDocument"], "52998224725");
    assert_eq!(now["approvedDiscountBy"], Value::Null);

    // Cash needs an open session
    let cash = s.method("Dinheiro");
    let pay = json!({ "payments": [{ "paymentMethodId": cash, "amount": 30, "receivedAmount": 50 }] });
    let complete = format!("/v1/sales-orders/{sid}/complete");
    assert_eq!(api.post(&complete, pay.clone(), t).await.expect(409)["code"], "cash_session_required");
    let short = api.post(&complete, json!({ "payments": [{ "paymentMethodId": cash, "amount": 20 }] }), t).await.expect(422);
    assert_eq!(short["errors"]["payments"], json!(["A soma dos pagamentos (20) deve ser igual ao total (30)."]));
    assert_eq!(api.post(&complete, json!({}), t).await.expect(422)["errors"]["payments"], json!(["não deve ser nulo"]));
    let (till, bank) = (s.account("cash"), s.account("checking"));
    let wrong = api.post("/v1/cash-sessions/open", json!({ "storeId": s.store, "financialAccountId": bank }), t).await.expect(422);
    assert_eq!(wrong["errors"]["financialAccountId"], json!(["Informe uma conta do tipo caixa."]));
    let opened = api.post("/v1/cash-sessions/open", json!({ "storeId": s.store, "financialAccountId": till, "openingAmount": 100,
        "fromAccountId": bank }), t).await;
    assert_eq!(opened.status, 201);
    let session = id(&opened.body);
    assert_eq!(api.post("/v1/cash-sessions/open", json!({ "storeId": s.store, "financialAccountId": till }), t).await.expect(409)["code"],
        "cash_session_open");
    assert_eq!(api.get(&format!("/v1/cash-sessions/current?storeId={}", s.store.as_str().unwrap()), t).await.expect(200)["id"], session);
    assert_eq!(api.get(&format!("/v1/financial-accounts/{bank}"), t).await.expect(200)["currentBalance"], "-100.00");

    // Completed: the stock out at the average cost, the money in the session
    let done = api.post(&complete, pay, t).await.expect(200);
    assert_eq!(done["status"], "completed");
    assert_eq!(done["changeAmount"], "20.00");
    assert_eq!(done["paidAmount"], "30.00");
    assert_eq!(done["cashSessionId"], session);
    assert_eq!(done["totalCost"], "12.00");
    assert_eq!(done["items"][0]["unitCost"], "4.0000");
    assert!(done["completedAt"].is_string());
    assert_eq!(balance(api, t, &s.p1).await, ("7.0000".into(), "0.0000".into()));
    let titles = api.get(&format!("/v1/financial-titles?sourceId={sid}"), t).await.expect(200);
    assert_eq!(titles[0]["description"], "Venda PV-000001 (Dinheiro)");
    assert_eq!(titles[0]["status"], "paid");
    assert_eq!(api.get(&format!("/v1/financial-accounts/{till}"), t).await.expect(200)["currentBalance"], "130.00");
    assert_eq!(api.post(&complete, json!({}), t).await.expect(409)["code"], "invalid_status");

    // The printed sale
    let printed = api.get(&format!("/v1/sales-orders/{sid}/print"), t).await.expect(200);
    assert_eq!(printed["totalInWords"], "trinta reais");
    assert_eq!(printed["customer"]["name"], "Ana");
    assert_eq!(printed["payments"][0]["method"], "Dinheiro");
    assert_eq!(printed["company"]["document"], A);

    // The session: withdrawals and supplies, the summary and the closing
    let out = api.post(&format!("/v1/cash-sessions/{session}/withdrawal"), json!({ "amount": 10, "description": " banco " }), t).await.expect(200);
    assert_eq!(out["description"], "Sangria: banco");
    assert_eq!(out["kind"], "cash_withdrawal");
    api.post(&format!("/v1/cash-sessions/{session}/supply"), json!({ "amount": 5 }), t).await.expect(200);
    let summary = api.get(&format!("/v1/cash-sessions/{session}/summary"), t).await.expect(200);
    assert_eq!(summary["openingAmount"], "100.00");
    assert_eq!(summary["cashSales"], "30.00");
    assert_eq!(summary["expected"], "125.00");
    assert_eq!(summary["methods"][0]["amount"], "30.00");
    let closed = api.post(&format!("/v1/cash-sessions/{session}/close"), json!({ "closingAmountDeclared": 120 }), t).await.expect(200);
    assert_eq!(closed["status"], "closed");
    assert_eq!(closed["closingAmountExpected"], "125.00");
    assert_eq!(closed["difference"], "-5.00");
    assert_eq!(closed["closingSummary"][0]["name"], "Dinheiro");
    assert_eq!(api.get(&format!("/v1/financial-accounts/{till}"), t).await.expect(200)["currentBalance"], "120.00");
    assert_eq!(api.post(&format!("/v1/cash-sessions/{session}/supply"), json!({ "amount": 5 }), t).await.expect(409)["code"], "invalid_status");

    // Cancelled: the money reversed, the title cancelled, the goods back
    assert_eq!(api.post(&format!("/v1/sales-orders/{sid}/cancel"), json!({}), t).await.expect(422)["errors"]["reason"],
        json!(["não deve estar em branco"]));
    let cancelled = api.post(&format!("/v1/sales-orders/{sid}/cancel"), json!({ "reason": "desistiu" }), t).await.expect(200);
    assert_eq!(cancelled["status"], "cancelled");
    assert_eq!(balance(api, t, &s.p1).await, ("10.0000".into(), "0.0000".into()));
    assert_eq!(api.get(&format!("/v1/financial-titles?sourceId={sid}"), t).await.expect(200)[0]["status"], "cancelled");
    assert_eq!(api.get(&format!("/v1/financial-accounts/{till}"), t).await.expect(200)["currentBalance"], "90.00");

    // A duplicate is a new draft
    let copy = api.post(&format!("/v1/sales-orders/{sid}/duplicate"), json!({}), t).await;
    assert_eq!(copy.status, 201);
    assert_eq!(copy.body["code"], "PV-000002");
    assert_eq!(copy.body["status"], "draft");
    assert_eq!(copy.body["items"][0]["quantity"], "3.0000");
}

#[tokio::test]
async fn sold_at_once_by_card_and_on_credit() {
    let s = setup().await;
    let (api, t) = (&s.api, Some(s.token.as_str()));

    // A card with a fee
    let credit = s.method("Cartão de crédito");
    let mut method = api.get(&format!("/v1/payment-methods/{credit}"), t).await.expect(200);
    method["feePercent"] = json!("2.5");
    api.put(&format!("/v1/payment-methods/{credit}"), method, t).await.expect(204);
    let sale = api.post("/v1/sales-orders", json!({ "storeId": s.store, "channel": "pos", "complete": true,
        "items": [{ "productId": s.p2, "quantity": 8 }],
        "payments": [{ "paymentMethodId": credit, "amount": 20, "installments": 3 }] }), t).await.expect(201);
    assert_eq!(sale["status"], "completed");
    assert_eq!(sale["code"], "PV-000001");
    assert_eq!(sale["cashSessionId"], Value::Null);
    assert_eq!(sale["totalCost"], "8.00");
    let title = api.get(&format!("/v1/financial-titles?sourceId={}", id(&sale)), t).await.expect(200);
    assert_eq!(title[0]["installments"][0]["feeAmount"], "0.50");
    let cards = s.account("card_receivables");
    assert_eq!(api.get(&format!("/v1/financial-accounts/{cards}"), t).await.expect(200)["currentBalance"], "19.50");
    assert_eq!(balance(api, t, &s.p2).await.0, "92.0000");

    // On credit: the customer, then three monthly installments
    let store_credit = s.method("Crediário");
    let items = json!([{ "productId": s.p1, "quantity": 1 }]);
    let anonymous = api.post("/v1/sales-orders", json!({ "storeId": s.store, "complete": true, "items": items,
        "payments": [{ "paymentMethodId": store_credit, "amount": 10, "installments": 3 }] }), t).await.expect(422);
    assert_eq!(anonymous["errors"]["customerId"], json!(["Crediário exige o cliente."]));
    let too_many = api.post("/v1/sales-orders", json!({ "storeId": s.store, "customerId": s.customer, "complete": true, "items": items,
        "payments": [{ "paymentMethodId": s.method("PIX"), "amount": 10, "installments": 2 }] }), t).await.expect(422);
    assert_eq!(too_many["errors"]["payments[0].installments"], json!(["PIX aceita até 1 parcelas."]));
    let on_credit = api.post("/v1/sales-orders", json!({ "storeId": s.store, "customerId": s.customer, "complete": true, "items": items,
        "payments": [{ "paymentMethodId": store_credit, "amount": 10, "installments": 3, "firstDueDate": "2027-01-31" }] }), t).await.expect(201);
    let receivable = api.get(&format!("/v1/financial-titles?sourceId={}", id(&on_credit)), t).await.expect(200);
    assert_eq!(receivable[0]["status"], "open");
    let dues: Vec<(&str, &str)> = receivable[0]["installments"].as_array().unwrap().iter()
        .map(|i| (i["dueDate"].as_str().unwrap(), i["amount"].as_str().unwrap())).collect();
    assert_eq!(dues, [("2027-01-31", "3.34"), ("2027-02-28", "3.33"), ("2027-03-31", "3.33")]);

    // Paid in part, the sale is not cancelled until the payment is reversed
    let bank = s.account("checking");
    let installment = id(&receivable[0]["installments"][0]);
    api.post(&format!("/v1/financial-installments/{installment}/settle"), json!({ "accountId": bank }), t).await.expect(200);
    let refused = api.post(&format!("/v1/sales-orders/{}/cancel", id(&on_credit)), json!({ "reason": "x" }), t).await.expect(409);
    assert_eq!(refused["code"], "title_has_settlements");
    // The card sale is cancelled with its fee
    api.post(&format!("/v1/sales-orders/{}/cancel", id(&sale)), json!({ "reason": "x" }), t).await.expect(200);
    assert_eq!(api.get(&format!("/v1/financial-accounts/{cards}"), t).await.expect(200)["currentBalance"], "0.00");
}

#[tokio::test]
async fn a_seller_sees_only_their_own_sales() {
    let s = setup().await;
    let (api, t) = (&s.api, Some(s.token.as_str()));
    let role = api.post("/v1/roles", json!({ "code": "clerk", "name": "Balconista",
        "permissionCodes": ["sales.read", "sales.create", "sales.update", "stores.read"] }), t).await.expect(201);
    api.post("/v1/users/invitations", json!({ "email": "joao@loja.com", "roleIds": [id(&role)] }), t).await.expect(201);
    let link = api.mailed_token("invite", "joao@loja.com").await;
    let joao = api.post(&format!("/v1/auth/invitations/{link}/accept"), json!({ "name": "João", "password": "senha-joao-1" }), None).await.expect(200);
    let j = token(&joao);
    let j = Some(j.as_str());

    let items = json!([{ "productId": s.p1, "quantity": 1 }]);
    let maria = api.post("/v1/sales-orders", json!({ "storeId": s.store, "items": items }), t).await.expect(201);
    let mine = api.post("/v1/sales-orders", json!({ "storeId": s.store, "items": items, "sellerId": maria["sellerId"] }), j).await.expect(201);
    assert_ne!(mine["sellerId"], maria["sellerId"]);
    assert_eq!(mine["totalCost"], Value::Null);
    let list = api.get("/v1/sales-orders", j).await;
    assert_eq!(list.header("x-total-count"), "1");
    assert_eq!(list.body[0]["id"], mine["id"]);
    api.get(&format!("/v1/sales-orders/{}", id(&maria)), j).await.expect(404);
    api.post(&format!("/v1/sales-orders/{}/quote", id(&maria)), json!({}), j).await.expect(404);
    assert_eq!(api.get("/v1/sales-orders", t).await.header("x-total-count"), "2");

    // Above 10% needs sales.discount_override
    let discount = api.post("/v1/sales-orders", json!({ "storeId": s.store, "discountPercent": 11, "items": items }), j).await.expect(403);
    assert_eq!(discount["code"], "discount_requires_approval");
    assert_eq!(discount["detail"], "Desconto acima de 10% exige aprovação.");
    let complete = api.post("/v1/sales-orders", json!({ "storeId": s.store, "complete": true, "items": items }), j).await.expect(403);
    assert_eq!(complete["detail"], "Permissão necessária: sales.complete");
}
