// Warehouses, balances, movements, adjustments, transfers and inventory counts (04 §6, §11.2)

use serde_json::{Value, json};

use crate::support::*;

async fn product(api: &Api, session: &Session, sku: &str) -> String {
    let body = json!({
        "sku": sku,
        "name": format!("Produto {sku}"),
        "unitId": api.unit_id(session, "UN").await,
        "salePrice": "20",
        "costPrice": "5",
        "minStock": "3",
    });
    api.create(session, "/v1/products", body).await
}

async fn default_warehouse(api: &Api, session: &Session) -> String {
    let warehouses = api
        .get("/v1/warehouses?isDefault=true", Some(session))
        .await
        .expect(200);
    assert_eq!(warehouses.as_array().map(Vec::len), Some(1));
    s(&warehouses, "[0].id")
}

async fn adjust(api: &Api, session: &Session, warehouse: &str, reason: &str, item: Value) -> Value {
    let body = json!({"warehouseId": warehouse, "reason": reason, "items": [item]});
    api.post("/v1/stock/adjustments", body, Some(session))
        .await
        .expect(201)
}

fn balance(api: &Api, session: &Session, query: &str) -> impl Future<Output = Value> {
    let path = format!("/v1/stock/balances?{query}");
    async move { api.get(&path, Some(session)).await.expect(200) }
}

#[tokio::test]
async fn a_new_store_gets_its_default_warehouse() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let store = api
        .create(&owner, "/v1/stores", json!({"name": "Filial"}))
        .await;
    let warehouses = api
        .get(&format!("/v1/warehouses?storeId={store}"), o)
        .await
        .expect(200);
    assert_eq!(all(&warehouses, "code"), ["D02"]);
    assert_eq!(warehouses[0]["isDefault"], json!(true));
    let warehouse = s(&warehouses, "[0].id");
    // The default is changed by setting another one, and is not deleted
    let other = api
        .create(
            &owner,
            "/v1/warehouses",
            json!({"storeId": store, "code": "d03", "name": "Fundos", "isDefault": true}),
        )
        .await;
    assert_eq!(
        api.get(&format!("/v1/warehouses/{warehouse}"), o)
            .await
            .expect(200)["isDefault"],
        json!(false)
    );
    let created = api
        .get(&format!("/v1/warehouses/{other}"), o)
        .await
        .expect(200);
    assert_eq!(s(&created, "code"), "D03");
    assert_eq!(created["isDefault"], json!(true));
    api.delete(&format!("/v1/warehouses/{other}"), o)
        .await
        .problem(409, "default_warehouse");
    // A warehouse with stock is not deleted
    let product = product(&api, &owner, "P1").await;
    adjust(
        &api,
        &owner,
        &warehouse,
        "initial",
        json!({"productId": product, "quantity": "2"}),
    )
    .await;
    api.delete(&format!("/v1/warehouses/{warehouse}"), o)
        .await
        .problem(409, "warehouse_not_empty");
}

#[tokio::test]
async fn entries_keep_the_weighted_average_cost() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let warehouse = default_warehouse(&api, &owner).await;
    let product = product(&api, &owner, "P1").await;
    adjust(
        &api,
        &owner,
        &warehouse,
        "initial",
        json!({"productId": product, "quantity": "10", "unitCost": "4"}),
    )
    .await;
    let item = json!({"productId": product, "direction": "in", "quantity": "30", "unitCost": "8"});
    adjust(&api, &owner, &warehouse, "adjustment", item).await;
    // (10 × 4 + 30 × 8) / 40 = 7
    let balances = balance(&api, &owner, &format!("productId={product}")).await;
    assert_eq!(s(&balances, "[0].quantity"), "40.0000");
    assert_eq!(s(&balances, "[0].averageCost"), "7.0000");
    assert_eq!(
        s(
            &api.get(&format!("/v1/products/{product}"), o)
                .await
                .expect(200),
            "averageCost"
        ),
        "7.0000"
    );
    // Exits take the average cost and keep it
    adjust(
        &api,
        &owner,
        &warehouse,
        "loss",
        json!({"productId": product, "quantity": "5"}),
    )
    .await;
    let reply = api
        .get(&format!("/v1/products/{product}/movements"), o)
        .await;
    assert_eq!(reply.header("x-total-count").as_deref(), Some("3"));
    let movements = reply.expect(200);
    assert_eq!(s(&movements, "[0].reason"), "loss");
    assert_eq!(s(&movements, "[0].direction"), "out");
    assert_eq!(s(&movements, "[0].unitCost"), "7.0000");
    assert_eq!(s(&movements, "[0].totalCost"), "35.00");
    assert_eq!(s(&movements, "[0].balanceAfter"), "35.0000");
    assert_eq!(s(&movements, "[0].averageCostAfter"), "7.0000");
    assert_eq!(s(&movements, "[0].sku"), "P1");
    // newQuantity moves the difference
    adjust(
        &api,
        &owner,
        &warehouse,
        "adjustment",
        json!({"productId": product, "newQuantity": "32"}),
    )
    .await;
    let stock = api
        .get(&format!("/v1/products/{product}/stock"), o)
        .await
        .expect(200);
    assert_eq!(s(&stock, "[0].quantity"), "32.0000");
    assert_eq!(s(&stock, "[0].available"), "32.0000");
    assert_eq!(s(&stock, "[0].warehouseCode"), "D01");
    // The averageCost of the product is in its history
    let revisions = api
        .get(&format!("/v1/products/{product}/revisions"), o)
        .await
        .expect(200);
    assert_eq!(all(&revisions, "type")[..2], ["create", "update"]);
    api.get(&format!("/v1/products/{}/stock", uuid_v7()), o)
        .await
        .problem(404, "not_found");
    api.get("/v1/stock/movements?dateFrom=ontem", o)
        .await
        .problem(400, "bad_request");
    let today = chrono::Utc::now().format("%Y-%m-%d").to_string();
    let reply = api
        .get(
            &format!("/v1/stock/movements?productId={product}&dateFrom=2020-01-01&dateTo={today}"),
            o,
        )
        .await;
    assert_eq!(reply.expect(200).as_array().map(Vec::len), Some(4));
}

#[tokio::test]
async fn an_exit_needs_stock() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let warehouse = default_warehouse(&api, &owner).await;
    let product = product(&api, &owner, "P1").await;
    adjust(
        &api,
        &owner,
        &warehouse,
        "initial",
        json!({"productId": product, "quantity": "2"}),
    )
    .await;
    let body = json!({"warehouseId": warehouse, "reason": "loss", "items": [{"productId": product, "quantity": "3"}]});
    let error = api
        .post("/v1/stock/adjustments", body, o)
        .await
        .problem(409, "insufficient_stock");
    assert_eq!(
        error["errors"]["items[0]"],
        json!(["P1: disponível 2, necessário 3."])
    );
    // loss only goes out
    let body = json!({"warehouseId": warehouse, "reason": "loss", "items": [{"productId": product, "direction": "in", "quantity": "1"}]});
    api.post("/v1/stock/adjustments", body, o)
        .await
        .invalid("items[0].direction");
    let body = json!({"warehouseId": warehouse, "reason": "adjustment", "items": [{"productId": product}]});
    api.post("/v1/stock/adjustments", body, o)
        .await
        .invalid("items[0]");
    api.post(
        "/v1/stock/adjustments",
        json!({"warehouseId": warehouse, "reason": "sale", "items": []}),
        o,
    )
    .await
    .expect(422);
    let body = json!({"warehouseId": uuid_v7(), "reason": "initial", "items": [{"productId": product, "quantity": "1"}]});
    api.post("/v1/stock/adjustments", body, o)
        .await
        .invalid("warehouseId");
    assert_eq!(
        s(
            &balance(&api, &owner, &format!("productId={product}")).await,
            "[0].quantity"
        ),
        "2.0000"
    );
}

#[tokio::test(flavor = "multi_thread", worker_threads = 4)]
async fn concurrent_exits_never_take_the_balance_below_zero() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let warehouse = default_warehouse(&api, &owner).await;
    let product = product(&api, &owner, "P1").await;
    adjust(
        &api,
        &owner,
        &warehouse,
        "initial",
        json!({"productId": product, "quantity": "10"}),
    )
    .await;
    let body = json!({"warehouseId": warehouse, "reason": "internal_use", "items": [{"productId": product, "quantity": "1"}]});
    let mut tasks = tokio::task::JoinSet::new();
    for _ in 0..20 {
        let (http, url, token, body) = (
            api.http.clone(),
            format!("{}/v1/stock/adjustments", api.base),
            owner.access.clone(),
            body.to_string(),
        );
        tasks.spawn(async move {
            let request = http
                .post(url)
                .bearer_auth(token)
                .header("content-type", "application/json")
                .body(body);
            request.send().await.expect("an answer").status().as_u16()
        });
    }
    let statuses = tasks.join_all().await;
    assert_eq!(
        statuses.iter().filter(|s| **s == 201).count(),
        10,
        "{statuses:?}"
    );
    assert_eq!(
        statuses.iter().filter(|s| **s == 409).count(),
        10,
        "{statuses:?}"
    );
    assert_eq!(
        s(
            &balance(&api, &owner, &format!("productId={product}")).await,
            "[0].quantity"
        ),
        "0.0000"
    );
}

#[tokio::test]
async fn a_manual_movement_is_reversed_once() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let warehouse = default_warehouse(&api, &owner).await;
    let product = product(&api, &owner, "P1").await;
    let adjustment = adjust(
        &api,
        &owner,
        &warehouse,
        "initial",
        json!({"productId": product, "quantity": "4", "unitCost": "2"}),
    )
    .await;
    assert_eq!(adjustment["movements"].as_array().map(Vec::len), Some(1));
    assert_eq!(adjustment["movements"][0]["sourceId"], adjustment["id"]);
    let movement = s(&adjustment, "movements[0].id");
    let reversal = api
        .post(
            &format!("/v1/stock/movements/{movement}/reverse"),
            json!(null),
            o,
        )
        .await
        .expect(200);
    assert_eq!(s(&reversal, "reason"), "reversal");
    assert_eq!(s(&reversal, "direction"), "out");
    assert_eq!(s(&reversal, "reversalOf"), movement);
    api.post(
        &format!("/v1/stock/movements/{movement}/reverse"),
        json!(null),
        o,
    )
    .await
    .problem(409, "already_reversed");
    let again = s(&reversal, "id");
    api.post(
        &format!("/v1/stock/movements/{again}/reverse"),
        json!(null),
        o,
    )
    .await
    .problem(409, "not_reversible");
    api.post(
        &format!("/v1/stock/movements/{}/reverse", uuid_v7()),
        json!(null),
        o,
    )
    .await
    .problem(404, "not_found");
    assert_eq!(
        s(
            &balance(&api, &owner, &format!("productId={product}")).await,
            "[0].quantity"
        ),
        "0.0000"
    );
}

#[tokio::test]
async fn low_stock_compares_to_the_minimum() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let warehouse = default_warehouse(&api, &owner).await;
    let low = product(&api, &owner, "P1").await;
    let ok = product(&api, &owner, "P2").await;
    let none = product(&api, &owner, "P3").await;
    adjust(
        &api,
        &owner,
        &warehouse,
        "initial",
        json!({"productId": low, "quantity": "2"}),
    )
    .await;
    adjust(
        &api,
        &owner,
        &warehouse,
        "initial",
        json!({"productId": ok, "quantity": "5"}),
    )
    .await;
    let mut lows = all(
        &api.get("/v1/products?lowStock=true", o).await.expect(200),
        "id",
    );
    lows.sort();
    let mut expected = vec![low.clone(), none];
    expected.sort();
    assert_eq!(lows, expected);
    let store = s(&api.get("/v1/stores", o).await.expect(200), "[0].id");
    let other = api
        .create(&owner, "/v1/stores", json!({"name": "Filial"}))
        .await;
    assert_eq!(
        api.get(&format!("/v1/products?lowStock=true&storeId={store}"), o)
            .await
            .expect(200)
            .as_array()
            .map(Vec::len),
        Some(2)
    );
    assert_eq!(
        api.get(&format!("/v1/products?lowStock=true&storeId={other}"), o)
            .await
            .expect(200)
            .as_array()
            .map(Vec::len),
        Some(3)
    );
    assert_eq!(
        all(&balance(&api, &owner, "belowMin=true").await, "productId"),
        [low.as_str()]
    );
    assert_eq!(
        all(&balance(&api, &owner, "q=p2").await, "productId"),
        [ok.as_str()]
    );
    assert_eq!(
        all(
            &balance(&api, &owner, &format!("storeId={other}")).await,
            "productId"
        ),
        Vec::<String>::new()
    );
}

#[tokio::test]
async fn the_cost_of_the_stock_is_only_for_who_may_see_it() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let seller = api.member(&owner, "seller").await;
    let sl = Some(&seller);
    let warehouse = default_warehouse(&api, &owner).await;
    let product = product(&api, &owner, "P1").await;
    adjust(
        &api,
        &owner,
        &warehouse,
        "initial",
        json!({"productId": product, "quantity": "2", "unitCost": "3"}),
    )
    .await;
    let balances = api.get("/v1/stock/balances", sl).await.expect(200);
    assert_eq!(s(&balances, "[0].quantity"), "2.0000");
    assert!(balances[0]["averageCost"].is_null());
    let movements = api.get("/v1/stock/movements", sl).await.expect(200);
    assert!(movements[0]["unitCost"].is_null());
    assert!(movements[0]["totalCost"].is_null());
    let body = json!({"warehouseId": warehouse, "reason": "initial", "items": [{"productId": product, "quantity": "1"}]});
    api.post("/v1/stock/adjustments", body, sl)
        .await
        .expect(403);
    api.get("/v1/stock/transfers", sl).await.expect(403);
    api.get("/v1/inventory-counts", sl).await.expect(403);
}

#[tokio::test]
async fn a_transfer_moves_the_stock_at_the_origin_cost() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let from = default_warehouse(&api, &owner).await;
    let store = s(&api.get("/v1/stores", o).await.expect(200), "[0].id");
    let to = api
        .create(
            &owner,
            "/v1/warehouses",
            json!({"storeId": store, "code": "D02", "name": "Vitrine"}),
        )
        .await;
    let product = product(&api, &owner, "P1").await;
    adjust(
        &api,
        &owner,
        &from,
        "initial",
        json!({"productId": product, "quantity": "10", "unitCost": "6"}),
    )
    .await;
    let body = json!({"fromWarehouseId": from, "toWarehouseId": to, "items": [{"productId": product, "quantity": "4"}]});
    let transfer = api
        .create(&owner, "/v1/stock/transfers", body.clone())
        .await;
    let draft = api
        .get(&format!("/v1/stock/transfers/{transfer}"), o)
        .await
        .expect(200);
    assert_eq!(s(&draft, "code"), "TRF-000001");
    assert_eq!(s(&draft, "status"), "draft");
    assert_eq!(s(&draft, "items[0].quantity"), "4.0000");
    // The API keeps the number and the status
    let mut changed = draft.clone();
    changed["status"] = json!("completed");
    changed["code"] = json!("X");
    changed["notes"] = json!("Vitrine nova");
    api.put(&format!("/v1/stock/transfers/{transfer}"), changed, o)
        .await
        .expect(204);
    let draft = api
        .get(&format!("/v1/stock/transfers/{transfer}"), o)
        .await
        .expect(200);
    assert_eq!(
        (s(&draft, "code"), s(&draft, "status")),
        ("TRF-000001".into(), "draft".into())
    );
    let done = api
        .post(
            &format!("/v1/stock/transfers/{transfer}/complete"),
            json!(null),
            o,
        )
        .await
        .expect(200);
    assert_eq!(s(&done, "status"), "completed");
    assert!(done["completedAt"].is_string());
    let target = balance(
        &api,
        &owner,
        &format!("productId={product}&warehouseId={to}"),
    )
    .await;
    assert_eq!(s(&target, "[0].quantity"), "4.0000");
    assert_eq!(s(&target, "[0].averageCost"), "6.0000");
    assert_eq!(
        s(
            &balance(
                &api,
                &owner,
                &format!("productId={product}&warehouseId={from}")
            )
            .await,
            "[0].quantity"
        ),
        "6.0000"
    );
    let mut reasons = all(
        &api.get(&format!("/v1/stock/movements?sourceId={transfer}"), o)
            .await
            .expect(200),
        "reason",
    );
    reasons.sort();
    assert_eq!(reasons, ["transfer_in", "transfer_out"]);
    // Done is done
    api.post(
        &format!("/v1/stock/transfers/{transfer}/cancel"),
        json!(null),
        o,
    )
    .await
    .problem(409, "invalid_status");
    api.post(
        &format!("/v1/stock/transfers/{transfer}/complete"),
        json!(null),
        o,
    )
    .await
    .problem(409, "invalid_status");
    api.delete(&format!("/v1/stock/transfers/{transfer}"), o)
        .await
        .problem(409, "invalid_status");
    let same = json!({"fromWarehouseId": from, "toWarehouseId": from, "items": [{"productId": product, "quantity": "1"}]});
    api.post("/v1/stock/transfers", same, o)
        .await
        .invalid("toWarehouseId");
    api.post(
        "/v1/stock/transfers",
        json!({"fromWarehouseId": from, "toWarehouseId": to, "items": []}),
        o,
    )
    .await
    .invalid("items");
    let twice = json!({"fromWarehouseId": from, "toWarehouseId": to, "items": [
        {"productId": product, "quantity": "1"}, {"productId": product, "quantity": "2"},
    ]});
    api.post("/v1/stock/transfers", twice, o)
        .await
        .invalid("items[1].productId");
    // More than the origin has
    let much = json!({"fromWarehouseId": from, "toWarehouseId": to, "items": [{"productId": product, "quantity": "7"}]});
    let second = api.create(&owner, "/v1/stock/transfers", much).await;
    assert_eq!(
        s(
            &api.get(&format!("/v1/stock/transfers/{second}"), o)
                .await
                .expect(200),
            "code"
        ),
        "TRF-000002"
    );
    api.post(
        &format!("/v1/stock/transfers/{second}/complete"),
        json!(null),
        o,
    )
    .await
    .problem(409, "insufficient_stock");
    let cancelled = api
        .post(
            &format!("/v1/stock/transfers/{second}/cancel"),
            json!(null),
            o,
        )
        .await
        .expect(200);
    assert_eq!(s(&cancelled, "status"), "cancelled");
}

#[tokio::test]
async fn an_inventory_count_adjusts_the_differences() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let warehouse = default_warehouse(&api, &owner).await;
    let more = product(&api, &owner, "P1").await;
    let less = product(&api, &owner, "P2").await;
    let same = product(&api, &owner, "P3").await;
    for product in [&more, &less, &same] {
        adjust(
            &api,
            &owner,
            &warehouse,
            "initial",
            json!({"productId": product, "quantity": "5"}),
        )
        .await;
    }
    let count = api
        .create(
            &owner,
            "/v1/inventory-counts",
            json!({"warehouseId": warehouse, "scope": "full"}),
        )
        .await;
    let open = api
        .get(&format!("/v1/inventory-counts/{count}"), o)
        .await
        .expect(200);
    assert_eq!(
        (s(&open, "code"), s(&open, "status")),
        ("INV-000001".into(), "open".into())
    );
    let started = api
        .post(
            &format!("/v1/inventory-counts/{count}/start"),
            json!(null),
            o,
        )
        .await
        .expect(200);
    assert_eq!(s(&started, "status"), "counting");
    assert_eq!(started["items"].as_array().map(Vec::len), Some(3));
    assert_eq!(
        s(
            find(&started["items"], "productId", &more),
            "expectedQuantity"
        ),
        "5.0000"
    );
    assert!(find(&started["items"], "productId", &more)["difference"].is_null());
    let counts = json!({"items": [
        {"productId": more, "countedQuantity": "7"},
        {"productId": less, "countedQuantity": "1"},
        {"productId": same, "countedQuantity": "5"},
    ]});
    let counted = api
        .put(&format!("/v1/inventory-counts/{count}/items"), counts, o)
        .await
        .expect(200);
    assert_eq!(
        s(find(&counted["items"], "productId", &less), "difference"),
        "-4.0000"
    );
    assert_eq!(
        s(find(&counted["items"], "productId", &less), "countedBy"),
        owner.user_id
    );
    // Counted is not changed by a PUT of the count
    api.put(
        &format!("/v1/inventory-counts/{count}"),
        json!({"warehouseId": warehouse}),
        o,
    )
    .await
    .problem(409, "invalid_status");
    let closed = api
        .post(
            &format!("/v1/inventory-counts/{count}/close"),
            json!(null),
            o,
        )
        .await
        .expect(200);
    assert_eq!(s(&closed, "status"), "closed");
    assert_eq!(
        s(
            &balance(&api, &owner, &format!("productId={more}")).await,
            "[0].quantity"
        ),
        "7.0000"
    );
    assert_eq!(
        s(
            &balance(&api, &owner, &format!("productId={less}")).await,
            "[0].quantity"
        ),
        "1.0000"
    );
    assert_eq!(
        all(
            &api.get(&format!("/v1/stock/movements?sourceId={count}"), o)
                .await
                .expect(200),
            "reason"
        ),
        ["inventory", "inventory"]
    );
    api.post(
        &format!("/v1/inventory-counts/{count}/cancel"),
        json!(null),
        o,
    )
    .await
    .problem(409, "invalid_status");
}

#[tokio::test]
async fn an_inventory_count_takes_its_products() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let warehouse = default_warehouse(&api, &owner).await;
    let parts = api
        .create(&owner, "/v1/product-categories", json!({"name": "Peças"}))
        .await;
    let filters = api
        .create(
            &owner,
            "/v1/product-categories",
            json!({"name": "Filtros", "parentId": parts}),
        )
        .await;
    let inside = product(&api, &owner, "P1").await;
    let mut body = api
        .get(&format!("/v1/products/{inside}"), o)
        .await
        .expect(200);
    body["categoryId"] = json!(filters);
    api.put(&format!("/v1/products/{inside}"), body, o)
        .await
        .expect(204);
    let outside = product(&api, &owner, "P2").await;
    api.post(
        "/v1/inventory-counts",
        json!({"warehouseId": warehouse, "scope": "category"}),
        o,
    )
    .await
    .invalid("categoryId");
    api.post(
        "/v1/inventory-counts",
        json!({"warehouseId": warehouse, "scope": "selected"}),
        o,
    )
    .await
    .invalid("items");
    api.post(
        "/v1/inventory-counts",
        json!({"warehouseId": warehouse, "items": [{"productId": inside}]}),
        o,
    )
    .await
    .invalid("items");
    let by_category = api
        .create(
            &owner,
            "/v1/inventory-counts",
            json!({"warehouseId": warehouse, "scope": "category", "categoryId": parts}),
        )
        .await;
    let started = api
        .post(
            &format!("/v1/inventory-counts/{by_category}/start"),
            json!(null),
            o,
        )
        .await
        .expect(200);
    assert_eq!(all(&started["items"], "productId"), [inside.as_str()]);
    assert_eq!(s(&started, "items[0].expectedQuantity"), "0.0000");
    // A product found on the shelf joins the count
    let found = json!({"items": [{"productId": outside, "countedQuantity": "2"}]});
    let counted = api
        .put(
            &format!("/v1/inventory-counts/{by_category}/items"),
            found,
            o,
        )
        .await
        .expect(200);
    assert_eq!(counted["items"].as_array().map(Vec::len), Some(2));
    api.post(
        &format!("/v1/inventory-counts/{by_category}/close"),
        json!(null),
        o,
    )
    .await
    .expect(200);
    assert_eq!(
        s(
            &balance(&api, &owner, &format!("productId={outside}")).await,
            "[0].quantity"
        ),
        "2.0000"
    );
    let selected = api.create(&owner, "/v1/inventory-counts", json!({"warehouseId": warehouse, "scope": "selected", "items": [{"productId": outside}]})).await;
    let started = api
        .post(
            &format!("/v1/inventory-counts/{selected}/start"),
            json!(null),
            o,
        )
        .await
        .expect(200);
    assert_eq!(s(&started, "items[0].expectedQuantity"), "2.0000");
    api.put(
        &format!("/v1/inventory-counts/{selected}/items"),
        json!({"items": []}),
        o,
    )
    .await
    .invalid("items");
    assert_eq!(
        s(
            &api.post(
                &format!("/v1/inventory-counts/{selected}/cancel"),
                json!(null),
                o
            )
            .await
            .expect(200),
            "status"
        ),
        "cancelled"
    );
    api.delete(&format!("/v1/inventory-counts/{selected}"), o)
        .await
        .problem(409, "invalid_status");
}
