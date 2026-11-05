// Each company in its own schema (t_<cnpj>): the company tables have no tenant_id, and a
// company never reads or writes the rows of another one

use serde_json::json;

use crate::support::*;

// The signup makes the schema of the company at the last migration; public keeps only the
// global tables
#[tokio::test]
async fn each_company_has_its_own_schema() {
    let api = Api::start().await;
    let a = api.signup("Loja A").await;
    let (name, version): (Option<String>, i32) =
        sqlx::query_as("select schema_name, schema_version from company where id = $1")
            .bind(&a.company_id)
            .fetch_one(&api.admin)
            .await
            .unwrap();
    let schema = format!("t_{}", a.company_id.to_lowercase());
    assert_eq!(name.as_deref(), Some(schema.as_str()));
    assert_eq!(version, decisao::core::migrate::version());
    let tables = api
        .count_in(
            &a.company_id,
            "select count(*) from information_schema.tables where table_schema = current_schema()",
        )
        .await;
    assert!(tables >= 30, "Only {tables} tables in {schema}");
    let shared: Vec<String> = sqlx::query_scalar(
        "select table_name::text from information_schema.columns
         where table_schema = 'public' and column_name = 'tenant_id'",
    )
    .fetch_all(&api.admin)
    .await
    .unwrap();
    assert!(shared.is_empty(), "{shared:?}");
    for table in ["product", "sales_order", "stock_balance", "role"] {
        let public: bool = sqlx::query_scalar(
            "select exists (select 1 from information_schema.tables where table_schema = 'public' and table_name = $1)",
        )
        .bind(table)
        .fetch_one(&api.admin)
        .await
        .unwrap();
        assert!(!public, "{table} in public");
    }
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
    // Past the API too: the schema of B has no store of A
    let error = sqlx::query(
        "update warehouse set store_id = $1::uuid, is_default = false where id = $2::uuid",
    )
    .bind(&store_a)
    .bind(&warehouse_b)
    .execute(&mut *api.in_company(&b.company_id).await)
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
    // A PUT is an upsert: the key is per company too, so B gets its own row and the one of A
    // stays
    api.put(
        &format!("/v1/colors/{id}"),
        json!({"name": "Roubado", "rgb": "#000000"}),
        Some(&b),
    )
    .await
    .expect(201);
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
