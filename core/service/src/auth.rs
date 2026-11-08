//! The flows of docs/02-api.md §5.4: signup, signin, refresh, signout, switch-tenant, the
//! profile, the sessions, the passwords and the invitations. They start without a company
//! and read the global tables; for the rows of a company (its seed, a membership, an access)
//! the transaction enters the company it just resolved (`tenant::enter`), so a failure
//! undoes everything at once.

use chrono::Duration;
use entity::{company, custom_user, invitation, password_reset_token, refresh_token, role, store, user_company};
use sea_orm::sea_query::Expr;
use sea_orm::{
    ActiveModelTrait, ActiveValue::Set, ColumnTrait, ConnectionTrait, DatabaseConnection, DatabaseTransaction, EntityTrait,
    IntoActiveModel, QueryFilter, QueryOrder, QuerySelect, TransactionTrait,
};
use serde::Serialize;
use serde_json::json;
use uuid::Uuid;

use crate::access::{self, Access, Accesses};
use crate::audit::Trail;
use crate::clock::{self, Instant};
use crate::error::{Error, Fields, Result};
use crate::jwt::{Grant, Jwt};
use crate::memberships::{self, RoleRef};
use crate::security::{self, Passwords, normalize_email};
use crate::{mail, seeder, tenant};

const TERMS_VERSION: &str = "1";
const TAX_REGIMES: [&str; 5] = ["mei", "simples_nacional", "simples_excesso", "lucro_presumido", "lucro_real"];
const MAX_FAILED_LOGINS: i32 = 5;

/// What the flows need besides the database
#[derive(Clone)]
pub struct Auth {
    pub db: DatabaseConnection,
    pub jwt: std::sync::Arc<Jwt>,
    pub passwords: Passwords,
    pub accesses: Accesses,
    pub refresh_ttl_days: i64,
    pub invite_ttl_hours: i64,
    pub reset_ttl_minutes: i64,
    pub web_url: String,
    pub images: crate::images::Images,
}

/// Where a request comes from, kept with its session
#[derive(Debug, Clone, Default)]
pub struct Client {
    pub ip: Option<String>,
    pub user_agent: Option<String>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct UserView {
    pub id: Uuid,
    pub name: String,
    pub email: String,
    pub phone: Option<String>,
    pub locale: String,
    pub avatar_url: Option<String>,
    pub avatar_thumb_url: Option<String>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CompanyView {
    pub id: String,
    pub cnpj: String,
    pub legal_name: String,
    pub trade_name: String,
    pub logo_url: Option<String>,
    pub logo_thumb_url: Option<String>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = CompanyAccess)]
#[serde(rename_all = "camelCase")]
pub struct CompanyChoice {
    pub tenant_id: String,
    pub cnpj: String,
    pub trade_name: String,
    pub roles: Vec<String>,
}

/// The tokens of a session with the user, the company and what the user may do there
#[derive(Debug, Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct AuthResponse {
    pub access_token: String,
    #[serde(with = "crate::json::instant")]
    #[schema(value_type = String, format = DateTime)]
    pub access_token_expires_at: Instant,
    pub refresh_token: String,
    #[serde(with = "crate::json::instant")]
    #[schema(value_type = String, format = DateTime)]
    pub refresh_token_expires_at: Instant,
    pub user: UserView,
    pub company: CompanyView,
    pub roles: Vec<String>,
    pub permissions: Vec<String>,
    pub companies: Vec<CompanyChoice>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct MeResponse {
    pub user: UserView,
    pub company: CompanyView,
    pub roles: Vec<String>,
    pub permissions: Vec<String>,
    pub stores: Vec<Uuid>,
    pub companies: Vec<CompanyChoice>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SessionView {
    pub family_id: Uuid,
    pub company_id: String,
    pub company_name: Option<String>,
    #[serde(with = "crate::json::instant")]
    #[schema(value_type = String, format = DateTime)]
    pub started_at: Instant,
    #[serde(with = "crate::json::instant")]
    #[schema(value_type = String, format = DateTime)]
    pub last_used_at: Instant,
    #[serde(with = "crate::json::instant")]
    #[schema(value_type = String, format = DateTime)]
    pub expires_at: Instant,
    pub user_agent: Option<String>,
    pub ip: Option<String>,
    pub current: bool,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = InvitationPreview)]
#[serde(rename_all = "camelCase")]
pub struct InvitationView {
    pub company_name: String,
    pub email: String,
    pub has_account: bool,
    #[serde(with = "crate::json::instant")]
    #[schema(value_type = String, format = DateTime)]
    pub expires_at: Instant,
}

pub struct SignUpUser {
    pub name: String,
    pub email: String,
    pub password: String,
    pub phone: Option<String>,
    pub accept_terms: Option<bool>,
}

#[derive(Default)]
pub struct SignUpAddress {
    pub zip_code: Option<String>,
    pub street: Option<String>,
    pub number: Option<String>,
    pub complement: Option<String>,
    pub district: Option<String>,
    pub city: Option<String>,
    pub city_ibge_code: Option<String>,
    pub state: Option<String>,
}

pub struct SignUpCompany {
    pub cnpj: String,
    pub legal_name: String,
    pub trade_name: String,
    pub tax_regime: Option<String>,
    pub state_registration: Option<String>,
    pub email: Option<String>,
    pub phone: Option<String>,
    pub address: SignUpAddress,
}

/// The caller of a flow that needs a token
pub struct Session {
    pub user: Uuid,
    pub company: String,
    pub membership: Option<Uuid>,
    pub session: Option<Uuid>,
}

pub fn user_view(images: &crate::images::Images, u: &custom_user::Model) -> UserView {
    let avatar = u.avatar_path.as_deref();
    UserView {
        id: u.id, name: u.name.clone(), email: u.email.clone(), phone: u.phone.clone(), locale: u.locale.clone(),
        avatar_url: images.url(avatar), avatar_thumb_url: images.thumbnail_url(avatar),
    }
}

pub fn company_view(images: &crate::images::Images, c: &company::Model) -> CompanyView {
    let logo = c.logo_path.as_deref();
    CompanyView {
        id: c.id.clone(), cnpj: c.id.clone(), legal_name: c.legal_name.clone(), trade_name: c.trade_name.clone(),
        logo_url: images.url(logo), logo_thumb_url: images.thumbnail_url(logo),
    }
}

/// The active memberships of active companies of the user, by trade name
pub async fn active_companies(db: &impl ConnectionTrait, user: Uuid) -> Result<Vec<CompanyChoice>> {
    let rows = user_company::Entity::find()
        .filter(user_company::Column::UserId.eq(user))
        .filter(user_company::Column::Status.eq("active"))
        .find_also_related(company::Entity)
        .all(db)
        .await?;
    let mut list: Vec<CompanyChoice> = rows
        .into_iter()
        .filter_map(|(u, c)| c.filter(|c| c.status == "active").map(|c| (u, c)))
        .map(|(u, c)| CompanyChoice { tenant_id: c.id.clone(), cnpj: c.id, trade_name: c.trade_name, roles: u.roles })
        .collect();
    list.sort_by(|a, b| a.trade_name.cmp(&b.trade_name).then(a.tenant_id.cmp(&b.tenant_id)));
    Ok(list)
}

async fn lock_user(db: &impl ConnectionTrait, id: Uuid) -> Result<custom_user::Model> {
    custom_user::Entity::find_by_id(id).lock_exclusive().one(db).await?.ok_or(Error::NotFound)
}

async fn revoke_family(db: &impl ConnectionTrait, family: Uuid) -> Result<()> {
    refresh_token::Entity::update_many()
        .col_expr(refresh_token::Column::RevokedAt, Expr::value(clock::now()))
        .filter(refresh_token::Column::FamilyId.eq(family))
        .filter(refresh_token::Column::RevokedAt.is_null())
        .exec(db)
        .await?;
    Ok(())
}

/// Ends every session of the user, but the one kept
async fn revoke_user(db: &impl ConnectionTrait, user: Uuid, kept: Option<Uuid>) -> Result<()> {
    let mut update = refresh_token::Entity::update_many()
        .col_expr(refresh_token::Column::RevokedAt, Expr::value(clock::now()))
        .filter(refresh_token::Column::UserId.eq(user))
        .filter(refresh_token::Column::RevokedAt.is_null());
    if let Some(kept) = kept {
        update = update.filter(refresh_token::Column::FamilyId.ne(kept));
    }
    update.exec(db).await?;
    Ok(())
}

fn check_policy(field: &str, password: &str, email: &str) -> Result<()> {
    let errors = security::policy_errors(Some(password), email);
    if errors.is_empty() {
        return Ok(());
    }
    Err(Error::Invalid([(field.to_string(), errors)].into()))
}

impl Auth {
    /// The tokens of the user in the company, in the transaction: a refresh token (a new
    /// session, or the next of its family), the last company of the user, the company marked
    /// as in use (its inactivity countdown starts over) and the access token with the roles
    async fn issue(&self, txn: &DatabaseTransaction, user: custom_user::Model, company_id: &str, family: Option<Uuid>,
        client: &Client) -> Result<(AuthResponse, Uuid)> {
        let membership = user_company::Entity::find()
            .filter(user_company::Column::UserId.eq(user.id))
            .filter(user_company::Column::CompanyId.eq(company_id))
            .filter(user_company::Column::Status.eq("active"))
            .one(txn)
            .await?
            .ok_or_else(Error::inactive)?
            .membership_id;
        let row = company::Entity::find_by_id(company_id.to_string())
            .one(txn)
            .await?
            .filter(|c| c.status == "active")
            .ok_or_else(Error::inactive)?;
        tenant::enter(txn, company_id).await?;
        let access: Access = access::read(txn, company_id, membership).await?;
        if !access.active {
            return Err(Error::inactive());
        }
        let now = clock::now();
        let refresh = security::new_token();
        let refresh_id = Uuid::now_v7();
        let session = family.unwrap_or_else(Uuid::now_v7);
        let refresh_expires = now + Duration::days(self.refresh_ttl_days);
        refresh_token::Entity::insert(refresh_token::ActiveModel {
            id: Set(refresh_id),
            user_id: Set(user.id),
            company_id: Set(company_id.to_string()),
            family_id: Set(session),
            token_hash: Set(security::token_hash(&refresh)),
            expires_at: Set(refresh_expires),
            revoked_at: Set(None),
            replaced_by: Set(None),
            user_agent: Set(client.user_agent.clone()),
            ip: Set(client.ip.clone()),
            created_at: Set(now),
        })
        .exec_without_returning(txn)
        .await?;
        let mut u = user.clone().into_active_model();
        u.last_tenant_id = Set(Some(company_id.to_string()));
        u.update(txn).await?;
        let mut c = row.clone().into_active_model();
        c.last_access_at = Set(Some(now));
        c.inactivity_warnings = Set(0);
        c.update(txn).await?;
        let (token, expires) = self
            .jwt
            .issue(&Grant { user: user.id, email: &user.email, roles: &access.roles, company: company_id, membership, session })
            .map_err(|e| Error::Db(sea_orm::DbErr::Custom(e)))?;
        let access_expires = chrono::DateTime::from_timestamp(expires as i64, 0).unwrap_or_default().fixed_offset();
        let response = AuthResponse {
            access_token: token,
            access_token_expires_at: access_expires,
            refresh_token: refresh,
            refresh_token_expires_at: refresh_expires,
            user: user_view(&self.images, &user),
            company: company_view(&self.images, &row),
            permissions: access.visible_permissions(),
            roles: access.roles,
            companies: active_companies(txn, user.id).await?,
        };
        Ok((response, refresh_id))
    }

    /// A new company with its owner (a new user), its seed and the owner membership in one
    /// transaction; then the tokens of the owner
    pub async fn sign_up(&self, user: SignUpUser, company: SignUpCompany, client: &Client) -> Result<AuthResponse> {
        let cnpj = crate::documents::normalize_cnpj(&company.cnpj);
        let email = normalize_email(&user.email);
        let mut errors = Fields::default();
        if !crate::documents::is_valid_cnpj(&cnpj) {
            errors.add("company.cnpj", "CNPJ inválido.");
        }
        if user.accept_terms != Some(true) {
            errors.add("user.acceptTerms", "É preciso aceitar os termos de uso.");
        }
        for message in security::policy_errors(Some(&user.password), &email) {
            errors.add("user.password", message);
        }
        let tax_regime = company.tax_regime.clone().unwrap_or_else(|| "simples_nacional".into());
        if !TAX_REGIMES.contains(&tax_regime.as_str()) {
            errors.add("company.taxRegime", "Regime tributário inválido.");
        }
        errors.check()?;
        if company::Entity::find_by_id(cnpj.clone()).one(&self.db).await?.is_some() {
            return Err(Error::Conflict("company_already_registered", "Empresa já cadastrada.".into()));
        }
        if custom_user::Entity::find().filter(custom_user::Column::Email.eq(&email)).one(&self.db).await?.is_some() {
            return Err(Error::Conflict("email_already_registered", "E-mail já cadastrado.".into()));
        }
        let hash = self.passwords.hash(&user.password).await;
        let user_id = Uuid::now_v7();
        let now = clock::now();
        let txn = self.db.begin().await?;
        let a = company.address;
        company::Entity::insert(company::ActiveModel {
            id: Set(cnpj.clone()),
            created_at: Set(Some(now)),
            created_by: Set(None),
            updated_at: Set(Some(now)),
            updated_by: Set(None),
            legal_name: Set(company.legal_name),
            trade_name: Set(company.trade_name.clone()),
            tax_regime: Set(tax_regime),
            state_registration: Set(company.state_registration),
            email: Set(company.email.as_deref().map(normalize_email)),
            phone: Set(company.phone),
            zip_code: Set(a.zip_code),
            street: Set(a.street),
            number: Set(a.number),
            complement: Set(a.complement),
            district: Set(a.district),
            city: Set(a.city),
            city_ibge_code: Set(a.city_ibge_code),
            state: Set(a.state),
            status: Set("active".into()),
            terms_version: Set(Some(TERMS_VERSION.into())),
            logo_path: Set(None),
            last_access_at: Set(Some(now)),
            inactivity_warnings: Set(0),
            inactivity_warned_at: Set(None),
        })
        .exec_without_returning(&txn)
        .await?;
        custom_user::Entity::insert(custom_user::ActiveModel {
            id: Set(user_id),
            name: Set(user.name.clone()),
            email: Set(email.clone()),
            password_hash: Set(hash),
            phone: Set(user.phone),
            locale: Set("pt-BR".into()),
            terms_accepted_at: Set(Some(now)),
            password_changed_at: Set(None),
            avatar_path: Set(None),
            last_login_at: Set(None),
            last_tenant_id: Set(None),
            failed_login_count: Set(0),
            locked_until: Set(None),
            created_at: Set(Some(now)),
            created_by: Set(None),
            updated_at: Set(Some(now)),
            updated_by: Set(None),
        })
        .exec_without_returning(&txn)
        .await?;
        tenant::enter(&txn, &cnpj).await?;
        let owner = seeder::seed(&txn, &cnpj).await?;
        let mut trail = Trail::new(&cnpj, Some(user_id));
        memberships::create(&txn, &mut trail, &cnpj, Some(user_id), user_id, vec![owner], vec![], true).await?;
        mail::enqueue(&txn, Some(&cnpj), &email, "welcome",
            json!({ "name": user.name, "company": company.trade_name, "link": self.web_url })).await?;
        let created = custom_user::Entity::find_by_id(user_id).one(&txn).await?.ok_or(Error::NotFound)?;
        let (response, _) = self.issue(&txn, created, &cnpj, None, client).await?;
        txn.commit().await?;
        Ok(response)
    }

    /// The tokens of the user in the asked company, else the last one used, else the first by
    /// trade name. Five wrong passwords lock the account for 15 minutes; an unknown e-mail
    /// costs the time of a password check, so the answer does not tell it apart.
    pub async fn sign_in(&self, email: &str, password: &str, tenant_id: Option<&str>, client: &Client) -> Result<AuthResponse> {
        let email = normalize_email(email);
        let now = clock::now();
        let Some(found) = custom_user::Entity::find().filter(custom_user::Column::Email.eq(&email)).one(&self.db).await? else {
            self.passwords.match_dummy(password).await;
            return Err(Error::invalid_credentials());
        };
        if found.locked_until.is_some_and(|until| until > now) {
            return Err(Error::Unauthorized("account_locked",
                "Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos."));
        }
        let matches = self.passwords.matches(password, &found.password_hash).await;
        let txn = self.db.begin().await?;
        let user = lock_user(&txn, found.id).await?;
        let mut u = user.clone().into_active_model();
        if !matches {
            let failed = user.failed_login_count + 1;
            if failed >= MAX_FAILED_LOGINS {
                u.failed_login_count = Set(0);
                u.locked_until = Set(Some(now + Duration::minutes(15)));
            } else {
                u.failed_login_count = Set(failed);
            }
            // The count survives the 401
            u.update(&txn).await?;
            txn.commit().await?;
            return Err(Error::invalid_credentials());
        }
        if security::needs_rehash(&user.password_hash) {
            u.password_hash = Set(self.passwords.hash(password).await);
        }
        u.failed_login_count = Set(0);
        u.locked_until = Set(None);
        u.last_login_at = Set(Some(now));
        let user = u.update(&txn).await?;
        let ids: Vec<String> = active_companies(&txn, user.id).await?.into_iter().map(|c| c.tenant_id).collect();
        if ids.is_empty() {
            return Err(Error::Forbidden("membership_inactive", "Este usuário não tem acesso a nenhuma empresa ativa.".into()));
        }
        let company = match tenant_id {
            Some(t) if ids.iter().any(|i| i == t) => t.to_string(),
            Some(_) => return Err(Error::inactive()),
            None => user.last_tenant_id.clone().filter(|last| ids.contains(last)).unwrap_or_else(|| ids[0].clone()),
        };
        let (response, _) = self.issue(&txn, user, &company, None, client).await?;
        txn.commit().await?;
        Ok(response)
    }

    /// The next tokens of the session; the refresh token used is revoked. A revoked token used
    /// again may have been stolen, so its whole session ends.
    pub async fn refresh(&self, token: &str, client: &Client) -> Result<AuthResponse> {
        let txn = self.db.begin().await?;
        let found = refresh_token::Entity::find()
            .filter(refresh_token::Column::TokenHash.eq(security::token_hash(token)))
            .lock_exclusive()
            .one(&txn)
            .await?
            .ok_or_else(Error::invalid_refresh)?;
        if found.revoked_at.is_some() {
            revoke_family(&txn, found.family_id).await?;
            txn.commit().await?;
            return Err(Error::invalid_refresh());
        }
        if found.expires_at <= clock::now() {
            return Err(Error::Unauthorized("token_expired", "Sessão expirada. Entre de novo."));
        }
        let user = custom_user::Entity::find_by_id(found.user_id).one(&txn).await?.ok_or_else(Error::invalid_refresh)?;
        let (response, next) = self.issue(&txn, user, &found.company_id, Some(found.family_id), client).await?;
        let mut t = found.into_active_model();
        t.revoked_at = Set(Some(clock::now()));
        t.replaced_by = Set(Some(next));
        t.update(&txn).await?;
        txn.commit().await?;
        Ok(response)
    }

    /// Ends the session (of the access token, or of the refresh token sent), or all of them
    pub async fn sign_out(&self, caller: &Session, refresh: Option<&str>, all_devices: bool) -> Result<()> {
        let txn = self.db.begin().await?;
        if all_devices {
            revoke_user(&txn, caller.user, None).await?;
        } else {
            let mut family = caller.session;
            if let Some(refresh) = refresh {
                let found = refresh_token::Entity::find()
                    .filter(refresh_token::Column::TokenHash.eq(security::token_hash(refresh)))
                    .one(&txn)
                    .await?;
                if let Some(found) = found.filter(|t| t.user_id == caller.user) {
                    family = Some(found.family_id);
                }
            }
            if let Some(f) = family {
                revoke_family(&txn, f).await?;
            }
        }
        txn.commit().await?;
        Ok(())
    }

    /// A new session in another company of the user; the current one ends
    pub async fn switch_tenant(&self, caller: &Session, tenant_id: &str, client: &Client) -> Result<AuthResponse> {
        if !crate::documents::is_tenant_id(tenant_id) {
            return Err(Error::inactive());
        }
        let txn = self.db.begin().await?;
        let user = custom_user::Entity::find_by_id(caller.user).one(&txn).await?.ok_or(Error::NotFound)?;
        let (response, _) = self.issue(&txn, user, tenant_id, None, client).await?;
        if let Some(session) = caller.session {
            revoke_family(&txn, session).await?;
        }
        txn.commit().await?;
        Ok(response)
    }

    /// The user, the company of the token and what the user may do there
    pub async fn me(&self, caller: &Session) -> Result<MeResponse> {
        let membership = caller.membership.ok_or(Error::Unauthorized("token_invalid", "Token de acesso inválido ou expirado."))?;
        let access = self.accesses.load(&self.db, &caller.company, membership).await?;
        let user = custom_user::Entity::find_by_id(caller.user).one(&self.db).await?.ok_or(Error::NotFound)?;
        let row = company::Entity::find_by_id(caller.company.clone()).one(&self.db).await?.ok_or_else(Error::inactive)?;
        Ok(MeResponse {
            user: user_view(&self.images, &user),
            company: company_view(&self.images, &row),
            permissions: access.visible_permissions(),
            roles: access.roles,
            stores: access.stores,
            companies: active_companies(&self.db, user.id).await?,
        })
    }

    /// Replaces (or with none removes) the avatar of the user, kept in users/{userId}/avatar:
    /// the user is global, so the key has no company prefix
    pub async fn replace_avatar(&self, caller: &Session, data: Option<Vec<u8>>) -> Result<()> {
        let user = caller.user;
        self.images.replace(&format!("users/{user}/avatar"), data, async |key| {
            let txn = self.db.begin().await?;
            let found = lock_user(&txn, user).await?;
            let previous = found.avatar_path.clone();
            let mut u = found.into_active_model();
            u.avatar_path = Set(key);
            u.updated_at = Set(Some(clock::now()));
            u.update(&txn).await?;
            txn.commit().await?;
            Ok((previous, ()))
        }).await
    }

    /// Replaces (or with none removes) the logo of the company of the caller, kept in
    /// {companyId}/company/logo; answers the company
    pub async fn replace_logo(&self, caller: &Session, data: Option<Vec<u8>>) -> Result<CompanyView> {
        let id = caller.company.clone();
        self.images.replace(&format!("{id}/company/logo"), data, async |key| {
            let txn = self.db.begin().await?;
            let found = company::Entity::find_by_id(id.clone()).lock_exclusive().one(&txn).await?.ok_or(Error::NotFound)?;
            let previous = found.logo_path.clone();
            let mut c = found.into_active_model();
            c.logo_path = Set(key);
            c.updated_at = Set(Some(clock::now()));
            let saved = c.update(&txn).await?;
            txn.commit().await?;
            Ok((previous, company_view(&self.images, &saved)))
        }).await
    }

    /// The name, phone and locale of the user (a locale left out is kept)
    pub async fn update_me(&self, caller: &Session, name: String, phone: Option<String>, locale: Option<String>) -> Result<MeResponse> {
        let txn = self.db.begin().await?;
        let user = lock_user(&txn, caller.user).await?;
        let mut u = user.into_active_model();
        u.name = Set(name);
        u.phone = Set(phone);
        if let Some(locale) = locale {
            u.locale = Set(locale);
        }
        u.updated_at = Set(Some(clock::now()));
        u.updated_by = Set(Some(caller.user));
        u.update(&txn).await?;
        txn.commit().await?;
        self.me(caller).await
    }

    /// The live sessions of the user, the newest first
    pub async fn sessions(&self, caller: &Session) -> Result<Vec<SessionView>> {
        let now = clock::now();
        let live = refresh_token::Entity::find()
            .filter(refresh_token::Column::UserId.eq(caller.user))
            .filter(refresh_token::Column::RevokedAt.is_null())
            .filter(refresh_token::Column::ExpiresAt.gt(now))
            .order_by_desc(refresh_token::Column::CreatedAt)
            .find_also_related(company::Entity)
            .all(&self.db)
            .await?;
        let families: Vec<Uuid> = live.iter().map(|(t, _)| t.family_id).collect();
        let starts: Vec<(Uuid, Instant)> = refresh_token::Entity::find()
            .select_only()
            .column(refresh_token::Column::FamilyId)
            .column_as(refresh_token::Column::CreatedAt.min(), "started")
            .filter(refresh_token::Column::UserId.eq(caller.user))
            .filter(refresh_token::Column::FamilyId.is_in(families))
            .group_by(refresh_token::Column::FamilyId)
            .into_tuple()
            .all(&self.db)
            .await?;
        Ok(live
            .into_iter()
            .map(|(t, c)| SessionView {
                family_id: t.family_id,
                company_id: t.company_id,
                company_name: c.map(|c| c.trade_name),
                started_at: starts.iter().find(|(f, _)| *f == t.family_id).map_or(t.created_at, |(_, s)| *s),
                last_used_at: t.created_at,
                expires_at: t.expires_at,
                user_agent: t.user_agent,
                ip: t.ip,
                current: caller.session == Some(t.family_id),
            })
            .collect())
    }

    /// Ends a live session of the user (404 for another one)
    pub async fn end_session(&self, caller: &Session, family: Uuid) -> Result<()> {
        let txn = self.db.begin().await?;
        let live = refresh_token::Entity::find()
            .filter(refresh_token::Column::UserId.eq(caller.user))
            .filter(refresh_token::Column::FamilyId.eq(family))
            .filter(refresh_token::Column::RevokedAt.is_null())
            .one(&txn)
            .await?;
        if live.is_none() {
            return Err(Error::NotFound);
        }
        revoke_family(&txn, family).await?;
        txn.commit().await?;
        Ok(())
    }

    /// The other sessions of the user end, this one stays
    pub async fn change_password(&self, caller: &Session, current: &str, new: &str) -> Result<()> {
        let txn = self.db.begin().await?;
        let user = lock_user(&txn, caller.user).await?;
        if !self.passwords.matches(current, &user.password_hash).await {
            return Err(Error::invalid("currentPassword", "Senha atual incorreta."));
        }
        check_policy("newPassword", new, &user.email)?;
        let now = clock::now();
        let id = user.id;
        let mut u = user.into_active_model();
        u.password_hash = Set(self.passwords.hash(new).await);
        u.password_changed_at = Set(Some(now));
        u.updated_at = Set(Some(now));
        u.update(&txn).await?;
        revoke_user(&txn, id, caller.session).await?;
        txn.commit().await?;
        Ok(())
    }

    /// E-mails a link to choose a new password; the same answer whether the e-mail has an account
    pub async fn recover_password(&self, email: &str, client: &Client) -> Result<()> {
        let email = normalize_email(email);
        let txn = self.db.begin().await?;
        if let Some(user) = custom_user::Entity::find().filter(custom_user::Column::Email.eq(&email)).one(&txn).await? {
            let token = security::new_token();
            let now = clock::now();
            password_reset_token::Entity::insert(password_reset_token::ActiveModel {
                id: Set(Uuid::now_v7()),
                user_id: Set(user.id),
                token_hash: Set(security::token_hash(&token)),
                expires_at: Set(now + Duration::minutes(self.reset_ttl_minutes)),
                used_at: Set(None),
                ip: Set(client.ip.clone()),
                created_at: Set(now),
            })
            .exec_without_returning(&txn)
            .await?;
            mail::enqueue(&txn, None, &user.email, "reset_password", json!({
                "name": user.name,
                "link": format!("{}/auth/change-password?token={token}", self.web_url),
                "minutes": self.reset_ttl_minutes.to_string(),
            }))
            .await?;
        }
        txn.commit().await?;
        Ok(())
    }

    /// Every session ends, as whoever had the old password is signed out
    pub async fn reset_password(&self, token: &str, new: &str) -> Result<()> {
        let txn = self.db.begin().await?;
        let now = clock::now();
        let reset = password_reset_token::Entity::find()
            .filter(password_reset_token::Column::TokenHash.eq(security::token_hash(token)))
            .filter(password_reset_token::Column::UsedAt.is_null())
            .filter(password_reset_token::Column::ExpiresAt.gt(now))
            .lock_exclusive()
            .one(&txn)
            .await?
            .ok_or_else(|| Error::invalid("token", "Link inválido ou expirado."))?;
        let user = lock_user(&txn, reset.user_id).await?;
        check_policy("newPassword", new, &user.email)?;
        let id = user.id;
        let mut u = user.into_active_model();
        u.password_hash = Set(self.passwords.hash(new).await);
        u.password_changed_at = Set(Some(now));
        u.failed_login_count = Set(0);
        u.locked_until = Set(None);
        u.updated_at = Set(Some(now));
        u.update(&txn).await?;
        let mut r = reset.into_active_model();
        r.used_at = Set(Some(now));
        r.update(&txn).await?;
        revoke_user(&txn, id, None).await?;
        txn.commit().await?;
        Ok(())
    }

    /// The pending invitation of a token: 404 for an unknown, used or expired one
    async fn pending(&self, db: &impl ConnectionTrait, token: &str) -> Result<invitation::Model> {
        invitation::Entity::find()
            .filter(invitation::Column::TokenHash.eq(security::token_hash(token)))
            .filter(invitation::Column::Status.eq("pending"))
            .filter(invitation::Column::ExpiresAt.gt(clock::now()))
            .one(db)
            .await?
            .ok_or(Error::NotFound)
    }

    /// What the page of the invitation shows, without a token
    pub async fn invitation(&self, token: &str) -> Result<InvitationView> {
        let invitation = self.pending(&self.db, token).await?;
        let company = company::Entity::find_by_id(invitation.company_id.clone()).one(&self.db).await?.ok_or(Error::NotFound)?;
        let has_account = custom_user::Entity::find()
            .filter(custom_user::Column::Email.eq(&invitation.email))
            .one(&self.db)
            .await?
            .is_some();
        Ok(InvitationView { company_name: company.trade_name, email: invitation.email, has_account, expires_at: invitation.expires_at })
    }

    /// The user (new, or the one of the e-mail) joins the company with the roles and stores of
    /// the invitation that still exist, and gets its tokens there
    pub async fn accept_invitation(&self, token: &str, signed_in: Option<Uuid>, name: Option<&str>, password: Option<&str>,
        client: &Client) -> Result<AuthResponse> {
        let pending = self.pending(&self.db, token).await?;
        let existing = custom_user::Entity::find().filter(custom_user::Column::Email.eq(&pending.email)).one(&self.db).await?;
        let mut new_user = None;
        let user_id = match &existing {
            None => {
                let mut errors = Fields::default();
                if name.is_none_or(|n| n.trim().is_empty()) {
                    errors.add("name", "Informe o nome.");
                }
                for message in security::policy_errors(password, &pending.email) {
                    errors.add("password", message);
                }
                errors.check()?;
                new_user = Some(self.passwords.hash(password.unwrap_or_default()).await);
                Uuid::now_v7()
            }
            Some(user) => {
                let matches = match password {
                    Some(p) if signed_in != Some(user.id) => self.passwords.matches(p, &user.password_hash).await,
                    _ => signed_in == Some(user.id),
                };
                if !matches {
                    return Err(Error::invalid_credentials());
                }
                let member = user_company::Entity::find()
                    .filter(user_company::Column::UserId.eq(user.id))
                    .filter(user_company::Column::CompanyId.eq(&pending.company_id))
                    .one(&self.db)
                    .await?;
                if member.is_some() {
                    return Err(Error::Conflict("duplicate", "Você já faz parte desta empresa.".into()));
                }
                user.id
            }
        };
        let txn = tenant::begin(&self.db, &pending.company_id).await?;
        let now = clock::now();
        if let Some(hash) = new_user {
            custom_user::Entity::insert(custom_user::ActiveModel {
                id: Set(user_id), name: Set(name.unwrap_or_default().trim().to_string()), email: Set(pending.email.clone()),
                password_hash: Set(hash), phone: Set(None), locale: Set("pt-BR".into()), terms_accepted_at: Set(None),
                password_changed_at: Set(None), avatar_path: Set(None), last_login_at: Set(None), last_tenant_id: Set(None),
                failed_login_count: Set(0), locked_until: Set(None), created_at: Set(Some(now)), created_by: Set(None),
                updated_at: Set(Some(now)), updated_by: Set(None),
            })
            .exec_without_returning(&txn)
            .await?;
        }
        let row = invitation::Entity::find_by_id(pending.id).lock_exclusive().one(&txn).await?.ok_or(Error::NotFound)?;
        if row.status != "pending" {
            return Err(Error::NotFound);
        }
        let roles: Vec<RoleRef> = role::Entity::find()
            .filter(role::Column::Id.is_in(row.role_ids.clone()))
            .all(&txn)
            .await?
            .into_iter()
            .map(|r| RoleRef { id: r.id, code: r.code, name: r.name })
            .collect();
        let stores: Vec<Uuid> = store::Entity::find()
            .filter(store::Column::Id.is_in(row.store_ids.clone()))
            .select_only()
            .column(store::Column::Id)
            .into_tuple()
            .all(&txn)
            .await?;
        let mut i = row.into_active_model();
        i.status = Set("accepted".into());
        i.accepted_at = Set(Some(now));
        i.accepted_user_id = Set(Some(user_id));
        i.update(&txn).await?;
        let mut trail = Trail::new(&pending.company_id, signed_in);
        memberships::create(&txn, &mut trail, &pending.company_id, signed_in, user_id, roles, stores, false).await?;
        let user = custom_user::Entity::find_by_id(user_id).one(&txn).await?.ok_or(Error::NotFound)?;
        let (response, _) = self.issue(&txn, user, &pending.company_id, None, client).await?;
        txn.commit().await?;
        self.accesses.invalidate();
        Ok(response)
    }
}
