//! The roles of the company (04 §2): a code, a name and permission codes of the catalog. The
//! system roles of the seed keep their code and cannot be deleted; owner cannot be changed.

use entity::role;
use sea_orm::ActiveValue::Set;
use serde::{Deserialize, Serialize};
use uuid::Uuid;
use validator::Validate;

use crate::catalog;
use crate::crud::{Resource, Tx};
use crate::error::{Error, Result};
use crate::filters::{Column, Kind, col};

pub struct Roles;

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct RoleBody {
    pub code: Option<String>,
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub name: Option<String>,
    #[validate(length(max = 1000, message = "tamanho deve ser entre 0 e 1000"))]
    pub description: Option<String>,
    pub permission_codes: Option<Vec<String>>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct RoleView {
    pub id: Uuid,
    pub code: String,
    pub name: String,
    pub description: Option<String>,
    pub is_system: bool,
    pub permission_codes: Vec<String>,
}

fn is_code(code: &str) -> bool {
    let b = code.as_bytes();
    (2..=50).contains(&b.len()) && b[0].is_ascii_lowercase() && b.iter().all(|c| c.is_ascii_lowercase() || c.is_ascii_digit() || *c == b'_')
}

impl Resource for Roles {
    type Entity = role::Entity;
    type Model = role::Model;
    type Active = role::ActiveModel;
    type Body = RoleBody;
    type View = RoleView;

    const ENTITY: &'static str = "Role";
    const PERMISSION: &'static str = "roles";
    const TRASH_PERMISSION: Option<&'static str> = Some("roles.delete");
    const COLUMNS: &'static [Column] = &[
        col("code", "code", Kind::Text, false),
        col("name", "name", Kind::Text, false),
        col("description", "description", Kind::Text, true),
        col("isSystem", "is_system", Kind::Bool, false),
        col("permissionCodes", "permission_codes", Kind::List, false),
    ];
    const SEARCH: &'static [&'static str] = &["code", "name"];
    const CHANGES_ACCESS: bool = true;

    fn view(m: &role::Model) -> RoleView {
        RoleView {
            id: m.id, code: m.code.clone(), name: m.name.clone(), description: m.description.clone(), is_system: m.is_system,
            permission_codes: m.permission_codes.clone(),
        }
    }

    fn fill(body: &RoleBody, active: &mut role::ActiveModel, existing: Option<&role::Model>) {
        active.code = Set(body.code.clone().unwrap_or_default());
        active.name = Set(body.name.clone().unwrap_or_default());
        active.description = Set(body.description.clone());
        // Set only by the seed
        active.is_system = Set(existing.is_some_and(|e| e.is_system));
        active.permission_codes = Set(body.permission_codes.clone().unwrap_or_default());
    }

    async fn validate(_: &mut Tx<'_>, body: &mut RoleBody, existing: Option<&role::Model>) -> Result<()> {
        let code = body.code.clone().unwrap_or_default();
        if let Some(existing) = existing {
            if existing.code == catalog::OWNER {
                return Err(Error::Conflict("conflict", "O perfil owner não pode ser alterado.".into()));
            }
            if existing.is_system && existing.code != code {
                return Err(Error::invalid("code", "O código de um perfil de sistema não pode ser alterado."));
            }
        }
        if !is_code(&code) {
            return Err(Error::invalid("code", "Use de 2 a 50 letras minúsculas, números ou _, começando por uma letra."));
        }
        if body.name.as_deref().is_none_or(|n| n.trim().is_empty()) {
            return Err(Error::invalid("name", "Informe o nome."));
        }
        let mut codes = body.permission_codes.clone().unwrap_or_default();
        codes.sort();
        codes.dedup();
        let unknown: Vec<&str> = codes.iter().map(String::as_str).filter(|c| !catalog::is_known(c)).collect();
        if !unknown.is_empty() {
            return Err(Error::invalid("permissionCodes", format!("Permissões desconhecidas: {}", unknown.join(", "))));
        }
        body.permission_codes = Some(codes);
        Ok(())
    }

    async fn before_delete(_: &mut Tx<'_>, model: &role::Model) -> Result<()> {
        if model.is_system {
            return Err(Error::Conflict("cannot_delete", "Perfis de sistema não podem ser excluídos.".into()));
        }
        Ok(())
    }
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
pub struct PermissionView {
    pub code: &'static str,
    pub description: &'static str,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
pub struct ModuleView {
    pub module: &'static str,
    pub permissions: Vec<PermissionView>,
}

/// The catalog by module, for the role editor
pub fn permissions_by_module() -> Vec<ModuleView> {
    let mut list: Vec<_> = catalog::PERMISSIONS.iter().collect();
    list.sort_by(|a, b| a.module.cmp(b.module).then(a.code.cmp(b.code)));
    let mut modules: Vec<ModuleView> = Vec::new();
    for p in list {
        match modules.last_mut() {
            Some(m) if m.module == p.module => m.permissions.push(PermissionView { code: p.code, description: p.description }),
            _ => modules.push(ModuleView { module: p.module, permissions: vec![PermissionView { code: p.code, description: p.description }] }),
        }
    }
    modules
}
