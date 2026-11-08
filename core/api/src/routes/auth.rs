//! `/v1/auth`: signup, signin, refresh, signout, switch-tenant, the profile, the sessions,
//! the passwords and the invitations (docs/02-api.md §5.4). The rules are in `service::auth`.

use axum::Json;
use axum::extract::{ConnectInfo, Path, State};
use axum::http::{HeaderMap, StatusCode};
use axum::response::IntoResponse;
use serde::{Deserialize, Serialize};
use service::auth::{Client, SignUpAddress, SignUpCompany, SignUpUser};
use uuid::Uuid;
use validator::Validate;

use crate::body::{Body, OptionalBody, not_blank};
use crate::error::AppResult;
use crate::extract::{Caller, MaybeCaller, Upload};
use crate::state::AppState;
use utoipa_axum::router::OpenApiRouter;
use utoipa_axum::routes;

pub fn routes() -> OpenApiRouter<AppState> {
    OpenApiRouter::new()
        .routes(routes!(sign_up))
        .routes(routes!(sign_in))
        .routes(routes!(refresh))
        .routes(routes!(sign_out))
        .routes(routes!(switch_tenant))
        .routes(routes!(me, update_me))
        .routes(routes!(put_avatar, delete_avatar))
        .routes(routes!(put_logo, delete_logo))
        .routes(routes!(sessions))
        .routes(routes!(end_session))
        .routes(routes!(change_password))
        .routes(routes!(recover_password))
        .routes(routes!(reset_password))
        .routes(routes!(invitation))
        .routes(routes!(accept_invitation))
}

/// The first X-Forwarded-For (or the connection) and the User-Agent
fn client(headers: &HeaderMap, peer: Option<std::net::SocketAddr>) -> Client {
    let forwarded = headers
        .get("x-forwarded-for")
        .and_then(|v| v.to_str().ok())
        .and_then(|v| v.split(',').next())
        .map(str::trim)
        .filter(|v| !v.is_empty())
        .map(str::to_string);
    let ip = forwarded.or_else(|| peer.map(|p| p.ip().to_string())).map(|ip| ip.chars().take(45).collect());
    let user_agent = headers
        .get(axum::http::header::USER_AGENT)
        .and_then(|v| v.to_str().ok())
        .filter(|v| !v.is_empty())
        .map(|v| v.chars().take(500).collect());
    Client { ip, user_agent }
}

/// The address of the connection, when the server was started with it
struct Peer(Option<std::net::SocketAddr>);

impl<S: Send + Sync> axum::extract::FromRequestParts<S> for Peer {
    type Rejection = std::convert::Infallible;

    async fn from_request_parts(parts: &mut axum::http::request::Parts, _: &S) -> Result<Self, Self::Rejection> {
        Ok(Peer(parts.extensions.get::<ConnectInfo<std::net::SocketAddr>>().map(|ConnectInfo(a)| *a)))
    }
}

fn peer(p: Peer) -> Option<std::net::SocketAddr> {
    p.0
}

#[derive(Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
struct SignUpRequest {
    #[validate(required(message = "não deve ser nulo"), nested)]
    user: Option<SignUpUserBody>,
    #[validate(required(message = "não deve ser nulo"), nested)]
    company: Option<SignUpCompanyBody>,
}

#[derive(Deserialize, Serialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
struct SignUpUserBody {
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    name: Option<String>,
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), email(message = "deve ser um endereço de e-mail bem formado"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    email: Option<String>,
    #[validate(required(message = "não deve ser nulo"))]
    password: Option<String>,
    #[validate(length(max = 30, message = "tamanho deve ser entre 0 e 30"))]
    phone: Option<String>,
    accept_terms: Option<bool>,
}

#[derive(Deserialize, Serialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
struct SignUpCompanyBody {
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"))]
    cnpj: Option<String>,
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    legal_name: Option<String>,
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    trade_name: Option<String>,
    tax_regime: Option<String>,
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    state_registration: Option<String>,
    #[validate(email(message = "deve ser um endereço de e-mail bem formado"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    email: Option<String>,
    #[validate(length(max = 30, message = "tamanho deve ser entre 0 e 30"))]
    phone: Option<String>,
    #[validate(nested)]
    address: Option<AddressBody>,
}

#[derive(Deserialize, Serialize, Validate, utoipa::ToSchema)]
#[schema(as = SignUpAddressBody)]
#[serde(rename_all = "camelCase")]
struct AddressBody {
    #[validate(length(max = 8, message = "tamanho deve ser entre 0 e 8"))]
    zip_code: Option<String>,
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    street: Option<String>,
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    number: Option<String>,
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    complement: Option<String>,
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    district: Option<String>,
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    city: Option<String>,
    #[validate(length(max = 7, message = "tamanho deve ser entre 0 e 7"))]
    city_ibge_code: Option<String>,
    #[validate(length(max = 2, message = "tamanho deve ser entre 0 e 2"))]
    state: Option<String>,
}

#[utoipa::path(
    post,
    path = "/v1/auth/signup",
    tag = "Auth",
    summary = "Cadastra a empresa e o proprietário",
    request_body = SignUpRequest,
    responses(
        (status = 201, description = "Criado", body = service::auth::AuthResponse),
        (status = 409, description = "Já cadastrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json")
    ),
    security(())
)]
async fn sign_up(State(state): State<AppState>, headers: HeaderMap, p: Peer, Body(r): Body<SignUpRequest>) -> AppResult<impl IntoResponse> {
    let (u, c) = (r.user.unwrap_or_else(|| unreachable!()), r.company.unwrap_or_else(|| unreachable!()));
    let a = c.address.unwrap_or(AddressBody {
        zip_code: None, street: None, number: None, complement: None, district: None, city: None, city_ibge_code: None, state: None,
    });
    let response = state
        .auth
        .sign_up(
            SignUpUser {
                name: u.name.unwrap_or_default(),
                email: u.email.unwrap_or_default(),
                password: u.password.unwrap_or_default(),
                phone: u.phone,
                accept_terms: u.accept_terms,
            },
            SignUpCompany {
                cnpj: c.cnpj.unwrap_or_default(),
                legal_name: c.legal_name.unwrap_or_default(),
                trade_name: c.trade_name.unwrap_or_default(),
                tax_regime: c.tax_regime,
                state_registration: c.state_registration,
                email: c.email,
                phone: c.phone,
                address: SignUpAddress {
                    zip_code: a.zip_code, street: a.street, number: a.number, complement: a.complement, district: a.district,
                    city: a.city, city_ibge_code: a.city_ibge_code, state: a.state,
                },
            },
            &client(&headers, peer(p)),
        )
        .await?;
    Ok((StatusCode::CREATED, Json(response)))
}

#[derive(Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
struct SignInRequest {
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"))]
    email: Option<String>,
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"))]
    password: Option<String>,
    tenant_id: Option<String>,
}

#[utoipa::path(
    post,
    path = "/v1/auth/signin",
    tag = "Auth",
    summary = "Entra com e-mail e senha",
    request_body = SignInRequest,
    responses(
        (status = 200, description = "OK", body = service::auth::AuthResponse),
        (status = 401, description = "Credenciais inválidas", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 403, description = "Sem acesso", body = crate::openapi::Problem, content_type = "application/problem+json")
    ),
    security(())
)]
async fn sign_in(State(state): State<AppState>, headers: HeaderMap, p: Peer, Body(r): Body<SignInRequest>) -> AppResult<impl IntoResponse> {
    let response = state
        .auth
        .sign_in(&r.email.unwrap_or_default(), &r.password.unwrap_or_default(), r.tenant_id.as_deref(), &client(&headers, peer(p)))
        .await?;
    Ok(Json(response))
}

#[derive(Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
struct RefreshRequest {
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"))]
    refresh_token: Option<String>,
}

#[utoipa::path(
    post,
    path = "/v1/auth/refresh",
    tag = "Auth",
    summary = "Troca o refresh token",
    request_body = RefreshRequest,
    responses(
        (status = 200, description = "OK", body = service::auth::AuthResponse),
        (status = 401, description = "Sessão inválida", body = crate::openapi::Problem, content_type = "application/problem+json")
    ),
    security(())
)]
async fn refresh(State(state): State<AppState>, headers: HeaderMap, p: Peer, Body(r): Body<RefreshRequest>) -> AppResult<impl IntoResponse> {
    Ok(Json(state.auth.refresh(&r.refresh_token.unwrap_or_default(), &client(&headers, peer(p))).await?))
}

#[derive(Deserialize, Validate, Default, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
struct SignOutRequest {
    refresh_token: Option<String>,
    all_devices: Option<bool>,
}

#[utoipa::path(
    post,
    path = "/v1/auth/signout",
    tag = "Auth",
    summary = "Sai (desta sessão ou de todas)",
    request_body = SignOutRequest,
    responses(
        (status = 204, description = "Feito"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn sign_out(State(state): State<AppState>, caller: Caller, OptionalBody(r): OptionalBody<SignOutRequest>) -> AppResult<impl IntoResponse> {
    state.auth.sign_out(&caller.session(), r.refresh_token.as_deref(), r.all_devices == Some(true)).await?;
    Ok(StatusCode::NO_CONTENT)
}

#[derive(Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
struct SwitchTenantRequest {
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"))]
    tenant_id: Option<String>,
}

#[utoipa::path(
    post,
    path = "/v1/auth/switch-tenant",
    tag = "Auth",
    summary = "Troca de empresa",
    request_body = SwitchTenantRequest,
    responses(
        (status = 200, description = "OK", body = service::auth::AuthResponse),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn switch_tenant(State(state): State<AppState>, caller: Caller, headers: HeaderMap, p: Peer, Body(r): Body<SwitchTenantRequest>)
    -> AppResult<impl IntoResponse> {
    Ok(Json(state.auth.switch_tenant(&caller.session(), &r.tenant_id.unwrap_or_default(), &client(&headers, peer(p))).await?))
}

#[utoipa::path(
    put,
    path = "/v1/auth/me/avatar",
    tag = "Auth",
    summary = "Envia a foto",
    request_body(content = crate::openapi::FileUpload, content_type = "multipart/form-data"),
    responses(
        (status = 200, description = "OK", body = service::auth::MeResponse),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn put_avatar(State(state): State<AppState>, caller: Caller, upload: Upload) -> AppResult<impl IntoResponse> {
    state.auth.replace_avatar(&caller.session(), Some(upload.file)).await?;
    Ok(Json(state.auth.me(&caller.session()).await?))
}

#[utoipa::path(
    delete,
    path = "/v1/auth/me/avatar",
    tag = "Auth",
    summary = "Remove a foto",
    responses(
        (status = 204, description = "Feito"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn delete_avatar(State(state): State<AppState>, caller: Caller) -> AppResult<StatusCode> {
    state.auth.replace_avatar(&caller.session(), None).await?;
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    put,
    path = "/v1/companies/current/logo",
    tag = "Companies",
    summary = "Envia o logo (company.update)",
    request_body(content = crate::openapi::FileUpload, content_type = "multipart/form-data"),
    responses(
        (status = 200, description = "OK", body = service::auth::CompanyView),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn put_logo(State(state): State<AppState>, caller: Caller, upload: Upload) -> AppResult<impl IntoResponse> {
    caller.require(&state, "company.update").await?;
    Ok(Json(state.auth.replace_logo(&caller.session(), Some(upload.file)).await?))
}

#[utoipa::path(
    delete,
    path = "/v1/companies/current/logo",
    tag = "Companies",
    summary = "Remove o logo (company.update)",
    responses(
        (status = 204, description = "Feito"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn delete_logo(State(state): State<AppState>, caller: Caller) -> AppResult<StatusCode> {
    caller.require(&state, "company.update").await?;
    state.auth.replace_logo(&caller.session(), None).await?;
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    get,
    path = "/v1/auth/me",
    tag = "Auth",
    summary = "O usuário e a empresa atuais",
    responses(
        (status = 200, description = "OK", body = service::auth::MeResponse),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn me(State(state): State<AppState>, caller: Caller) -> AppResult<impl IntoResponse> {
    caller.company()?;
    Ok(Json(state.auth.me(&caller.session()).await?))
}

#[derive(Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
struct UpdateMeRequest {
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    name: Option<String>,
    #[validate(length(max = 30, message = "tamanho deve ser entre 0 e 30"))]
    phone: Option<String>,
    #[validate(length(max = 10, message = "tamanho deve ser entre 0 e 10"))]
    locale: Option<String>,
}

#[utoipa::path(
    put,
    path = "/v1/auth/me",
    tag = "Auth",
    summary = "Altera o perfil",
    request_body = UpdateMeRequest,
    responses(
        (status = 200, description = "OK", body = service::auth::MeResponse),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn update_me(State(state): State<AppState>, caller: Caller, Body(r): Body<UpdateMeRequest>) -> AppResult<impl IntoResponse> {
    caller.company()?;
    Ok(Json(state.auth.update_me(&caller.session(), r.name.unwrap_or_default(), r.phone, r.locale).await?))
}

#[utoipa::path(
    get,
    path = "/v1/auth/sessions",
    tag = "Auth",
    summary = "As sessões abertas",
    responses(
        (status = 200, description = "OK", body = [service::auth::SessionView]),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn sessions(State(state): State<AppState>, caller: Caller) -> AppResult<impl IntoResponse> {
    Ok(Json(state.auth.sessions(&caller.session()).await?))
}

#[utoipa::path(
    delete,
    path = "/v1/auth/sessions/{familyId}",
    tag = "Auth",
    summary = "Encerra uma sessão",
    params(("familyId" = uuid::Uuid, Path)),
    responses(
        (status = 204, description = "Feito"),
        (status = 404, description = "Não encontrada", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn end_session(State(state): State<AppState>, caller: Caller, Path(family): Path<String>) -> AppResult<impl IntoResponse> {
    let family = crate::extract::path_id(&family)?;
    state.auth.end_session(&caller.session(), family).await?;
    Ok(StatusCode::NO_CONTENT)
}

#[derive(Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
struct ChangePasswordRequest {
    #[validate(required(message = "não deve ser nulo"))]
    current_password: Option<String>,
    #[validate(required(message = "não deve ser nulo"))]
    new_password: Option<String>,
}

#[utoipa::path(
    post,
    path = "/v1/auth/change-password",
    tag = "Auth",
    summary = "Troca a senha",
    request_body = ChangePasswordRequest,
    responses(
        (status = 204, description = "Feito"),
        (status = 422, description = "Senha inválida", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn change_password(State(state): State<AppState>, caller: Caller, Body(r): Body<ChangePasswordRequest>) -> AppResult<impl IntoResponse> {
    state
        .auth
        .change_password(&caller.session(), &r.current_password.unwrap_or_default(), &r.new_password.unwrap_or_default())
        .await?;
    Ok(StatusCode::NO_CONTENT)
}

#[derive(Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
struct RecoverPasswordRequest {
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), email(message = "deve ser um endereço de e-mail bem formado"))]
    email: Option<String>,
}

#[utoipa::path(
    post,
    path = "/v1/auth/recover-password",
    tag = "Auth",
    summary = "Envia o link de nova senha",
    request_body = RecoverPasswordRequest,
    responses(
        (status = 202, description = "Aceito")
    ),
    security(())
)]
async fn recover_password(State(state): State<AppState>, headers: HeaderMap, p: Peer, Body(r): Body<RecoverPasswordRequest>)
    -> AppResult<impl IntoResponse> {
    state.auth.recover_password(&r.email.unwrap_or_default(), &client(&headers, peer(p))).await?;
    Ok(StatusCode::ACCEPTED)
}

#[derive(Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
struct ResetPasswordRequest {
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"))]
    token: Option<String>,
    #[validate(required(message = "não deve ser nulo"))]
    new_password: Option<String>,
}

#[utoipa::path(
    post,
    path = "/v1/auth/reset-password",
    tag = "Auth",
    summary = "Define a senha pelo link",
    request_body = ResetPasswordRequest,
    responses(
        (status = 204, description = "Feito"),
        (status = 422, description = "Link inválido", body = crate::openapi::Problem, content_type = "application/problem+json")
    ),
    security(())
)]
async fn reset_password(State(state): State<AppState>, Body(r): Body<ResetPasswordRequest>) -> AppResult<impl IntoResponse> {
    state.auth.reset_password(&r.token.unwrap_or_default(), &r.new_password.unwrap_or_default()).await?;
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    get,
    path = "/v1/auth/invitations/{token}",
    tag = "Auth",
    summary = "O convite do link",
    params(("token" = String, Path)),
    responses(
        (status = 200, description = "OK", body = service::auth::InvitationView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json")
    ),
    security(())
)]
async fn invitation(State(state): State<AppState>, Path(token): Path<String>) -> AppResult<impl IntoResponse> {
    Ok(Json(state.auth.invitation(&token).await?))
}

#[derive(Deserialize, Validate, Default, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
struct AcceptInvitationRequest {
    name: Option<String>,
    password: Option<String>,
}

#[utoipa::path(
    post,
    path = "/v1/auth/invitations/{token}/accept",
    tag = "Auth",
    summary = "Aceita o convite",
    params(("token" = String, Path)),
    request_body = AcceptInvitationRequest,
    responses(
        (status = 200, description = "OK", body = service::auth::AuthResponse),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json")
    ),
    security(())
)]
async fn accept_invitation(State(state): State<AppState>, MaybeCaller(caller): MaybeCaller, headers: HeaderMap, p: Peer,
    Path(token): Path<String>, OptionalBody(r): OptionalBody<AcceptInvitationRequest>) -> AppResult<impl IntoResponse> {
    let signed_in: Option<Uuid> = caller.map(|c| c.claims.sub);
    let response = state
        .auth
        .accept_invitation(&token, signed_in, r.name.as_deref(), r.password.as_deref(), &client(&headers, peer(p)))
        .await?;
    Ok(Json(response))
}
