// The API behind PgBouncer in transaction mode, with the configuration of production
// (docker/pgbouncer.ini): the pools of the companies set their schema with a SET search_path,
// and PgBouncer hands its server connections from one company to another. Without
// track_extra_parameters = search_path, or with PostgreSQL 17 or older, a company reads the
// products of another one here.

use serde_json::json;

use crate::support::*;

#[tokio::test]
async fn behind_pgbouncer_each_company_reads_only_its_own_rows() {
    if external() {
        return;
    }
    let Some(bouncer) = pgbouncer() else {
        eprintln!("skipped: no pgbouncer (PGBOUNCER_BIN or pgbouncer on the PATH)");
        return;
    };
    let api = Api::with(&[("DATABASE_URL", bouncer.url.as_str())]).await;
    // The signup makes the schemas through PgBouncer too
    let mut companies = Vec::new();
    for name in ["Loja A", "Loja B", "Loja C"] {
        let session = api.signup(name).await;
        let sku = format!("SKU-{}", session.company_id);
        let body = json!({"sku": sku, "name": format!("Produto {name}"),
            "unitId": api.unit_id(&session, "UN").await, "salePrice": "20"});
        api.create(&session, "/v1/products", body).await;
        companies.push((session.access, sku));
    }
    // The companies read at once, taking turns on the one server connection
    let mut tasks = tokio::task::JoinSet::new();
    for i in 0..60 {
        let (token, sku) = companies[i % companies.len()].clone();
        let (http, url) = (api.http.clone(), format!("{}/v1/products", api.base));
        tasks.spawn(async move {
            let reply = http
                .get(url)
                .bearer_auth(token)
                .send()
                .await
                .expect("an answer");
            let status = reply.status().as_u16();
            let skus: Vec<String> = reply
                .json::<serde_json::Value>()
                .await
                .ok()
                .and_then(|body| body.as_array().cloned())
                .unwrap_or_default()
                .iter()
                .filter_map(|product| product["sku"].as_str().map(str::to_string))
                .collect();
            (status, sku, skus)
        });
    }
    for (status, sku, skus) in tasks.join_all().await {
        assert_eq!(status, 200, "the products of {sku}");
        assert_eq!(skus, vec![sku.clone()], "the products a company read");
    }
}
