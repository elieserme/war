use std::collections::BTreeSet;
use std::sync::Arc;
use std::time::Duration;

use axum::extract::FromRequestParts;
use axum::http::request::Parts;
use moka::future::Cache;
use sqlx::{PgConnection, PgPool};
use tokio::sync::OnceCell;
use uuid::Uuid;

use super::problem::{ApiError, ApiResult, Problem};
use crate::state::AppState;

pub const OWNER_ROLE: &str = "owner";
pub const INACTIVE: &str = "membership_inactive";

/// What a membership may do in its company: its roles, their permissions and its stores
/// (CustomAccess). owner passes every check (04 §2.2).
#[derive(Clone, Debug, Default)]
pub struct Access {
    pub active: bool,
    pub owner: bool,
    pub roles: Vec<String>,
    pub permissions: BTreeSet<String>,
    pub store_ids: Vec<Uuid>,
}

impl Access {
    /// What clients see: owner is "*" rather than the whole catalog (04 §3)
    pub fn visible_permissions(&self) -> Vec<String> {
        if self.owner {
            vec!["*".to_string()]
        } else {
            self.permissions.iter().cloned().collect()
        }
    }
}

/// Loads the access of a membership of the company, cached for 60 s and invalidated on
/// this instance when roles or memberships change; other replicas catch up within the TTL
pub struct Accesses {
    cache: Cache<(String, Uuid), Arc<Access>>,
}

impl Default for Accesses {
    fn default() -> Self {
        Accesses {
            cache: Cache::builder()
                .time_to_live(Duration::from_secs(60))
                .max_capacity(100_000)
                .build(),
        }
    }
}

impl Accesses {
    pub async fn load(
        &self,
        db: &PgPool,
        company_id: &str,
        membership_id: Uuid,
    ) -> ApiResult<Arc<Access>> {
        let key = (company_id.to_string(), membership_id);
        // One load per key: the requests that miss it together (as when it expires under
        // load) wait for that one instead of each taking a connection
        self.cache
            .try_get_with(key, async {
                let mut conn = db.acquire().await?;
                Ok::<_, sqlx::Error>(Arc::new(read(&mut conn, company_id, membership_id).await?))
            })
            .await
            .map_err(|error| match &*error {
                sqlx::Error::PoolTimedOut => Problem::unavailable().into(),
                other => ApiError::Internal(format!("database: {other}")),
            })
    }

    pub fn invalidate(&self) {
        self.cache.invalidate_all();
    }
}

/// The access as stored now, on the connection of the caller (in its transaction)
pub async fn read(
    conn: &mut PgConnection,
    company_id: &str,
    membership_id: Uuid,
) -> Result<Access, sqlx::Error> {
    let active: Option<bool> = sqlx::query_scalar(
        "select m.status = 'active' and c.status = 'active' from membership m join company c on c.id = m.tenant_id
         where m.id = $1 and m.tenant_id = $2",
    )
    .bind(membership_id)
    .bind(company_id)
    .fetch_optional(&mut *conn)
    .await?;
    let Some(active) = active else {
        return Ok(Access::default());
    };
    let roles: Vec<String> = sqlx::query_scalar(
        "select r.code from membership_role mr join role r on r.id = mr.role_id where mr.membership_id = $1 order by r.code",
    )
    .bind(membership_id)
    .fetch_all(&mut *conn)
    .await?;
    let owner = roles.iter().any(|r| r == OWNER_ROLE);
    let permissions: Vec<String> = if owner {
        sqlx::query_scalar("select code from permission")
            .fetch_all(&mut *conn)
            .await?
    } else {
        sqlx::query_scalar(
            "select distinct unnest(r.permission_codes) from membership_role mr join role r on r.id = mr.role_id
             where mr.membership_id = $1",
        )
        .bind(membership_id)
        .fetch_all(&mut *conn)
        .await?
    };
    let store_ids: Vec<Uuid> = sqlx::query_scalar(
        "select store_id from membership_store where membership_id = $1 order by store_id",
    )
    .bind(membership_id)
    .fetch_all(&mut *conn)
    .await?;
    Ok(Access {
        active,
        owner,
        roles,
        permissions: permissions.into_iter().collect(),
        store_ids,
    })
}

/// The caller of a request: the claims of its access token (sub, tid, mid, sid) and the
/// permissions of its membership, loaded on the first check. Extracting it refuses a
/// request without a valid token (401).
pub struct Caller {
    pub user_id: Uuid,
    pub email: Option<String>,
    pub company_id: Option<String>,
    pub membership_id: Option<Uuid>,
    pub session_id: Option<Uuid>,
    access: OnceCell<Arc<Access>>,
}

impl Caller {
    pub fn company(&self) -> ApiResult<&str> {
        self.company_id
            .as_deref()
            .ok_or_else(|| Problem::unauthorized("unauthorized", "Autenticação necessária.").into())
    }

    pub async fn access(&self, state: &AppState) -> ApiResult<Arc<Access>> {
        self.access
            .get_or_try_init(|| async {
                match (&self.company_id, self.membership_id) {
                    (Some(company), Some(membership)) => {
                        state.accesses.load(&state.db, company, membership).await
                    }
                    _ => Ok(Arc::new(Access::default())),
                }
            })
            .await
            .cloned()
    }

    /// 403 membership_inactive, or forbidden without the permission
    pub async fn require(&self, state: &AppState, permission: &str) -> ApiResult<()> {
        let access = self.access(state).await?;
        if !access.active {
            return Err(
                Problem::forbidden(INACTIVE, "O acesso a esta empresa está suspenso.").into(),
            );
        }
        if !access.permissions.contains(permission) {
            return Err(Problem::forbidden(
                "forbidden",
                format!("Permissão necessária: {permission}"),
            )
            .into());
        }
        Ok(())
    }

    pub async fn can(&self, state: &AppState, permission: &str) -> ApiResult<bool> {
        let access = self.access(state).await?;
        Ok(access.active && access.permissions.contains(permission))
    }
}

fn bearer(parts: &Parts) -> Option<String> {
    let header = parts
        .headers
        .get(axum::http::header::AUTHORIZATION)?
        .to_str()
        .ok()?;
    let (scheme, token) = header.split_at_checked(7)?;
    scheme
        .eq_ignore_ascii_case("bearer ")
        .then(|| token.trim().to_string())
}

fn authenticate(parts: &Parts, state: &AppState) -> ApiResult<Caller> {
    let Some(token) = bearer(parts) else {
        return Err(Problem::unauthorized("unauthorized", "Autenticação necessária.").into());
    };
    let claims = state.jwt.validate(&token).map_err(|code| {
        ApiError::from(Problem::unauthorized(
            code,
            "Token de acesso inválido ou expirado.",
        ))
    })?;
    Ok(Caller {
        user_id: claims.user_id,
        email: claims.email,
        company_id: claims.company_id,
        membership_id: claims.membership_id,
        session_id: claims.session_id,
        access: OnceCell::new(),
    })
}

impl FromRequestParts<AppState> for Caller {
    type Rejection = ApiError;

    async fn from_request_parts(
        parts: &mut Parts,
        state: &AppState,
    ) -> Result<Self, Self::Rejection> {
        let caller = authenticate(parts, state)?;
        // Loaded before the handler, so no handler checks a permission for the first time
        // while it holds a connection (a second one from the pool could wait for its own)
        caller.access(state).await?;
        Ok(caller)
    }
}

/// The caller when the request has a valid token; routes open to everyone use it
pub struct MaybeCaller(pub Option<Caller>);

impl FromRequestParts<AppState> for MaybeCaller {
    type Rejection = ApiError;

    async fn from_request_parts(
        parts: &mut Parts,
        state: &AppState,
    ) -> Result<Self, Self::Rejection> {
        let Ok(caller) = authenticate(parts, state) else {
            return Ok(MaybeCaller(None));
        };
        caller.access(state).await?;
        Ok(MaybeCaller(Some(caller)))
    }
}
