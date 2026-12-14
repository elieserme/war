use std::collections::BTreeMap;

use axum::{
    extract::Request,
    http::{HeaderName, HeaderValue, StatusCode, header},
    middleware::Next,
    response::{IntoResponse, Response},
};
use regex::Regex;
use serde::Serialize;
use std::sync::OnceLock;
use utoipa::ToSchema;
use uuid::Uuid;

const ERROR_TYPE_BASE: &str = "https://decisao.net/errors/";

pub static X_REQUEST_ID: HeaderName = HeaderName::from_static("x-request-id");

#[derive(Clone, Debug)]
pub struct RequestId(pub String);

fn safe_id_regex() -> &'static Regex {
    static RE: OnceLock<Regex> = OnceLock::new();
    RE.get_or_init(|| Regex::new(r"^[A-Za-z0-9._-]{1,64}$").unwrap())
}

/// Middleware that ensures every request and response carries a safe `X-Request-Id`.
pub async fn request_id_middleware(mut req: Request, next: Next) -> Response {
    let incoming = req
        .headers()
        .get(&X_REQUEST_ID)
        .and_then(|v| v.to_str().ok())
        .filter(|s| safe_id_regex().is_match(s))
        .map(ToOwned::to_owned)
        .unwrap_or_else(|| Uuid::now_v7().to_string());

    req.extensions_mut().insert(RequestId(incoming.clone()));
    let mut res = next.run(req).await;
    if let Ok(val) = HeaderValue::from_str(&incoming) {
        res.headers_mut().insert(X_REQUEST_ID.clone(), val);
    }
    res
}

/// RFC 7807 `application/problem+json` response body (contract 02 §8.2).
#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ProblemBody {
    #[serde(rename = "type")]
    pub kind: String,
    pub title: String,
    pub status: u16,
    pub code: String,
    pub detail: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub errors: Option<BTreeMap<String, Vec<String>>>,
    pub request_id: String,
}

/// Validation error accumulator (HTTP 422).
#[derive(Debug, Default, Clone)]
pub struct ValidationErrors {
    fields: BTreeMap<String, Vec<String>>,
}

impl ValidationErrors {
    pub fn new() -> Self {
        Self::default()
    }

    pub fn add(&mut self, field: impl Into<String>, message: impl Into<String>) {
        self.fields
            .entry(field.into())
            .or_default()
            .push(message.into());
    }

    pub fn is_empty(&self) -> bool {
        self.fields.is_empty()
    }

    pub fn check(mut self) -> Result<(), AppError> {
        if self.fields.is_empty() {
            return Ok(());
        }
        for msgs in self.fields.values_mut() {
            msgs.sort();
        }
        Err(AppError::validation(self.fields))
    }
}

/// Unified API error type rendered as `application/problem+json` (or bare `409` on DB constraint conflict).
#[derive(Debug, thiserror::Error)]
pub enum AppError {
    #[error("{status} {code}: {detail}")]
    Problem {
        status: StatusCode,
        code: String,
        title: String,
        detail: String,
        errors: Option<BTreeMap<String, Vec<String>>>,
    },
    /// Database constraint conflict (unique/FK violation): HTTP 409 without a body, matching Go API.
    #[error("conflict")]
    DbConflict,
    #[error("internal error: {0}")]
    Internal(#[from] anyhow::Error),
}

impl AppError {
    pub fn problem(
        status: StatusCode,
        code: impl Into<String>,
        title: impl Into<String>,
        detail: impl Into<String>,
    ) -> Self {
        Self::Problem {
            status,
            code: code.into(),
            title: title.into(),
            detail: detail.into(),
            errors: None,
        }
    }

    pub fn validation(errors: BTreeMap<String, Vec<String>>) -> Self {
        Self::Problem {
            status: StatusCode::UNPROCESSABLE_ENTITY,
            code: "validation_error".into(),
            title: "Dados inválidos".into(),
            detail: "Um ou mais campos são inválidos.".into(),
            errors: Some(errors),
        }
    }

    pub fn invalid(field: impl Into<String>, message: impl Into<String>) -> Self {
        let mut errs = ValidationErrors::new();
        errs.add(field, message);
        errs.check().unwrap_err()
    }

    pub fn invalid_reference(field: impl Into<String>) -> Self {
        Self::invalid(field, "Referência inválida ou inexistente.")
    }

    pub fn bad_request(detail: impl Into<String>) -> Self {
        Self::problem(StatusCode::BAD_REQUEST, "bad_request", "Requisição inválida", detail)
    }

    pub fn unauthorized(code: impl Into<String>, detail: impl Into<String>) -> Self {
        Self::problem(StatusCode::UNAUTHORIZED, code, "Não autenticado", detail)
    }

    pub fn forbidden(code: impl Into<String>, detail: impl Into<String>) -> Self {
        Self::problem(StatusCode::FORBIDDEN, code, "Acesso negado", detail)
    }

    pub fn not_found() -> Self {
        Self::not_found_because("Registro não encontrado.")
    }

    pub fn not_found_because(detail: impl Into<String>) -> Self {
        Self::problem(StatusCode::NOT_FOUND, "not_found", "Não encontrado", detail)
    }

    pub fn conflict(code: impl Into<String>, detail: impl Into<String>) -> Self {
        Self::problem(StatusCode::CONFLICT, code, "Conflito", detail)
    }

    pub fn invalid_status(status: &str, action: &str) -> Self {
        Self::conflict(
            "invalid_status",
            format!("Não é possível {action} no status '{status}'."),
        )
    }

    pub fn unsupported_media_type(detail: impl Into<String>) -> Self {
        Self::problem(
            StatusCode::UNSUPPORTED_MEDIA_TYPE,
            "unsupported_media_type",
            "Tipo de conteúdo não suportado",
            detail,
        )
    }

    pub fn payload_too_large(detail: impl Into<String>) -> Self {
        Self::problem(
            StatusCode::PAYLOAD_TOO_LARGE,
            "payload_too_large",
            "Requisição muito grande",
            detail,
        )
    }

    pub fn unavailable(detail: impl Into<String>) -> Self {
        Self::problem(
            StatusCode::SERVICE_UNAVAILABLE,
            "service_unavailable",
            "Serviço indisponível",
            detail,
        )
    }

    /// Maps a `sqlx::Error` to `AppError`: SQLSTATE 23xxx -> bare 409 Conflict, RowNotFound -> 404,
    /// PoolTimedOut -> 503 Unavailable, else 500 Internal.
    pub fn from_db(err: sqlx::Error) -> Self {
        match &err {
            sqlx::Error::RowNotFound => Self::not_found(),
            sqlx::Error::PoolTimedOut => {
                Self::unavailable("A API está ocupada; tente de novo em instantes.")
            }
            sqlx::Error::Database(db_err) => {
                if let Some(code) = db_err.code() {
                    if code.starts_with("23") {
                        return Self::DbConflict;
                    }
                    if code == "40001" || code == "40P01" {
                        return Self::unavailable("Conflito de concorrência; tente novamente.");
                    }
                }
                Self::Internal(err.into())
            }
            _ => Self::Internal(err.into()),
        }
    }
}

impl From<sqlx::Error> for AppError {
    fn from(err: sqlx::Error) -> Self {
        Self::from_db(err)
    }
}

impl From<validator::ValidationErrors> for AppError {
    fn from(value: validator::ValidationErrors) -> Self {
        let mut errs = ValidationErrors::new();
        for (field, field_errs) in value.field_errors() {
            for e in field_errs {
                let msg = e
                    .message
                    .as_ref()
                    .map(|m| m.to_string())
                    .unwrap_or_else(|| "valor inválido".to_string());
                errs.add(field.to_string(), msg);
            }
        }
        errs.check().unwrap_err()
    }
}

impl IntoResponse for AppError {
    fn into_response(self) -> Response {
        let request_id = Uuid::now_v7().to_string();
        match self {
            AppError::DbConflict => StatusCode::CONFLICT.into_response(),
            AppError::Problem {
                status,
                code,
                title,
                detail,
                errors,
            } => {
                if status.as_u16() >= 500 {
                    tracing::warn!(status = status.as_u16(), code = %code, detail = %detail, "problem response");
                }
                let body = ProblemBody {
                    kind: format!("{ERROR_TYPE_BASE}{code}"),
                    title,
                    status: status.as_u16(),
                    code,
                    detail,
                    errors,
                    request_id,
                };
                let json = serde_json::to_vec(&body).unwrap_or_else(|_| b"{}".to_vec());
                let mut res = (
                    status,
                    [(header::CONTENT_TYPE, "application/problem+json")],
                    json,
                )
                    .into_response();
                if status == StatusCode::SERVICE_UNAVAILABLE {
                    res.headers_mut()
                        .insert(header::RETRY_AFTER, HeaderValue::from_static("1"));
                }
                res
            }
            AppError::Internal(err) => {
                tracing::error!(error = ?err, request_id = %request_id, "unexpected internal error");
                let body = ProblemBody {
                    kind: format!("{ERROR_TYPE_BASE}internal_error"),
                    title: "Erro interno".into(),
                    status: 500,
                    code: "internal_error".into(),
                    detail: "Erro inesperado. Informe o requestId ao suporte.".into(),
                    errors: None,
                    request_id,
                };
                let json = serde_json::to_vec(&body).unwrap_or_else(|_| b"{}".to_vec());
                (
                    StatusCode::INTERNAL_SERVER_ERROR,
                    [(header::CONTENT_TYPE, "application/problem+json")],
                    json,
                )
                    .into_response()
            }
        }
    }
}

pub type AppResult<T> = Result<T, AppError>;
