//! The caller of the request, from the Bearer token (docs/02-api.md §5.3): `401` without a
//! valid one. The company of the token is the tenant of the request: it is never taken from
//! a header, the query or the body.

use axum::extract::FromRequestParts;
use axum::http::header::AUTHORIZATION;
use axum::http::request::Parts;
use sea_orm::{DatabaseTransaction, DbErr};

use service::access::Access;
use service::auth::Session;
use service::crud::Actor;
use service::jwt::Claims;
use crate::error::{AppError, Problem};
use crate::state::AppState;

#[derive(Debug, Clone)]
pub struct Caller {
    pub claims: Claims,
}

impl Caller {
    /// The company of the token; 401 for a token without one
    pub fn company(&self) -> Result<&str, Problem> {
        if self.claims.tid.is_empty() {
            return Err(Problem::unauthorized("unauthorized", "Autenticação necessária."));
        }
        Ok(&self.claims.tid)
    }

    /// The session of the flows of auth
    pub fn session(&self) -> Session {
        Session { user: self.claims.sub, company: self.claims.tid.clone(), membership: self.claims.mid, session: self.claims.sid }
    }

    /// The access of the membership (cached 60 s): 403 membership_inactive for a suspended
    /// one, 403 forbidden without the permission; the owner passes all
    pub async fn require(&self, state: &AppState, permission: &str) -> Result<Access, AppError> {
        let access = self.access(state).await?;
        access.require(permission)?;
        Ok(access)
    }

    /// The caller as the rules take it: the company, the user and the access (whose
    /// permissions the rules check)
    pub async fn actor(&self, state: &AppState) -> Result<Actor, AppError> {
        let access = self.access(state).await?;
        Ok(Actor { tenant: self.company()?.to_string(), user: self.claims.sub, access, images: state.images.clone(), writes: state.writes.clone() })
    }

    pub async fn access(&self, state: &AppState) -> Result<Access, AppError> {
        let company = self.company()?;
        let Some(membership) = self.claims.mid else {
            return Ok(Access::default());
        };
        Ok(state.accesses.load(&state.db, company, membership).await?)
    }

    /// A transaction in the company of the caller (row level security on it)
    pub async fn begin(&self, state: &AppState) -> Result<DatabaseTransaction, AppError> {
        let company = self.company()?;
        service::tenant::begin(&state.db, company).await.map_err(|e: DbErr| e.into())
    }
}

pub use service::documents::is_tenant_id;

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
