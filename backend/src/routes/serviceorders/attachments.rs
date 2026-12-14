use std::sync::Arc;

use axum::{
    Json, Router,
    extract::{Multipart, Path, State},
    http::{HeaderMap, HeaderValue, StatusCode, header},
    response::{IntoResponse, Response},
    routing::{delete, get},
};
use chrono::{DateTime, Utc};
use serde::Serialize;
use sha2::{Digest, Sha256};
use sqlx::FromRow;
use utoipa::ToSchema;
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    audit::notify_changes,
    auth::Caller,
    error::{AppError, AppResult, ValidationErrors},
    ids::{is_v7, new_id, now_utc},
    storage::{is_supported_image, read_multipart_with_fields},
};

use super::{ensure_order_visible_read, lock_order_visible};

pub const ATTACHMENT_ENTITY_TYPE: &str = "service_orders";
const MAX_ATTACHMENTS: i64 = 30;

pub fn router() -> Router<Arc<AppState>> {
    Router::new()
        .route(
            "/v1/service-orders/{id}/attachments",
            get(list_attachments).post(add_attachment),
        )
        .route(
            "/v1/service-orders/{id}/attachments/{attachmentId}",
            delete(remove_attachment),
        )
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct AttachmentView {
    pub id: Uuid,
    pub kind: String,
    pub file_name: String,
    pub content_type: String,
    pub size: i32,
    pub description: Option<String>,
    pub url: String,
    pub thumb_url: Option<String>,
    pub created_at: Option<DateTime<Utc>>,
    pub created_by: Option<Uuid>,
}

#[derive(FromRow)]
struct AttachmentRow {
    id: Uuid,
    kind: String,
    path: String,
    thumb_path: Option<String>,
    file_name: String,
    mime_type: String,
    size_bytes: i32,
    description: Option<String>,
    created_at: Option<DateTime<Utc>>,
    created_by: Option<Uuid>,
}

impl AttachmentRow {
    fn into_view(self, state: &AppState) -> AttachmentView {
        let url = state.images.presigned(&self.path);
        let thumb_url = self
            .thumb_path
            .as_deref()
            .map(|p| state.images.presigned(p));
        AttachmentView {
            id: self.id,
            kind: self.kind,
            file_name: self.file_name,
            content_type: self.mime_type,
            size: self.size_bytes,
            description: self.description,
            url,
            thumb_url,
            created_at: self.created_at,
            created_by: self.created_by,
        }
    }
}

fn is_pdf(data: &[u8]) -> bool {
    data.starts_with(b"%PDF-")
}

fn clean_file_name(sent: Option<&str>, pdf: bool) -> String {
    let mut name = sent.unwrap_or("").trim().to_string();
    if let Some(idx) = name.rfind(['/', '\\']) {
        name = name[idx + 1..].to_string();
    }
    if name.is_empty() {
        return if pdf {
            "documento.pdf".to_string()
        } else {
            "foto.jpg".to_string()
        };
    }
    if name.chars().count() > 255 {
        name = name.chars().take(255).collect();
    }
    name
}

#[utoipa::path(
    get,
    path = "/v1/service-orders/{id}/attachments",
    tag = "ServiceOrders",
    params(("id" = Uuid, Path, description = "ID da ordem de serviço")),
    responses((status = 200, body = Vec<AttachmentView>)),
    security(("Bearer" = []))
)]
pub async fn list_attachments(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<AttachmentView>>> {
    let tenant = caller.allow("service_orders.read")?;
    ensure_order_visible_read(&state.db, tenant, &caller, id).await?;

    let rows: Vec<AttachmentRow> = sqlx::query_as(
        r#"
        SELECT id, kind, path, thumb_path, file_name, mime_type, size_bytes, description, created_at, created_by
        FROM public.attachment
        WHERE tenant_id = $1 AND entity_type = $2 AND entity_id = $3
        ORDER BY created_at, id
        "#,
    )
    .bind(tenant)
    .bind(ATTACHMENT_ENTITY_TYPE)
    .bind(id)
    .fetch_all(&state.db)
    .await?;

    Ok(Json(
        rows.into_iter().map(|r| r.into_view(&state)).collect(),
    ))
}

#[utoipa::path(
    post,
    path = "/v1/service-orders/{id}/attachments",
    tag = "ServiceOrders",
    params(("id" = Uuid, Path, description = "ID da ordem de serviço")),
    responses(
        (status = 201, body = AttachmentView),
        (status = 200, body = AttachmentView)
    ),
    security(("Bearer" = []))
)]
pub async fn add_attachment(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    headers: HeaderMap,
    multipart: Multipart,
) -> AppResult<Response> {
    let tenant = caller.allow("service_orders.update")?;
    let (data, orig_name, fields) = read_multipart_with_fields(multipart).await?;

    state.images.check_size(data.len())?;
    let image = is_supported_image(&data);
    let pdf = is_pdf(&data);
    if !image && !pdf {
        return Err(AppError::unsupported_media_type(
            "Envie uma foto (JPEG, PNG ou WebP) ou um PDF.",
        ));
    }

    let kind = fields
        .get("kind")
        .map(|s| s.trim().to_string())
        .filter(|s| !s.is_empty())
        .unwrap_or_else(|| if image { "photo" } else { "document" }.to_string());

    let mut errs = ValidationErrors::default();
    if !matches!(kind.as_str(), "photo" | "document" | "other") {
        errs.add("kind", "deve ser photo, document ou other");
    }
    let description = fields
        .get("description")
        .map(|s| s.trim().to_string())
        .filter(|s| !s.is_empty());
    if let Some(ref d) = description {
        if d.chars().count() > 255 {
            errs.add("description", "A descrição pode ter no máximo 255 caracteres.");
        }
    }
    errs.check()?;

    let file_name = clean_file_name(
        fields
            .get("fileName")
            .map(String::as_str)
            .or(orig_name.as_deref()),
        pdf,
    );
    let raw_checksum = hex::encode(Sha256::digest(&data));
    let raw_size = data.len() as i32;

    // Optional client-supplied UUIDv7 (multipart field "id" or header "X-Idempotency-Key").
    let raw_key = fields
        .get("id")
        .map(|s| s.trim().to_string())
        .filter(|s| !s.is_empty())
        .or_else(|| {
            headers
                .get("x-idempotency-key")
                .and_then(|v| v.to_str().ok())
                .map(|s| s.trim().to_string())
                .filter(|s| !s.is_empty())
        });

    let (attachment_id, client_id) = if let Some(key) = raw_key {
        let parsed = Uuid::parse_str(&key)
            .ok()
            .filter(|u| is_v7(*u))
            .ok_or_else(|| {
                AppError::bad_request("Chave de idempotência inválida: informe um UUID v7.")
            })?;
        // Fast-path idempotent check
        if ensure_order_visible_read(&state.db, tenant, &caller, id)
            .await
            .is_ok()
        {
            let existing: Option<AttachmentRow> = sqlx::query_as(
                r#"
                SELECT id, kind, path, thumb_path, file_name, mime_type, size_bytes, description, created_at, created_by
                FROM public.attachment
                WHERE tenant_id = $1 AND id = $2 AND entity_type = $3 AND entity_id = $4
                "#,
            )
            .bind(tenant)
            .bind(parsed)
            .bind(ATTACHMENT_ENTITY_TYPE)
            .bind(id)
            .fetch_optional(&state.db)
            .await?;
            if let Some(row) = existing {
                return Ok((StatusCode::OK, Json(row.into_view(&state))).into_response());
            }
        }
        (parsed, true)
    } else {
        (new_id(), false)
    };

    let prefix = format!("{tenant}/service-orders/{id}/attachments");
    let (path, thumb_path, mime_type) = if image {
        let uploaded = state.images.upload_image_detailed(&prefix, data).await?;
        (
            uploaded.key,
            Some(uploaded.thumb_key),
            uploaded.content_type.to_string(),
        )
    } else {
        let key = format!("{prefix}/{attachment_id}.pdf");
        state
            .images
            .storage
            .put(&key, data, "application/pdf", "private, max-age=86400")
            .await
            .map_err(|_| {
                AppError::unavailable("Não foi possível guardar o arquivo. Tente de novo.")
            })?;
        (key, None, "application/pdf".to_string())
    };

    let now = now_utc();
    let insert_res: AppResult<AttachmentRow> = async {
        let mut tx = state.db.begin().await?;
        let order = lock_order_visible(&mut tx, tenant, &caller, id).await?;
        if order.status == "cancelled" {
            return Err(AppError::invalid_status("cancelled", "anexar"));
        }
        let count: i64 = sqlx::query_scalar(
            "SELECT COUNT(*) FROM public.attachment WHERE tenant_id = $1 AND entity_type = $2 AND entity_id = $3",
        )
        .bind(tenant)
        .bind(ATTACHMENT_ENTITY_TYPE)
        .bind(id)
        .fetch_one(&mut *tx)
        .await?;
        if count >= MAX_ATTACHMENTS {
            return Err(AppError::invalid(
                "file",
                format!("Uma OS tem no máximo {MAX_ATTACHMENTS} anexos."),
            ));
        }

        let row: AttachmentRow = sqlx::query_as(
            r#"
            INSERT INTO public.attachment (
                tenant_id, id, entity_type, entity_id, kind, path, thumb_path,
                file_name, mime_type, size_bytes, checksum_sha256, description,
                created_at, created_by, updated_at, updated_by
            )
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $13, $14)
            RETURNING id, kind, path, thumb_path, file_name, mime_type, size_bytes, description, created_at, created_by
            "#,
        )
        .bind(tenant)
        .bind(attachment_id)
        .bind(ATTACHMENT_ENTITY_TYPE)
        .bind(id)
        .bind(&kind)
        .bind(&path)
        .bind(&thumb_path)
        .bind(&file_name)
        .bind(&mime_type)
        .bind(raw_size)
        .bind(&raw_checksum)
        .bind(&description)
        .bind(now)
        .bind(caller.user_id)
        .fetch_one(&mut *tx)
        .await?;

        notify_changes(&mut tx, tenant, "service_order").await?;
        tx.commit().await?;
        Ok(row)
    }
    .await;

    match insert_res {
        Ok(row) => {
            let mut resp = (StatusCode::CREATED, Json(row.into_view(&state))).into_response();
            if let Ok(val) = HeaderValue::from_str(&format!(
                "/v1/service-orders/{id}/attachments/{attachment_id}"
            )) {
                resp.headers_mut().insert(header::LOCATION, val);
            }
            Ok(resp)
        }
        Err(err) => {
            // Clean up uploaded object(s)
            if thumb_path.is_some() {
                state.images.delete(&path).await;
            } else {
                state.images.delete_single(&path).await;
            }
            // Handle concurrent idempotent retry cleanly
            if client_id && matches!(err, AppError::DbConflict) {
                let existing: Option<AttachmentRow> = sqlx::query_as(
                    r#"
                    SELECT id, kind, path, thumb_path, file_name, mime_type, size_bytes, description, created_at, created_by
                    FROM public.attachment
                    WHERE tenant_id = $1 AND id = $2 AND entity_type = $3 AND entity_id = $4
                    "#,
                )
                .bind(tenant)
                .bind(attachment_id)
                .bind(ATTACHMENT_ENTITY_TYPE)
                .bind(id)
                .fetch_optional(&state.db)
                .await?;
                if let Some(row) = existing {
                    return Ok((StatusCode::OK, Json(row.into_view(&state))).into_response());
                }
            }
            Err(err)
        }
    }
}

#[utoipa::path(
    delete,
    path = "/v1/service-orders/{id}/attachments/{attachmentId}",
    tag = "ServiceOrders",
    params(
        ("id" = Uuid, Path, description = "ID da ordem de serviço"),
        ("attachmentId" = Uuid, Path, description = "ID do anexo")
    ),
    responses((status = 204)),
    security(("Bearer" = []))
)]
pub async fn remove_attachment(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path((id, attachment_id)): Path<(Uuid, Uuid)>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("service_orders.update")?;
    let mut tx = state.db.begin().await?;
    let _order = lock_order_visible(&mut tx, tenant, &caller, id).await?;

    let removed: Option<(String, Option<String>)> = sqlx::query_as(
        r#"
        DELETE FROM public.attachment
        WHERE tenant_id = $1 AND id = $2 AND entity_type = $3 AND entity_id = $4
        RETURNING path, thumb_path
        "#,
    )
    .bind(tenant)
    .bind(attachment_id)
    .bind(ATTACHMENT_ENTITY_TYPE)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;

    let Some((path, thumb_path)) = removed else {
        return Err(AppError::not_found_because("Anexo não encontrado."));
    };

    notify_changes(&mut tx, tenant, "service_order").await?;
    tx.commit().await?;

    if thumb_path.is_some() {
        state.images.delete(&path).await;
    } else {
        state.images.delete_single(&path).await;
    }

    Ok(StatusCode::NO_CONTENT)
}
