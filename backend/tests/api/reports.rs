// Reports in JSON, CSV and PDF from the same query (04 §12.2, 02 §17)

use serde_json::{Value, json};

use crate::support::*;

fn today() -> String {
    (chrono::Utc::now() - chrono::Duration::hours(3))
        .date_naive()
        .to_string()
}

/// The text of a PDF report, as a reader would show it
async fn pdf(api: &Api, session: &Session, path: &str) -> String {
    let (status, headers, body) = api.download(path, session).await;
    assert_eq!(status, 200, "{}", String::from_utf8_lossy(&body));
    assert_eq!(headers["content-type"], "application/pdf");
    assert_eq!(headers["cache-control"], "no-store");
    assert!(body.starts_with(b"%PDF-"));
    pdf_extract::extract_text_from_mem(&body).expect("a readable PDF")
}

#[track_caller]
fn has(text: &str, part: &str) {
    assert!(text.contains(part), "No \"{part}\" in:\n{text}");
}

async fn warehouse(api: &Api, owner: &Session) -> String {
    let found = api
        .get("/v1/warehouses?isDefault=true", Some(owner))
        .await
        .expect(200);
    s(&found, "[0].id")
}

/// A product with 10 in the default warehouse at cost 4, minimum 20
async fn stocked(api: &Api, owner: &Session, sku: &str, price: &str) -> String {
    let body = json!({"sku": sku, "name": format!("Produto {sku}"), "unitId": api.unit_id(owner, "UN").await,
        "salePrice": price, "minStock": "20"});
    let id = api.create(owner, "/v1/products", body).await;
    let adjustment = json!({"warehouseId": warehouse(api, owner).await, "reason": "initial",
        "items": [{"productId": id, "quantity": "10", "unitCost": "4"}]});
    api.post("/v1/stock/adjustments", adjustment, Some(owner))
        .await
        .expect(201);
    id
}

async fn method(api: &Api, session: &Session, kind: &str) -> String {
    let found = api
        .get(&format!("/v1/payment-methods?kind={kind}"), Some(session))
        .await
        .expect(200);
    s(&found, "[0].id")
}

async fn open_cash(api: &Api, session: &Session, opening: &str) -> String {
    let methods = api
        .get("/v1/payment-methods?kind=cash", Some(session))
        .await
        .expect(200);
    let body = json!({"storeId": api.store(session).await,
        "financialAccountId": s(&methods, "[0].financialAccountId"), "openingAmount": opening});
    let opened = api
        .post("/v1/cash-sessions/open", body, Some(session))
        .await
        .expect(201);
    s(&opened, "id")
}

/// A completed sale paid by pix
async fn sold(api: &Api, session: &Session, product: &str, quantity: &str, amount: &str) -> String {
    let body = json!({
        "storeId": api.store(session).await,
        "complete": true,
        "items": [{"productId": product, "quantity": quantity}],
        "payments": [{"paymentMethodId": method(api, session, "pix").await, "amount": amount}],
    });
    api.create(session, "/v1/sales-orders", body).await
}

async fn report(api: &Api, session: &Session, path: &str) -> Value {
    api.get(path, Some(session)).await.expect(200)
}

#[tokio::test]
async fn the_price_list_in_the_three_formats() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let category = api
        .create(
            &owner,
            "/v1/product-categories",
            json!({"name": "Acessórios"}),
        )
        .await;
    let unit = api.unit_id(&owner, "UN").await;
    let capa = json!({"sku": "CAPA", "name": "Capa de silicone", "unitId": unit, "categoryId": category,
        "salePrice": "1234.5", "costPrice": "10"});
    api.create(&owner, "/v1/products", capa).await;
    let pel = json!({"sku": "PEL", "name": "Película", "unitId": unit, "salePrice": "20"});
    api.create(&owner, "/v1/products", pel).await;
    let catalog = report(&api, &owner, "/v1/reports").await;
    assert!(all(&catalog, "id").contains(&"price-list".to_string()));
    let entry = find(&catalog, "id", "price-list");
    assert!(all(&entry["params"], "name").contains(&"categoryId".to_string()));
    let list = report(&api, &owner, "/v1/reports/price-list").await;
    assert_eq!(all(&list["rows"], "name"), ["Capa de silicone", "Película"]);
    assert_eq!(all(&list["rows"], "group"), ["Acessórios", "Sem categoria"]);
    assert_eq!(s(&list, "rows[0].salePrice"), "1234.50");
    assert!(!all(&list["columns"], "key").contains(&"cost".to_string()));
    assert_eq!(s(&list, "totals.count"), "2");
    let with_cost = report(&api, &owner, "/v1/reports/price-list?withCost=true").await;
    assert!(all(&with_cost["columns"], "key").contains(&"margin".to_string()));
    let csv = api
        .get("/v1/reports/price-list?format=csv", Some(&owner))
        .await;
    assert_eq!(csv.status, 200);
    let disposition = csv.header("content-disposition").unwrap_or_default();
    assert!(
        disposition.starts_with("attachment; filename=\"lista-de-precos-"),
        "{disposition}"
    );
    assert!(
        csv.text.starts_with("\u{FEFF}Categoria;SKU;"),
        "{}",
        csv.text
    );
    assert!(
        csv.text
            .contains("Acessórios;CAPA;;Capa de silicone;UN;1234,50;"),
        "{}",
        csv.text
    );
    let path = format!("/v1/reports/price-list?format=pdf&categoryId={category}");
    let text = pdf(&api, &owner, &path).await;
    has(&text, "Lista de preços");
    has(&text, "Categoria: Acessórios");
    has(&text, "Capa de silicone");
    has(&text, "R$ 1.234,50");
    has(&text, "Página 1 de 1");
    assert!(!text.contains("Película"), "{text}");
}

#[tokio::test]
async fn the_csv_starts_with_the_byte_order_mark() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let (status, headers, bytes) = api
        .download("/v1/reports/price-list?format=csv", &owner)
        .await;
    assert_eq!(status, 200);
    assert_eq!(&bytes[..3], [0xEF, 0xBB, 0xBF]);
    let content_type = headers["content-type"].to_str().unwrap_or_default();
    assert!(content_type.starts_with("text/csv"), "{content_type}");
}

#[tokio::test]
async fn an_empty_report_is_a_pdf_with_the_message() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let text = pdf(
        &api,
        &owner,
        "/v1/reports/price-list?format=pdf&kind=service",
    )
    .await;
    has(
        &text,
        "Nenhum registro encontrado para os filtros informados.",
    );
}

#[tokio::test]
async fn the_parameters_are_checked() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let wrong = api
        .get("/v1/reports/price-list?kind=nada", Some(&owner))
        .await
        .expect(422);
    assert!(wrong["errors"]["kind"].is_array(), "{wrong}");
    for path in [
        "/v1/reports/price-list?categoryId=x",
        "/v1/reports/price-list?format=xls",
    ] {
        api.get(path, Some(&owner)).await.expect(422);
    }
    api.get("/v1/reports/nada", Some(&owner)).await.expect(404);
    let technician = api.member(&owner, "technician").await;
    let catalog = report(&api, &technician, "/v1/reports").await;
    assert!(!all(&catalog, "id").contains(&"stock-position".to_string()));
}

#[tokio::test]
async fn every_report_runs_in_the_three_formats() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let a = stocked(&api, &owner, "A", "50").await;
    let b = stocked(&api, &owner, "B", "20").await;
    let session = open_cash(&api, &owner, "50").await;
    sold(&api, &owner, &a, "2", "100").await;
    sold(&api, &owner, &b, "1", "20").await;
    let body = json!({"warehouseId": warehouse(&api, &owner).await, "scope": "full"});
    let count = api.create(&owner, "/v1/inventory-counts", body).await;
    api.post(
        &format!("/v1/inventory-counts/{count}/start"),
        Value::Null,
        Some(&owner),
    )
    .await
    .expect(200);
    let today = today();
    let values = [
        ("dateFrom", today.clone()),
        ("dateTo", today.clone()),
        ("kind", "receivable".to_string()),
        ("sessionId", session.clone()),
        ("countId", count),
        ("month", today[..7].to_string()),
    ];
    let catalog = report(&api, &owner, "/v1/reports").await;
    let catalog = catalog.as_array().expect("a list");
    assert_eq!(catalog.len(), 16);
    for entry in catalog {
        let id = s(entry, "id");
        let mut query = format!("/v1/reports/{id}?");
        for param in entry["params"].as_array().expect("a list") {
            let name = s(param, "name");
            if let Some((_, value)) = values.iter().find(|(n, _)| *n == name)
                && (param["required"] == json!(true) || id == "dre")
            {
                query.push_str(&format!("{name}={value}&"));
            }
        }
        let answer = report(&api, &owner, &format!("{query}format=json")).await;
        assert_eq!(s(&answer, "report"), id);
        let csv = api.get(&format!("{query}format=csv"), Some(&owner)).await;
        assert_eq!(csv.status, 200, "{id}: {}", csv.text);
        has(
            &pdf(&api, &owner, &format!("{query}format=pdf")).await,
            "Loja A",
        );
    }
    // The stock at cost: 8 × 4 + 9 × 4
    let valuation = report(&api, &owner, "/v1/reports/stock-valuation").await;
    assert_eq!(s(&valuation, "totals.total"), "68.00");
    has(
        &pdf(&api, &owner, "/v1/reports/stock-valuation?format=pdf").await,
        "R$ 68,00",
    );
    // A takes 83,33% (A, the first is always A); B closes the 100,00% (C, after 95%)
    let period = format!("dateFrom={today}&dateTo={today}");
    let abc = report(&api, &owner, &format!("/v1/reports/abc-curve?{period}")).await;
    assert_eq!(all(&abc["rows"], "sku"), ["A", "B"]);
    assert_eq!(all(&abc["rows"], "percent"), ["83.33", "16.67"]);
    assert_eq!(all(&abc["rows"], "cumulative"), ["83.33", "100.00"]);
    assert_eq!(all(&abc["rows"], "abcClass"), ["A", "C"]);
    assert_eq!(
        s(&abc, "notes[0]"),
        "Classe A: 1 produto (50,00% dos itens, 83,33% do valor)"
    );
    let path = format!("/v1/reports/abc-curve?format=pdf&{period}");
    let text = pdf(&api, &owner, &path).await;
    has(&text, "83,33%");
    has(&text, "100,00%");
    has(&text, "Critério: faturamento");
    let path = format!("/v1/reports/sales?groupBy=payment_method&{period}");
    let sales = report(&api, &owner, &path).await;
    assert_eq!(s(&sales, "rows[0].label"), "PIX");
    assert_eq!(s(&sales, "rows[0].total"), "120.00");
    let low = report(&api, &owner, "/v1/reports/low-stock").await;
    assert_eq!(all(&low["rows"], "sku"), ["A", "B"]);
    assert_eq!(all(&low["rows"], "suggestion"), ["12.0000", "11.0000"]);
    let path = format!("/v1/reports/cash-session?sessionId={session}");
    let cash = report(&api, &owner, &path).await;
    assert_eq!(s(&cash, "notes[0]"), "Abertura: R$ 50,00");
}

#[tokio::test]
async fn a_company_sees_only_its_data() {
    let api = Api::start().await;
    let first = api.signup("Loja A").await;
    let body = json!({"sku": "SEGREDO", "name": "Produto secreto", "unitId": api.unit_id(&first, "UN").await,
        "salePrice": "10"});
    api.create(&first, "/v1/products", body).await;
    let count = api
        .create(
            &first,
            "/v1/inventory-counts",
            json!({"warehouseId": warehouse(&api, &first).await, "scope": "full"}),
        )
        .await;
    let session = open_cash(&api, &first, "10").await;
    let second = api.signup("Loja B").await;
    let text = pdf(&api, &second, "/v1/reports/price-list?format=pdf").await;
    has(&text, "Loja B");
    assert!(
        !text.contains("Produto secreto") && !text.contains("Loja A"),
        "{text}"
    );
    // The reports of a document of another company do not find it
    for path in [
        format!("/v1/reports/cash-session?sessionId={session}"),
        format!("/v1/reports/inventory-count-sheet?countId={count}"),
    ] {
        api.get(&path, Some(&second)).await.expect(404);
    }
}

#[tokio::test]
async fn the_period_is_limited() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    for path in [
        "/v1/reports/sales?dateFrom=2026-01-01",
        "/v1/reports/sales?dateFrom=2025-01-01&dateTo=2026-01-02",
    ] {
        let wrong = api.get(path, Some(&owner)).await.expect(422);
        assert!(wrong["errors"]["dateTo"].is_array(), "{path}: {wrong}");
    }
    api.get(
        "/v1/reports/sales?dateFrom=2026-02-01&dateTo=2026-01-01",
        Some(&owner),
    )
    .await
    .expect(422);
    let wrong = api.get("/v1/reports/dre", Some(&owner)).await.expect(422);
    assert!(wrong["errors"]["month"].is_array(), "{wrong}");
    let sales = report(
        &api,
        &owner,
        "/v1/reports/sales?dateFrom=2026-01-01&dateTo=2026-01-31",
    )
    .await;
    assert_eq!(s(&sales, "filters[0]"), "Período: 01/01/2026 a 31/01/2026");
}

#[tokio::test]
async fn a_seller_sees_only_their_sales() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let a = stocked(&api, &owner, "A", "50").await;
    let seller = api.member(&owner, "seller").await;
    open_cash(&api, &owner, "50").await;
    open_cash(&api, &seller, "50").await;
    sold(&api, &owner, &a, "1", "50").await;
    sold(&api, &seller, &a, "2", "100").await;
    let period = format!("dateFrom={}&dateTo={}", today(), today());
    let path = format!("/v1/reports/sales-orders?{period}");
    assert_eq!(
        s(&report(&api, &owner, &path).await, "totals.total"),
        "150.00"
    );
    assert_eq!(
        s(&report(&api, &seller, &path).await, "totals.total"),
        "100.00"
    );
    // Without products.view_cost, no cost columns
    let sales = report(&api, &seller, &format!("/v1/reports/sales?{period}")).await;
    assert!(!all(&sales["columns"], "key").contains(&"margin".to_string()));
    api.get("/v1/reports/stock-position", Some(&seller))
        .await
        .expect(403);
}

#[tokio::test]
async fn the_dashboard_sums_the_period() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let a = stocked(&api, &owner, "A", "50").await;
    open_cash(&api, &owner, "50").await;
    sold(&api, &owner, &a, "2", "100").await;
    sold(&api, &owner, &a, "1", "50").await;
    let summary = report(&api, &owner, "/v1/dashboard/summary?period=7d").await;
    assert_eq!(s(&summary, "sales.current.count"), "2");
    assert_eq!(s(&summary, "sales.current.total"), "150.00");
    assert_eq!(s(&summary, "sales.current.averageTicket"), "75.00");
    assert_eq!(s(&summary, "sales.previous.count"), "0");
    assert_eq!(s(&summary, "serviceOrders[0].status"), "open");
    assert_eq!(s(&summary, "receivable.overdue"), "0.00");
    assert!(all(&summary["accounts"], "name").contains(&"Conta bancária".to_string()));
    assert_eq!(s(&summary, "lowStock"), "1");
    assert_eq!(s(&summary, "topProducts[0].sku"), "A");
    assert_eq!(s(&summary, "topProducts[0].quantity"), "3.0000");
    let chart = report(&api, &owner, "/v1/dashboard/sales-chart?period=7d").await;
    assert_eq!(chart.as_array().map(Vec::len), Some(7));
    assert_eq!(s(&chart, "[6].total"), "150.00");
    let months = report(
        &api,
        &owner,
        "/v1/dashboard/sales-chart?period=month&groupBy=month",
    )
    .await;
    assert_eq!(months.as_array().map(Vec::len), Some(1));
    api.get(
        "/v1/dashboard/summary?period=custom&dateFrom=2026-01-01",
        Some(&owner),
    )
    .await
    .expect(422);
    // A technician sees the dashboard, but not the money
    let technician = api.member(&owner, "technician").await;
    let limited = report(&api, &technician, "/v1/dashboard/summary").await;
    assert_eq!(s(&limited, "sales.current.count"), "0");
    assert!(limited["accounts"].is_null());
}
