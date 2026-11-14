//! The reports (04 §12.2, 02 §17): the catalog by permission, the parameters checked, and
//! the same query in JSON, CSV and PDF: prices, stock, the kardex, the ABC curve, the sales,
//! the commissions, the titles, the cash flow, the DRE and the aging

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

fn today() -> String {
    (chrono::Utc::now() - chrono::Duration::hours(3)).date_naive().to_string()
}

#[tokio::test]
async fn reports_in_json_csv_and_pdf() {
    let api = TestApi::start().await;
    let owner = token(&api.sign_up("Loja A", A, "maria@loja.com").await);
    let t = Some(owner.as_str());
    let warehouses = api.get("/v1/warehouses", t).await.expect(200);
    let warehouse = id(&warehouses[0]);
    let store = warehouses[0]["storeId"].clone();
    let unit = id(&api.get("/v1/units?code=UN", t).await.expect(200)[0]);
    let p1 = id(&api.post("/v1/products", json!({ "sku": "p1", "name": "Parafuso", "unitId": unit, "salePrice": 10, "minStock": 20 }), t)
        .await.expect(201));
    let p2 = id(&api.post("/v1/products", json!({ "sku": "p2", "name": "Arruela; larga", "unitId": unit, "salePrice": "2.5" }), t).await.expect(201));
    api.post("/v1/stock/adjustments", json!({ "warehouseId": warehouse, "reason": "initial", "items": [
        { "productId": p1, "quantity": 10, "unitCost": 4 }, { "productId": p2, "quantity": 100, "unitCost": 1 }] }), t).await.expect(201);
    let methods = api.get("/v1/payment-methods?size=20", t).await.expect(200);
    let pix = id(methods.as_array().unwrap().iter().find(|m| m["name"] == "PIX").unwrap());
    let sale = api.post("/v1/sales-orders", json!({ "storeId": store, "complete": true,
        "items": [{ "productId": p1, "quantity": 3 }, { "productId": p2, "quantity": 4 }],
        "payments": [{ "paymentMethodId": pix, "amount": 40 }] }), t).await.expect(201);
    assert_eq!(sale["status"], "completed");
    let day = today();
    let period = format!("dateFrom={day}&dateTo={day}");

    // The catalog: all 16 for the owner, with their parameters
    let catalog = api.get("/v1/reports", t).await.expect(200);
    assert_eq!(catalog.as_array().unwrap().len(), 16);
    assert_eq!(catalog[0]["id"], "price-list");
    assert_eq!(catalog[0]["params"][2], json!({ "name": "kind", "label": "Tipo", "type": "enum", "required": false,
        "defaultValue": "all", "values": ["product", "service", "all"] }));
    assert_eq!(catalog[0]["params"][0]["values"], Value::Null);
    let cash = catalog.as_array().unwrap().iter().find(|r| r["id"] == "cash-session").unwrap();
    assert_eq!(cash["permission"], Value::Null);
    let kardex = catalog.as_array().unwrap().iter().find(|r| r["id"] == "stock-movements").unwrap();
    assert_eq!(kardex["params"][4]["values"][0], "initial");

    // The parameters
    api.get("/v1/reports/nope", t).await.expect(404);
    assert!(api.get("/v1/reports/price-list?format=xml", t).await.expect(422)["errors"]["format"].is_array());
    assert_eq!(api.get("/v1/reports/abc-curve", t).await.expect(422)["errors"]["dateFrom"], json!(["Obrigatório."]));
    let long = api.get("/v1/reports/abc-curve?dateFrom=2025-01-01&dateTo=2026-01-02", t).await.expect(422);
    assert_eq!(long["errors"]["dateTo"], json!(["O período é de no máximo 366 dias."]));
    assert_eq!(api.get("/v1/reports/price-list?kind=x", t).await.expect(422)["errors"]["kind"], json!(["Use product, service, all."]));
    assert!(api.get("/v1/reports/price-list?categoryId=abc", t).await.expect(422)["errors"]["categoryId"].is_array());
    let missing = api.get(&format!("/v1/reports/price-list?brandId={}", uuid::Uuid::now_v7()), t).await.expect(422);
    assert_eq!(missing["errors"]["brandId"], json!(["Registro não encontrado."]));

    // The price list, with the stock and the cost
    let prices = api.get("/v1/reports/price-list?withStock=true&withCost=true", t).await.expect(200);
    assert_eq!(prices["report"], "price-list");
    assert_eq!(prices["filters"], json!(["Estoque: todas as lojas"]));
    assert_eq!(prices["columns"].as_array().unwrap().len(), 9);
    assert_eq!(prices["rows"][0]["group"], "Sem categoria");
    assert_eq!(prices["rows"][0]["sku"], "P2");
    assert_eq!(prices["rows"][1]["available"], "7.0000");
    assert_eq!(prices["rows"][1]["margin"], "60.00");
    assert_eq!(prices["totals"], json!({ "count": 2 }));
    let plain = api.get("/v1/reports/price-list", t).await.expect(200);
    assert_eq!(plain["columns"].as_array().unwrap().len(), 6);

    // CSV: ";", BOM, CRLF, a decimal comma; the file named by the day
    let csv = api.http.get(api.url("/v1/reports/price-list?format=csv")).bearer_auth(&owner).send().await.unwrap();
    assert_eq!(csv.headers()["content-type"], "text/csv; charset=UTF-8");
    assert_eq!(csv.headers()["content-disposition"].to_str().unwrap(), format!("attachment; filename=\"lista-de-precos-{day}.csv\""));
    assert_eq!(csv.headers()["cache-control"], "no-store");
    let text = csv.text().await.unwrap();
    assert!(text.starts_with("\u{FEFF}Categoria;SKU;Código de barras;Produto;Un.;Preço;Promoção\r\n"), "{text}");
    assert!(text.contains("Sem categoria;P2;;\"Arruela; larga\";UN;2,50;\r\n"), "{text}");

    // PDF, by the format or the Accept header
    let pdf = api.http.get(api.url(&format!("/v1/reports/abc-curve?{period}"))).bearer_auth(&owner)
        .header("accept", "application/pdf").send().await.unwrap();
    assert_eq!(pdf.status(), 200);
    assert_eq!(pdf.headers()["content-type"], "application/pdf");
    assert_eq!(pdf.headers()["content-disposition"].to_str().unwrap(), format!("attachment; filename=\"curva-abc-{day}-a-{day}.pdf\""));
    let bytes = pdf.bytes().await.unwrap();
    assert!(bytes.starts_with(b"%PDF-"));
    let pdf = api.http.get(api.url("/v1/reports/stock-position?format=pdf")).bearer_auth(&owner)
        .header("accept-encoding", "gzip").send().await.unwrap();
    assert_eq!(pdf.status(), 200);
    // A PDF is compressed already: never gzipped
    assert!(pdf.headers().get("content-encoding").is_none());
    assert!(pdf.bytes().await.unwrap().starts_with(b"%PDF-"));

    // Stock: the position, the kardex, below the minimum
    let position = api.get("/v1/reports/stock-position", t).await.expect(200);
    assert_eq!(position["rows"][1]["available"], "7.0000");
    let low = api.get("/v1/reports/low-stock", t).await.expect(200);
    assert_eq!(low["rows"].as_array().unwrap().len(), 1);
    assert_eq!(low["rows"][0]["suggestion"], "13.0000");
    let valuation = api.get("/v1/reports/stock-valuation", t).await.expect(200);
    assert_eq!(valuation["totals"]["total"], "124.00");
    let movements = api.get(&format!("/v1/reports/stock-movements?{period}&productId={p1}"), t).await.expect(200);
    let rows = movements["rows"].as_array().unwrap();
    assert_eq!(rows.len(), 4, "{movements}");
    assert_eq!(rows[0]["reason"], "Saldo inicial");
    assert_eq!(rows[0]["balance"], "0");
    assert_eq!(rows[1]["in"], "10.0000");
    assert_eq!(rows[2]["out"], "3.0000");
    assert_eq!(rows[2]["document"], "PV-000001");
    assert_eq!(rows[3], json!({ "group": "P1 — Parafuso · Principal", "reason": "Saldo final", "balance": "7.0000" }));
    assert_eq!(movements["filters"][0], format!("Período: {} a {}", br(&day), br(&day)));

    // The ABC curve closes at 100%
    let abc = api.get(&format!("/v1/reports/abc-curve?{period}"), t).await.expect(200);
    assert_eq!(abc["rows"][0]["sku"], "P1");
    assert_eq!(abc["rows"][0]["percent"], "75.00");
    assert_eq!(abc["rows"][1]["cumulative"], "100.00");
    assert_eq!(abc["rows"][1]["abcClass"], "C");
    assert_eq!(abc["notes"][0], "Classe A: 1 produto (50,00% dos itens, 75,00% do valor)");
    assert_eq!(api.get(&format!("/v1/reports/abc-curve?{period}&thresholdA=99"), t).await.expect(422)["errors"]["thresholdB"],
        json!(["Use 0 < thresholdA ≤ thresholdB ≤ 100."]));

    // The sales
    let by_day = api.get(&format!("/v1/reports/sales?{period}"), t).await.expect(200);
    assert_eq!(by_day["columns"][0]["label"], "Dia");
    assert_eq!(by_day["rows"][0]["count"], 1);
    assert_eq!(by_day["rows"][0]["total"], "40.00");
    assert_eq!(by_day["rows"][0]["cost"], "16.00");
    assert_eq!(by_day["rows"][0]["marginPercent"], "60.00");
    let by_product = api.get(&format!("/v1/reports/sales?{period}&groupBy=product"), t).await.expect(200);
    assert_eq!(by_product["rows"][0]["label"], "P1 — Parafuso");
    let by_method = api.get(&format!("/v1/reports/sales?{period}&groupBy=payment_method"), t).await.expect(200);
    assert_eq!(by_method["rows"][0]["label"], "PIX");
    assert!(by_method["columns"].as_array().unwrap().iter().all(|c| c["key"] != "cost"));
    let orders = api.get(&format!("/v1/reports/sales-orders?{period}"), t).await.expect(200);
    assert_eq!(orders["rows"][0]["methods"], "PIX");
    assert_eq!(orders["rows"][0]["customer"], "Consumidor final");
    assert_eq!(orders["rows"][0]["status"], "Concluída");
    assert_eq!(orders["rows"][0]["seller"], "Maria");
    let commissions = api.get(&format!("/v1/reports/commissions?{period}"), t).await.expect(200);
    assert_eq!(commissions["rows"][0]["person"], "Maria");
    assert_eq!(commissions["rows"][0]["base"], "40.00");
    let services = api.get(&format!("/v1/reports/service-orders?{period}"), t).await.expect(200);
    assert_eq!(services["notes"], json!(["Faturamento das entregues: R$ 0,00 em 0 OS"]));

    // The money
    let titles = api.get(&format!("/v1/reports/financial-titles?kind=receivable&{period}"), t).await.expect(200);
    assert_eq!(titles["rows"][0]["group"], "Paga");
    assert_eq!(titles["rows"][0]["code"].as_str().unwrap().split(' ').nth(1), Some("1/1"));
    assert_eq!(titles["totals"]["paid"], "40.00");
    let flow = api.get(&format!("/v1/reports/cash-flow?{period}"), t).await.expect(200);
    assert_eq!(flow["rows"][0]["inflow"], "40.00");
    assert_eq!(flow["notes"][1], "Saldo final: R$ 40,00");
    let dre = api.get(&format!("/v1/reports/dre?month={}", &day[..7]), t).await.expect(200);
    assert_eq!(dre["rows"][0], json!({ "line": "Receita bruta", "amount": "40.00", "percent": "100.00" }));
    assert_eq!(dre["rows"].as_array().unwrap().last().unwrap()["line"], "= Resultado líquido");
    assert!(api.get("/v1/reports/dre", t).await.expect(422)["errors"]["month"].is_array());
    let aging = api.get("/v1/reports/aging?kind=receivable", t).await.expect(200);
    assert_eq!(aging["rows"], json!([]));
    api.get(&format!("/v1/reports/cash-session?sessionId={}", uuid::Uuid::now_v7()), t).await.expect(404);
}

fn br(day: &str) -> String {
    format!("{}/{}/{}", &day[8..10], &day[5..7], &day[..4])
}

#[tokio::test]
async fn the_catalog_follows_the_permissions() {
    let api = TestApi::start().await;
    let owner = token(&api.sign_up("Loja A", A, "maria@loja.com").await);
    let t = Some(owner.as_str());
    let role = api.post("/v1/roles", json!({ "code": "stock", "name": "Estoque", "permissionCodes": ["reports.stock"] }), t).await.expect(201);
    api.post("/v1/users/invitations", json!({ "email": "joao@loja.com", "roleIds": [id(&role)] }), t).await.expect(201);
    let link = api.mailed_token("invite", "joao@loja.com").await;
    let joao = token(&api.post(&format!("/v1/auth/invitations/{link}/accept"), json!({ "name": "João", "password": "senha-joao-1" }), None)
        .await.expect(200));
    let j = Some(joao.as_str());
    let catalog = api.get("/v1/reports", j).await.expect(200);
    let ids: Vec<&str> = catalog.as_array().unwrap().iter().map(|r| r["id"].as_str().unwrap()).collect();
    // Valuation needs products.view_cost too
    assert_eq!(ids, ["stock-position", "stock-movements", "low-stock"]);
    let refused = api.get("/v1/reports/stock-valuation", j).await.expect(403);
    assert_eq!(refused["detail"], "Permissão necessária: reports.stock");
    api.get("/v1/reports/stock-position", j).await.expect(200);
}
