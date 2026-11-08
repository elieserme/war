//! The errors of the API as `application/problem+json` (RFC 9457, docs/02-api.md §8.2),
//! with the request id of the response in `requestId`.

use std::collections::BTreeMap;

use axum::http::{HeaderValue, StatusCode, header};
use axum::response::{IntoResponse, Response};
use sea_orm::{DbErr, RuntimeErr, SqlErr};
use serde::Serialize;

pub const TYPE_BASE: &str = "https://decisao.net/errors/";

tokio::task_local! {
    /// The request id of the request being answered (set by the request id middleware)
    pub static REQUEST_ID: String;
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Problem {
    #[serde(skip)]
    pub status: StatusCode,
    pub code: &'static str,
    pub title: &'static str,
    pub detail: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub errors: Option<BTreeMap<String, Vec<String>>>,
}

impl Problem {
    pub fn new(status: StatusCode, code: &'static str, title: &'static str, detail: impl Into<String>) -> Self {
        Self { status, code, title, detail: detail.into(), errors: None }
    }

    pub fn bad_request(detail: impl Into<String>) -> Self {
        Self::new(StatusCode::BAD_REQUEST, "bad_request", "Requisição inválida", detail)
    }
    pub fn unauthorized(code: &'static str, detail: impl Into<String>) -> Self {
        Self::new(StatusCode::UNAUTHORIZED, code, "Não autenticado", detail)
    }
    pub fn forbidden(code: &'static str, detail: impl Into<String>) -> Self {
        Self::new(StatusCode::FORBIDDEN, code, "Acesso negado", detail)
    }
    pub fn not_found() -> Self {
        Self::new(StatusCode::NOT_FOUND, "not_found", "Não encontrado", "Registro não encontrado.")
    }
    pub fn conflict(code: &'static str, detail: impl Into<String>) -> Self {
        Self::new(StatusCode::CONFLICT, code, "Conflito", detail)
    }
    pub fn validation(errors: BTreeMap<String, Vec<String>>) -> Self {
        let mut p = Self::new(StatusCode::UNPROCESSABLE_ENTITY, "validation_error", "Dados inválidos",
            "Um ou mais campos são inválidos.");
        p.errors = Some(errors);
        p
    }
    pub fn invalid_reference(field: &str) -> Self {
        let mut p = Self::new(StatusCode::UNPROCESSABLE_ENTITY, "invalid_reference", "Referência inválida",
            "Um ou mais registros informados não existem.");
        p.errors = Some(BTreeMap::from([(field.to_string(), vec!["Registro não encontrado.".to_string()])]));
        p
    }
    pub fn unsupported_media_type() -> Self {
        Self::of_status(StatusCode::UNSUPPORTED_MEDIA_TYPE)
    }
    pub fn unavailable() -> Self {
        Self::new(StatusCode::SERVICE_UNAVAILABLE, "service_unavailable", "Serviço indisponível",
            "A API está ocupada; tente de novo em instantes.")
    }
    pub fn internal() -> Self {
        Self::new(StatusCode::INTERNAL_SERVER_ERROR, "internal_error", "Erro interno",
            "Erro inesperado. Informe o requestId ao suporte.")
    }

    /// The problem of an empty answer of the routing or of a layer (404, 405, 413, ...)
    pub fn of_status(status: StatusCode) -> Self {
        match status {
            StatusCode::BAD_REQUEST => Self::bad_request("Requisição inválida."),
            StatusCode::UNAUTHORIZED => Self::unauthorized("unauthorized", "Autenticação necessária."),
            StatusCode::FORBIDDEN => Self::forbidden("forbidden", "Acesso negado."),
            StatusCode::NOT_FOUND => Self::new(status, "not_found", "Não encontrado", "Recurso não encontrado."),
            StatusCode::METHOD_NOT_ALLOWED => {
                Self::new(status, "method_not_allowed", "Método não permitido", "Método não permitido nesta rota.")
            }
            StatusCode::NOT_ACCEPTABLE => {
                Self::new(status, "not_acceptable", "Formato não aceito", "A API responde em application/json.")
            }
            StatusCode::PAYLOAD_TOO_LARGE => Self::new(status, "payload_too_large", "Requisição muito grande",
                "O corpo da requisição excede o limite."),
            StatusCode::UNSUPPORTED_MEDIA_TYPE => Self::new(status, "unsupported_media_type",
                "Tipo de conteúdo não suportado", "Tipo de conteúdo não suportado nesta rota."),
            StatusCode::SERVICE_UNAVAILABLE => Self::unavailable(),
            _ => Self::internal(),
        }
    }
}

#[derive(Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
struct Body<'a> {
    #[serde(rename = "type")]
    kind: String,
    title: &'a str,
    status: u16,
    code: &'a str,
    detail: &'a str,
    #[serde(skip_serializing_if = "Option::is_none")]
    errors: Option<&'a BTreeMap<String, Vec<String>>>,
    request_id: String,
}

impl IntoResponse for Problem {
    fn into_response(self) -> Response {
        let body = Body {
            kind: format!("{TYPE_BASE}{}", self.code),
            title: self.title,
            status: self.status.as_u16(),
            code: self.code,
            detail: &self.detail,
            errors: self.errors.as_ref(),
            request_id: REQUEST_ID.try_with(Clone::clone).unwrap_or_default(),
        };
        let mut response = (self.status, serde_json::to_vec(&body).unwrap_or_default()).into_response();
        let headers = response.headers_mut();
        headers.insert(header::CONTENT_TYPE, HeaderValue::from_static("application/problem+json"));
        if self.status == StatusCode::SERVICE_UNAVAILABLE {
            headers.insert(header::RETRY_AFTER, HeaderValue::from_static("1"));
        }
        response
    }
}

/// What a handler fails with
#[derive(Debug, thiserror::Error)]
pub enum AppError {
    #[error("{} {}: {}", .0.status, .0.code, .0.detail)]
    Problem(Problem),
    /// A constraint of the database: 409 without a body (§8.2)
    #[error("conflict")]
    Conflict,
    #[error("database: {0}")]
    Db(DbErr),
    #[error("{0}")]
    Internal(String),
}

pub type AppResult<T> = Result<T, AppError>;

impl From<Problem> for AppError {
    fn from(p: Problem) -> Self { AppError::Problem(p) }
}

impl From<service::error::Error> for AppError {
    fn from(e: service::error::Error) -> Self {
        use service::error::Error as E;
        match e {
            E::Invalid(errors) => Problem::validation(errors).into(),
            E::Unauthorized(code, detail) => Problem::unauthorized(code, detail).into(),
            E::Forbidden(code, detail) => Problem::forbidden(code, detail).into(),
            E::NotFound => Problem::not_found().into(),
            E::BadRequest(detail) => Problem::bad_request(detail).into(),
            E::Conflicted => AppError::Conflict,
            E::InvalidReference(field) => Problem::invalid_reference(field).into(),
            E::Conflict(code, detail) => Problem::conflict(code, detail).into(),
            E::Shortage(errors) => {
                let mut p = Problem::new(StatusCode::CONFLICT, "insufficient_stock", "Estoque insuficiente",
                    "Um ou mais itens não têm saldo disponível.");
                p.errors = Some(errors);
                p.into()
            }
            E::Status(status, code, title, detail) => {
                Problem::new(StatusCode::from_u16(status).unwrap_or(StatusCode::BAD_REQUEST), code, title, detail).into()
            }
            E::Internal(e) => AppError::Internal(e),
            E::Db(e) => e.into(),
        }
    }
}

impl From<DbErr> for AppError {
    fn from(e: DbErr) -> Self {
        match e.sql_err() {
            Some(SqlErr::UniqueConstraintViolation(_) | SqlErr::ForeignKeyConstraintViolation(_)) => AppError::Conflict,
            _ if is_acquire_timeout(&e) => AppError::Problem(Problem::unavailable()),
            _ => AppError::Db(e),
        }
    }
}

fn is_acquire_timeout(e: &DbErr) -> bool {
    match e {
        DbErr::ConnectionAcquire(_) => true,
        DbErr::Conn(RuntimeErr::SqlxError(s)) | DbErr::Exec(RuntimeErr::SqlxError(s)) | DbErr::Query(RuntimeErr::SqlxError(s)) => {
            matches!(s.as_ref(), sea_orm::sqlx::Error::PoolTimedOut)
        }
        _ => false,
    }
}

impl IntoResponse for AppError {
    fn into_response(self) -> Response {
        match self {
            AppError::Problem(p) => p.into_response(),
            AppError::Conflict => StatusCode::CONFLICT.into_response(),
            AppError::Db(e) => {
                tracing::error!(error = %e, "database error");
                Problem::internal().into_response()
            }
            AppError::Internal(e) => {
                tracing::error!(error = %e, "internal error");
                Problem::internal().into_response()
            }
        }
    }
}
