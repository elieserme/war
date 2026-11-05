// Signup, signin, tokens, sessions and passwords (02 §5, 04 §3)

use serde_json::json;

use crate::support::*;

#[tokio::test]
async fn signup_creates_the_company_with_its_owner() {
    let api = Api::start().await;
    let email = email("dona");
    let cnpj = cnpj();
    let body = api
        .post(
            "/v1/auth/signup",
            signup_body(&email, &cnpj, "Loja A"),
            None,
        )
        .await
        .expect(201);
    assert!(body["accessToken"].is_string());
    assert!(body["refreshToken"].is_string());
    assert_eq!(body["roles"], json!(["owner"]));
    assert_eq!(body["permissions"], json!(["*"]));
    assert_eq!(s(&body, "company.id"), cnpj);
    assert_eq!(s(&body, "company.cnpj"), cnpj);
    assert!(body["company"]["logoUrl"].is_null());
    assert_eq!(s(&body, "user.email"), email);
    assert!(body["user"]["avatarUrl"].is_null());
    assert_eq!(s(&body, "companies[0].tenantId"), cnpj);
    api.mailed_token(&email, "welcome").await;
}

// CNPJs of digits only keep working next to the alphanumeric ones
#[tokio::test]
async fn signup_takes_a_numeric_cnpj() {
    let api = Api::start().await;
    let cnpj = numeric_cnpj();
    let body = api
        .post(
            "/v1/auth/signup",
            signup_body(&email("dona"), &cnpj, "Loja Numérica"),
            None,
        )
        .await
        .expect(201);
    assert_eq!(s(&body, "company.id"), cnpj);
}

#[tokio::test]
async fn signup_refuses_invalid_data_and_existing_company_or_email() {
    let api = Api::start().await;
    let body = api
        .post(
            "/v1/auth/signup",
            json!({
                "user": {"name": "X", "email": "bad", "password": "short", "acceptTerms": false},
                "company": {"cnpj": "11111111111111", "legalName": "X", "tradeName": "X"},
            }),
            None,
        )
        .await
        .problem(422, "validation_error");
    assert!(body["errors"]["user.email"].is_array(), "{body}");
    let owner = api.signup("Loja A").await;
    api.post(
        "/v1/auth/signup",
        signup_body(&email("outra"), &owner.company_id, "Outra"),
        None,
    )
    .await
    .problem(409, "company_already_registered");
    api.post(
        "/v1/auth/signup",
        signup_body(&owner.email, &cnpj(), "Outra"),
        None,
    )
    .await
    .problem(409, "email_already_registered");
}

#[tokio::test]
async fn signin_checks_the_credentials() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    api.post(
        "/v1/auth/signin",
        json!({"email": owner.email, "password": "Errada123"}),
        None,
    )
    .await
    .problem(401, "invalid_credentials");
    api.post(
        "/v1/auth/signin",
        json!({"email": email("ninguem"), "password": PASSWORD}),
        None,
    )
    .await
    .problem(401, "invalid_credentials");
    // The e-mail is compared in lower case
    let session = api.signin(&owner.email.to_uppercase(), PASSWORD).await;
    let me = api.get("/v1/auth/me", Some(&session)).await.expect(200);
    assert_eq!(s(&me, "user.email"), owner.email);
    assert_eq!(s(&me, "company.tradeName"), "Loja A");
    assert_eq!(me["roles"], json!(["owner"]));
}

#[tokio::test]
async fn protected_routes_need_a_valid_token() {
    let api = Api::start().await;
    api.get("/v1/colors", None)
        .await
        .problem(401, "unauthorized");
    api.send(
        reqwest::Method::GET,
        "/v1/colors",
        Body::None,
        Some("not.a.jwt"),
        &[],
    )
    .await
    .problem(401, "token_invalid");
}

#[tokio::test]
async fn refresh_rotates_and_reuse_ends_the_session() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let rotated = s(
        &api.post(
            "/v1/auth/refresh",
            json!({"refreshToken": owner.refresh}),
            None,
        )
        .await
        .expect(200),
        "refreshToken",
    );
    assert_ne!(owner.refresh, rotated);
    // Presenting the old token again revokes the whole family, the newest token too
    api.post(
        "/v1/auth/refresh",
        json!({"refreshToken": owner.refresh}),
        None,
    )
    .await
    .problem(401, "token_invalid");
    api.post("/v1/auth/refresh", json!({"refreshToken": rotated}), None)
        .await
        .problem(401, "token_invalid");
}

#[tokio::test]
async fn signout_revokes_the_refresh_token() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    api.post(
        "/v1/auth/signout",
        json!({"refreshToken": owner.refresh}),
        Some(&owner),
    )
    .await
    .expect(204);
    api.post(
        "/v1/auth/refresh",
        json!({"refreshToken": owner.refresh}),
        None,
    )
    .await
    .problem(401, "token_invalid");
}

#[tokio::test]
async fn sessions_can_be_listed_and_ended() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let other = api.signin(&owner.email, PASSWORD).await;
    let sessions = api.get("/v1/auth/sessions", Some(&owner)).await.expect(200);
    let list = sessions.as_array().unwrap();
    assert!(list.iter().any(|s| s["current"] == json!(true)));
    let other_family = s(
        list.iter().find(|s| s["current"] == json!(false)).unwrap(),
        "familyId",
    );
    api.delete(&format!("/v1/auth/sessions/{other_family}"), Some(&owner))
        .await
        .expect(204);
    api.post(
        "/v1/auth/refresh",
        json!({"refreshToken": other.refresh}),
        None,
    )
    .await
    .expect(401);
    api.delete(&format!("/v1/auth/sessions/{}", uuid_v7()), Some(&owner))
        .await
        .problem(404, "not_found");
}

#[tokio::test]
async fn change_password_ends_the_other_sessions() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let other = api.signin(&owner.email, PASSWORD).await;
    let wrong = json!({"currentPassword": "Errada123", "newPassword": "Nova@Senha2026"});
    api.post("/v1/auth/change-password", wrong, Some(&owner))
        .await
        .invalid("currentPassword");
    let right = json!({"currentPassword": PASSWORD, "newPassword": "Nova@Senha2026"});
    api.post("/v1/auth/change-password", right, Some(&owner))
        .await
        .expect(204);
    api.post(
        "/v1/auth/refresh",
        json!({"refreshToken": other.refresh}),
        None,
    )
    .await
    .expect(401);
    api.post(
        "/v1/auth/refresh",
        json!({"refreshToken": owner.refresh}),
        None,
    )
    .await
    .expect(200);
    api.signin(&owner.email, "Nova@Senha2026").await;
}

#[tokio::test]
async fn recover_and_reset_the_password() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    api.post(
        "/v1/auth/recover-password",
        json!({"email": email("ninguem")}),
        None,
    )
    .await
    .expect(202);
    api.post(
        "/v1/auth/recover-password",
        json!({"email": owner.email}),
        None,
    )
    .await
    .expect(202);
    let token = api.mailed_token(&owner.email, "reset_password").await;
    api.post(
        "/v1/auth/reset-password",
        json!({"token": token, "newPassword": "123"}),
        None,
    )
    .await
    .invalid("newPassword");
    api.post(
        "/v1/auth/reset-password",
        json!({"token": token, "newPassword": "Outra@Senha2026"}),
        None,
    )
    .await
    .expect(204);
    // Single use
    api.post(
        "/v1/auth/reset-password",
        json!({"token": token, "newPassword": "Outra@Senha2026"}),
        None,
    )
    .await
    .invalid("token");
    // A reset ends every session
    api.post(
        "/v1/auth/refresh",
        json!({"refreshToken": owner.refresh}),
        None,
    )
    .await
    .expect(401);
    api.signin(&owner.email, "Outra@Senha2026").await;
}

#[tokio::test]
async fn five_wrong_passwords_lock_the_account() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    for _ in 0..5 {
        api.post(
            "/v1/auth/signin",
            json!({"email": owner.email, "password": "Errada123"}),
            None,
        )
        .await
        .problem(401, "invalid_credentials");
    }
    api.post(
        "/v1/auth/signin",
        json!({"email": owner.email, "password": PASSWORD}),
        None,
    )
    .await
    .problem(401, "account_locked");
}

#[tokio::test]
async fn me_can_be_updated() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    api.put(
        "/v1/auth/me",
        json!({"name": "Maria Souza", "phone": "11988887777", "locale": "pt-BR"}),
        Some(&owner),
    )
    .await
    .expect(200);
    let me = api.get("/v1/auth/me", Some(&owner)).await.expect(200);
    assert_eq!(s(&me, "user.name"), "Maria Souza");
    assert_eq!(s(&me, "user.phone"), "11988887777");
    assert_eq!(me["permissions"], json!(["*"]));
    api.put("/v1/auth/me", json!({"name": " "}), Some(&owner))
        .await
        .invalid("name");
}

#[tokio::test]
async fn the_avatar_and_the_logo_are_images() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let token = Some(owner.access.as_str());
    let me = api
        .send(
            reqwest::Method::PUT,
            "/v1/auth/me/avatar",
            Body::Form(file_form(png(), "a.png", "image/png")),
            token,
            &[],
        )
        .await
        .expect(200);
    assert!(s(&me, "user.avatarUrl").starts_with("memory://users/"));
    assert!(me["user"]["avatarThumbUrl"].is_string());
    api.send(
        reqwest::Method::PUT,
        "/v1/auth/me/avatar",
        Body::Form(file_form(b"texto".to_vec(), "a.txt", "text/plain")),
        token,
        &[],
    )
    .await
    .problem(415, "unsupported_media_type");
    api.delete("/v1/auth/me/avatar", Some(&owner))
        .await
        .expect(204);
    assert!(api.get("/v1/auth/me", Some(&owner)).await.expect(200)["user"]["avatarUrl"].is_null());
    let company = api
        .send(
            reqwest::Method::PUT,
            "/v1/companies/current/logo",
            Body::Form(file_form(png(), "l.png", "image/png")),
            token,
            &[],
        )
        .await
        .expect(200);
    assert!(s(&company, "logoUrl").contains(&format!("{}/company/logo", owner.company_id)));
    let seller = api.member(&owner, "seller").await;
    api.send(
        reqwest::Method::PUT,
        "/v1/companies/current/logo",
        Body::Form(file_form(png(), "l.png", "image/png")),
        Some(&seller.access),
        &[],
    )
    .await
    .problem(403, "forbidden");
    api.delete("/v1/companies/current/logo", Some(&owner))
        .await
        .expect(204);
}
