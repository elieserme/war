//! The caller of the request, from the Bearer token (docs/02-api.md §5.3): `401` without a
//! valid one. The company of the token is the tenant of the request: it is never taken from
//! a header, the query or the body.

use axum::extract::FromRequestParts;
use axum::http::header::AUTHORIZATION;
use axum::http::request::Parts;
use sea_orm::{DatabaseTransaction, DbErr};

use crate::auth::jwt::Claims;
use crate::error::{AppError, Problem};
use crate::state::AppState;

#[derive(Debug, Clone)]
pub struct Caller {
    pub claims: Claims,
}

impl Caller {
    /// The company of the token; 403 for a token without one
    pub fn company(&self) -> Result<&str, Problem> {
        if self.claims.tid.is_empty() {
            return Err(Problem::forbidden("membership_inactive", "Sem empresa ativa."));
        }
        Ok(&self.claims.tid)
    }

    /// A transaction in the company of the caller (row level security on it)
    pub async fn begin(&self, state: &AppState) -> Result<DatabaseTransaction, AppError> {
        let company = self.company()?;
        service::tenant::begin(&state.db, company).await.map_err(|e: DbErr| e.into())
    }
}

/// `[0-9A-Z]{12}[0-9]{2}`: a CNPJ (or the alphanumeric CNPJ) without punctuation
pub fn is_tenant_id(id: &str) -> bool {
    let b = id.as_bytes();
    b.len() == 14
        && b[..12].iter().all(|c| c.is_ascii_digit() || c.is_ascii_uppercase())
        && b[12..].iter().all(u8::is_ascii_digit)
}

fn bearer(parts: &Parts) -> Option<&str> {
    let header = parts.headers.get(AUTHORIZATION)?.to_str().ok()?;
    let (scheme, token) = header.split_at_checked(7)?;
    scheme.eq_ignore_ascii_case("bearer ").then(|| token.trim()).filter(|t| !t.is_empty())
}

impl FromRequestParts<AppState> for Caller {
    type Rejection = AppError;

    async fn from_request_parts(parts: &mut Parts, state: &AppState) -> Result<Self, Self::Rejection> {
        let Some(token) = bearer(parts) else {
            return Err(Problem::unauthorized("unauthorized", "Autenticação necessária.").into());
        };
        let claims = state.jwt.verify(token).await.map_err(|refusal| {
            Problem::unauthorized(refusal.code(), "Token de acesso inválido ou expirado.")
        })?;
        if !claims.tid.is_empty() && !is_tenant_id(&claims.tid) {
            return Err(Problem::unauthorized("token_invalid", "Token de acesso inválido ou expirado.").into());
        }
        Ok(Caller { claims })
    }
}

/// The caller of a route where the token is optional: none without a valid one
pub struct MaybeCaller(pub Option<Caller>);

impl FromRequestParts<AppState> for MaybeCaller {
    type Rejection = AppError;

    async fn from_request_parts(parts: &mut Parts, state: &AppState) -> Result<Self, Self::Rejection> {
        Ok(MaybeCaller(Caller::from_request_parts(parts, state).await.ok()))
    }
}

#[cfg(test)]
mod tests {
    #[test]
    fn tenant_ids() {
        assert!(super::is_tenant_id("11222333000181"));
        assert!(super::is_tenant_id("12ABC34501DE35"));
        assert!(!super::is_tenant_id("11222333000"));
        assert!(!super::is_tenant_id("11222333AB018X"));
        assert!(!super::is_tenant_id("1122233300018a"));
    }
}
