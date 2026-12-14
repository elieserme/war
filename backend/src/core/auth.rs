use std::collections::{HashMap, HashSet};
use std::sync::{Arc, RwLock};
use std::time::{Duration, Instant};

use axum::{
    extract::FromRequestParts,
    http::{HeaderMap, request::Parts},
};
use sqlx::PgPool;
use uuid::Uuid;

use crate::AppState;
use crate::core::error::{AppError, AppResult};

const ACCESS_TTL: Duration = Duration::from_secs(60);

#[derive(Debug, Clone)]
pub struct Access {
    pub active: bool,
    pub read_only: bool,
    pub company_blocked: bool,
    pub user_blocked: bool,
    pub owner: bool,
    pub roles: Vec<String>,
    pub permissions: HashSet<String>,
    pub store_ids: Vec<Uuid>,
    pub max_discount_percent: Option<rust_decimal::Decimal>,
}

impl Access {
    pub fn visible_permissions(&self) -> Vec<String> {
        if self.owner {
            return vec!["*".to_string()];
        }
        let mut list: Vec<String> = self.permissions.iter().cloned().collect();
        list.sort();
        list
    }
}

struct CachedAccess {
    access: Access,
    expires: Instant,
}

/// Per-tenant membership access cache (`tenant -> membership_id -> CachedAccess`),
/// invalidated across replicas via `NOTIFY decisao_access`.
pub struct AccessCache {
    instance_id: String,
    entries: RwLock<HashMap<String, HashMap<Uuid, CachedAccess>>>,
}

impl AccessCache {
    pub fn new() -> Self {
        Self {
            instance_id: crate::core::ids::new_id().to_string(),
            entries: RwLock::new(HashMap::new()),
        }
    }

    pub fn invalidate_all_local(&self) {
        if let Ok(mut guard) = self.entries.write() {
            guard.clear();
        }
    }

    pub fn invalidate_tenant_local(&self, tenant: &str) {
        if let Ok(mut guard) = self.entries.write() {
            guard.remove(tenant);
        }
    }

    pub async fn invalidate_tenant(&self, pool: &PgPool, tenant: &str) {
        self.invalidate_tenant_local(tenant);
        let payload = format!("{}|{}", self.instance_id, tenant);
        if let Err(err) = sqlx::query("SELECT pg_notify('decisao_access', $1)")
            .bind(&payload)
            .execute(pool)
            .await
        {
            tracing::warn!(error = %err, "failed to notify decisao_access");
        }
    }

    pub async fn invalidate_all(&self, pool: &PgPool) {
        self.invalidate_all_local();
        let payload = format!("{}|", self.instance_id);
        if let Err(err) = sqlx::query("SELECT pg_notify('decisao_access', $1)")
            .bind(&payload)
            .execute(pool)
            .await
        {
            tracing::warn!(error = %err, "failed to notify decisao_access");
        }
    }

    pub fn instance_id(&self) -> &str {
        &self.instance_id
    }

    /// Loads membership access from cache or PostgreSQL (no RLS, explicit `tenant_id` discriminator).
    pub async fn load(&self, pool: &PgPool, tenant: &str, membership_id: Uuid) -> AppResult<Access> {
        let now = Instant::now();
        if let Ok(guard) = self.entries.read() {
            if let Some(hit) = guard.get(tenant).and_then(|m| m.get(&membership_id)) {
                if now < hit.expires {
                    return Ok(hit.access.clone());
                }
            }
        }
        let access = read_access(pool, tenant, membership_id).await?;
        if let Ok(mut guard) = self.entries.write() {
            guard
                .entry(tenant.to_string())
                .or_default()
                .insert(
                    membership_id,
                    CachedAccess {
                        access: access.clone(),
                        expires: now + ACCESS_TTL,
                    },
                );
        }
        Ok(access)
    }
}

impl Default for AccessCache {
    fn default() -> Self {
        Self::new()
    }
}

pub async fn read_access(pool: &PgPool, tenant: &str, membership_id: Uuid) -> AppResult<Access> {
    let mut conn = pool.acquire().await?;
    read_access_conn(&mut conn, tenant, membership_id).await
}

pub async fn read_access_conn(
    conn: &mut sqlx::PgConnection,
    tenant: &str,
    membership_id: Uuid,
) -> AppResult<Access> {
    let row: Option<(
        String,
        String,
        bool,
        bool,
    )> = sqlx::query_as(
        r#"
        SELECT
            m.status,
            c.status AS company_status,
            (u.blocked_at IS NOT NULL) AS user_blocked,
            COALESCE((SELECT s.status = 'read_only' FROM public.subscription s WHERE s.company_id = m.tenant_id), false) AS read_only
        FROM public.membership m
        JOIN public.company c ON c.id = m.tenant_id
        JOIN public.custom_user u ON u.id = m.user_id
        WHERE m.tenant_id = $1 AND m.id = $2
        "#,
    )
    .bind(tenant)
    .bind(membership_id)
    .fetch_optional(&mut *conn)
    .await?;

    let Some((status, company_status, user_blocked, read_only)) = row else {
        return Ok(Access {
            active: false,
            read_only: false,
            company_blocked: false,
            user_blocked: false,
            owner: false,
            roles: Vec::new(),
            permissions: HashSet::new(),
            store_ids: Vec::new(),
            max_discount_percent: None,
        });
    };

    let role_rows: Vec<(String, Vec<String>)> = sqlx::query_as(
        r#"
        SELECT r.code, COALESCE(r.permission_codes, '{}')
        FROM public.membership_role mr
        JOIN public.role r ON r.tenant_id = mr.tenant_id AND r.id = mr.role_id
        WHERE mr.tenant_id = $1 AND mr.membership_id = $2
        ORDER BY r.code
        "#,
    )
    .bind(tenant)
    .bind(membership_id)
    .fetch_all(&mut *conn)
    .await?;

    let mut roles = Vec::with_capacity(role_rows.len());
    let mut permissions = HashSet::new();
    let mut owner = false;
    for (code, perms) in role_rows {
        if code == "owner" {
            owner = true;
        }
        roles.push(code);
        for p in perms {
            permissions.insert(p);
        }
    }

    let store_ids: Vec<Uuid> = sqlx::query_scalar(
        "SELECT store_id FROM public.membership_store WHERE tenant_id = $1 AND membership_id = $2 ORDER BY store_id",
    )
    .bind(tenant)
    .bind(membership_id)
    .fetch_all(&mut *conn)
    .await?;

    Ok(Access {
        active: status == "active",
        read_only,
        company_blocked: company_status == "suspended",
        user_blocked,
        owner,
        roles,
        permissions,
        store_ids,
        max_discount_percent: None,
    })
}

/// Authenticated company user extracted from `Authorization: Bearer <token>`.
#[derive(Debug, Clone)]
pub struct Caller {
    pub user_id: Uuid,
    pub email: String,
    pub company_id: String,
    pub membership_id: Option<Uuid>,
    pub session_id: Option<Uuid>,
    pub expires_at: chrono::DateTime<chrono::Utc>,
    pub access: Access,
}

impl Caller {
    pub fn can(&self, permission: &str) -> bool {
        self.access.active
            && !self.access.company_blocked
            && !self.access.user_blocked
            && (self.access.owner || self.access.permissions.contains(permission))
    }

    /// Ensures the caller has an active membership & company (does not require a specific permission).
    pub fn active_company(&self) -> AppResult<&str> {
        if self.company_id.is_empty() {
            return Err(AppError::unauthorized("token_invalid", "Token sem empresa."));
        }
        if self.access.user_blocked {
            return Err(AppError::forbidden("account_blocked", "Esta conta está bloqueada."));
        }
        if self.access.company_blocked {
            return Err(AppError::forbidden(
                "company_blocked",
                "O acesso a esta empresa está bloqueado. Fale com o suporte.",
            ));
        }
        if !self.access.active {
            return Err(AppError::forbidden(
                "membership_inactive",
                "O acesso a esta empresa está suspenso.",
            ));
        }
        Ok(&self.company_id)
    }

    /// Requires a specific permission and returns the active `tenant_id` discriminator.
    pub fn allow(&self, permission: &str) -> AppResult<&str> {
        let tenant = self.active_company()?;
        if !self.access.owner && !self.access.permissions.contains(permission) {
            return Err(AppError::forbidden(
                "forbidden",
                "Você não tem permissão para esta ação.",
            ));
        }
        Ok(tenant)
    }

    /// Blocks mutating operations when the subscription is in `read_only` mode.
    pub fn require_writable(&self) -> AppResult<()> {
        if self.access.read_only {
            return Err(AppError::forbidden(
                "subscription_read_only",
                "A assinatura desta empresa está vencida. Regularize o pagamento para voltar a editar.",
            ));
        }
        Ok(())
    }

    /// Allowed store IDs for this caller (`None` means unrestricted access to all stores).
    pub fn store_scope(&self) -> Option<&[Uuid]> {
        if self.access.owner || self.access.store_ids.is_empty() {
            None
        } else {
            Some(&self.access.store_ids)
        }
    }

    pub fn allowed_store(&self, store_id: Uuid) -> bool {
        match self.store_scope() {
            None => true,
            Some(ids) => ids.contains(&store_id),
        }
    }
}

impl FromRequestParts<Arc<AppState>> for Caller {
    type Rejection = AppError;

    async fn from_request_parts(
        parts: &mut Parts,
        state: &Arc<AppState>,
    ) -> Result<Self, Self::Rejection> {
        let token = bearer_token(&parts.headers)
            .ok_or_else(|| AppError::unauthorized("unauthorized", "Autenticação necessária."))?;
        let claims = state.jwt.validate(token).map_err(|code| {
            AppError::unauthorized(code, "Token de acesso inválido ou expirado.")
        })?;
        let access = match (claims.company_id.as_str(), claims.membership_id) {
            (tid, Some(mid)) if !tid.is_empty() => {
                state.access_cache.load(&state.db, tid, mid).await?
            }
            _ => Access {
                active: false,
                read_only: false,
                company_blocked: false,
                user_blocked: false,
                owner: false,
                roles: Vec::new(),
                permissions: HashSet::new(),
                store_ids: Vec::new(),
                max_discount_percent: None,
            },
        };
        Ok(Caller {
            user_id: claims.user_id,
            email: claims.email,
            company_id: claims.company_id,
            membership_id: claims.membership_id,
            session_id: claims.session_id,
            expires_at: claims.expires_at,
            access,
        })
    }
}

/// Optional authenticated company user (returns `None` if no `Authorization` header is present).
#[derive(Debug, Clone)]
pub struct OptionalCaller(pub Option<Caller>);

impl FromRequestParts<Arc<AppState>> for OptionalCaller {
    type Rejection = AppError;

    async fn from_request_parts(
        parts: &mut Parts,
        state: &Arc<AppState>,
    ) -> Result<Self, Self::Rejection> {
        if bearer_token(&parts.headers).is_none() {
            return Ok(OptionalCaller(None));
        }
        Caller::from_request_parts(parts, state)
            .await
            .map(|c| OptionalCaller(Some(c)))
    }
}

/// Checks if a tenant ID has a valid 14-character uppercase alphanumeric CNPJ shape.
pub fn is_valid_tenant_id(tenant: &str) -> bool {
    tenant.len() == 14
        && tenant
            .bytes()
            .all(|b| b.is_ascii_digit() || b.is_ascii_uppercase())
}

/// Authenticated platform operator/partner account (`Authorization: Bearer <platform-token>`).
#[derive(Debug, Clone)]
pub struct PlatformCaller {
    pub account_id: Uuid,
    pub email: String,
    pub role: String,
    pub partner_id: Option<Uuid>,
    pub session_id: Uuid,
    pub ip: Option<String>,
}

impl PlatformCaller {
    pub fn require_operator(&self) -> AppResult<()> {
        if self.role != "operator" {
            return Err(AppError::forbidden(
                "forbidden",
                "Só para operadores da plataforma.",
            ));
        }
        Ok(())
    }
}

impl FromRequestParts<Arc<AppState>> for PlatformCaller {
    type Rejection = AppError;

    async fn from_request_parts(
        parts: &mut Parts,
        state: &Arc<AppState>,
    ) -> Result<Self, Self::Rejection> {
        let token = bearer_token(&parts.headers)
            .ok_or_else(|| AppError::unauthorized("unauthorized", "Autenticação necessária."))?;
        let claims = state.jwt.validate_platform(token, false).map_err(|code| {
            AppError::unauthorized(code, "Token de acesso inválido ou expirado.")
        })?;

        let row: Option<(String, String, Option<Uuid>, bool)> = sqlx::query_as(
            r#"
            SELECT a.status, a.role, a.partner_id,
                   EXISTS (
                       SELECT 1 FROM public.platform_session s
                       WHERE s.family_id = $2 AND s.account_id = a.id
                         AND s.revoked_at IS NULL AND s.expires_at > now()
                   )
            FROM public.platform_account a
            WHERE a.id = $1
            "#,
        )
        .bind(claims.account_id)
        .bind(claims.session_id)
        .fetch_optional(&state.db)
        .await?;

        let Some((status, role, partner_id, live)) = row else {
            return Err(AppError::unauthorized(
                "token_invalid",
                "Sessão encerrada. Entre de novo.",
            ));
        };
        if !live {
            return Err(AppError::unauthorized(
                "token_invalid",
                "Sessão encerrada. Entre de novo.",
            ));
        }
        if status != "active" {
            return Err(AppError::forbidden(
                "account_blocked",
                "Esta conta está bloqueada.",
            ));
        }

        Ok(PlatformCaller {
            account_id: claims.account_id,
            email: claims.email,
            role,
            partner_id,
            session_id: claims.session_id,
            ip: client_ip(&parts.headers),
        })
    }
}

pub fn bearer_token(headers: &HeaderMap) -> Option<&str> {
    let val = headers.get(axum::http::header::AUTHORIZATION)?.to_str().ok()?;
    let (scheme, token) = val.split_once(' ')?;
    if scheme.eq_ignore_ascii_case("bearer") && !token.trim().is_empty() {
        Some(token.trim())
    } else {
        None
    }
}

/// Extracts client IP from Cloudflare `CF-Connecting-IP`, else first `X-Forwarded-For` entry.
pub fn client_ip(headers: &HeaderMap) -> Option<String> {
    let mut ip = headers
        .get("cf-connecting-ip")
        .and_then(|v| v.to_str().ok())
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .map(ToOwned::to_owned);

    if ip.is_none() {
        ip = headers
            .get("x-forwarded-for")
            .and_then(|v| v.to_str().ok())
            .and_then(|s| s.split(',').next())
            .map(str::trim)
            .filter(|s| !s.is_empty())
            .map(ToOwned::to_owned);
    }
    ip.map(|mut s| {
        if s.len() > 45 {
            s.truncate(45);
        }
        s
    })
}

/// Background listener for cross-replica `NOTIFY decisao_access` invalidations.
pub async fn listen_access_invalidations(
    database_url: String,
    cache: Arc<AccessCache>,
    mut shutdown: tokio::sync::watch::Receiver<bool>,
) {
    loop {
        if *shutdown.borrow() {
            return;
        }
        let Ok(mut listener) = sqlx::postgres::PgListener::connect(&database_url).await else {
            tokio::select! {
                _ = tokio::time::sleep(Duration::from_secs(5)) => continue,
                _ = shutdown.changed() => return,
            }
        };
        if let Err(err) = listener.listen("decisao_access").await {
            tracing::warn!(error = %err, "failed to LISTEN decisao_access");
            tokio::time::sleep(Duration::from_secs(5)).await;
            continue;
        }
        loop {
            tokio::select! {
                res = listener.recv() => {
                    match res {
                        Ok(notification) => {
                            let payload = notification.payload();
                            if let Some((origin, tenant)) = payload.split_once('|') {
                                if origin == cache.instance_id() {
                                    continue;
                                }
                                if tenant.is_empty() {
                                    cache.invalidate_all_local();
                                } else {
                                    cache.invalidate_tenant_local(tenant);
                                }
                            } else if payload != cache.instance_id() {
                                cache.invalidate_all_local();
                            }
                        }
                        Err(err) => {
                            tracing::warn!(error = %err, "decisao_access listener disconnected");
                            break;
                        }
                    }
                }
                _ = shutdown.changed() => return,
            }
        }
    }
}
