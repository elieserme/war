use std::sync::Arc;

use axum::{
    Json, Router,
    extract::{Path, Query, State},
    http::{HeaderMap, HeaderValue, StatusCode, header},
    response::{IntoResponse, Response},
    routing::{get, post},
};
use chrono::{DateTime, Utc};
use serde::{Deserialize, Serialize};
use serde_json::json;
use sqlx::{FromRow, PgPool};
use utoipa::{IntoParams, ToSchema};
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    audit::record_platform_audit,
    auth::{PlatformCaller, client_ip},
    error::{AppError, AppResult, ValidationErrors},
    ids::{is_valid_email, new_id, normalize_email, now_utc},
    mail::Mailer,
    pagination::{PageResponse, search_pattern},
};

const PLATFORM_CONTACTS_PREFIX: &str = "/v1/platform/contacts/";
const MAX_NAME: usize = 255;
const MAX_EMAIL: usize = 255;
const MAX_PHONE: usize = 40;
const MAX_SUBJECT: usize = 200;
const MAX_BODY: usize = 10_000;
const EXCERPT_SIZE: usize = 600;
const DEFAULT_REPLY_MAIL: &str = "info@decisao.net";

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SubmitContactRequest {
    pub name: Option<String>,
    pub email: Option<String>,
    pub phone: Option<String>,
    pub subject: Option<String>,
    pub message: Option<String>,
    pub locale: Option<String>,
    /// Honeypot field: bots that fill it receive a silent 201 without storing.
    pub website: Option<String>,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SubmitContactResponse {
    pub id: Uuid,
    pub number: i64,
}

#[derive(Debug, Deserialize, ToSchema)]
pub struct ContactReplyRequest {
    pub body: Option<String>,
}

#[derive(Debug, Deserialize, IntoParams)]
pub struct ListContactsQuery {
    pub page: Option<i64>,
    pub size: Option<i64>,
    pub status: Option<String>,
    pub q: Option<String>,
}

#[derive(Debug, Clone, FromRow)]
struct ContactRow {
    id: Uuid,
    number: i64,
    name: String,
    email: String,
    phone: Option<String>,
    subject: String,
    message: String,
    locale: String,
    status: String,
    ip: Option<String>,
    last_activity_at: DateTime<Utc>,
    replied_at: Option<DateTime<Utc>>,
    closed_at: Option<DateTime<Utc>>,
    created_at: DateTime<Utc>,
    reply_count: i64,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ContactSummary {
    pub id: Uuid,
    pub number: i64,
    pub name: String,
    pub email: String,
    pub phone: Option<String>,
    pub subject: String,
    pub locale: String,
    pub status: String,
    pub reply_count: i64,
    pub last_activity_at: DateTime<Utc>,
    pub replied_at: Option<DateTime<Utc>>,
    pub closed_at: Option<DateTime<Utc>>,
    pub created_at: DateTime<Utc>,
}

#[derive(Debug, Serialize, ToSchema, FromRow)]
#[serde(rename_all = "camelCase")]
pub struct ContactReplyView {
    pub id: Uuid,
    pub author_name: String,
    pub body: String,
    pub created_at: DateTime<Utc>,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ContactDetail {
    #[serde(flatten)]
    pub summary: ContactSummary,
    pub message: String,
    pub ip: Option<String>,
    pub replies: Vec<ContactReplyView>,
}

impl From<ContactRow> for ContactSummary {
    fn from(r: ContactRow) -> Self {
        Self {
            id: r.id,
            number: r.number,
            name: r.name,
            email: r.email,
            phone: r.phone,
            subject: r.subject,
            locale: r.locale,
            status: r.status,
            reply_count: r.reply_count,
            last_activity_at: r.last_activity_at,
            replied_at: r.replied_at,
            closed_at: r.closed_at,
            created_at: r.created_at,
        }
    }
}

pub fn routes() -> Router<Arc<AppState>> {
    Router::new()
        .route("/v1/contact", post(submit_contact))
        .route("/v1/platform/contacts", get(list_contacts))
        .route("/v1/platform/contacts/{id}", get(get_contact))
        .route("/v1/platform/contacts/{id}/replies", post(reply_contact))
        .route("/v1/platform/contacts/{id}/close", post(close_contact))
        .route("/v1/platform/contacts/{id}/reopen", post(reopen_contact))
}

fn trim_non_empty(s: Option<&str>) -> Option<String> {
    s.map(str::trim)
        .filter(|v| !v.is_empty())
        .map(ToOwned::to_owned)
}

fn excerpt(body: &str) -> String {
    let trimmed = body.trim();
    if trimmed.chars().count() > EXCERPT_SIZE {
        let cut: String = trimmed.chars().take(EXCERPT_SIZE).collect();
        format!("{cut}…")
    } else {
        trimmed.to_string()
    }
}

async fn load_detail(pool: &PgPool, id: Uuid) -> AppResult<Option<ContactDetail>> {
    let row: Option<ContactRow> = sqlx::query_as(
        r#"
        SELECT c.id, c.number, c.name, c.email, c.phone, c.subject, c.message, c.locale,
               c.status, c.ip, c.last_activity_at, c.replied_at, c.closed_at, c.created_at,
               (SELECT COUNT(*) FROM public.contact_reply r WHERE r.contact_id = c.id) AS reply_count
        FROM public.contact_message c
        WHERE c.id = $1
        "#,
    )
    .bind(id)
    .fetch_optional(pool)
    .await?;

    let Some(entry) = row else {
        return Ok(None);
    };
    let replies: Vec<ContactReplyView> = sqlx::query_as(
        r#"
        SELECT id, author_name, body, created_at
        FROM public.contact_reply
        WHERE contact_id = $1
        ORDER BY created_at, id
        "#,
    )
    .bind(entry.id)
    .fetch_all(pool)
    .await?;

    let message = entry.message.clone();
    let ip = entry.ip.clone();
    Ok(Some(ContactDetail {
        summary: entry.into(),
        message,
        ip,
        replies,
    }))
}

#[utoipa::path(
    post,
    path = "/v1/contact",
    tag = "contact",
    request_body = SubmitContactRequest,
    responses(
        (status = 201, description = "Contato registrado", body = SubmitContactResponse),
        (status = 422, description = "Dados inválidos")
    )
)]
pub async fn submit_contact(
    State(state): State<Arc<AppState>>,
    headers: HeaderMap,
    Json(req): Json<SubmitContactRequest>,
) -> AppResult<(StatusCode, Json<SubmitContactResponse>)> {
    if req.website.as_deref().is_some_and(|w| !w.trim().is_empty()) {
        return Ok((
            StatusCode::CREATED,
            Json(SubmitContactResponse {
                id: new_id(),
                number: 0,
            }),
        ));
    }

    let mut errs = ValidationErrors::new();
    let name = trim_non_empty(req.name.as_deref());
    match &name {
        None => errs.add("name", "obrigatório"),
        Some(v) if v.chars().count() > MAX_NAME => {
            errs.add("name", format!("deve ter no máximo {MAX_NAME} caracteres"))
        }
        _ => {}
    }
    let email_raw = trim_non_empty(req.email.as_deref());
    match &email_raw {
        None => errs.add("email", "obrigatório"),
        Some(v) => {
            if !is_valid_email(v) {
                errs.add("email", "e-mail inválido");
            }
            if v.chars().count() > MAX_EMAIL {
                errs.add("email", format!("deve ter no máximo {MAX_EMAIL} caracteres"));
            }
        }
    }
    let phone = trim_non_empty(req.phone.as_deref());
    if let Some(p) = &phone {
        if p.chars().count() > MAX_PHONE {
            errs.add("phone", format!("deve ter no máximo {MAX_PHONE} caracteres"));
        }
    }
    let subject = trim_non_empty(req.subject.as_deref());
    match &subject {
        None => errs.add("subject", "obrigatório"),
        Some(v) if v.chars().count() > MAX_SUBJECT => {
            errs.add("subject", format!("deve ter no máximo {MAX_SUBJECT} caracteres"))
        }
        _ => {}
    }
    let message = trim_non_empty(req.message.as_deref());
    match &message {
        None => errs.add("message", "obrigatório"),
        Some(v) if v.chars().count() > MAX_BODY => {
            errs.add("message", format!("deve ter no máximo {MAX_BODY} caracteres"))
        }
        _ => {}
    }
    let locale = match trim_non_empty(req.locale.as_deref()) {
        None => "pt-br".to_string(),
        Some(loc) => {
            let low = loc.to_ascii_lowercase();
            if !matches!(low.as_str(), "pt-br" | "en" | "es") {
                errs.add("locale", "deve ser pt-br, en ou es");
            }
            low
        }
    };
    errs.check()?;

    let name = name.unwrap();
    let email = normalize_email(&email_raw.unwrap());
    let subject = subject.unwrap();
    let message = message.unwrap();
    let ip = client_ip(&headers);
    let id = new_id();
    let now = now_utc();

    let mut tx = state.db.begin().await?;
    let number: i64 = sqlx::query_scalar(
        r#"
        INSERT INTO public.contact_message (id, name, email, phone, subject, message, locale, status, ip, last_activity_at, created_at)
        VALUES ($1, $2, $3, $4, $5, $6, $7, 'open', $8, $9, $9)
        RETURNING number
        "#,
    )
    .bind(id)
    .bind(&name)
    .bind(&email)
    .bind(&phone)
    .bind(&subject)
    .bind(&message)
    .bind(&locale)
    .bind(&ip)
    .bind(now)
    .fetch_one(&mut *tx)
    .await?;

    if !state.settings.support_email.is_empty() {
        let link = format!(
            "{}/contacts/{id}",
            state.settings.admin_url.trim_end_matches('/')
        );
        let payload = json!({
            "number": number.to_string(),
            "sender": name,
            "email": email,
            "phone": phone.clone().unwrap_or_default(),
            "subject": subject,
            "excerpt": excerpt(&message),
            "link": link,
        });
        Mailer::enqueue(
            &mut *tx,
            None,
            &state.settings.support_email,
            "contact_received",
            &payload,
        )
        .await?;
    }

    tx.commit().await?;
    Ok((StatusCode::CREATED, Json(SubmitContactResponse { id, number })))
}

#[utoipa::path(
    get,
    path = "/v1/platform/contacts",
    tag = "platform",
    security(("platformAuth" = [])),
    params(ListContactsQuery),
    responses((status = 200, description = "Lista paginada de contatos", body = [ContactSummary]))
)]
pub async fn list_contacts(
    caller: PlatformCaller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<ListContactsQuery>,
) -> AppResult<PageResponse<ContactSummary>> {
    caller.require_operator()?;
    let page = query.page.unwrap_or(0);
    let size = query.size.unwrap_or(20);
    if page < 0 {
        return Err(AppError::bad_request("O parâmetro 'page' deve ser >= 0."));
    }
    if size <= 0 {
        return Err(AppError::bad_request("O parâmetro 'size' deve ser > 0."));
    }
    let size = size.min(crate::core::pagination::MAX_PAGE_SIZE);
    let status = query.status.unwrap_or_default().trim().to_string();
    let q = query.q.unwrap_or_default().trim().to_string();
    let pattern = search_pattern(&q);

    let total: i64 = sqlx::query_scalar(
        r#"
        SELECT COUNT(*)
        FROM public.contact_message c
        WHERE ($1 = '' OR c.status = $1 OR ($1 = 'active' AND c.status <> 'closed'))
          AND ($2 = '' OR c.name ILIKE $3 OR c.email ILIKE $3 OR COALESCE(c.phone, '') ILIKE $3
               OR c.subject ILIKE $3 OR c.message ILIKE $3 OR c.number::text = $2)
        "#,
    )
    .bind(&status)
    .bind(&q)
    .bind(&pattern)
    .fetch_one(&state.db)
    .await?;

    let rows: Vec<ContactRow> = sqlx::query_as(
        r#"
        SELECT c.id, c.number, c.name, c.email, c.phone, c.subject, c.message, c.locale,
               c.status, c.ip, c.last_activity_at, c.replied_at, c.closed_at, c.created_at,
               (SELECT COUNT(*) FROM public.contact_reply r WHERE r.contact_id = c.id) AS reply_count
        FROM public.contact_message c
        WHERE ($1 = '' OR c.status = $1 OR ($1 = 'active' AND c.status <> 'closed'))
          AND ($2 = '' OR c.name ILIKE $3 OR c.email ILIKE $3 OR COALESCE(c.phone, '') ILIKE $3
               OR c.subject ILIKE $3 OR c.message ILIKE $3 OR c.number::text = $2)
        ORDER BY c.last_activity_at DESC, c.number DESC
        LIMIT $4 OFFSET $5
        "#,
    )
    .bind(&status)
    .bind(&q)
    .bind(&pattern)
    .bind(size)
    .bind(page * size)
    .fetch_all(&state.db)
    .await?;

    Ok(PageResponse {
        items: rows.into_iter().map(Into::into).collect(),
        page,
        size,
        total,
        base_path: "/v1/platform/contacts".to_string(),
    })
}

#[utoipa::path(
    get,
    path = "/v1/platform/contacts/{id}",
    tag = "platform",
    security(("platformAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do contato")),
    responses(
        (status = 200, description = "Detalhe do contato", body = ContactDetail),
        (status = 404, description = "Não encontrado")
    )
)]
pub async fn get_contact(
    caller: PlatformCaller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<ContactDetail>> {
    caller.require_operator()?;
    let detail = load_detail(&state.db, id)
        .await?
        .ok_or_else(AppError::not_found)?;
    Ok(Json(detail))
}

#[utoipa::path(
    post,
    path = "/v1/platform/contacts/{id}/replies",
    tag = "platform",
    security(("platformAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do contato")),
    request_body = ContactReplyRequest,
    responses(
        (status = 201, description = "Resposta enviada", body = ContactDetail),
        (status = 404, description = "Não encontrado")
    )
)]
pub async fn reply_contact(
    caller: PlatformCaller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
    Json(req): Json<ContactReplyRequest>,
) -> AppResult<Response> {
    caller.require_operator()?;
    let mut errs = ValidationErrors::new();
    let body = trim_non_empty(req.body.as_deref());
    match &body {
        None => errs.add("body", "obrigatório"),
        Some(v) if v.chars().count() > MAX_BODY => {
            errs.add("body", format!("deve ter no máximo {MAX_BODY} caracteres"))
        }
        _ => {}
    }
    errs.check()?;
    let reply_body = body.unwrap();

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let locked: Option<(i64, String, String, String)> = sqlx::query_as(
        "SELECT number, name, email, subject FROM public.contact_message WHERE id = $1 FOR UPDATE",
    )
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;
    let Some((number, contact_name, contact_email, subject)) = locked else {
        return Err(AppError::not_found());
    };

    let author_name: String =
        sqlx::query_scalar("SELECT name FROM public.platform_account WHERE id = $1")
            .bind(caller.account_id)
            .fetch_one(&mut *tx)
            .await?;

    sqlx::query(
        r#"
        INSERT INTO public.contact_reply (id, contact_id, account_id, author_name, body, created_at)
        VALUES ($1, $2, $3, $4, $5, $6)
        "#,
    )
    .bind(new_id())
    .bind(id)
    .bind(caller.account_id)
    .bind(&author_name)
    .bind(&reply_body)
    .bind(now)
    .execute(&mut *tx)
    .await?;

    sqlx::query(
        r#"
        UPDATE public.contact_message
        SET status = 'replied', replied_at = $2, last_activity_at = $2,
            closed_at = NULL, closed_by = NULL, updated_at = $2
        WHERE id = $1
        "#,
    )
    .bind(id)
    .bind(now)
    .execute(&mut *tx)
    .await?;

    let reply_email = if state.settings.support_email.trim().is_empty() {
        DEFAULT_REPLY_MAIL.to_string()
    } else {
        state.settings.support_email.trim().to_string()
    };
    let payload = json!({
        "number": number.to_string(),
        "name": contact_name,
        "subject": subject,
        "author": author_name,
        "reply": reply_body,
        "replyEmail": reply_email,
    });
    Mailer::enqueue(&mut *tx, None, &contact_email, "contact_reply", &payload).await?;

    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "contact.replied",
        "contact_message",
        &id.to_string(),
        &json!({ "number": number, "email": contact_email }),
    )
    .await?;

    tx.commit().await?;

    let detail = load_detail(&state.db, id)
        .await?
        .ok_or_else(AppError::not_found)?;
    let mut res = (StatusCode::CREATED, Json(detail)).into_response();
    if let Ok(loc) = HeaderValue::from_str(&format!("{PLATFORM_CONTACTS_PREFIX}{id}")) {
        res.headers_mut().insert(header::LOCATION, loc);
    }
    Ok(res)
}

#[utoipa::path(
    post,
    path = "/v1/platform/contacts/{id}/close",
    tag = "platform",
    security(("platformAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do contato")),
    responses(
        (status = 200, description = "Contato encerrado", body = ContactDetail),
        (status = 409, description = "Contato já encerrado")
    )
)]
pub async fn close_contact(
    caller: PlatformCaller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<ContactDetail>> {
    caller.require_operator()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let locked: Option<(i64, String, String)> = sqlx::query_as(
        "SELECT number, email, status FROM public.contact_message WHERE id = $1 FOR UPDATE",
    )
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;
    let Some((number, email, status)) = locked else {
        return Err(AppError::not_found());
    };
    if status == "closed" {
        return Err(AppError::conflict(
            "contact_closed",
            "O contato já está encerrado.",
        ));
    }

    sqlx::query(
        r#"
        UPDATE public.contact_message
        SET status = 'closed', closed_at = $2, closed_by = $3, updated_at = $2
        WHERE id = $1
        "#,
    )
    .bind(id)
    .bind(now)
    .bind(caller.account_id)
    .execute(&mut *tx)
    .await?;

    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "contact.closed",
        "contact_message",
        &id.to_string(),
        &json!({ "number": number, "email": email }),
    )
    .await?;

    tx.commit().await?;
    let detail = load_detail(&state.db, id)
        .await?
        .ok_or_else(AppError::not_found)?;
    Ok(Json(detail))
}

#[utoipa::path(
    post,
    path = "/v1/platform/contacts/{id}/reopen",
    tag = "platform",
    security(("platformAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do contato")),
    responses(
        (status = 200, description = "Contato reaberto", body = ContactDetail),
        (status = 409, description = "Contato não está encerrado")
    )
)]
pub async fn reopen_contact(
    caller: PlatformCaller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<ContactDetail>> {
    caller.require_operator()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let locked: Option<(i64, String, String, Option<DateTime<Utc>>)> = sqlx::query_as(
        "SELECT number, email, status, replied_at FROM public.contact_message WHERE id = $1 FOR UPDATE",
    )
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;
    let Some((number, email, status, replied_at)) = locked else {
        return Err(AppError::not_found());
    };
    if status != "closed" {
        return Err(AppError::conflict(
            "contact_not_closed",
            "O contato não está encerrado.",
        ));
    }

    let next_status = if replied_at.is_some() { "replied" } else { "open" };
    sqlx::query(
        r#"
        UPDATE public.contact_message
        SET status = $2, closed_at = NULL, closed_by = NULL, updated_at = $3
        WHERE id = $1
        "#,
    )
    .bind(id)
    .bind(next_status)
    .bind(now)
    .execute(&mut *tx)
    .await?;

    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "contact.reopened",
        "contact_message",
        &id.to_string(),
        &json!({ "number": number, "email": email }),
    )
    .await?;

    tx.commit().await?;
    let detail = load_detail(&state.db, id)
        .await?
        .ok_or_else(AppError::not_found)?;
    Ok(Json(detail))
}
