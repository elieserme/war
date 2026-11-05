use std::borrow::Cow;
use std::collections::BTreeMap;

use axum::http::StatusCode;
use axum::response::{IntoResponse, Response};

/// A failure answered as application/problem+json (02 §8.2). `code` is the stable
/// identifier clients switch on; `detail` is for people. The body, with the request id, is
/// written by the request middleware (http::requests), which finds the problem in the
/// extensions of the response.
#[derive(Clone, Debug)]
pub struct Problem {
    pub status: u16,
    pub code: Cow<'static, str>,
    pub title: Cow<'static, str>,
    pub detail: String,
    pub errors: Option<BTreeMap<String, Vec<String>>>,
}

impl Problem {
    pub fn new(
        status: u16,
        code: &'static str,
        title: &'static str,
        detail: impl Into<String>,
    ) -> Self {
        Problem {
            status,
            code: Cow::Borrowed(code),
            title: Cow::Borrowed(title),
            detail: detail.into(),
            errors: None,
        }
    }

    pub fn validation(errors: BTreeMap<String, Vec<String>>) -> Self {
        Problem {
            errors: Some(errors),
            ..Problem::new(
                422,
                "validation_error",
                "Dados inválidos",
                "Um ou mais campos são inválidos.",
            )
        }
    }

    pub fn field(field: impl Into<String>, message: impl Into<String>) -> Self {
        Problem::validation(BTreeMap::from([(field.into(), vec![message.into()])]))
    }

    pub fn unauthorized(code: &'static str, detail: impl Into<String>) -> Self {
        Problem::new(401, code, "Não autenticado", detail)
    }

    pub fn forbidden(code: &'static str, detail: impl Into<String>) -> Self {
        Problem::new(403, code, "Acesso negado", detail)
    }

    pub fn not_found() -> Self {
        Problem::new(
            404,
            "not_found",
            "Não encontrado",
            "Registro não encontrado.",
        )
    }

    pub fn not_found_because(detail: impl Into<String>) -> Self {
        Problem::new(404, "not_found", "Não encontrado", detail)
    }

    pub fn conflict(code: &'static str, detail: impl Into<String>) -> Self {
        Problem::new(409, code, "Conflito", detail)
    }

    pub fn bad_request(detail: impl Into<String>) -> Self {
        Problem::new(400, "bad_request", "Requisição inválida", detail)
    }

    pub fn unsupported_media_type() -> Self {
        Problem::new(
            415,
            "unsupported_media_type",
            "Tipo de conteúdo não suportado",
            "Tipo de conteúdo não suportado nesta rota.",
        )
    }

    pub fn too_large() -> Self {
        Problem::new(
            413,
            "payload_too_large",
            "Requisição muito grande",
            "O corpo da requisição excede o limite.",
        )
    }

    pub fn unavailable() -> Self {
        Problem::new(
            503,
            "service_unavailable",
            "Serviço indisponível",
            "A API está ocupada; tente de novo em instantes.",
        )
    }

    pub fn internal() -> Self {
        Problem::new(
            500,
            "internal_error",
            "Erro interno",
            "Erro inesperado. Informe o requestId ao suporte.",
        )
    }

    /// 422 invalid_reference: an id of the body that does not exist in the company
    pub fn invalid_reference(field: &str) -> Self {
        Problem {
            errors: Some(BTreeMap::from([(
                field.to_string(),
                vec!["Registro não encontrado.".to_string()],
            )])),
            ..Problem::new(
                422,
                "invalid_reference",
                "Referência inválida",
                "Um ou mais registros informados não existem.",
            )
        }
    }

    /// The problem of a status the routing answers without a body (404, 405, ...)
    pub fn of_status(status: u16) -> Option<Self> {
        Some(match status {
            401 => Problem::unauthorized("unauthorized", "Autenticação necessária."),
            404 => Problem::not_found(),
            405 => Problem::new(
                405,
                "method_not_allowed",
                "Método não permitido",
                "Método não permitido nesta rota.",
            ),
            406 => Problem::new(
                406,
                "not_acceptable",
                "Formato não aceito",
                "A API responde em application/json.",
            ),
            413 => Problem::too_large(),
            415 => Problem::unsupported_media_type(),
            _ => return None,
        })
    }
}

/// The failures of a handler
#[derive(Debug)]
pub enum ApiError {
    Problem(Problem),
    /// 409 without a body: a constraint of the database, or the restore of a record that
    /// exists, as the Java API answers them
    Conflict,
    /// 500: logged with the request id, answered as internal_error
    Internal(String),
}

pub type ApiResult<T> = Result<T, ApiError>;

impl From<Problem> for ApiError {
    fn from(problem: Problem) -> Self {
        ApiError::Problem(problem)
    }
}

impl From<sqlx::Error> for ApiError {
    fn from(error: sqlx::Error) -> Self {
        match &error {
            sqlx::Error::Database(db) if db.code().is_some_and(|code| code.starts_with("23")) => {
                ApiError::Conflict
            }
            sqlx::Error::PoolTimedOut => ApiError::Problem(Problem::unavailable()),
            _ => ApiError::Internal(format!("database: {error}")),
        }
    }
}

/// A constraint (SQLSTATE 23...) answers 409; the wait for a connection running out, 503
impl From<sea_orm::DbErr> for ApiError {
    fn from(error: sea_orm::DbErr) -> Self {
        if super::db::sql_state(&error).is_some_and(|code| code.starts_with("23")) {
            ApiError::Conflict
        } else if super::db::timed_out(&error) {
            ApiError::Problem(Problem::unavailable())
        } else {
            ApiError::Internal(format!("database: {error}"))
        }
    }
}

impl From<serde_json::Error> for ApiError {
    fn from(error: serde_json::Error) -> Self {
        ApiError::Internal(format!("json: {error}"))
    }
}

/// The problem of a response, written by the middleware
#[derive(Clone, Debug)]
pub struct ProblemOf(pub Problem);

/// A response that must stay without a body (409 of a constraint)
#[derive(Clone, Copy, Debug)]
pub struct NoBody;

/// The cause of a 500, logged by the middleware with the request id
#[derive(Clone, Debug)]
pub struct InternalCause(pub String);

impl IntoResponse for Problem {
    fn into_response(self) -> Response {
        let mut response = StatusCode::from_u16(self.status)
            .unwrap_or(StatusCode::INTERNAL_SERVER_ERROR)
            .into_response();
        response.extensions_mut().insert(ProblemOf(self));
        response
    }
}

impl IntoResponse for ApiError {
    fn into_response(self) -> Response {
        match self {
            ApiError::Problem(problem) => problem.into_response(),
            ApiError::Conflict => {
                let mut response = StatusCode::CONFLICT.into_response();
                response.extensions_mut().insert(NoBody);
                response
            }
            ApiError::Internal(cause) => {
                let mut response = Problem::internal().into_response();
                response.extensions_mut().insert(InternalCause(cause));
                response
            }
        }
    }
}

/// Collects the messages of several fields, sorted, as Bean Validation reports them
#[derive(Default, Debug)]
pub struct Errors {
    fields: BTreeMap<String, Vec<String>>,
}

impl Errors {
    pub fn new() -> Self {
        Errors::default()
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

    pub fn has(&self, field: &str) -> bool {
        self.fields.contains_key(field)
    }

    /// 422 validation_error with every message, when there is any
    pub fn check(self) -> Result<(), Problem> {
        if self.fields.is_empty() {
            return Ok(());
        }
        let mut fields = self.fields;
        for messages in fields.values_mut() {
            messages.sort();
        }
        Err(Problem::validation(fields))
    }
}
