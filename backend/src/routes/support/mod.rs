use std::collections::HashMap;
use std::sync::Arc;

use axum::{
    Json, Router,
    extract::{FromRequest, Multipart, Path, Query, Request, State},
    http::{HeaderValue, StatusCode, header},
    response::{IntoResponse, Response},
    routing::{get, post},
};
use chrono::{DateTime, Duration, Utc};
use serde::{Deserialize, Serialize};
use serde_json::json;
use sqlx::{FromRow, PgConnection, Postgres, Transaction};
use utoipa::{IntoParams, ToSchema};
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    audit::record_platform_audit,
    auth::{Caller, PlatformCaller},
    error::{AppError, AppResult, ValidationErrors},
    ids::{new_id, now_utc},
    mail::Mailer,
    pagination::{PageQuery, PageResponse, search_pattern},
    storage::is_supported_image,
};

pub const MANAGE: &str = "support.manage";
pub const REOPEN_DAYS: i64 = 7;
const MAX_SUBJECT: usize = 200;
const MAX_BODY: usize = 10_000;
const MAX_FILES: usize = 5;
const EXCERPT_SIZE: usize = 600;

pub fn router() -> Router<Arc<AppState>> {
    Router::new()
        .route("/v1/support/tickets", get(list_company_tickets).post(open_company_ticket))
        .route("/v1/support/tickets/{id}", get(get_company_ticket))
        .route("/v1/support/tickets/{id}/messages", post(reply_company_ticket))
        .route(
            "/v1/platform/support/tickets",
            get(list_platform_tickets).post(open_platform_ticket),
        )
        .route("/v1/platform/support/tickets/{id}", get(get_platform_ticket))
        .route(
            "/v1/platform/support/tickets/{id}/messages",
            post(reply_platform_ticket),
        )
        .route("/v1/platform/support/tickets/{id}/close", post(close_platform_ticket))
}

fn category_label(cat: &str) -> Option<&'static str> {
    match cat {
        "question" => Some("Dúvida"),
        "problem" => Some("Problema"),
        "billing" => Some("Cobrança"),
        "suggestion" => Some("Sugestão"),
        _ => None,
    }
}

// ---------------------------------------------------------------------------
// Views & Query params
// ---------------------------------------------------------------------------

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SupportUserRef {
    pub id: Uuid,
    pub name: Option<String>,
    pub email: Option<String>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SupportAttachmentView {
    pub id: Uuid,
    pub file_name: String,
    pub content_type: String,
    pub size: i32,
    pub url: String,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SupportMessageView {
    pub id: Uuid,
    pub author: String,
    pub author_name: String,
    pub body: String,
    pub created_at: DateTime<Utc>,
    pub attachments: Vec<SupportAttachmentView>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SupportTicketView {
    pub id: Uuid,
    pub number: i64,
    pub company_id: String,
    pub company_name: String,
    pub user: Option<SupportUserRef>,
    pub subject: String,
    pub category: String,
    pub status: String,
    pub opened_by: String,
    pub last_message_at: DateTime<Utc>,
    pub last_author: Option<String>,
    pub message_count: i64,
    pub created_at: DateTime<Utc>,
    pub closed_at: Option<DateTime<Utc>>,
    pub reopen_until: Option<DateTime<Utc>>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub messages: Option<Vec<SupportMessageView>>,
}

#[derive(Debug, FromRow)]
struct TicketRow {
    id: Uuid,
    number: i64,
    company_id: String,
    company_name: String,
    user_id: Option<Uuid>,
    user_name: Option<String>,
    user_email: Option<String>,
    subject: String,
    category: String,
    status: String,
    opened_by: String,
    last_message_at: DateTime<Utc>,
    created_at: DateTime<Utc>,
    closed_at: Option<DateTime<Utc>>,
    message_count: i64,
    last_author: Option<String>,
}

const TICKET_SELECT: &str = r#"
    SELECT t.id, t.number, t.company_id, c.trade_name AS company_name,
           t.user_id, u.name AS user_name, u.email AS user_email,
           t.subject, t.category, t.status, t.opened_by,
           t.last_message_at, t.created_at, t.closed_at,
           (SELECT COUNT(*) FROM public.support_message m WHERE m.ticket_id = t.id) AS message_count,
           (SELECT m.author FROM public.support_message m WHERE m.ticket_id = t.id ORDER BY m.created_at DESC, m.id DESC LIMIT 1) AS last_author
    FROM public.support_ticket t
    JOIN public.company c ON c.id = t.company_id
    LEFT JOIN public.custom_user u ON u.id = t.user_id
"#;

impl TicketRow {
    fn reopen_until(&self) -> Option<DateTime<Utc>> {
        self.closed_at.map(|c| c + Duration::days(REOPEN_DAYS))
    }

    fn into_view(self, messages: Option<Vec<SupportMessageView>>) -> SupportTicketView {
        let reopen_until = self.reopen_until();
        let user = self.user_id.map(|id| SupportUserRef {
            id,
            name: self.user_name,
            email: self.user_email,
        });
        SupportTicketView {
            id: self.id,
            number: self.number,
            company_id: self.company_id,
            company_name: self.company_name,
            user,
            subject: self.subject,
            category: self.category,
            status: self.status,
            opened_by: self.opened_by,
            last_message_at: self.last_message_at,
            last_author: self.last_author,
            message_count: self.message_count,
            created_at: self.created_at,
            closed_at: self.closed_at,
            reopen_until,
            messages,
        }
    }
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct CompanyTicketsQuery {
    pub page: Option<i64>,
    pub size: Option<i64>,
    pub status: Option<String>,
    pub q: Option<String>,
    pub mine: Option<bool>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct PlatformTicketsQuery {
    pub page: Option<i64>,
    pub size: Option<i64>,
    pub status: Option<String>,
    pub company_id: Option<String>,
    pub category: Option<String>,
    pub q: Option<String>,
}

// ---------------------------------------------------------------------------
// Incoming message parser (JSON or multipart with up to 5 files)
// ---------------------------------------------------------------------------

struct UploadedFile {
    file_name: String,
    data: Vec<u8>,
}

struct ParsedMessage {
    company_id: String,
    user_id: Option<Uuid>,
    subject: String,
    category: String,
    body: String,
    files: Vec<UploadedFile>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct JsonMessageBody {
    company_id: Option<String>,
    user_id: Option<Uuid>,
    subject: Option<String>,
    category: Option<String>,
    body: Option<String>,
}

async fn read_message_payload(state: &Arc<AppState>, req: Request) -> AppResult<ParsedMessage> {
    let ct = req
        .headers()
        .get(header::CONTENT_TYPE)
        .and_then(|v| v.to_str().ok())
        .unwrap_or("")
        .to_lowercase();

    if ct.starts_with("multipart/form-data") {
        let mut mp = Multipart::from_request(req, state)
            .await
            .map_err(|_| AppError::bad_request("Upload multipart inválido."))?;
        let mut fields: HashMap<String, String> = HashMap::new();
        let mut files: Vec<UploadedFile> = Vec::new();
        while let Some(field) = mp
            .next_field()
            .await
            .map_err(|_| AppError::bad_request("Upload multipart inválido."))?
        {
            let name = field.name().map(ToOwned::to_owned).unwrap_or_default();
            let file_name = field.file_name().map(ToOwned::to_owned);
            if file_name.is_some() || name == "files" || name == "file" {
                let data = field
                    .bytes()
                    .await
                    .map_err(|_| AppError::bad_request("Não foi possível ler o arquivo."))?
                    .to_vec();
                files.push(UploadedFile {
                    file_name: file_name.unwrap_or_else(|| "anexo".to_string()),
                    data,
                });
            } else if let Ok(txt) = field.text().await {
                fields.insert(name, txt);
            }
        }
        let user_id = fields
            .get("userId")
            .map(|s| s.trim())
            .filter(|s| !s.is_empty())
            .map(|s| {
                Uuid::parse_str(s).map_err(|_| AppError::invalid("userId", "UUID inválido."))
            })
            .transpose()?;
        return Ok(ParsedMessage {
            company_id: fields
                .get("companyId")
                .map(|s| s.trim().to_uppercase())
                .unwrap_or_default(),
            user_id,
            subject: fields.get("subject").cloned().unwrap_or_default(),
            category: fields.get("category").cloned().unwrap_or_default(),
            body: fields.get("body").cloned().unwrap_or_default(),
            files,
        });
    }

    let Json(j) = Json::<JsonMessageBody>::from_request(req, state)
        .await
        .map_err(|_| AppError::bad_request("Corpo JSON inválido."))?;
    Ok(ParsedMessage {
        company_id: j
            .company_id
            .as_deref()
            .map(|s| s.trim().to_uppercase())
            .unwrap_or_default(),
        user_id: j.user_id,
        subject: j.subject.unwrap_or_default(),
        category: j.category.unwrap_or_default(),
        body: j.body.unwrap_or_default(),
        files: Vec::new(),
    })
}

fn validate_message(m: &ParsedMessage, opening: bool) -> AppResult<()> {
    let mut errs = ValidationErrors::default();
    if opening {
        let s = m.subject.trim();
        if s.is_empty() || s.chars().count() > MAX_SUBJECT {
            errs.add(
                "subject",
                format!("Informe o assunto (até {MAX_SUBJECT} caracteres)."),
            );
        }
        if category_label(&m.category).is_none() {
            errs.add("category", "deve ser question, problem, billing ou suggestion");
        }
    }
    let b = m.body.trim();
    if b.is_empty() || b.chars().count() > MAX_BODY {
        errs.add(
            "body",
            format!("Informe a mensagem (até {MAX_BODY} caracteres)."),
        );
    }
    if m.files.len() > MAX_FILES {
        errs.add("files", format!("envie no máximo {MAX_FILES} arquivos"));
    }
    errs.check()
}

struct StoredSupportFile {
    id: Uuid,
    file_name: String,
    content_type: String,
    size_bytes: i32,
    storage_key: String,
}

async fn store_files(
    state: &AppState,
    company_id: &str,
    ticket_id: Uuid,
    files: &[UploadedFile],
) -> AppResult<Vec<StoredSupportFile>> {
    let mut stored = Vec::with_capacity(files.len());
    for f in files {
        if let Err(err) = state.images.check_size(f.data.len()) {
            cleanup_files(state, &stored).await;
            return Err(err);
        }
        let is_img = is_supported_image(&f.data);
        let is_pdf = f.data.starts_with(b"%PDF-");
        if !is_img && !is_pdf {
            cleanup_files(state, &stored).await;
            return Err(AppError::unsupported_media_type(
                "Envie uma imagem (JPEG, PNG ou WebP) ou um PDF.",
            ));
        }
        let id = new_id();
        let clean_name: String = f
            .file_name
            .rsplit(['/', '\\'])
            .next()
            .unwrap_or("anexo")
            .trim()
            .chars()
            .take(255)
            .collect();
        let prefix = format!("{company_id}/support/{ticket_id}");
        if is_img {
            match state.images.upload_image_detailed(&prefix, f.data.clone()).await {
                Ok(up) => stored.push(StoredSupportFile {
                    id,
                    file_name: if clean_name.is_empty() {
                        "imagem.jpg".into()
                    } else {
                        clean_name
                    },
                    content_type: up.content_type.to_string(),
                    size_bytes: up.size_bytes as i32,
                    storage_key: up.key,
                }),
                Err(err) => {
                    cleanup_files(state, &stored).await;
                    return Err(err);
                }
            }
        } else {
            let key = format!("{prefix}/{id}.pdf");
            if let Err(_) = state
                .images
                .storage
                .put(&key, f.data.clone(), "application/pdf", "private, max-age=86400")
                .await
            {
                cleanup_files(state, &stored).await;
                return Err(AppError::unavailable(
                    "Não foi possível guardar o arquivo. Tente de novo.",
                ));
            }
            stored.push(StoredSupportFile {
                id,
                file_name: if clean_name.is_empty() {
                    "documento.pdf".into()
                } else {
                    clean_name
                },
                content_type: "application/pdf".to_string(),
                size_bytes: f.data.len() as i32,
                storage_key: key,
            });
        }
    }
    Ok(stored)
}

async fn cleanup_files(state: &AppState, files: &[StoredSupportFile]) {
    for f in files {
        if f.content_type == "application/pdf" {
            state.images.delete_single(&f.storage_key).await;
        } else {
            state.images.delete(&f.storage_key).await;
        }
    }
}

async fn load_ticket(
    conn: &mut PgConnection,
    id: Uuid,
    company_id: Option<&str>,
) -> AppResult<Option<TicketRow>> {
    let sql = format!("{TICKET_SELECT} WHERE t.id = $1 AND ($2 = '' OR t.company_id = $2)");
    let row = sqlx::query_as(&sql)
        .bind(id)
        .bind(company_id.unwrap_or(""))
        .fetch_optional(conn)
        .await?;
    Ok(row)
}

async fn hydrate_ticket_detail(
    state: &AppState,
    ticket: TicketRow,
) -> AppResult<SupportTicketView> {
    let msg_rows: Vec<(Uuid, String, String, String, DateTime<Utc>)> = sqlx::query_as(
        r#"
        SELECT id, author, author_name, body, created_at
        FROM public.support_message
        WHERE ticket_id = $1
        ORDER BY created_at, id
        "#,
    )
    .bind(ticket.id)
    .fetch_all(&state.db)
    .await?;

    let att_rows: Vec<(Uuid, Uuid, String, String, i32, String)> = sqlx::query_as(
        r#"
        SELECT a.message_id, a.id, a.file_name, a.content_type, a.size_bytes, a.storage_key
        FROM public.support_attachment a
        JOIN public.support_message m ON m.id = a.message_id
        WHERE m.ticket_id = $1
        ORDER BY a.created_at, a.id
        "#,
    )
    .bind(ticket.id)
    .fetch_all(&state.db)
    .await?;

    let mut att_map: HashMap<Uuid, Vec<SupportAttachmentView>> = HashMap::new();
    for (mid, id, file_name, content_type, size, key) in att_rows {
        att_map
            .entry(mid)
            .or_default()
            .push(SupportAttachmentView {
                id,
                file_name,
                content_type,
                size,
                url: state.images.presigned(&key),
            });
    }

    let messages = msg_rows
        .into_iter()
        .map(|(id, author, author_name, body, created_at)| SupportMessageView {
            id,
            author,
            author_name,
            body,
            created_at,
            attachments: att_map.remove(&id).unwrap_or_default(),
        })
        .collect();

    Ok(ticket.into_view(Some(messages)))
}

#[allow(clippy::too_many_arguments)]
async fn insert_message(
    tx: &mut Transaction<'_, Postgres>,
    ticket_id: Uuid,
    author: &str,
    user_id: Option<Uuid>,
    account_id: Option<Uuid>,
    author_name: &str,
    body: &str,
    files: &[StoredSupportFile],
    now: DateTime<Utc>,
) -> AppResult<()> {
    let msg_id = new_id();
    sqlx::query(
        r#"
        INSERT INTO public.support_message (
            id, ticket_id, author, user_id, account_id, author_name, body, created_at
        )
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
        "#,
    )
    .bind(msg_id)
    .bind(ticket_id)
    .bind(author)
    .bind(user_id)
    .bind(account_id)
    .bind(author_name)
    .bind(body.trim())
    .bind(now)
    .execute(&mut **tx)
    .await?;

    for f in files {
        sqlx::query(
            r#"
            INSERT INTO public.support_attachment (
                id, message_id, file_name, content_type, size_bytes, storage_key, created_at
            )
            VALUES ($1, $2, $3, $4, $5, $6, $7)
            "#,
        )
        .bind(f.id)
        .bind(msg_id)
        .bind(&f.file_name)
        .bind(&f.content_type)
        .bind(f.size_bytes)
        .bind(&f.storage_key)
        .bind(now)
        .execute(&mut **tx)
        .await?;
    }
    Ok(())
}

fn excerpt_of(body: &str) -> String {
    let trimmed = body.trim();
    if trimmed.chars().count() > EXCERPT_SIZE {
        let mut s: String = trimmed.chars().take(EXCERPT_SIZE).collect();
        s.push('…');
        s
    } else {
        trimmed.to_string()
    }
}

async fn notify_team(
    tx: &mut Transaction<'_, Postgres>,
    state: &AppState,
    t: &TicketRow,
    template: &str,
    author: &str,
    body: &str,
) -> AppResult<()> {
    if state.settings.support_email.trim().is_empty() {
        return Ok(());
    }
    let payload = json!({
        "number": t.number.to_string(),
        "company": t.company_name,
        "subject": t.subject,
        "category": category_label(&t.category).unwrap_or(&t.category),
        "excerpt": excerpt_of(body),
        "author": author,
        "link": format!("{}/support/{}", state.settings.admin_url.trim_end_matches('/'), t.id),
    });
    Mailer::enqueue(
        &mut **tx,
        Some(&t.company_id),
        &state.settings.support_email,
        template,
        &payload,
    )
    .await?;
    Ok(())
}

async fn notify_user(
    tx: &mut Transaction<'_, Postgres>,
    state: &AppState,
    t: &TicketRow,
    template: &str,
    body: &str,
) -> AppResult<()> {
    let Some(ref email) = t.user_email else {
        return Ok(());
    };
    let payload = json!({
        "name": t.user_name.as_deref().unwrap_or(""),
        "number": t.number.to_string(),
        "company": t.company_name,
        "subject": t.subject,
        "category": category_label(&t.category).unwrap_or(&t.category),
        "excerpt": excerpt_of(body),
        "link": format!("{}/support/{}", state.settings.web_url.trim_end_matches('/'), t.id),
    });
    Mailer::enqueue(&mut **tx, Some(&t.company_id), email, template, &payload).await?;
    Ok(())
}

fn company_visible(caller: &Caller, t: &TicketRow) -> bool {
    caller.can(MANAGE) || t.user_id == Some(caller.user_id)
}

// ---------------------------------------------------------------------------
// Company Routes (/v1/support/*)
// ---------------------------------------------------------------------------

#[utoipa::path(
    get,
    path = "/v1/support/tickets",
    tag = "Support",
    params(CompanyTicketsQuery),
    responses((status = 200, body = Vec<SupportTicketView>)),
    security(("Bearer" = []))
)]
pub async fn list_company_tickets(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(query): Query<CompanyTicketsQuery>,
) -> AppResult<Response> {
    let company = caller.active_company()?;
    let (page, size) = PageQuery::of(query.page, query.size).resolve()?;
    let all = caller.can(MANAGE) && !query.mine.unwrap_or(false);
    let status = query.status.unwrap_or_default();
    let q_clean = query.q.as_deref().map(str::trim).unwrap_or("").to_string();
    let pat = search_pattern(&q_clean);

    let where_clause = r#"
        WHERE t.company_id = $1
          AND ($2 OR t.user_id = $3)
          AND ($4 = '' OR t.status = $4 OR ($4 = 'open' AND t.status <> 'closed'))
          AND ($5 = '' OR t.subject ILIKE $6 OR t.number::text = $5)
    "#;
    let total: i64 = sqlx::query_scalar(&format!(
        "SELECT COUNT(*) FROM public.support_ticket t {where_clause}"
    ))
    .bind(company)
    .bind(all)
    .bind(caller.user_id)
    .bind(&status)
    .bind(&q_clean)
    .bind(&pat)
    .fetch_one(&state.db)
    .await?;

    let rows: Vec<TicketRow> = sqlx::query_as(&format!(
        "{TICKET_SELECT} {where_clause} ORDER BY t.last_message_at DESC, t.id DESC LIMIT $7 OFFSET $8"
    ))
    .bind(company)
    .bind(all)
    .bind(caller.user_id)
    .bind(&status)
    .bind(&q_clean)
    .bind(&pat)
    .bind(size)
    .bind(page * size)
    .fetch_all(&state.db)
    .await?;

    let items: Vec<SupportTicketView> = rows.into_iter().map(|r| r.into_view(None)).collect();
    Ok(PageResponse::new(items, page, size, total, "/v1/support/tickets").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/support/tickets/{id}",
    tag = "Support",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = SupportTicketView)),
    security(("Bearer" = []))
)]
pub async fn get_company_ticket(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<SupportTicketView>> {
    let company = caller.active_company()?;
    let mut conn = state.db.acquire().await?;
    let t = load_ticket(&mut conn, id, Some(company))
        .await?
        .ok_or_else(AppError::not_found)?;
    drop(conn);
    if !company_visible(&caller, &t) {
        return Err(AppError::not_found());
    }
    Ok(Json(hydrate_ticket_detail(&state, t).await?))
}

#[utoipa::path(
    post,
    path = "/v1/support/tickets",
    tag = "Support",
    responses((status = 201, body = SupportTicketView)),
    security(("Bearer" = []))
)]
pub async fn open_company_ticket(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    req: Request,
) -> AppResult<Response> {
    let company = caller.active_company()?.to_string();
    let msg = read_message_payload(&state, req).await?;
    validate_message(&msg, true)?;

    let id = new_id();
    let stored = store_files(&state, &company, id, &msg.files).await?;
    let now = now_utc();

    let res: AppResult<()> = async {
        let mut tx = state.db.begin().await?;
        let name: String =
            sqlx::query_scalar("SELECT name FROM public.custom_user WHERE id = $1")
                .bind(caller.user_id)
                .fetch_one(&mut *tx)
                .await?;
        sqlx::query(
            r#"
            INSERT INTO public.support_ticket (
                id, company_id, user_id, subject, category, status, opened_by,
                last_message_at, created_at
            )
            VALUES ($1, $2, $3, $4, $5, 'waiting_support', 'user', $6, $6)
            "#,
        )
        .bind(id)
        .bind(&company)
        .bind(caller.user_id)
        .bind(msg.subject.trim())
        .bind(&msg.category)
        .bind(now)
        .execute(&mut *tx)
        .await?;

        insert_message(
            &mut tx,
            id,
            "user",
            Some(caller.user_id),
            None,
            &name,
            &msg.body,
            &stored,
            now,
        )
        .await?;
        if let Some(t) = load_ticket(&mut tx, id, Some(&company)).await? {
            notify_team(&mut tx, &state, &t, "support_opened", &name, &msg.body).await?;
        }
        tx.commit().await?;
        Ok(())
    }
    .await;

    if let Err(err) = res {
        cleanup_files(&state, &stored).await;
        return Err(err);
    }

    let mut conn = state.db.acquire().await?;
    let t = load_ticket(&mut conn, id, None)
        .await?
        .ok_or_else(AppError::not_found)?;
    drop(conn);
    let view = hydrate_ticket_detail(&state, t).await?;
    let mut resp = (StatusCode::CREATED, Json(view)).into_response();
    if let Ok(val) = HeaderValue::from_str(&format!("/v1/support/tickets/{id}")) {
        resp.headers_mut().insert(header::LOCATION, val);
    }
    Ok(resp)
}

#[utoipa::path(
    post,
    path = "/v1/support/tickets/{id}/messages",
    tag = "Support",
    params(("id" = Uuid, Path)),
    responses((status = 201, body = SupportTicketView)),
    security(("Bearer" = []))
)]
pub async fn reply_company_ticket(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    req: Request,
) -> AppResult<Response> {
    let company = caller.active_company()?.to_string();
    let msg = read_message_payload(&state, req).await?;
    validate_message(&msg, false)?;

    let stored = store_files(&state, &company, id, &msg.files).await?;
    let now = now_utc();

    let res: AppResult<()> = async {
        let mut tx = state.db.begin().await?;
        let exists: Option<Uuid> = sqlx::query_scalar(
            "SELECT id FROM public.support_ticket WHERE id = $1 AND company_id = $2 FOR UPDATE",
        )
        .bind(id)
        .bind(&company)
        .fetch_optional(&mut *tx)
        .await?;
        if exists.is_none() {
            return Err(AppError::not_found());
        }
        let t = load_ticket(&mut tx, id, Some(&company))
            .await?
            .ok_or_else(AppError::not_found)?;
        if !company_visible(&caller, &t) {
            return Err(AppError::not_found());
        }
        if t.status == "closed" && t.reopen_until().is_some_and(|u| now > u) {
            return Err(AppError::conflict(
                "ticket_closed",
                "O chamado foi encerrado há mais de 7 dias. Abra um novo chamado.",
            ));
        }

        let name: String =
            sqlx::query_scalar("SELECT name FROM public.custom_user WHERE id = $1")
                .bind(caller.user_id)
                .fetch_one(&mut *tx)
                .await?;
        sqlx::query(
            r#"
            UPDATE public.support_ticket
            SET status = 'waiting_support', closed_at = NULL, closed_by = NULL,
                last_message_at = $2, updated_at = $2
            WHERE id = $1
            "#,
        )
        .bind(id)
        .bind(now)
        .execute(&mut *tx)
        .await?;

        insert_message(
            &mut tx,
            id,
            "user",
            Some(caller.user_id),
            None,
            &name,
            &msg.body,
            &stored,
            now,
        )
        .await?;
        notify_team(&mut tx, &state, &t, "support_user_reply", &name, &msg.body).await?;
        tx.commit().await?;
        Ok(())
    }
    .await;

    if let Err(err) = res {
        cleanup_files(&state, &stored).await;
        return Err(err);
    }

    let mut conn = state.db.acquire().await?;
    let t = load_ticket(&mut conn, id, None)
        .await?
        .ok_or_else(AppError::not_found)?;
    drop(conn);
    let view = hydrate_ticket_detail(&state, t).await?;
    Ok((StatusCode::CREATED, Json(view)).into_response())
}

// ---------------------------------------------------------------------------
// Platform Routes (/v1/platform/support/*)
// ---------------------------------------------------------------------------

#[utoipa::path(
    get,
    path = "/v1/platform/support/tickets",
    tag = "platform",
    params(PlatformTicketsQuery),
    responses((status = 200, body = Vec<SupportTicketView>)),
    security(("platformAuth" = []))
)]
pub async fn list_platform_tickets(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Query(query): Query<PlatformTicketsQuery>,
) -> AppResult<Response> {
    caller.require_operator()?;
    let (page, size) = PageQuery::of(query.page, query.size).resolve()?;
    let status = query.status.unwrap_or_default();
    let company = query
        .company_id
        .as_deref()
        .map(str::trim)
        .unwrap_or("")
        .to_uppercase();
    let category = query.category.unwrap_or_default();
    let q_clean = query.q.as_deref().map(str::trim).unwrap_or("").to_string();
    let pat = search_pattern(&q_clean);

    let where_clause = r#"
        WHERE ($1 = '' OR t.status = $1 OR ($1 = 'open' AND t.status <> 'closed'))
          AND ($2 = '' OR t.company_id = $2)
          AND ($3 = '' OR t.category = $3)
          AND ($4 = '' OR t.subject ILIKE $5 OR c.trade_name ILIKE $5 OR c.legal_name ILIKE $5 OR t.company_id = UPPER($4) OR t.number::text = $4)
    "#;
    let total: i64 = sqlx::query_scalar(&format!(
        "SELECT COUNT(*) FROM public.support_ticket t JOIN public.company c ON c.id = t.company_id {where_clause}"
    ))
    .bind(&status)
    .bind(&company)
    .bind(&category)
    .bind(&q_clean)
    .bind(&pat)
    .fetch_one(&state.db)
    .await?;

    let rows: Vec<TicketRow> = sqlx::query_as(&format!(
        "{TICKET_SELECT} {where_clause} ORDER BY t.last_message_at DESC, t.id DESC LIMIT $6 OFFSET $7"
    ))
    .bind(&status)
    .bind(&company)
    .bind(&category)
    .bind(&q_clean)
    .bind(&pat)
    .bind(size)
    .bind(page * size)
    .fetch_all(&state.db)
    .await?;

    let items: Vec<SupportTicketView> = rows.into_iter().map(|r| r.into_view(None)).collect();
    Ok(
        PageResponse::new(items, page, size, total, "/v1/platform/support/tickets")
            .into_response(),
    )
}

#[utoipa::path(
    get,
    path = "/v1/platform/support/tickets/{id}",
    tag = "platform",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = SupportTicketView)),
    security(("platformAuth" = []))
)]
pub async fn get_platform_ticket(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<SupportTicketView>> {
    caller.require_operator()?;
    let mut conn = state.db.acquire().await?;
    let t = load_ticket(&mut conn, id, None)
        .await?
        .ok_or_else(AppError::not_found)?;
    drop(conn);
    Ok(Json(hydrate_ticket_detail(&state, t).await?))
}

#[utoipa::path(
    post,
    path = "/v1/platform/support/tickets",
    tag = "platform",
    responses((status = 201, body = SupportTicketView)),
    security(("platformAuth" = []))
)]
pub async fn open_platform_ticket(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    req: Request,
) -> AppResult<Response> {
    caller.require_operator()?;
    let msg = read_message_payload(&state, req).await?;
    validate_message(&msg, true)?;

    let mut errs = ValidationErrors::default();
    if msg.company_id.is_empty() {
        errs.add("companyId", "não deve ser nulo");
    }
    let Some(user_id) = msg.user_id else {
        errs.add("userId", "não deve ser nulo");
        return Err(errs.check().unwrap_err());
    };
    errs.check()?;

    let comp_ok: bool =
        sqlx::query_scalar("SELECT EXISTS(SELECT 1 FROM public.company WHERE id = $1)")
            .bind(&msg.company_id)
            .fetch_one(&state.db)
            .await?;
    if !comp_ok {
        return Err(AppError::invalid("companyId", "empresa não encontrada"));
    }
    let user_ok: bool = sqlx::query_scalar(
        "SELECT EXISTS(SELECT 1 FROM public.user_company WHERE company_id = $1 AND user_id = $2)",
    )
    .bind(&msg.company_id)
    .bind(user_id)
    .fetch_one(&state.db)
    .await?;
    if !user_ok {
        return Err(AppError::invalid("userId", "não é usuário da empresa"));
    }

    let id = new_id();
    let stored = store_files(&state, &msg.company_id, id, &msg.files).await?;
    let now = now_utc();

    let res: AppResult<()> = async {
        let mut tx = state.db.begin().await?;
        let name: String =
            sqlx::query_scalar("SELECT name FROM public.platform_account WHERE id = $1")
                .bind(caller.account_id)
                .fetch_one(&mut *tx)
                .await?;
        sqlx::query(
            r#"
            INSERT INTO public.support_ticket (
                id, company_id, user_id, subject, category, status, opened_by,
                account_id, last_message_at, created_at
            )
            VALUES ($1, $2, $3, $4, $5, 'waiting_user', 'operator', $6, $7, $7)
            "#,
        )
        .bind(id)
        .bind(&msg.company_id)
        .bind(user_id)
        .bind(msg.subject.trim())
        .bind(&msg.category)
        .bind(caller.account_id)
        .bind(now)
        .execute(&mut *tx)
        .await?;

        insert_message(
            &mut tx,
            id,
            "operator",
            None,
            Some(caller.account_id),
            &name,
            &msg.body,
            &stored,
            now,
        )
        .await?;
        if let Some(t) = load_ticket(&mut tx, id, None).await? {
            notify_user(&mut tx, &state, &t, "support_created", &msg.body).await?;
            record_platform_audit(
                &mut tx,
                Some(caller.account_id),
                caller.ip.as_deref(),
                now,
                "support.ticket_opened",
                "support_ticket",
                &id.to_string(),
                &json!({ "number": t.number, "company": t.company_id, "subject": t.subject }),
            )
            .await?;
        }
        tx.commit().await?;
        Ok(())
    }
    .await;

    if let Err(err) = res {
        cleanup_files(&state, &stored).await;
        return Err(err);
    }

    let mut conn = state.db.acquire().await?;
    let t = load_ticket(&mut conn, id, None)
        .await?
        .ok_or_else(AppError::not_found)?;
    drop(conn);
    let view = hydrate_ticket_detail(&state, t).await?;
    let mut resp = (StatusCode::CREATED, Json(view)).into_response();
    if let Ok(val) = HeaderValue::from_str(&format!("/v1/platform/support/tickets/{id}")) {
        resp.headers_mut().insert(header::LOCATION, val);
    }
    Ok(resp)
}

#[utoipa::path(
    post,
    path = "/v1/platform/support/tickets/{id}/messages",
    tag = "platform",
    params(("id" = Uuid, Path)),
    responses((status = 201, body = SupportTicketView)),
    security(("platformAuth" = []))
)]
pub async fn reply_platform_ticket(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
    req: Request,
) -> AppResult<Response> {
    caller.require_operator()?;
    let msg = read_message_payload(&state, req).await?;
    validate_message(&msg, false)?;

    let mut conn = state.db.acquire().await?;
    let existing = load_ticket(&mut conn, id, None)
        .await?
        .ok_or_else(AppError::not_found)?;
    drop(conn);

    let stored = store_files(&state, &existing.company_id, id, &msg.files).await?;
    let now = now_utc();

    let res: AppResult<()> = async {
        let mut tx = state.db.begin().await?;
        let _: Uuid =
            sqlx::query_scalar("SELECT id FROM public.support_ticket WHERE id = $1 FOR UPDATE")
                .bind(id)
                .fetch_optional(&mut *tx)
                .await?
                .ok_or_else(AppError::not_found)?;
        let t = load_ticket(&mut tx, id, None)
            .await?
            .ok_or_else(AppError::not_found)?;
        let name: String =
            sqlx::query_scalar("SELECT name FROM public.platform_account WHERE id = $1")
                .bind(caller.account_id)
                .fetch_one(&mut *tx)
                .await?;
        sqlx::query(
            r#"
            UPDATE public.support_ticket
            SET status = 'waiting_user', closed_at = NULL, closed_by = NULL,
                last_message_at = $2, updated_at = $2
            WHERE id = $1
            "#,
        )
        .bind(id)
        .bind(now)
        .execute(&mut *tx)
        .await?;

        insert_message(
            &mut tx,
            id,
            "operator",
            None,
            Some(caller.account_id),
            &name,
            &msg.body,
            &stored,
            now,
        )
        .await?;
        notify_user(&mut tx, &state, &t, "support_reply", &msg.body).await?;
        record_platform_audit(
            &mut tx,
            Some(caller.account_id),
            caller.ip.as_deref(),
            now,
            "support.ticket_replied",
            "support_ticket",
            &id.to_string(),
            &json!({ "number": t.number, "company": t.company_id }),
        )
        .await?;
        tx.commit().await?;
        Ok(())
    }
    .await;

    if let Err(err) = res {
        cleanup_files(&state, &stored).await;
        return Err(err);
    }

    let mut conn = state.db.acquire().await?;
    let t = load_ticket(&mut conn, id, None)
        .await?
        .ok_or_else(AppError::not_found)?;
    drop(conn);
    let view = hydrate_ticket_detail(&state, t).await?;
    Ok((StatusCode::CREATED, Json(view)).into_response())
}

#[utoipa::path(
    post,
    path = "/v1/platform/support/tickets/{id}/close",
    tag = "platform",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = SupportTicketView)),
    security(("platformAuth" = []))
)]
pub async fn close_platform_ticket(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<SupportTicketView>> {
    caller.require_operator()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let _: Uuid =
        sqlx::query_scalar("SELECT id FROM public.support_ticket WHERE id = $1 FOR UPDATE")
            .bind(id)
            .fetch_optional(&mut *tx)
            .await?
            .ok_or_else(AppError::not_found)?;
    let t = load_ticket(&mut tx, id, None)
        .await?
        .ok_or_else(AppError::not_found)?;
    if t.status == "closed" {
        return Err(AppError::conflict(
            "ticket_closed",
            "O chamado já está encerrado.",
        ));
    }
    sqlx::query(
        "UPDATE public.support_ticket SET status = 'closed', closed_at = $2, closed_by = $3, updated_at = $2 WHERE id = $1",
    )
    .bind(id)
    .bind(now)
    .bind(caller.account_id)
    .execute(&mut *tx)
    .await?;

    notify_user(&mut tx, &state, &t, "support_closed", "").await?;
    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "support.ticket_closed",
        "support_ticket",
        &id.to_string(),
        &json!({ "number": t.number, "company": t.company_id }),
    )
    .await?;
    tx.commit().await?;

    let mut conn = state.db.acquire().await?;
    let reloaded = load_ticket(&mut conn, id, None)
        .await?
        .ok_or_else(AppError::not_found)?;
    drop(conn);
    Ok(Json(hydrate_ticket_detail(&state, reloaded).await?))
}
