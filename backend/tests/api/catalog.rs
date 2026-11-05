// The CRUD of the resources on colors, brands and stores (02 §8.1)

use reqwest::Method;
use serde_json::json;

use crate::support::*;

#[tokio::test]
async fn crud_of_a_color() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let reply = api
        .post("/v1/colors", json!({"name": "red", "rgb": "#f00"}), o)
        .await;
    let created = reply.expect(201);
    assert!(reply.header("location").unwrap().contains("/v1/colors/"));
    let id = reply.location_id();
    assert_eq!(s(&created, "id"), id);
    // The audit columns are filters and sorts, not part of the answer
    assert!(created.get("createdAt").is_none());
    assert_eq!(
        s(
            &api.get(&format!("/v1/colors/{id}"), o).await.expect(200),
            "name"
        ),
        "RED"
    );
    api.put(
        &format!("/v1/colors/{id}"),
        json!({"name": "dark red", "rgb": "#800"}),
        o,
    )
    .await
    .expect(204);
    assert_eq!(
        s(
            &api.get(&format!("/v1/colors/{id}"), o).await.expect(200),
            "name"
        ),
        "DARK RED"
    );
    api.delete(&format!("/v1/colors/{id}"), o).await.expect(204);
    api.get(&format!("/v1/colors/{id}"), o).await.expect(404);
}

#[tokio::test]
async fn put_creates_when_the_id_is_new() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let id = uuid_v7();
    let reply = api
        .put(
            &format!("/v1/colors/{id}"),
            json!({"name": "green", "rgb": "#0f0"}),
            Some(&owner),
        )
        .await;
    reply.expect(201);
    assert!(
        reply
            .header("location")
            .unwrap()
            .ends_with(&format!("/v1/colors/{id}"))
    );
    assert_eq!(
        s(
            &api.get(&format!("/v1/colors/{id}"), Some(&owner))
                .await
                .expect(200),
            "name"
        ),
        "GREEN"
    );
}

#[tokio::test]
async fn a_duplicate_name_is_a_conflict_without_body() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    api.post(
        "/v1/colors",
        json!({"name": "red", "rgb": "#f00"}),
        Some(&owner),
    )
    .await
    .expect(201);
    let reply = api
        .post(
            "/v1/colors",
            json!({"name": "red", "rgb": "#e00"}),
            Some(&owner),
        )
        .await;
    reply.expect(409);
    assert!(reply.text.is_empty());
}

#[tokio::test]
async fn list_filters_sorts_pages_and_counts() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    for name in ["Ford", "Fiat", "Volkswagen", "Chevrolet"] {
        api.post("/v1/brands", json!({"name": name}), o)
            .await
            .expect(201);
    }
    assert_eq!(
        all(
            &api.get("/v1/brands?sort=name", o).await.expect(200),
            "name"
        ),
        ["CHEVROLET", "FIAT", "FORD", "VOLKSWAGEN"]
    );
    let page = api.get("/v1/brands?sort=-name&page=0&size=2", o).await;
    assert_eq!(all(&page.expect(200), "name"), ["VOLKSWAGEN", "FORD"]);
    assert_eq!(page.header("x-total-count").as_deref(), Some("4"));
    let link = page.header("link").unwrap();
    assert!(
        link.contains("rel=\"next\"")
            && link.contains("rel=\"last\"")
            && !link.contains("rel=\"prev"),
        "{link}"
    );
    let mut names = all(
        &api.get("/v1/brands?name:startswith=f", o).await.expect(200),
        "name",
    );
    names.sort();
    assert_eq!(names, ["FIAT", "FORD"]);
    assert_eq!(
        all(
            &api.get("/v1/brands?name:contains=WAG", o).await.expect(200),
            "name"
        ),
        ["VOLKSWAGEN"]
    );
    assert_eq!(
        all(
            &api.get("/v1/brands?name=fiat", o).await.expect(200),
            "name"
        ),
        ["FIAT"]
    );
    assert!(
        !all(
            &api.get("/v1/brands?name:ne=Fiat", o).await.expect(200),
            "name"
        )
        .contains(&"FIAT".to_string())
    );
    assert_eq!(
        all(
            &api.get("/v1/brands?name:in=FIAT&name:in=ford&sort=name", o)
                .await
                .expect(200),
            "name"
        ),
        ["FIAT", "FORD"]
    );
    assert_eq!(api.get("/v1/brands/count", o).await.text, "4");
    // Brands search no field: q is ignored
    assert_eq!(
        api.get("/v1/brands?q=olks", o)
            .await
            .expect(200)
            .as_array()
            .unwrap()
            .len(),
        4
    );
    assert_eq!(
        all(
            &api.get("/v1/brands?sort=-createdAt&size=1", o)
                .await
                .expect(200),
            "name"
        ),
        ["CHEVROLET"]
    );
}

#[tokio::test]
async fn a_brand_keeps_its_models() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let id = api
        .create(
            &owner,
            "/v1/brands",
            json!({"name": "Fiat", "models": [{"name": "Uno"}, {"name": "Palio"}]}),
        )
        .await;
    let brand = api.get(&format!("/v1/brands/{id}"), o).await.expect(200);
    assert_eq!(all(&brand["models"], "name"), ["UNO", "PALIO"]);
    // Models with an id are kept, without one created, missing ones deleted
    let uno = brand["models"][0].clone();
    api.put(
        &format!("/v1/brands/{id}"),
        json!({"name": "Fiat", "models": [uno, {"name": "Mobi"}]}),
        o,
    )
    .await
    .expect(204);
    let brand = api.get(&format!("/v1/brands/{id}"), o).await.expect(200);
    assert_eq!(all(&brand["models"], "name"), ["UNO", "MOBI"]);
    assert_eq!(brand["models"][0]["id"], uno["id"]);
    assert_eq!(
        all(
            &api.get(&format!("/v1/brands/{id}/revisions"), o)
                .await
                .expect(200),
            "type"
        ),
        ["create", "update"]
    );
    // An unchanged update is not history
    let same = api.get(&format!("/v1/brands/{id}"), o).await.expect(200);
    api.put(&format!("/v1/brands/{id}"), same, o)
        .await
        .expect(204);
    assert_eq!(
        api.get(&format!("/v1/brands/{id}/revisions"), o)
            .await
            .expect(200)
            .as_array()
            .unwrap()
            .len(),
        2
    );
}

#[tokio::test]
async fn a_new_model_may_take_the_name_of_one_that_leaves() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let id = api
        .create(
            &owner,
            "/v1/brands",
            json!({"name": "Fiat", "models": [{"name": "Uno"}, {"name": "Palio"}]}),
        )
        .await;
    let brand = api.get(&format!("/v1/brands/{id}"), o).await.expect(200);
    let uno = brand["models"][0].clone();
    // Every model sent without its id: the stored ones leave and new ones take their names
    api.put(
        &format!("/v1/brands/{id}"),
        json!({"name": "Fiat", "models": [{"name": "Uno"}, {"name": "Palio"}]}),
        o,
    )
    .await
    .expect(204);
    let brand = api.get(&format!("/v1/brands/{id}"), o).await.expect(200);
    assert_eq!(all(&brand["models"], "name"), ["UNO", "PALIO"]);
    assert_ne!(brand["models"][0]["id"], uno["id"]);
    // A rename frees the old name for a new model of the same request
    let (uno, palio) = (brand["models"][0].clone(), brand["models"][1].clone());
    let mut renamed = palio.clone();
    renamed["name"] = json!("Palio Weekend");
    api.put(
        &format!("/v1/brands/{id}"),
        json!({"name": "Fiat", "models": [uno, renamed, {"name": "Palio"}]}),
        o,
    )
    .await
    .expect(204);
    let brand = api.get(&format!("/v1/brands/{id}"), o).await.expect(200);
    assert_eq!(
        all(&brand["models"], "name"),
        ["UNO", "PALIO WEEKEND", "PALIO"]
    );
    assert_eq!(brand["models"][1]["id"], palio["id"]);
}

#[tokio::test]
async fn deleted_records_go_to_the_trash_and_come_back() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let id = api
        .create(&owner, "/v1/stores", json!({"name": "Filial"}))
        .await;
    api.put(
        &format!("/v1/stores/{id}"),
        json!({"name": "Filial Centro"}),
        o,
    )
    .await
    .expect(204);
    api.delete(&format!("/v1/stores/{id}"), o).await.expect(204);
    let trash = api.get("/v1/stores/trash", o).await.expect(200);
    assert!(all(&trash, "data.id").contains(&id));
    assert!(all(&trash, "data.name").contains(&"FILIAL CENTRO".to_string()));
    assert_eq!(
        s(
            &api.post(&format!("/v1/stores/{id}/restore"), json!(null), o)
                .await
                .expect(200),
            "name"
        ),
        "FILIAL CENTRO"
    );
    api.get(&format!("/v1/stores/{id}"), o).await.expect(200);
    assert!(!all(&api.get("/v1/stores/trash", o).await.expect(200), "data.id").contains(&id));
    // Restoring a record that exists is a conflict without body
    let reply = api
        .send(
            Method::POST,
            &format!("/v1/stores/{id}/restore"),
            Body::None,
            Some(&owner.access),
            &[],
        )
        .await;
    reply.expect(409);
    assert!(reply.text.is_empty());
    assert_eq!(
        all(
            &api.get(&format!("/v1/stores/{id}/revisions"), o)
                .await
                .expect(200),
            "type"
        ),
        ["create", "update", "delete", "create"]
    );
    // The head office of the signup has no history (the seed is not audited); an unknown id is 404
    let matriz = s(
        &api.get("/v1/stores?name=MATRIZ", o).await.expect(200),
        "[0].id",
    );
    assert_eq!(
        api.get(&format!("/v1/stores/{matriz}/revisions"), o)
            .await
            .expect(200),
        json!([])
    );
    api.get(&format!("/v1/stores/{}/revisions", uuid_v7()), o)
        .await
        .expect(404);
    api.post(&format!("/v1/stores/{}/restore", uuid_v7()), json!(null), o)
        .await
        .problem(404, "not_found");
}

#[tokio::test]
async fn bodies_are_validated() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    api.post("/v1/colors", json!({"rgb": "#fff"}), o)
        .await
        .invalid("name");
    api.raw(Method::POST, "/v1/colors", "{\"name\": null}", o)
        .await
        .invalid("name");
    api.post("/v1/colors", json!({"name": " "}), o)
        .await
        .invalid("name");
    api.post("/v1/colors", json!({"name": "x".repeat(256)}), o)
        .await
        .invalid("name");
    api.post("/v1/colors", json!({"name": "red", "rgb": "vermelho"}), o)
        .await
        .invalid("rgb");
    api.put(
        &format!("/v1/colors/{}", uuid_v7()),
        json!({"name": "red", "rgb": "#ff"}),
        o,
    )
    .await
    .invalid("rgb");
    api.post(
        "/v1/brands",
        json!({"name": "Fiat", "models": [{"name": ""}]}),
        o,
    )
    .await
    .invalid("models[0].name");
    api.post(
        "/v1/stores",
        json!({"name": "Matriz 2", "cnpj": "11111111111111"}),
        o,
    )
    .await
    .invalid("cnpj");
    // rgb is optional, and #rgb, #rrggbb and #rrggbbaa are taken
    for rgb in ["#fff", "#00ff00", "#00ff0080"] {
        api.post(
            "/v1/colors",
            json!({"name": format!("cor {rgb}"), "rgb": rgb}),
            o,
        )
        .await
        .expect(201);
    }
    api.post("/v1/colors", json!({"name": "sem rgb"}), o)
        .await
        .expect(201);
}

#[tokio::test]
async fn the_store_cnpj_is_kept_without_punctuation() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let cnpj = numeric_cnpj();
    let formatted = format!(
        "{}.{}.{}/{}-{}",
        &cnpj[..2],
        &cnpj[2..5],
        &cnpj[5..8],
        &cnpj[8..12],
        &cnpj[12..]
    );
    assert_eq!(
        s(
            &api.post(
                "/v1/stores",
                json!({"name": "Filial", "cnpj": formatted}),
                Some(&owner)
            )
            .await
            .expect(201),
            "cnpj"
        ),
        cnpj
    );
    assert!(
        api.post(
            "/v1/stores",
            json!({"name": "Sem CNPJ", "cnpj": ""}),
            Some(&owner)
        )
        .await
        .expect(201)["cnpj"]
            .is_null()
    );
}

#[tokio::test]
async fn json_responses_are_compressed() {
    // The Rust API leaves the compression to the HAProxy in front of it (docker-compose):
    // only the Go API compresses by itself
    if !external() {
        return;
    }
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    for i in 0..40 {
        api.post(
            "/v1/colors",
            json!({"name": format!("color {i}"), "rgb": format!("#{i:06x}")}),
            Some(&owner),
        )
        .await
        .expect(201);
    }
    let reply = api
        .send(
            Method::GET,
            "/v1/colors?size=40",
            Body::None,
            Some(&owner.access),
            &[("accept-encoding", "gzip")],
        )
        .await;
    assert_eq!(reply.status, 200);
    assert_eq!(reply.header("content-encoding").as_deref(), Some("gzip"));
}
