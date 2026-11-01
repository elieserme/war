// One database for every company: each company table has tenant_id, and the keys between
// company tables include it, so a company never reads or writes the rows of another one

use serde_json::json;

use crate::support::*;

// Ids are global, so a key on id alone would take the row of another company
#[tokio::test]
async fn every_foreign_key_between_company_tables_has_the_tenant() {
    // Reaches into the Rust API
    if external() {
        return;
    }
    let api = Api::start().await;
    let keys: Vec<(String, i32, String)> = sqlx::query_as(
        "select c.conname::text, cardinality(c.conkey),
             (select attname::text from pg_attribute where attrelid = c.conrelid and attnum = c.conkey[1])
         from pg_constraint c
         where c.contype = 'f' and c.connamespace = 'public'::regnamespace and c.confrelid <> 'company'::regclass
           and exists (select 1 from pg_attribute t where t.attrelid = c.conrelid and t.attname = 'tenant_id' and t.attnotnull)
           and exists (select 1 from pg_attribute t where t.attrelid = c.confrelid and t.attname = 'tenant_id' and t.attnotnull)",
    )
    .fetch_all(&api.admin)
    .await
    .unwrap();
    assert!(
        keys.len() >= 10,
        "Only {} keys between company tables",
        keys.len()
    );
    let wrong: Vec<&String> = keys
        .iter()
        .filter(|(_, n, first)| *n != 2 || first != "tenant_id")
        .map(|k| &k.0)
        .collect();
    assert!(wrong.is_empty(), "{wrong:?}");
}

#[tokio::test]
async fn the_database_refuses_a_reference_to_another_company() {
    let api = Api::start().await;
    let a = api.signup("Loja A").await;
    let b = api.signup("Loja B").await;
    let store_a = api.store(&a).await;
    let warehouse_b = s(
        &api.get("/v1/warehouses", Some(&b)).await.expect(200),
        "[0].id",
    );
    // Through the API: the store is not found in B
    let body = json!({"storeId": store_a, "code": "X1", "name": "X"});
    api.post("/v1/warehouses", body, Some(&b))
        .await
        .invalid("storeId");
    // Past the API too (one table for every company, in the Rust API)
    if external() {
        return;
    }
    // The key (tenant_id, store_id) has no store of A in company B
    let error = sqlx::query(
        "update warehouse set store_id = $1::uuid, is_default = false where id = $2::uuid",
    )
    .bind(&store_a)
    .bind(&warehouse_b)
    .execute(&api.admin)
    .await
    .unwrap_err();
    assert_eq!(
        error.as_database_error().and_then(|e| e.code()).as_deref(),
        Some("23503")
    );
}

#[tokio::test]
async fn a_company_never_sees_the_rows_of_another() {
    let api = Api::start().await;
    let a = api.signup("Loja A").await;
    let b = api.signup("Loja B").await;
    let id = api
        .create(
            &a,
            "/v1/colors",
            json!({"name": "Azul exclusivo", "rgb": "#0000ff"}),
        )
        .await;
    assert_eq!(api.get("/v1/colors", Some(&b)).await.expect(200), json!([]));
    assert_eq!(api.get("/v1/colors/count", Some(&b)).await.text, "0");
    api.get(&format!("/v1/colors/{id}"), Some(&b))
        .await
        .problem(404, "not_found");
    api.delete(&format!("/v1/colors/{id}"), Some(&b))
        .await
        .problem(404, "not_found");
    api.get(&format!("/v1/colors/{id}/revisions"), Some(&b))
        .await
        .problem(404, "not_found");
    api.post(&format!("/v1/colors/{id}/restore"), json!(null), Some(&b))
        .await
        .problem(404, "not_found");
    // The uniques are per company, so the same name is no conflict
    api.post("/v1/colors", json!({"name": "Azul exclusivo"}), Some(&b))
        .await
        .expect(201);
    // A PUT is an upsert: for B the id is free, but the row of A keeps the key. With a schema
    // per company (an external API) the key is per company too: B gets its own row
    api.put(
        &format!("/v1/colors/{id}"),
        json!({"name": "Roubado", "rgb": "#000000"}),
        Some(&b),
    )
    .await
    .expect(if external() { 201 } else { 409 });
    assert_eq!(
        s(
            &api.get(&format!("/v1/colors/{id}"), Some(&a))
                .await
                .expect(200),
            "name"
        ),
        "AZUL EXCLUSIVO"
    );
    // The seed of each company is its own: the same codes, other ids
    let roles_a = all(&api.get("/v1/roles", Some(&a)).await.expect(200), "id");
    let roles_b = all(&api.get("/v1/roles", Some(&b)).await.expect(200), "id");
    assert_eq!(roles_a.len(), 7);
    assert!(roles_a.iter().all(|r| !roles_b.contains(r)));
    // The members and invitations too
    api.invite(&a, &email("x"), "seller").await;
    assert_eq!(
        api.get("/v1/users/invitations", Some(&b)).await.expect(200),
        json!([])
    );
    assert_eq!(
        api.get("/v1/users", Some(&b))
            .await
            .expect(200)
            .as_array()
            .unwrap()
            .len(),
        1
    );
    let member_a = api.member_id(&a, &a.email).await;
    api.get(&format!("/v1/users/{member_a}"), Some(&b))
        .await
        .problem(404, "not_found");
}
