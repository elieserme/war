// Each company in its own schema (t_<cnpj>): the company tables have no tenant_id, and a
// company never reads or writes the rows of another one

use decisao::entities::company::warehouse;
use decisao::entities::global::company;
use sea_orm::sea_query::{Expr, ExprTrait, Query};
use sea_orm::{ColumnTrait, ConnectionTrait, EntityTrait, QueryFilter};
use serde_json::json;

use crate::support::*;

// The signup makes the schema of the company at the last migration; public keeps only the
// global tables
#[tokio::test]
async fn each_company_has_its_own_schema() {
    let api = Api::start().await;
    let a = api.signup("Loja A").await;
    let version = company::Entity::find_by_id(a.company_id.clone())
        .one(&api.admin)
        .await
        .unwrap()
        .unwrap()
        .schema_version;
    assert_eq!(version, decisao::core::migrate::version());
    let schema = format!("t_{}", a.company_id.to_lowercase());
    // The names of the tables of a schema, from information_schema
    let tables_of = |schema: String| {
        let api = &api;
        async move {
            let rows = api
                .admin
                .query_all(
                    &Query::select()
                        .column("table_name")
                        .from(("information_schema", "tables"))
                        .and_where(Expr::col("table_schema").eq(schema))
                        .to_owned(),
                )
                .await
                .unwrap();
            rows.iter()
                .map(|r| r.try_get_by_index::<String>(0).unwrap())
                .collect::<Vec<_>>()
        }
    };
    let tables = tables_of(schema.clone()).await;
    assert!(
        tables.len() >= 30,
        "Only {} tables in {schema}",
        tables.len()
    );
    let shared = api
        .admin
        .query_all(
            &Query::select()
                .column("table_name")
                .from(("information_schema", "columns"))
                .and_where(Expr::col("table_schema").eq("public"))
                .and_where(Expr::col("column_name").eq("tenant_id"))
                .to_owned(),
        )
        .await
        .unwrap();
    assert!(shared.is_empty(), "{} tables with tenant_id", shared.len());
    let public = tables_of("public".into()).await;
    for table in ["product", "sales_order", "stock_balance", "role"] {
        assert!(!public.iter().any(|t| t == table), "{table} in public");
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
    let tx = api.in_company(&b.company_id).await;
    let error = warehouse::Entity::update_many()
        .col_expr(
            warehouse::Column::StoreId,
            Expr::val(uuid::Uuid::parse_str(&store_a).unwrap()),
        )
        .filter(warehouse::Column::Id.eq(uuid::Uuid::parse_str(&warehouse_b).unwrap()))
        .exec(&tx)
        .await
        .unwrap_err();
    assert!(
        matches!(
            error.sql_err(),
            Some(sea_orm::SqlErr::ForeignKeyConstraintViolation(_))
        ),
        "{error}"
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
