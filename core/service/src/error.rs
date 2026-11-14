//! What the rules fail with; the HTTP layer answers each as its problem+json (§8.2)

use std::collections::BTreeMap;

use sea_orm::DbErr;

#[derive(Debug, thiserror::Error)]
pub enum Error {
    /// 422 validation_error, with the messages of each field
    #[error("invalid: {0:?}")]
    Invalid(BTreeMap<String, Vec<String>>),
    #[error("401 {0}: {1}")]
    Unauthorized(&'static str, &'static str),
    #[error("403 {0}: {1}")]
    Forbidden(&'static str, String),
    /// 400 bad_request, with the reason
    #[error("400 {0}")]
    BadRequest(String),
    #[error("404")]
    NotFound,
    /// 409 without a body: a constraint, or a restore of a record that exists (§8.2)
    #[error("409")]
    Conflicted,
    /// 422 invalid_reference: an id of the field that is not of the company
    #[error("422 invalid_reference {0}")]
    InvalidReference(&'static str),
    #[error("409 {0}: {1}")]
    Conflict(&'static str, String),
    /// 409 insufficient_stock, with the lines without stock
    #[error("409 insufficient_stock: {0:?}")]
    Shortage(BTreeMap<String, Vec<String>>),
    /// Another problem: status, code, title and detail (413 and 415 of an upload)
    #[error("{0} {1}: {3}")]
    Status(u16, &'static str, &'static str, String),
    /// A failure of something else than the database (the storage), logged as a 500
    #[error("internal: {0}")]
    Internal(String),
    #[error(transparent)]
    Db(#[from] DbErr),
}

pub type Result<T> = std::result::Result<T, Error>;

impl Error {
    pub fn invalid(field: &str, message: impl Into<String>) -> Self {
        Error::Invalid(BTreeMap::from([(field.to_string(), vec![message.into()])]))
    }

    pub fn inactive() -> Self {
        Error::Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.".into())
    }

    pub fn invalid_credentials() -> Self {
        Error::Unauthorized("invalid_credentials", "E-mail ou senha inválidos.")
    }

    pub fn invalid_refresh() -> Self {
        Error::Unauthorized("token_invalid", "Sessão inválida. Entre de novo.")
    }
}

/// The errors of several fields, checked together
#[derive(Default)]
pub struct Fields(BTreeMap<String, Vec<String>>);

impl Fields {
    pub fn add(&mut self, field: &str, message: impl Into<String>) {
        self.0.entry(field.to_string()).or_default().push(message.into());
    }

    pub fn check(self) -> Result<()> {
        if self.0.is_empty() { Ok(()) } else { Err(Error::Invalid(self.0)) }
    }
}
