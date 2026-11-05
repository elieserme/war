//! The roles of the company (04 §2): a code, a name and permission codes of the catalog. The
//! system roles of the seed keep their code and cannot be deleted; owner cannot be changed.

use async_trait::async_trait;
use axum::Router;
use axum::extract::State;
use axum::response::Response;
use axum::routing::get;
use serde_json::{Value, json};

use crate::auth::catalog::PERMISSIONS;
use crate::core::access::{Caller, OWNER_ROLE};
use crate::core::audit::Tx;
use crate::core::http;
use crate::core::model::{Default, Kind, Mode, Record, Val, field};
use crate::core::problem::{ApiResult, Problem};
use crate::core::resource::{self, Hooks, Spec};
use crate::core::validation::{self, max};
use crate::state::AppState;

const CODE: &str = "^[a-z][a-z0-9_]{1,49}$";

pub static ROLE: Spec = Spec {
    entity: "Role",
    table: "role",
    permission: "roles",
    trash_permission: Some("roles.delete"),
    guard: None,
    fields: &[
        field("code", "code", Kind::Text),
        field("name", "name", Kind::Text).rules(&[max(255)]),
        field("description", "description", Kind::Text).rules(&[max(1000)]),
        // Set only by the seed
        field("isSystem", "is_system", Kind::Bool)
            .value(Default::Bool(false))
            .mode(Mode::ReadOnly),
        field("permissionCodes", "permission_codes", Kind::TextList).value(Default::EmptyList),
    ],
    children: &[],
    search: &["code", "name"],
    extra: &[],
    hooks: &RoleHooks,
};

struct RoleHooks;

#[async_trait]
impl Hooks for RoleHooks {
    async fn validate(
        &self,
        _: &mut Tx,
        _: &Caller,
        record: &mut Record,
        existing: Option<&Record>,
    ) -> ApiResult<()> {
        if let Some(existing) = existing {
            if existing.text("code") == Some(OWNER_ROLE) {
                return Err(
                    Problem::conflict("conflict", "O perfil owner não pode ser alterado.").into(),
                );
            }
            if existing.bool("isSystem") && existing.text("code") != record.text("code") {
                return Err(Problem::field(
                    "code",
                    "O código de um perfil de sistema não pode ser alterado.",
                )
                .into());
            }
        }
        let code = record.text("code").unwrap_or("");
        if !validation::matches(CODE, code) {
            return Err(Problem::field(
                "code",
                "Use de 2 a 50 letras minúsculas, números ou _, começando por uma letra.",
            )
            .into());
        }
        if record.text("name").is_none_or(|n| n.trim().is_empty()) {
            return Err(Problem::field("name", "Informe o nome.").into());
        }
        let mut codes = match record.get("permissionCodes") {
            Val::TextList(list) => list.clone(),
            _ => vec![],
        };
        codes.sort();
        codes.dedup();
        let unknown: Vec<&str> = codes
            .iter()
            .map(String::as_str)
            .filter(|c| !PERMISSIONS.iter().any(|(code, _, _)| code == c))
            .collect();
        if !unknown.is_empty() {
            return Err(Problem::field(
                "permissionCodes",
                format!("Permissões desconhecidas: {}", unknown.join(", ")),
            )
            .into());
        }
        record.set("permissionCodes", Val::TextList(codes));
        Ok(())
    }

    async fn before_delete(&self, _: &mut Tx, record: &Record) -> ApiResult<()> {
        if record.bool("isSystem") {
            return Err(Problem::conflict(
                "cannot_delete",
                "Perfis de sistema não podem ser excluídos.",
            )
            .into());
        }
        Ok(())
    }

    fn after_write(&self, state: &AppState) {
        state.accesses.invalidate();
    }
}

/// The catalog by module, for the role editor
async fn permissions(State(state): State<AppState>, caller: Caller) -> ApiResult<Response> {
    caller.require(&state, "roles.read").await?;
    let mut list: Vec<&(&str, &str, &str)> = PERMISSIONS.iter().collect();
    list.sort_by(|a, b| (a.1, a.0).cmp(&(b.1, b.0)));
    let mut modules: Vec<Value> = vec![];
    let mut current: Option<&str> = None;
    for (code, module, description) in list {
        if current != Some(module) {
            modules.push(json!({"module": module, "permissions": []}));
            current = Some(module);
        }
        if let Some(Value::Array(items)) = modules.last_mut().and_then(|m| m.get_mut("permissions"))
        {
            items.push(json!({"code": code, "description": description}));
        }
    }
    Ok(http::ok(Value::Array(modules)))
}

pub fn routes() -> Router<AppState> {
    Router::new()
        .nest("/v1/roles", resource::routes(&ROLE))
        .route("/v1/permissions", get(permissions))
}
