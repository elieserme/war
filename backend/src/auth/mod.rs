//! Authentication and account (02 §5.4, 04 §3). Access tokens are JWTs of 15 min with the
//! company (tid), the membership (mid) and the session (sid); refresh tokens are opaque and
//! rotate. The global tables have no tenant_id; the company rows (the seed and the owner
//! membership at signup, the new member when accepting) are written as that company in the
//! same transaction.
//!
//! Writes that must survive a failure answered right after them (a lockout, the revocation of
//! a reused refresh family) commit before the problem is answered.

pub mod catalog;
pub mod seeder;

use crate::core::db::{self, DbConn};
use std::collections::BTreeMap;
use std::net::SocketAddr;

use axum::Router;
use axum::extract::{ConnectInfo, FromRequestParts, Path, State};
use axum::http::StatusCode;
use axum::http::request::Parts;
use axum::response::Response;
use axum::routing::{delete, get, post, put};
use chrono::{DateTime, Duration, Utc};
use serde::Deserialize;
use serde_json::{Value, json};
use uuid::Uuid;

use crate::core::access::{self, Caller, MaybeCaller};
use crate::core::audit::Tx;
use crate::core::documents;
use crate::core::http::{self, JsonBody};
use crate::core::ids;
use crate::core::images::Upload;
use crate::core::json::instant;
use crate::core::mail;
use crate::core::migrate;
use crate::core::problem::{ApiError, ApiResult, Errors, Problem};
use crate::core::security::{Passwords, opaque};
use crate::core::validation::{self, Rule, max};
use crate::entities::global::{
    company, custom_user, invitation, password_reset_token, refresh_token, user_company,
};
use crate::state::AppState;
use crate::users::members;
use sea_orm::sea_query::{Alias, Expr, ExprTrait, JoinType, Query};
use sea_orm::{
    ActiveValue::Set, ColumnTrait, DbErr, EntityTrait, QueryFilter, QueryOrder, QuerySelect,
    RelationTrait,
};

const MAX_FAILED_LOGINS: i32 = 5;
// Version of the terms of use and privacy policy accepted at signup (01 §7)
const TERMS_VERSION: &str = "1";
const TAX_REGIMES: [&str; 5] = [
    "mei",
    "simples_nacional",
    "simples_excesso",
    "lucro_presumido",
    "lucro_real",
];

/// Where a request comes from, kept with its session
pub struct Client {
    pub ip: Option<String>,
    pub user_agent: Option<String>,
}

impl<S: Send + Sync> FromRequestParts<S> for Client {
    type Rejection = ApiError;

    async fn from_request_parts(parts: &mut Parts, _: &S) -> Result<Self, Self::Rejection> {
        let forwarded = parts
            .headers
            .get("x-forwarded-for")
            .and_then(|v| v.to_str().ok())
            .and_then(|v| v.split(',').next())
            .map(|v| v.trim().to_string())
            .filter(|v| !v.is_empty());
        let ip = forwarded.or_else(|| {
            parts
                .extensions
                .get::<ConnectInfo<SocketAddr>>()
                .map(|c| c.0.ip().to_string())
        });
        let user_agent = parts
            .headers
            .get(axum::http::header::USER_AGENT)
            .and_then(|v| v.to_str().ok())
            .filter(|v| !v.is_empty())
            .map(|v| v.chars().take(500).collect());
        Ok(Client {
            ip: ip.map(|ip| ip.chars().take(45).collect()),
            user_agent,
        })
    }
}

type UserRow = custom_user::Model;
type CompanyRow = company::Model;

async fn user_by_id(conn: &DbConn, id: Uuid, lock: bool) -> ApiResult<UserRow> {
    let mut query = custom_user::Entity::find_by_id(id);
    if lock {
        query = query.lock_exclusive();
    }
    Ok(query
        .one(conn)
        .await?
        .ok_or_else(|| DbErr::RecordNotFound(format!("custom_user {id}")))?)
}

async fn user_by_email(conn: &DbConn, email: &str) -> ApiResult<Option<UserRow>> {
    Ok(custom_user::Entity::find()
        .filter(custom_user::Column::Email.eq(email))
        .one(conn)
        .await?)
}

async fn company_by_id(conn: &DbConn, id: &str) -> ApiResult<Option<CompanyRow>> {
    Ok(company::Entity::find_by_id(id).one(conn).await?)
}

fn now_sql() -> Expr {
    Expr::current_timestamp()
}

fn user_view(state: &AppState, user: &UserRow) -> Value {
    json!({
        "id": user.id,
        "name": user.name,
        "email": user.email,
        "phone": user.phone,
        "locale": user.locale,
        "avatarUrl": state.images.url(user.avatar_path.as_deref()),
        "avatarThumbUrl": state.images.thumbnail_url(user.avatar_path.as_deref()),
    })
}

fn company_view(state: &AppState, company: &CompanyRow) -> Value {
    json!({
        "id": company.id,
        "cnpj": company.id,
        "legalName": company.legal_name,
        "tradeName": company.trade_name,
        "logoUrl": state.images.url(company.logo_path.as_deref()),
        "logoThumbUrl": state.images.thumbnail_url(company.logo_path.as_deref()),
    })
}

/// Active memberships of active companies, by trade name
async fn companies(conn: &DbConn, user_id: Uuid) -> ApiResult<Vec<(String, String, Vec<String>)>> {
    Ok(user_company::Entity::find()
        .select_only()
        .column(company::Column::Id)
        .column(company::Column::TradeName)
        .column(user_company::Column::Roles)
        .join(JoinType::InnerJoin, user_company::Relation::Company.def())
        .filter(user_company::Column::UserId.eq(user_id))
        .filter(user_company::Column::Status.eq("active"))
        .filter(company::Column::Status.eq("active"))
        .order_by_asc(company::Column::TradeName)
        .order_by_asc(company::Column::Id)
        .into_tuple()
        .all(conn)
        .await?)
}

fn companies_view(list: &[(String, String, Vec<String>)]) -> Value {
    Value::Array(
        list.iter().map(|(id, name, roles)| json!({"tenantId": id, "cnpj": id, "tradeName": name, "roles": roles})).collect(),
    )
}

fn inactive() -> Problem {
    Problem::forbidden(
        "membership_inactive",
        "O acesso a esta empresa está suspenso.",
    )
}

fn invalid_credentials() -> Problem {
    Problem::unauthorized("invalid_credentials", "E-mail ou senha inválidos.")
}

fn invalid_refresh_token() -> Problem {
    Problem::unauthorized("token_invalid", "Sessão inválida. Entre de novo.")
}

/// Tokens for the user in the company, in the transaction; family None starts a new session.
/// Answers the AuthResponse and the id of the refresh token row.
async fn issue(
    tx: &mut Tx,
    user: &UserRow,
    company_id: &str,
    family: Option<Uuid>,
    client: &Client,
) -> ApiResult<(Value, Uuid)> {
    let state = tx.state.clone();
    let membership: Option<Uuid> = user_company::Entity::find()
        .select_only()
        .column(user_company::Column::MembershipId)
        .filter(user_company::Column::UserId.eq(user.id))
        .filter(user_company::Column::CompanyId.eq(company_id))
        .filter(user_company::Column::Status.eq("active"))
        .into_tuple()
        .one(tx.db())
        .await?;
    let membership = membership.ok_or_else(inactive)?;
    let company = company_by_id(tx.db(), company_id)
        .await?
        .filter(|c| c.status == "active")
        .ok_or_else(inactive)?;
    // The tables of the company, for its access; the global tables stay visible after it
    db::use_company(tx.db(), company_id).await?;
    let access = access::read(tx.db(), company_id, membership).await?;
    if !access.active {
        return Err(inactive().into());
    }
    let now = ids::now();
    let refresh = opaque::generate();
    let refresh_id = ids::new_id();
    let family = family.unwrap_or_else(ids::new_id);
    let refresh_expires = now + Duration::days(state.settings.refresh_token_ttl_days);
    refresh_token::Entity::insert(refresh_token::ActiveModel {
        id: Set(refresh_id),
        user_id: Set(user.id),
        company_id: Set(company_id.to_string()),
        family_id: Set(family),
        token_hash: Set(opaque::hash(&refresh)),
        expires_at: Set(refresh_expires),
        user_agent: Set(client.user_agent.clone()),
        ip: Set(client.ip.clone()),
        created_at: Set(now),
        ..Default::default()
    })
    .exec_without_returning(tx.db())
    .await?;
    custom_user::Entity::update_many()
        .col_expr(custom_user::Column::LastTenantId, Expr::val(company_id))
        .filter(custom_user::Column::Id.eq(user.id))
        .exec(tx.db())
        .await?;
    let access_expires = now + Duration::seconds(state.settings.access_token_ttl_seconds);
    let token = state
        .jwt
        .issue(
            user.id,
            &user.email,
            &access.roles,
            company_id,
            membership,
            family,
            now,
            access_expires,
        )
        .map_err(ApiError::Internal)?;
    let list = companies(tx.db(), user.id).await?;
    let response = json!({
        "accessToken": token,
        "accessTokenExpiresAt": instant(&access_expires),
        "refreshToken": refresh,
        "refreshTokenExpiresAt": instant(&refresh_expires),
        "user": user_view(&state, user),
        "company": company_view(&state, &company),
        "roles": access.roles,
        "permissions": access.visible_permissions(),
        "companies": companies_view(&list),
    });
    Ok((response, refresh_id))
}

/// A transaction of the global tables
async fn global(state: &AppState, actor: Uuid) -> ApiResult<Tx> {
    Tx::begin(state, "", actor).await
}

async fn revoke_family(conn: &DbConn, family: Uuid) -> ApiResult<()> {
    refresh_token::Entity::update_many()
        .col_expr(refresh_token::Column::RevokedAt, now_sql())
        .filter(refresh_token::Column::FamilyId.eq(family))
        .filter(refresh_token::Column::RevokedAt.is_null())
        .exec(conn)
        .await?;
    Ok(())
}

// Every session of the user, but the one kept
async fn revoke_user(conn: &DbConn, user_id: Uuid, except: Option<Uuid>) -> ApiResult<()> {
    let mut query = refresh_token::Entity::update_many()
        .col_expr(refresh_token::Column::RevokedAt, now_sql())
        .filter(refresh_token::Column::UserId.eq(user_id))
        .filter(refresh_token::Column::RevokedAt.is_null());
    if let Some(kept) = except {
        query = query.filter(refresh_token::Column::FamilyId.ne(kept));
    }
    query.exec(conn).await?;
    Ok(())
}

// ---- signup and signin

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct SignupUser {
    name: Option<String>,
    email: Option<String>,
    password: Option<String>,
    phone: Option<String>,
    accept_terms: Option<bool>,
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct SignupAddress {
    zip_code: Option<String>,
    street: Option<String>,
    number: Option<String>,
    complement: Option<String>,
    district: Option<String>,
    city: Option<String>,
    city_ibge_code: Option<String>,
    state: Option<String>,
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct SignupCompany {
    cnpj: Option<String>,
    legal_name: Option<String>,
    trade_name: Option<String>,
    tax_regime: Option<String>,
    state_registration: Option<String>,
    email: Option<String>,
    phone: Option<String>,
    address: Option<SignupAddress>,
}

#[derive(Deserialize, Default)]
#[serde(default)]
struct SignupRequest {
    user: Option<SignupUser>,
    company: Option<SignupCompany>,
}

fn check_signup(request: &SignupRequest) -> Result<(), Problem> {
    let mut e = Errors::new();
    match &request.user {
        None => e.add("user", "não deve ser nulo"),
        Some(user) => {
            validation::text(&mut e, "user.name", &user.name, &[Rule::NotBlank, max(255)]);
            validation::text(
                &mut e,
                "user.email",
                &user.email,
                &[Rule::NotBlank, Rule::Email, max(255)],
            );
            validation::text(&mut e, "user.password", &user.password, &[Rule::NotNull]);
            validation::text(&mut e, "user.phone", &user.phone, &[max(30)]);
        }
    }
    match &request.company {
        None => e.add("company", "não deve ser nulo"),
        Some(company) => {
            validation::text(&mut e, "company.cnpj", &company.cnpj, &[Rule::NotBlank]);
            validation::text(
                &mut e,
                "company.legalName",
                &company.legal_name,
                &[Rule::NotBlank, max(255)],
            );
            validation::text(
                &mut e,
                "company.tradeName",
                &company.trade_name,
                &[Rule::NotBlank, max(255)],
            );
            validation::text(
                &mut e,
                "company.stateRegistration",
                &company.state_registration,
                &[max(255)],
            );
            validation::text(
                &mut e,
                "company.email",
                &company.email,
                &[Rule::Email, max(255)],
            );
            validation::text(&mut e, "company.phone", &company.phone, &[max(30)]);
            if let Some(a) = &company.address {
                for (name, value, size) in [
                    ("zipCode", &a.zip_code, 8),
                    ("street", &a.street, 255),
                    ("number", &a.number, 255),
                    ("complement", &a.complement, 255),
                    ("district", &a.district, 255),
                    ("city", &a.city, 255),
                    ("cityIbgeCode", &a.city_ibge_code, 7),
                    ("state", &a.state, 2),
                ] {
                    validation::text(
                        &mut e,
                        &format!("company.address.{name}"),
                        value,
                        &[max(size)],
                    );
                }
            }
        }
    }
    e.check()
}

async fn signup(
    State(state): State<AppState>,
    client: Client,
    body: JsonBody,
) -> ApiResult<Response> {
    let request: SignupRequest = body.parse("request")?;
    check_signup(&request)?;
    let (user, company) = (
        request.user.unwrap_or_default(),
        request.company.unwrap_or_default(),
    );
    let address = company.address.unwrap_or_default();
    let cnpj = documents::normalize_cnpj(company.cnpj.as_deref().unwrap_or(""));
    let email = documents::normalize_email(user.email.as_deref().unwrap_or(""));
    let mut errors = Errors::new();
    if !documents::is_valid_cnpj(&cnpj) {
        errors.add("company.cnpj", "CNPJ inválido.");
    }
    if user.accept_terms != Some(true) {
        errors.add("user.acceptTerms", "É preciso aceitar os termos de uso.");
    }
    for message in Passwords::policy_errors(user.password.as_deref(), Some(&email)) {
        errors.add("user.password", message);
    }
    let tax_regime = company
        .tax_regime
        .clone()
        .unwrap_or_else(|| "simples_nacional".into());
    if !TAX_REGIMES.contains(&tax_regime.as_str()) {
        errors.add("company.taxRegime", "Regime tributário inválido.");
    }
    errors.check()?;
    let conn = state.db.global().await?;
    if company_by_id(&conn, &cnpj).await?.is_some() {
        return Err(
            Problem::conflict("company_already_registered", "Empresa já cadastrada.").into(),
        );
    }
    if user_by_email(&conn, &email).await?.is_some() {
        return Err(Problem::conflict("email_already_registered", "E-mail já cadastrado.").into());
    }
    drop(conn);
    let user_id = ids::new_id();
    let name = user.name.unwrap_or_default();
    let trade_name = company.trade_name.unwrap_or_default();
    let password = user.password.unwrap_or_default();
    let hash = Passwords::hash_limited(password)
        .await
        .ok_or_else(|| ApiError::Internal("The password hash did not run".into()))?;
    let mut tx = Tx::begin(&state, &cnpj, Uuid::nil()).await?;
    let now = tx.now;
    company::Entity::insert(company::ActiveModel {
        id: Set(cnpj.clone()),
        created_at: Set(Some(now)),
        updated_at: Set(Some(now)),
        legal_name: Set(company.legal_name.unwrap_or_default()),
        trade_name: Set(trade_name.clone()),
        tax_regime: Set(tax_regime.clone()),
        state_registration: Set(company.state_registration),
        email: Set(company.email.map(|e| documents::normalize_email(&e))),
        phone: Set(company.phone),
        zip_code: Set(address.zip_code),
        street: Set(address.street),
        number: Set(address.number),
        complement: Set(address.complement),
        district: Set(address.district),
        city: Set(address.city),
        city_ibge_code: Set(address.city_ibge_code),
        state: Set(address.state),
        terms_version: Set(Some(TERMS_VERSION.into())),
        ..Default::default()
    })
    .exec_without_returning(tx.db())
    .await?;
    custom_user::Entity::insert(custom_user::ActiveModel {
        id: Set(user_id),
        created_at: Set(Some(now)),
        updated_at: Set(Some(now)),
        name: Set(name.clone()),
        email: Set(email.clone()),
        password_hash: Set(hash),
        phone: Set(user.phone),
        terms_accepted_at: Set(Some(now)),
        ..Default::default()
    })
    .exec_without_returning(tx.db())
    .await?;
    // The schema of the company, with its tables, in this transaction
    migrate::upgrade(tx.db(), &cnpj, 0).await?;
    tx.auditing = false;
    let owner = seeder::seed(&mut tx, &cnpj).await?;
    tx.auditing = true;
    members::create(&mut tx, user_id, vec![owner], vec![], true).await?;
    let payload = BTreeMap::from([
        ("name", name),
        ("company", trade_name),
        ("link", state.settings.web_url.clone()),
    ]);
    mail::enqueue(&mut tx, Some(&cnpj), &email, "welcome", payload).await?;
    tx.commit().await?;

    let mut tx = global(&state, user_id).await?;
    let user = user_by_id(tx.db(), user_id, false).await?;
    let (response, _) = issue(&mut tx, &user, &cnpj, None, &client).await?;
    tx.commit().await?;
    Ok(http::json_response(StatusCode::CREATED, response))
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct SigninRequest {
    email: Option<String>,
    password: Option<String>,
    tenant_id: Option<String>,
}

async fn signin(
    State(state): State<AppState>,
    client: Client,
    body: JsonBody,
) -> ApiResult<Response> {
    let request: SigninRequest = body.parse("request")?;
    let mut e = Errors::new();
    validation::text(&mut e, "email", &request.email, &[Rule::NotBlank]);
    validation::text(&mut e, "password", &request.password, &[Rule::NotBlank]);
    e.check()?;
    let password = request.password.unwrap_or_default();
    let email = documents::normalize_email(request.email.as_deref().unwrap_or(""));
    let now = ids::now();
    let found = user_by_email(&*state.db.global().await?, &email).await?;
    let Some(found) = found else {
        let password = password.clone();
        Passwords::match_dummy_limited(password).await;
        return Err(invalid_credentials().into());
    };
    if found.locked_until.is_some_and(|until| until > now) {
        return Err(Problem::unauthorized(
            "account_locked",
            "Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos.",
        )
        .into());
    }
    let (check, hash) = (password.clone(), found.password_hash.clone());
    let matches = Passwords::matches_limited(check, hash).await;
    let mut tx = global(&state, found.id).await?;
    let mut user = user_by_id(tx.db(), found.id, true).await?;
    if !matches {
        user.failed_login_count += 1;
        let (count, locked) = if user.failed_login_count >= MAX_FAILED_LOGINS {
            (0, Some(now + Duration::minutes(15)))
        } else {
            (user.failed_login_count, user.locked_until)
        };
        custom_user::Entity::update_many()
            .col_expr(custom_user::Column::FailedLoginCount, Expr::val(count))
            .col_expr(custom_user::Column::LockedUntil, Expr::val(locked))
            .filter(custom_user::Column::Id.eq(user.id))
            .exec(tx.db())
            .await?;
        tx.commit().await?;
        return Err(invalid_credentials().into());
    }
    if Passwords::needs_rehash(&user.password_hash) {
        let password = password.clone();
        user.password_hash = Passwords::hash_limited(password)
            .await
            .ok_or_else(|| ApiError::Internal("The password hash did not run".into()))?;
    }
    custom_user::Entity::update_many()
        .col_expr(
            custom_user::Column::PasswordHash,
            Expr::val(user.password_hash.clone()),
        )
        .col_expr(custom_user::Column::FailedLoginCount, Expr::val(0))
        .col_expr(
            custom_user::Column::LockedUntil,
            Expr::val(None::<DateTime<Utc>>),
        )
        .col_expr(custom_user::Column::LastLoginAt, Expr::val(now))
        .filter(custom_user::Column::Id.eq(user.id))
        .exec(tx.db())
        .await?;
    let company = choose_company(tx.db(), &user, request.tenant_id.as_deref()).await?;
    let (response, _) = issue(&mut tx, &user, &company, None, &client).await?;
    tx.commit().await?;
    Ok(http::ok(response))
}

// The asked company, else the last one used, else the first by trade name (02 §5.4)
async fn choose_company(
    conn: &DbConn,
    user: &UserRow,
    tenant_id: Option<&str>,
) -> ApiResult<String> {
    let ids: Vec<String> = companies(conn, user.id)
        .await?
        .into_iter()
        .map(|(id, _, _)| id)
        .collect();
    if ids.is_empty() {
        return Err(Problem::forbidden(
            "membership_inactive",
            "Este usuário não tem acesso a nenhuma empresa ativa.",
        )
        .into());
    }
    if let Some(tenant) = tenant_id {
        return if ids.iter().any(|id| id == tenant) {
            Ok(tenant.to_string())
        } else {
            Err(inactive().into())
        };
    }
    Ok(match &user.last_tenant_id {
        Some(last) if ids.contains(last) => last.clone(),
        _ => ids[0].clone(),
    })
}

// ---- refresh token rotation and sessions

// id, user, company, family, expiry, revocation
type RefreshRow = (
    Uuid,
    Uuid,
    String,
    Uuid,
    DateTime<Utc>,
    Option<DateTime<Utc>>,
);
// family, company, its name, start, last use, expiry, user agent, ip
type SessionRow = (
    Uuid,
    String,
    Option<String>,
    Option<DateTime<Utc>>,
    DateTime<Utc>,
    DateTime<Utc>,
    Option<String>,
    Option<String>,
);

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct RefreshRequest {
    refresh_token: Option<String>,
}

async fn refresh(
    State(state): State<AppState>,
    client: Client,
    body: JsonBody,
) -> ApiResult<Response> {
    let request: RefreshRequest = body.parse("request")?;
    let mut e = Errors::new();
    validation::text(
        &mut e,
        "refreshToken",
        &request.refresh_token,
        &[Rule::NotBlank],
    );
    e.check()?;
    let hash = opaque::hash(request.refresh_token.as_deref().unwrap_or(""));
    let mut tx = global(&state, Uuid::nil()).await?;
    let token: Option<RefreshRow> = refresh_token::Entity::find()
        .select_only()
        .columns([
            refresh_token::Column::Id,
            refresh_token::Column::UserId,
            refresh_token::Column::CompanyId,
            refresh_token::Column::FamilyId,
            refresh_token::Column::ExpiresAt,
            refresh_token::Column::RevokedAt,
        ])
        .filter(refresh_token::Column::TokenHash.eq(&hash))
        .lock_exclusive()
        .into_tuple()
        .one(tx.db())
        .await?;
    let Some((id, user_id, company_id, family, expires_at, revoked_at)) = token else {
        return Err(invalid_refresh_token().into());
    };
    if revoked_at.is_some() {
        // Reuse of a rotated token: it may have been stolen, so the session ends
        revoke_family(tx.db(), family).await?;
        tx.commit().await?;
        return Err(invalid_refresh_token().into());
    }
    if expires_at <= ids::now() {
        return Err(
            Problem::unauthorized("token_expired", "Sessão expirada. Entre de novo.").into(),
        );
    }
    refresh_token::Entity::update_many()
        .col_expr(refresh_token::Column::RevokedAt, now_sql())
        .filter(refresh_token::Column::Id.eq(id))
        .exec(tx.db())
        .await?;
    let user = user_by_id(tx.db(), user_id, false).await?;
    let (response, next) = issue(&mut tx, &user, &company_id, Some(family), &client).await?;
    refresh_token::Entity::update_many()
        .col_expr(refresh_token::Column::ReplacedBy, Expr::val(next))
        .filter(refresh_token::Column::Id.eq(id))
        .exec(tx.db())
        .await?;
    tx.commit().await?;
    Ok(http::ok(response))
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct SignoutRequest {
    refresh_token: Option<String>,
    all_devices: Option<bool>,
}

async fn signout(
    State(state): State<AppState>,
    caller: Caller,
    body: JsonBody,
) -> ApiResult<Response> {
    let request: SignoutRequest = body.parse_optional()?.unwrap_or_default();
    let tx = global(&state, caller.user_id).await?;
    if request.all_devices == Some(true) {
        revoke_user(tx.db(), caller.user_id, None).await?;
    } else {
        let mut family = caller.session_id;
        if let Some(token) = &request.refresh_token {
            let found: Option<(Uuid, Uuid)> = refresh_token::Entity::find()
                .select_only()
                .columns([
                    refresh_token::Column::UserId,
                    refresh_token::Column::FamilyId,
                ])
                .filter(refresh_token::Column::TokenHash.eq(opaque::hash(token)))
                .into_tuple()
                .one(tx.db())
                .await?;
            if let Some((user, id)) = found
                && user == caller.user_id
            {
                family = Some(id);
            }
        }
        if let Some(family) = family {
            revoke_family(tx.db(), family).await?;
        }
    }
    tx.commit().await?;
    Ok(http::no_content())
}

async fn sessions(State(state): State<AppState>, caller: Caller) -> ApiResult<Response> {
    let conn = state.db.global().await?;
    // With the start of the session: the first token of its family
    let rows: Vec<SessionRow> = refresh_token::Entity::find()
        .select_only()
        .column(refresh_token::Column::FamilyId)
        .column(refresh_token::Column::CompanyId)
        .column(company::Column::TradeName)
        .expr({
            let s = Alias::new("s");
            Expr::from(
                Query::select()
                    .expr(Expr::col((s.clone(), refresh_token::Column::CreatedAt)).min())
                    .from_as(refresh_token::Entity, s.clone())
                    .and_where(
                        Expr::col((s.clone(), refresh_token::Column::UserId))
                            .equals((refresh_token::Entity, refresh_token::Column::UserId)),
                    )
                    .and_where(
                        Expr::col((s, refresh_token::Column::FamilyId))
                            .equals((refresh_token::Entity, refresh_token::Column::FamilyId)),
                    )
                    .to_owned(),
            )
        })
        .column(refresh_token::Column::CreatedAt)
        .column(refresh_token::Column::ExpiresAt)
        .column(refresh_token::Column::UserAgent)
        .column(refresh_token::Column::Ip)
        .join(JoinType::LeftJoin, refresh_token::Relation::Company.def())
        .filter(refresh_token::Column::UserId.eq(caller.user_id))
        .filter(refresh_token::Column::RevokedAt.is_null())
        .filter(Expr::col(refresh_token::Column::ExpiresAt).gt(now_sql()))
        .order_by_desc(refresh_token::Column::CreatedAt)
        .into_tuple()
        .all(&*conn)
        .await?;
    let list = rows
        .into_iter()
        .map(
            |(family, company, name, started, last, expires, agent, ip)| {
                json!({
                    "familyId": family,
                    "companyId": company,
                    "companyName": name,
                    "startedAt": started.map(|s| instant(&s)),
                    "lastUsedAt": instant(&last),
                    "expiresAt": instant(&expires),
                    "userAgent": agent,
                    "ip": ip,
                    "current": Some(family) == caller.session_id,
                })
            },
        )
        .collect();
    Ok(http::ok(Value::Array(list)))
}

async fn end_session(
    State(state): State<AppState>,
    caller: Caller,
    Path(family): Path<String>,
) -> ApiResult<Response> {
    let family = http::path_id(&family)?;
    let tx = global(&state, caller.user_id).await?;
    let live = refresh_token::Entity::find()
        .filter(refresh_token::Column::UserId.eq(caller.user_id))
        .filter(refresh_token::Column::FamilyId.eq(family))
        .filter(refresh_token::Column::RevokedAt.is_null())
        .one(tx.db())
        .await?
        .is_some();
    if !live {
        return Err(Problem::not_found().into());
    }
    revoke_family(tx.db(), family).await?;
    tx.commit().await?;
    Ok(http::no_content())
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct SwitchRequest {
    tenant_id: Option<String>,
}

async fn switch_tenant(
    State(state): State<AppState>,
    caller: Caller,
    client: Client,
    body: JsonBody,
) -> ApiResult<Response> {
    let request: SwitchRequest = body.parse("request")?;
    let mut e = Errors::new();
    validation::text(&mut e, "tenantId", &request.tenant_id, &[Rule::NotBlank]);
    e.check()?;
    let mut tx = global(&state, caller.user_id).await?;
    let user = user_by_id(tx.db(), caller.user_id, false).await?;
    let (response, _) = issue(
        &mut tx,
        &user,
        request.tenant_id.as_deref().unwrap_or(""),
        None,
        &client,
    )
    .await?;
    if let Some(family) = caller.session_id {
        revoke_family(tx.db(), family).await?;
    }
    tx.commit().await?;
    Ok(http::ok(response))
}

// ---- passwords

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct ChangePasswordRequest {
    current_password: Option<String>,
    new_password: Option<String>,
}

async fn hash_password(password: String) -> ApiResult<String> {
    Passwords::hash_limited(password)
        .await
        .ok_or_else(|| ApiError::Internal("The password hash did not run".into()))
}

fn check_policy(field: &str, password: &str, email: &str) -> Result<(), Problem> {
    let errors = Passwords::policy_errors(Some(password), Some(email));
    if errors.is_empty() {
        Ok(())
    } else {
        Err(Problem::validation(BTreeMap::from([(
            field.to_string(),
            errors,
        )])))
    }
}

async fn change_password(
    State(state): State<AppState>,
    caller: Caller,
    body: JsonBody,
) -> ApiResult<Response> {
    let request: ChangePasswordRequest = body.parse("request")?;
    let mut e = Errors::new();
    validation::text(
        &mut e,
        "currentPassword",
        &request.current_password,
        &[Rule::NotNull],
    );
    validation::text(
        &mut e,
        "newPassword",
        &request.new_password,
        &[Rule::NotNull],
    );
    e.check()?;
    let (current, new) = (
        request.current_password.unwrap_or_default(),
        request.new_password.unwrap_or_default(),
    );
    let tx = global(&state, caller.user_id).await?;
    let user = user_by_id(tx.db(), caller.user_id, true).await?;
    let hash = user.password_hash.clone();
    if !Passwords::matches_limited(current, hash).await {
        return Err(Problem::field("currentPassword", "Senha atual incorreta.").into());
    }
    check_policy("newPassword", &new, &user.email)?;
    custom_user::Entity::update_many()
        .col_expr(
            custom_user::Column::PasswordHash,
            Expr::val(hash_password(new).await?),
        )
        .col_expr(custom_user::Column::PasswordChangedAt, now_sql())
        .col_expr(custom_user::Column::UpdatedAt, now_sql())
        .filter(custom_user::Column::Id.eq(user.id))
        .exec(tx.db())
        .await?;
    revoke_user(tx.db(), user.id, caller.session_id).await?;
    tx.commit().await?;
    Ok(http::no_content())
}

#[derive(Deserialize, Default)]
#[serde(default)]
struct RecoverRequest {
    email: Option<String>,
}

// Always accepted, so the answer does not tell whether the e-mail has an account
async fn recover_password(
    State(state): State<AppState>,
    client: Client,
    body: JsonBody,
) -> ApiResult<Response> {
    let request: RecoverRequest = body.parse("request")?;
    let mut e = Errors::new();
    validation::text(
        &mut e,
        "email",
        &request.email,
        &[Rule::NotBlank, Rule::Email],
    );
    e.check()?;
    let email = documents::normalize_email(request.email.as_deref().unwrap_or(""));
    let mut tx = global(&state, Uuid::nil()).await?;
    if let Some(user) = user_by_email(tx.db(), &email).await? {
        let token = opaque::generate();
        let minutes = state.settings.password_reset_ttl_minutes;
        password_reset_token::Entity::insert(password_reset_token::ActiveModel {
            id: Set(ids::new_id()),
            user_id: Set(user.id),
            token_hash: Set(opaque::hash(&token)),
            expires_at: Set(tx.now + Duration::minutes(minutes)),
            ip: Set(client.ip.clone()),
            created_at: Set(tx.now),
            ..Default::default()
        })
        .exec_without_returning(tx.db())
        .await?;
        let payload = BTreeMap::from([
            ("name", user.name.clone()),
            (
                "link",
                format!(
                    "{}/auth/change-password?token={token}",
                    state.settings.web_url
                ),
            ),
            ("minutes", minutes.to_string()),
        ]);
        mail::enqueue(&mut tx, None, &user.email, "reset_password", payload).await?;
    }
    tx.commit().await?;
    Ok(http::status(StatusCode::ACCEPTED))
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct ResetPasswordRequest {
    token: Option<String>,
    new_password: Option<String>,
}

// Ends every session: whoever had the old password is signed out
async fn reset_password(State(state): State<AppState>, body: JsonBody) -> ApiResult<Response> {
    let request: ResetPasswordRequest = body.parse("request")?;
    let mut e = Errors::new();
    validation::text(&mut e, "token", &request.token, &[Rule::NotBlank]);
    validation::text(
        &mut e,
        "newPassword",
        &request.new_password,
        &[Rule::NotNull],
    );
    e.check()?;
    let tx = global(&state, Uuid::nil()).await?;
    let reset: Option<(Uuid, Uuid)> = password_reset_token::Entity::find()
        .select_only()
        .columns([
            password_reset_token::Column::Id,
            password_reset_token::Column::UserId,
        ])
        .filter(
            password_reset_token::Column::TokenHash
                .eq(opaque::hash(request.token.as_deref().unwrap_or(""))),
        )
        .filter(password_reset_token::Column::UsedAt.is_null())
        .filter(Expr::col(password_reset_token::Column::ExpiresAt).gt(now_sql()))
        .lock_exclusive()
        .into_tuple()
        .one(tx.db())
        .await?;
    let (reset, user_id) =
        reset.ok_or_else(|| Problem::field("token", "Link inválido ou expirado."))?;
    let user = user_by_id(tx.db(), user_id, true).await?;
    let password = request.new_password.unwrap_or_default();
    check_policy("newPassword", &password, &user.email)?;
    custom_user::Entity::update_many()
        .col_expr(
            custom_user::Column::PasswordHash,
            Expr::val(hash_password(password).await?),
        )
        .col_expr(custom_user::Column::PasswordChangedAt, now_sql())
        .col_expr(custom_user::Column::FailedLoginCount, Expr::val(0))
        .col_expr(
            custom_user::Column::LockedUntil,
            Expr::val(None::<DateTime<Utc>>),
        )
        .col_expr(custom_user::Column::UpdatedAt, now_sql())
        .filter(custom_user::Column::Id.eq(user.id))
        .exec(tx.db())
        .await?;
    password_reset_token::Entity::update_many()
        .col_expr(password_reset_token::Column::UsedAt, now_sql())
        .filter(password_reset_token::Column::Id.eq(reset))
        .exec(tx.db())
        .await?;
    revoke_user(tx.db(), user.id, None).await?;
    tx.commit().await?;
    Ok(http::no_content())
}

// ---- profile

async fn me_response(state: &AppState, caller: &Caller) -> ApiResult<Value> {
    let company_id = caller.company()?;
    let membership = caller.membership_id.ok_or_else(|| {
        Problem::unauthorized("token_invalid", "Token de acesso inválido ou expirado.")
    })?;
    let access = state
        .accesses
        .load(&state.db, company_id, membership)
        .await?;
    let conn = state.db.global().await?;
    let user = user_by_id(&conn, caller.user_id, false).await?;
    let company = company_by_id(&conn, company_id)
        .await?
        .ok_or_else(inactive)?;
    let list = companies(&conn, caller.user_id).await?;
    Ok(json!({
        "user": user_view(state, &user),
        "company": company_view(state, &company),
        "roles": access.roles,
        "permissions": access.visible_permissions(),
        "stores": access.store_ids,
        "companies": companies_view(&list),
    }))
}

async fn me(State(state): State<AppState>, caller: Caller) -> ApiResult<Response> {
    Ok(http::ok(me_response(&state, &caller).await?))
}

#[derive(Deserialize, Default)]
#[serde(default)]
struct UpdateMeRequest {
    name: Option<String>,
    phone: Option<String>,
    locale: Option<String>,
}

async fn update_me(
    State(state): State<AppState>,
    caller: Caller,
    body: JsonBody,
) -> ApiResult<Response> {
    let request: UpdateMeRequest = body.parse("request")?;
    let mut e = Errors::new();
    validation::text(&mut e, "name", &request.name, &[Rule::NotBlank, max(255)]);
    validation::text(&mut e, "phone", &request.phone, &[max(30)]);
    validation::text(&mut e, "locale", &request.locale, &[max(10)]);
    e.check()?;
    let tx = state.db.global().await?;
    let mut update = custom_user::Entity::update_many()
        .col_expr(custom_user::Column::Name, Expr::val(request.name))
        .col_expr(custom_user::Column::Phone, Expr::val(request.phone))
        .col_expr(custom_user::Column::UpdatedAt, now_sql());
    if let Some(locale) = request.locale {
        update = update.col_expr(custom_user::Column::Locale, Expr::val(locale));
    }
    update
        .filter(custom_user::Column::Id.eq(caller.user_id))
        .exec(&*tx)
        .await?;
    tx.commit().await?;
    me(State(state), caller).await
}

// In users/{userId}/avatar: the user is global, so the key has no company prefix
async fn replace_avatar(state: &AppState, user_id: Uuid, bytes: Option<Vec<u8>>) -> ApiResult<()> {
    let db = state.db.clone();
    state
        .images
        .replace(
            &format!("users/{user_id}/avatar"),
            bytes,
            |key| async move {
                let tx = db.begin("").await?;
                let previous: Option<String> = custom_user::Entity::find_by_id(user_id)
                    .select_only()
                    .column(custom_user::Column::AvatarPath)
                    .lock_exclusive()
                    .into_tuple()
                    .one(&*tx)
                    .await?
                    .flatten();
                custom_user::Entity::update_many()
                    .col_expr(custom_user::Column::AvatarPath, Expr::val(key))
                    .col_expr(custom_user::Column::UpdatedAt, now_sql())
                    .filter(custom_user::Column::Id.eq(user_id))
                    .exec(&*tx)
                    .await?;
                tx.commit().await?;
                Ok(previous)
            },
        )
        .await
}

async fn put_avatar(
    State(state): State<AppState>,
    caller: Caller,
    Upload(bytes, _): Upload,
) -> ApiResult<Response> {
    state.images.check_size(bytes.len())?;
    replace_avatar(&state, caller.user_id, Some(bytes)).await?;
    me(State(state), caller).await
}

async fn delete_avatar(State(state): State<AppState>, caller: Caller) -> ApiResult<Response> {
    replace_avatar(&state, caller.user_id, None).await?;
    Ok(http::no_content())
}

// The company lives in the global tables: its logo is in {companyId}/company/logo
async fn replace_logo(state: &AppState, company_id: &str, bytes: Option<Vec<u8>>) -> ApiResult<()> {
    let db = state.db.clone();
    let id = company_id.to_string();
    state
        .images
        .replace(
            &format!("{company_id}/company/logo"),
            bytes,
            |key| async move {
                let tx = db.begin("").await?;
                let previous: Option<String> = company::Entity::find_by_id(id.clone())
                    .select_only()
                    .column(company::Column::LogoPath)
                    .lock_exclusive()
                    .into_tuple()
                    .one(&*tx)
                    .await?
                    .flatten();
                company::Entity::update_many()
                    .col_expr(company::Column::LogoPath, Expr::val(key))
                    .col_expr(company::Column::UpdatedAt, now_sql())
                    .filter(company::Column::Id.eq(id.clone()))
                    .exec(&*tx)
                    .await?;
                tx.commit().await?;
                Ok(previous)
            },
        )
        .await
}

async fn put_logo(
    State(state): State<AppState>,
    caller: Caller,
    Upload(bytes, _): Upload,
) -> ApiResult<Response> {
    caller.require(&state, "company.update").await?;
    state.images.check_size(bytes.len())?;
    let company_id = caller.company()?.to_string();
    replace_logo(&state, &company_id, Some(bytes)).await?;
    let company = company_by_id(&*state.db.global().await?, &company_id)
        .await?
        .ok_or_else(Problem::not_found)?;
    Ok(http::ok(company_view(&state, &company)))
}

async fn delete_logo(State(state): State<AppState>, caller: Caller) -> ApiResult<Response> {
    caller.require(&state, "company.update").await?;
    replace_logo(&state, caller.company()?, None).await?;
    Ok(http::no_content())
}

// ---- invitations (the public side; /v1/users/invitations creates them)

struct Pending {
    id: Uuid,
    company_id: String,
    email: String,
    role_ids: Vec<Uuid>,
    store_ids: Vec<Uuid>,
    expires_at: DateTime<Utc>,
}

type PendingRow = (Uuid, String, String, Vec<Uuid>, Vec<Uuid>, DateTime<Utc>);

async fn find_pending(conn: &DbConn, token: &str) -> ApiResult<Option<Pending>> {
    let row: Option<PendingRow> = invitation::Entity::find()
        .select_only()
        .columns([
            invitation::Column::Id,
            invitation::Column::CompanyId,
            invitation::Column::Email,
            invitation::Column::RoleIds,
            invitation::Column::StoreIds,
            invitation::Column::ExpiresAt,
        ])
        .filter(invitation::Column::TokenHash.eq(opaque::hash(token)))
        .filter(invitation::Column::Status.eq("pending"))
        .filter(Expr::col(invitation::Column::ExpiresAt).gt(now_sql()))
        .into_tuple()
        .one(conn)
        .await?;
    Ok(row.map(
        |(id, company_id, email, role_ids, store_ids, expires_at)| Pending {
            id,
            company_id,
            email,
            role_ids,
            store_ids,
            expires_at,
        },
    ))
}

async fn invitation(
    State(state): State<AppState>,
    Path(token): Path<String>,
) -> ApiResult<Response> {
    let conn = state.db.global().await?;
    let invitation = find_pending(&conn, &token)
        .await?
        .ok_or_else(Problem::not_found)?;
    let company = company_by_id(&conn, &invitation.company_id)
        .await?
        .ok_or_else(Problem::not_found)?;
    let has_account = user_by_email(&conn, &invitation.email).await?.is_some();
    Ok(http::ok(json!({
        "companyName": company.trade_name,
        "email": invitation.email,
        "hasAccount": has_account,
        "expiresAt": instant(&invitation.expires_at),
    })))
}

#[derive(Deserialize, Default)]
#[serde(default)]
struct AcceptRequest {
    name: Option<String>,
    password: Option<String>,
}

/// Without an account, name and password create one. With an account, the caller must be
/// signed in as that user or give its password.
async fn accept(
    State(state): State<AppState>,
    MaybeCaller(caller): MaybeCaller,
    client: Client,
    Path(token): Path<String>,
    body: JsonBody,
) -> ApiResult<Response> {
    let request: AcceptRequest = body.parse_optional()?.unwrap_or_default();
    let conn = state.db.global().await?;
    let invitation = find_pending(&conn, &token)
        .await?
        .ok_or_else(Problem::not_found)?;
    let existing = user_by_email(&conn, &invitation.email).await?;
    drop(conn);
    let signed_in = caller.as_ref().map(|c| c.user_id);
    let (user_id, new_hash) = match &existing {
        None => {
            let mut errors = Errors::new();
            if request.name.as_deref().is_none_or(|n| n.trim().is_empty()) {
                errors.add("name", "Informe o nome.");
            }
            for message in
                Passwords::policy_errors(request.password.as_deref(), Some(&invitation.email))
            {
                errors.add("password", message);
            }
            errors.check()?;
            (
                ids::new_id(),
                Some(hash_password(request.password.clone().unwrap_or_default()).await?),
            )
        }
        Some(user) => {
            if Some(user.id) != signed_in {
                let (password, hash) = (request.password.clone(), user.password_hash.clone());
                let matches = match password {
                    Some(password) => Passwords::matches_limited(password, hash).await,
                    None => false,
                };
                if !matches {
                    return Err(invalid_credentials().into());
                }
            }
            let member = user_company::Entity::find()
                .filter(user_company::Column::UserId.eq(user.id))
                .filter(user_company::Column::CompanyId.eq(&invitation.company_id))
                .one(&*state.db.global().await?)
                .await?
                .is_some();
            if member {
                return Err(
                    Problem::conflict("duplicate", "Você já faz parte desta empresa.").into(),
                );
            }
            (user.id, None)
        }
    };
    let mut tx = Tx::begin(
        &state,
        &invitation.company_id,
        signed_in.unwrap_or_default(),
    )
    .await?;
    if let Some(hash) = new_hash {
        custom_user::Entity::insert(custom_user::ActiveModel {
            id: Set(user_id),
            created_at: Set(Some(tx.now)),
            updated_at: Set(Some(tx.now)),
            name: Set(request.name.as_deref().unwrap_or("").trim().to_string()),
            email: Set(invitation.email.clone()),
            password_hash: Set(hash),
            ..Default::default()
        })
        .exec_without_returning(tx.db())
        .await?;
    }
    let status: String = invitation::Entity::find_by_id(invitation.id)
        .select_only()
        .column(invitation::Column::Status)
        .lock_exclusive()
        .into_tuple()
        .one(tx.db())
        .await?
        .unwrap_or_default();
    if status != "pending" {
        return Err(Problem::not_found().into());
    }
    invitation::Entity::update_many()
        .col_expr(invitation::Column::Status, Expr::val("accepted"))
        .col_expr(invitation::Column::AcceptedAt, Expr::val(tx.now))
        .col_expr(invitation::Column::AcceptedUserId, Expr::val(user_id))
        .filter(invitation::Column::Id.eq(invitation.id))
        .exec(tx.db())
        .await?;
    let roles = members::existing_roles(tx.db(), &invitation.role_ids).await?;
    let stores = members::existing_stores(tx.db(), &invitation.store_ids).await?;
    members::create(&mut tx, user_id, roles, stores, false).await?;
    tx.commit().await?;
    state.accesses.invalidate();

    let mut tx = global(&state, user_id).await?;
    let user = user_by_id(tx.db(), user_id, false).await?;
    let (response, _) = issue(&mut tx, &user, &invitation.company_id, None, &client).await?;
    tx.commit().await?;
    Ok(http::ok(response))
}

pub fn routes() -> Router<AppState> {
    Router::new()
        .route("/v1/auth/signup", post(signup))
        .route("/v1/auth/signin", post(signin))
        .route("/v1/auth/refresh", post(refresh))
        .route("/v1/auth/signout", post(signout))
        .route("/v1/auth/recover-password", post(recover_password))
        .route("/v1/auth/reset-password", post(reset_password))
        .route("/v1/auth/change-password", post(change_password))
        .route("/v1/auth/me", get(me).put(update_me))
        .route("/v1/auth/me/avatar", put(put_avatar).delete(delete_avatar))
        .route("/v1/auth/switch-tenant", post(switch_tenant))
        .route("/v1/auth/sessions", get(sessions))
        .route("/v1/auth/sessions/{family_id}", delete(end_session))
        .route("/v1/auth/invitations/{token}", get(invitation))
        .route("/v1/auth/invitations/{token}/accept", post(accept))
        .route(
            "/v1/companies/current/logo",
            put(put_logo).delete(delete_logo),
        )
}
