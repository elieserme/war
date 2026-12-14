use std::collections::HashMap;
use std::sync::Arc;

use axum::{
    Json, Router,
    extract::{Path, Query, State},
    http::{HeaderValue, StatusCode, header},
    response::{IntoResponse, Response},
    routing::{get, post},
};
use chrono::{DateTime, NaiveDate, Utc};
use rust_decimal::Decimal;
use serde::{Deserialize, Serialize};
use serde_json::Value;
use sqlx::{FromRow, PgConnection, Postgres, Transaction};
use utoipa::{IntoParams, ToSchema};
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    audit::{REV_ADD, REV_DEL, REV_MOD, RevisionView, list_revisions, list_trash, record_audit},
    auth::Caller,
    error::{AppError, AppResult, ValidationErrors},
    ids::{
        is_v7, is_valid_cnpj, is_valid_cpf, is_valid_email, is_valid_state, is_valid_zip_code,
        new_id, normalize_cnpj, normalize_email, now_utc, only_digits, today_brt,
    },
    pagination::{PageQuery, PageResponse, search_pattern},
};

pub const PARTNER_ENTITY: &str = "Partner";

pub fn routes() -> Router<Arc<AppState>> {
    Router::new()
        .route("/v1/partners", get(list_partners).post(create_partner))
        .route("/v1/partners/lookup", get(lookup_partner))
        .route("/v1/partners/trash", get(trash_partners))
        .route(
            "/v1/partners/{id}",
            get(get_partner).put(update_partner).delete(delete_partner),
        )
        .route("/v1/partners/{id}/summary", get(partner_summary))
        .route("/v1/partners/{id}/restore", post(restore_partner))
        .route("/v1/partners/{id}/revisions", get(partner_revisions))
}

fn trim_opt(s: Option<&str>) -> Option<String> {
    s.map(str::trim)
        .filter(|v| !v.is_empty())
        .map(ToOwned::to_owned)
}

#[derive(Debug, Clone, FromRow, Serialize, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PartnerAddressView {
    pub id: Uuid,
    pub kind: String,
    pub zip_code: Option<String>,
    pub street: String,
    pub number: Option<String>,
    pub complement: Option<String>,
    pub district: Option<String>,
    pub city: String,
    pub city_ibge_code: Option<String>,
    pub state: String,
    pub country: String,
    pub is_default: bool,
}

#[derive(Debug, Clone, FromRow, Serialize, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PartnerContactView {
    pub id: Uuid,
    pub name: String,
    pub role: Option<String>,
    pub email: Option<String>,
    pub phone: Option<String>,
    pub notes: Option<String>,
}

#[derive(Debug, Clone, FromRow)]
struct PartnerRow {
    id: Uuid,
    code: Option<String>,
    person_type: String,
    document: Option<String>,
    name: String,
    trade_name: Option<String>,
    state_registration: Option<String>,
    ie_indicator: String,
    municipal_registration: Option<String>,
    birth_date: Option<NaiveDate>,
    email: Option<String>,
    phone: Option<String>,
    mobile: Option<String>,
    whatsapp: Option<String>,
    is_customer: bool,
    is_supplier: bool,
    credit_limit: Decimal,
    default_payment_term_id: Option<Uuid>,
    notes: Option<String>,
    tags: Vec<String>,
    active: bool,
    created_at: Option<DateTime<Utc>>,
    updated_at: Option<DateTime<Utc>>,
}

const PARTNER_COLS: &str = r#"
    id, code, person_type, document, name, trade_name, state_registration, ie_indicator,
    municipal_registration, birth_date, email, phone, mobile, whatsapp, is_customer,
    is_supplier, credit_limit, default_payment_term_id, notes, tags, active, created_at, updated_at
"#;

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PartnerView {
    pub id: Uuid,
    pub code: Option<String>,
    pub person_type: String,
    pub document: Option<String>,
    pub name: String,
    pub trade_name: Option<String>,
    pub state_registration: Option<String>,
    pub ie_indicator: String,
    pub municipal_registration: Option<String>,
    pub birth_date: Option<NaiveDate>,
    pub email: Option<String>,
    pub phone: Option<String>,
    pub mobile: Option<String>,
    pub whatsapp: Option<String>,
    pub is_customer: bool,
    pub is_supplier: bool,
    pub credit_limit: String,
    pub default_payment_term_id: Option<Uuid>,
    pub notes: Option<String>,
    pub tags: Vec<String>,
    pub active: bool,
    pub addresses: Vec<PartnerAddressView>,
    pub contacts: Vec<PartnerContactView>,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

impl PartnerRow {
    fn into_view(
        self,
        mut addresses: Vec<PartnerAddressView>,
        contacts: Vec<PartnerContactView>,
    ) -> PartnerView {
        // Default address first (stable).
        addresses.sort_by_key(|a| if a.is_default { 0 } else { 1 });
        PartnerView {
            id: self.id,
            code: self.code,
            person_type: self.person_type,
            document: self.document,
            name: self.name,
            trade_name: self.trade_name,
            state_registration: self.state_registration,
            ie_indicator: self.ie_indicator,
            municipal_registration: self.municipal_registration,
            birth_date: self.birth_date,
            email: self.email,
            phone: self.phone,
            mobile: self.mobile,
            whatsapp: self.whatsapp,
            is_customer: self.is_customer,
            is_supplier: self.is_supplier,
            credit_limit: format!("{:.2}", self.credit_limit.round_dp(2)),
            default_payment_term_id: self.default_payment_term_id,
            notes: self.notes,
            tags: self.tags,
            active: self.active,
            addresses,
            contacts,
            created_at: self.created_at,
            updated_at: self.updated_at,
        }
    }
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PartnerAddressInput {
    pub id: Option<Uuid>,
    pub kind: Option<String>,
    pub zip_code: Option<String>,
    pub street: Option<String>,
    pub number: Option<String>,
    pub complement: Option<String>,
    pub district: Option<String>,
    pub city: Option<String>,
    pub city_ibge_code: Option<String>,
    pub state: Option<String>,
    pub country: Option<String>,
    pub is_default: Option<bool>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PartnerContactInput {
    pub id: Option<Uuid>,
    pub name: Option<String>,
    pub role: Option<String>,
    pub email: Option<String>,
    pub phone: Option<String>,
    pub notes: Option<String>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PartnerRequest {
    /// Optional client-generated UUIDv7 for offline idempotent creation.
    pub id: Option<Uuid>,
    pub code: Option<String>,
    pub person_type: Option<String>,
    pub document: Option<String>,
    pub name: Option<String>,
    pub trade_name: Option<String>,
    pub state_registration: Option<String>,
    pub ie_indicator: Option<String>,
    pub municipal_registration: Option<String>,
    pub birth_date: Option<NaiveDate>,
    pub email: Option<String>,
    pub phone: Option<String>,
    pub mobile: Option<String>,
    pub whatsapp: Option<String>,
    pub is_customer: Option<bool>,
    pub is_supplier: Option<bool>,
    pub credit_limit: Option<Decimal>,
    pub default_payment_term_id: Option<Uuid>,
    pub notes: Option<String>,
    pub tags: Option<Vec<String>>,
    pub active: Option<bool>,
    pub addresses: Option<Vec<PartnerAddressInput>>,
    pub contacts: Option<Vec<PartnerContactInput>>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct PartnerQuery {
    pub page: Option<i64>,
    pub size: Option<i64>,
    pub q: Option<String>,
    pub person_type: Option<String>,
    pub is_customer: Option<bool>,
    pub is_supplier: Option<bool>,
    pub active: Option<bool>,
}

#[derive(Debug, Deserialize, IntoParams)]
pub struct LookupDocumentQuery {
    pub document: Option<String>,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PartnerSummaryView {
    pub partner_id: String,
    pub total_sold: String,
    pub sales_count: i64,
    pub last_sale_at: Option<DateTime<Utc>>,
    pub total_purchased: String,
    pub receipts_count: i64,
    pub open_receivable: String,
    pub overdue_receivable: String,
    pub open_payable: String,
    pub open_service_orders: i64,
}

async fn load_partner_children(
    conn: &mut PgConnection,
    tenant: &str,
    ids: &[Uuid],
) -> AppResult<(
    HashMap<Uuid, Vec<PartnerAddressView>>,
    HashMap<Uuid, Vec<PartnerContactView>>,
)> {
    let mut addrs: HashMap<Uuid, Vec<PartnerAddressView>> = HashMap::new();
    let mut contacts: HashMap<Uuid, Vec<PartnerContactView>> = HashMap::new();
    if ids.is_empty() {
        return Ok((addrs, contacts));
    }
    let addr_rows: Vec<(
        Uuid,
        Uuid,
        String,
        Option<String>,
        String,
        Option<String>,
        Option<String>,
        Option<String>,
        String,
        Option<String>,
        String,
        String,
        bool,
    )> = sqlx::query_as(
        r#"
        SELECT partner_id, id, kind, zip_code, street, number, complement, district,
               city, city_ibge_code, state, country, is_default
        FROM public.partner_address
        WHERE tenant_id = $1 AND partner_id = ANY($2)
        ORDER BY id
        "#,
    )
    .bind(tenant)
    .bind(ids)
    .fetch_all(&mut *conn)
    .await?;
    for (
        pid,
        id,
        kind,
        zip_code,
        street,
        number,
        complement,
        district,
        city,
        city_ibge_code,
        state,
        country,
        is_default,
    ) in addr_rows
    {
        addrs.entry(pid).or_default().push(PartnerAddressView {
            id,
            kind,
            zip_code,
            street,
            number,
            complement,
            district,
            city,
            city_ibge_code,
            state,
            country,
            is_default,
        });
    }

    let contact_rows: Vec<(
        Uuid,
        Uuid,
        String,
        Option<String>,
        Option<String>,
        Option<String>,
        Option<String>,
    )> = sqlx::query_as(
        r#"
        SELECT partner_id, id, name, role, email, phone, notes
        FROM public.partner_contact
        WHERE tenant_id = $1 AND partner_id = ANY($2)
        ORDER BY id
        "#,
    )
    .bind(tenant)
    .bind(ids)
    .fetch_all(&mut *conn)
    .await?;
    for (pid, id, name, role, email, phone, notes) in contact_rows {
        contacts.entry(pid).or_default().push(PartnerContactView {
            id,
            name,
            role,
            email,
            phone,
            notes,
        });
    }
    Ok((addrs, contacts))
}

struct ValidAddress {
    id: Option<Uuid>,
    kind: String,
    zip_code: Option<String>,
    street: String,
    number: Option<String>,
    complement: Option<String>,
    district: Option<String>,
    city: String,
    city_ibge_code: Option<String>,
    state: String,
    country: String,
    is_default: bool,
}

struct ValidContact {
    id: Option<Uuid>,
    name: String,
    role: Option<String>,
    email: Option<String>,
    phone: Option<String>,
    notes: Option<String>,
}

struct ValidPartner {
    code: Option<String>,
    person_type: String,
    document: Option<String>,
    name: String,
    trade_name: Option<String>,
    state_registration: Option<String>,
    ie_indicator: String,
    municipal_registration: Option<String>,
    birth_date: Option<NaiveDate>,
    email: Option<String>,
    phone: Option<String>,
    mobile: Option<String>,
    whatsapp: Option<String>,
    is_customer: bool,
    is_supplier: bool,
    credit_limit: Decimal,
    default_payment_term_id: Option<Uuid>,
    notes: Option<String>,
    tags: Vec<String>,
    active: bool,
    addresses: Vec<ValidAddress>,
    contacts: Vec<ValidContact>,
}

async fn validate_partner(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    req: &PartnerRequest,
) -> AppResult<ValidPartner> {
    let mut errs = ValidationErrors::new();
    let person_type = req.person_type.as_deref().unwrap_or_default().to_string();
    if person_type != "individual" && person_type != "company" {
        errs.add("personType", "deve ser individual ou company");
    }
    let name = trim_opt(req.name.as_deref());
    match &name {
        None => errs.add("name", "obrigatório"),
        Some(v) if v.chars().count() > 255 => errs.add("name", "deve ter no máximo 255 caracteres"),
        _ => {}
    }
    let ie_indicator = req
        .ie_indicator
        .as_deref()
        .unwrap_or("non_contributor")
        .to_string();
    if !matches!(
        ie_indicator.as_str(),
        "contributor" | "exempt" | "non_contributor"
    ) {
        errs.add("ieIndicator", "indicador de IE inválido");
    }
    let is_customer = req.is_customer.unwrap_or(true);
    let is_supplier = req.is_supplier.unwrap_or(false);
    if !is_customer && !is_supplier {
        errs.add(
            "isCustomer",
            "O parceiro deve ser cliente, fornecedor ou ambos.",
        );
    }

    let document = trim_opt(req.document.as_deref()).map(|d| {
        if person_type == "company" {
            normalize_cnpj(&d)
        } else {
            only_digits(&d).unwrap_or_default()
        }
    });
    if let Some(doc) = &document {
        if person_type == "individual" && !is_valid_cpf(doc) {
            errs.add("document", "CPF inválido.");
        } else if person_type == "company" && !is_valid_cnpj(doc) {
            errs.add("document", "CNPJ inválido.");
        }
    }
    if let Some(bd) = req.birth_date {
        if bd >= today_brt() {
            errs.add("birthDate", "deve ser uma data no passado");
        }
    }
    let email = trim_opt(req.email.as_deref()).map(|e| normalize_email(&e));
    if let Some(e) = &email {
        if !is_valid_email(e) {
            errs.add("email", "e-mail inválido");
        }
        if e.chars().count() > 255 {
            errs.add("email", "deve ter no máximo 255 caracteres");
        }
    }
    let credit_limit = req.credit_limit.unwrap_or(Decimal::ZERO);
    if credit_limit.is_sign_negative() {
        errs.add("creditLimit", "deve ser >= 0");
    }

    for (field, val, max) in [
        ("code", req.code.as_deref(), 50),
        ("tradeName", req.trade_name.as_deref(), 255),
        ("stateRegistration", req.state_registration.as_deref(), 30),
        ("municipalRegistration", req.municipal_registration.as_deref(), 30),
        ("phone", req.phone.as_deref(), 20),
        ("mobile", req.mobile.as_deref(), 20),
        ("whatsapp", req.whatsapp.as_deref(), 20),
        ("notes", req.notes.as_deref(), 5000),
    ] {
        if let Some(v) = val {
            if v.chars().count() > max {
                errs.add(field, format!("deve ter no máximo {max} caracteres"));
            }
        }
    }

    let mut addresses = Vec::new();
    let mut default_count = 0usize;
    if let Some(list) = &req.addresses {
        if list.len() > 50 {
            errs.add("addresses", "deve ter no máximo 50 endereços");
        }
        for (i, a) in list.iter().enumerate() {
            let kind = a.kind.as_deref().unwrap_or("main").to_string();
            if !matches!(kind.as_str(), "main" | "billing" | "shipping" | "other") {
                errs.add(format!("addresses[{i}].kind"), "tipo de endereço inválido");
            }
            let zip = trim_opt(a.zip_code.as_deref()).and_then(|z| only_digits(&z));
            if let Some(z) = &zip {
                if !is_valid_zip_code(z) {
                    errs.add(format!("addresses[{i}].zipCode"), "CEP deve ter 8 dígitos.");
                }
            }
            let street = trim_opt(a.street.as_deref());
            if street.is_none() {
                errs.add(format!("addresses[{i}].street"), "obrigatório");
            }
            let city = trim_opt(a.city.as_deref());
            if city.is_none() {
                errs.add(format!("addresses[{i}].city"), "obrigatório");
            }
            let state = trim_opt(a.state.as_deref()).map(|s| s.to_ascii_uppercase());
            match &state {
                None => errs.add(format!("addresses[{i}].state"), "obrigatório"),
                Some(uf) if !is_valid_state(uf) => {
                    errs.add(format!("addresses[{i}].state"), "UF inválida.");
                }
                _ => {}
            }
            let country = a.country.as_deref().unwrap_or("BR").trim().to_ascii_uppercase();
            if country.len() != 2 || !country.bytes().all(|b| b.is_ascii_uppercase()) {
                errs.add(format!("addresses[{i}].country"), "país inválido (ISO-2)");
            }
            let is_default = a.is_default.unwrap_or(false);
            if is_default {
                default_count += 1;
            }
            if let (Some(st), Some(ct), Some(uf)) = (street, city, state) {
                addresses.push(ValidAddress {
                    id: a.id,
                    kind,
                    zip_code: zip,
                    street: st,
                    number: trim_opt(a.number.as_deref()),
                    complement: trim_opt(a.complement.as_deref()),
                    district: trim_opt(a.district.as_deref()),
                    city: ct,
                    city_ibge_code: trim_opt(a.city_ibge_code.as_deref()),
                    state: uf,
                    country,
                    is_default,
                });
            }
        }
    }
    if default_count > 1 {
        errs.add("addresses", "Só um endereço pode ser o padrão.");
    }

    let mut contacts = Vec::new();
    if let Some(list) = &req.contacts {
        if list.len() > 50 {
            errs.add("contacts", "deve ter no máximo 50 contatos");
        }
        for (i, c) in list.iter().enumerate() {
            let cname = trim_opt(c.name.as_deref());
            if cname.is_none() {
                errs.add(format!("contacts[{i}].name"), "obrigatório");
            }
            let cemail = trim_opt(c.email.as_deref()).map(|e| normalize_email(&e));
            if let Some(e) = &cemail {
                if !is_valid_email(e) {
                    errs.add(format!("contacts[{i}].email"), "e-mail inválido");
                }
            }
            if let Some(n) = cname {
                contacts.push(ValidContact {
                    id: c.id,
                    name: n,
                    role: trim_opt(c.role.as_deref()),
                    email: cemail,
                    phone: trim_opt(c.phone.as_deref()),
                    notes: trim_opt(c.notes.as_deref()),
                });
            }
        }
    }

    let mut tags = Vec::new();
    if let Some(list) = &req.tags {
        for (i, t) in list.iter().enumerate() {
            let tr = t.trim();
            if tr.is_empty() || tr.chars().count() > 50 {
                errs.add(format!("tags[{i}]"), "tag inválida");
            } else {
                tags.push(tr.to_string());
            }
        }
    }
    errs.check()?;

    if let Some(term_id) = req.default_payment_term_id {
        let ok: bool = sqlx::query_scalar(
            "SELECT EXISTS (SELECT 1 FROM public.payment_term WHERE tenant_id = $1 AND id = $2)",
        )
        .bind(tenant)
        .bind(term_id)
        .fetch_one(&mut **tx)
        .await?;
        if !ok {
            return Err(AppError::invalid(
                "defaultPaymentTermId",
                "Condição de pagamento não encontrada.",
            ));
        }
    }

    Ok(ValidPartner {
        code: trim_opt(req.code.as_deref()),
        person_type,
        document,
        name: name.unwrap(),
        trade_name: trim_opt(req.trade_name.as_deref()),
        state_registration: trim_opt(req.state_registration.as_deref()),
        ie_indicator,
        municipal_registration: trim_opt(req.municipal_registration.as_deref()),
        birth_date: req.birth_date,
        email,
        phone: trim_opt(req.phone.as_deref()),
        mobile: trim_opt(req.mobile.as_deref()),
        whatsapp: trim_opt(req.whatsapp.as_deref()),
        is_customer,
        is_supplier,
        credit_limit: credit_limit.round_dp(2),
        default_payment_term_id: req.default_payment_term_id,
        notes: trim_opt(req.notes.as_deref()),
        tags,
        active: req.active.unwrap_or(true),
        addresses,
        contacts,
    })
}

async fn sync_partner_children(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    partner_id: Uuid,
    actor: Uuid,
    now: DateTime<Utc>,
    addresses: &[ValidAddress],
    contacts: &[ValidContact],
) -> AppResult<(Vec<PartnerAddressView>, Vec<PartnerContactView>)> {
    let existing_addrs: Vec<Uuid> = sqlx::query_scalar(
        "SELECT id FROM public.partner_address WHERE tenant_id = $1 AND partner_id = $2",
    )
    .bind(tenant)
    .bind(partner_id)
    .fetch_all(&mut **tx)
    .await?;

    let mut kept_addrs = Vec::new();
    let mut out_addrs = Vec::with_capacity(addresses.len());
    for a in addresses {
        if let Some(aid) = a.id {
            if existing_addrs.contains(&aid) {
                sqlx::query(
                    r#"
                    UPDATE public.partner_address
                    SET kind=$3, zip_code=$4, street=$5, number=$6, complement=$7, district=$8,
                        city=$9, city_ibge_code=$10, state=$11, country=$12, is_default=$13,
                        updated_at=$14, updated_by=$15
                    WHERE tenant_id=$1 AND id=$2
                    "#,
                )
                .bind(tenant)
                .bind(aid)
                .bind(&a.kind)
                .bind(&a.zip_code)
                .bind(&a.street)
                .bind(&a.number)
                .bind(&a.complement)
                .bind(&a.district)
                .bind(&a.city)
                .bind(&a.city_ibge_code)
                .bind(&a.state)
                .bind(&a.country)
                .bind(a.is_default)
                .bind(now)
                .bind(actor)
                .execute(&mut **tx)
                .await?;
                kept_addrs.push(aid);
                out_addrs.push(PartnerAddressView {
                    id: aid,
                    kind: a.kind.clone(),
                    zip_code: a.zip_code.clone(),
                    street: a.street.clone(),
                    number: a.number.clone(),
                    complement: a.complement.clone(),
                    district: a.district.clone(),
                    city: a.city.clone(),
                    city_ibge_code: a.city_ibge_code.clone(),
                    state: a.state.clone(),
                    country: a.country.clone(),
                    is_default: a.is_default,
                });
                continue;
            }
        }
        let aid = new_id();
        sqlx::query(
            r#"
            INSERT INTO public.partner_address (
                tenant_id, id, partner_id, kind, zip_code, street, number, complement, district,
                city, city_ibge_code, state, country, is_default, created_at, created_by, updated_at, updated_by
            )
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$15,$16)
            "#,
        )
        .bind(tenant)
        .bind(aid)
        .bind(partner_id)
        .bind(&a.kind)
        .bind(&a.zip_code)
        .bind(&a.street)
        .bind(&a.number)
        .bind(&a.complement)
        .bind(&a.district)
        .bind(&a.city)
        .bind(&a.city_ibge_code)
        .bind(&a.state)
        .bind(&a.country)
        .bind(a.is_default)
        .bind(now)
        .bind(actor)
        .execute(&mut **tx)
        .await?;
        kept_addrs.push(aid);
        out_addrs.push(PartnerAddressView {
            id: aid,
            kind: a.kind.clone(),
            zip_code: a.zip_code.clone(),
            street: a.street.clone(),
            number: a.number.clone(),
            complement: a.complement.clone(),
            district: a.district.clone(),
            city: a.city.clone(),
            city_ibge_code: a.city_ibge_code.clone(),
            state: a.state.clone(),
            country: a.country.clone(),
            is_default: a.is_default,
        });
    }
    for old in existing_addrs {
        if !kept_addrs.contains(&old) {
            sqlx::query("DELETE FROM public.partner_address WHERE tenant_id = $1 AND id = $2")
                .bind(tenant)
                .bind(old)
                .execute(&mut **tx)
                .await?;
        }
    }

    let existing_contacts: Vec<Uuid> = sqlx::query_scalar(
        "SELECT id FROM public.partner_contact WHERE tenant_id = $1 AND partner_id = $2",
    )
    .bind(tenant)
    .bind(partner_id)
    .fetch_all(&mut **tx)
    .await?;

    let mut kept_contacts = Vec::new();
    let mut out_contacts = Vec::with_capacity(contacts.len());
    for c in contacts {
        if let Some(cid) = c.id {
            if existing_contacts.contains(&cid) {
                sqlx::query(
                    r#"
                    UPDATE public.partner_contact
                    SET name=$3, role=$4, email=$5, phone=$6, notes=$7, updated_at=$8, updated_by=$9
                    WHERE tenant_id=$1 AND id=$2
                    "#,
                )
                .bind(tenant)
                .bind(cid)
                .bind(&c.name)
                .bind(&c.role)
                .bind(&c.email)
                .bind(&c.phone)
                .bind(&c.notes)
                .bind(now)
                .bind(actor)
                .execute(&mut **tx)
                .await?;
                kept_contacts.push(cid);
                out_contacts.push(PartnerContactView {
                    id: cid,
                    name: c.name.clone(),
                    role: c.role.clone(),
                    email: c.email.clone(),
                    phone: c.phone.clone(),
                    notes: c.notes.clone(),
                });
                continue;
            }
        }
        let cid = new_id();
        sqlx::query(
            r#"
            INSERT INTO public.partner_contact (
                tenant_id, id, partner_id, name, role, email, phone, notes,
                created_at, created_by, updated_at, updated_by
            )
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$9,$10)
            "#,
        )
        .bind(tenant)
        .bind(cid)
        .bind(partner_id)
        .bind(&c.name)
        .bind(&c.role)
        .bind(&c.email)
        .bind(&c.phone)
        .bind(&c.notes)
        .bind(now)
        .bind(actor)
        .execute(&mut **tx)
        .await?;
        kept_contacts.push(cid);
        out_contacts.push(PartnerContactView {
            id: cid,
            name: c.name.clone(),
            role: c.role.clone(),
            email: c.email.clone(),
            phone: c.phone.clone(),
            notes: c.notes.clone(),
        });
    }
    for old in existing_contacts {
        if !kept_contacts.contains(&old) {
            sqlx::query("DELETE FROM public.partner_contact WHERE tenant_id = $1 AND id = $2")
                .bind(tenant)
                .bind(old)
                .execute(&mut **tx)
                .await?;
        }
    }

    Ok((out_addrs, out_contacts))
}

#[utoipa::path(
    get,
    path = "/v1/partners",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(PartnerQuery),
    responses((status = 200, description = "Parceiros (clientes/fornecedores)", body = [PartnerView]))
)]
pub async fn list_partners(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<PartnerQuery>,
) -> AppResult<PageResponse<PartnerView>> {
    let tenant = caller.allow("partners.read")?;
    let page = query.page.unwrap_or(0);
    let size = query.size.unwrap_or(20).min(crate::core::pagination::MAX_PAGE_SIZE);
    if page < 0 || size <= 0 {
        return Err(AppError::bad_request("Parâmetros de paginação inválidos."));
    }
    let q = query.q.unwrap_or_default().trim().to_string();
    let pat = search_pattern(&q);

    let where_sql = r#"
        WHERE tenant_id = $1
          AND ($2::text IS NULL OR person_type = $2)
          AND ($3::bool IS NULL OR is_customer = $3)
          AND ($4::bool IS NULL OR is_supplier = $4)
          AND ($5::bool IS NULL OR active = $5)
          AND ($6 = '' OR public.search_text(name) LIKE public.search_text($7)
               OR public.search_text(COALESCE(trade_name, '')) LIKE public.search_text($7)
               OR public.search_text(COALESCE(document, '')) LIKE public.search_text($7)
               OR public.search_text(COALESCE(email, '')) LIKE public.search_text($7)
               OR public.search_text(COALESCE(phone, '')) LIKE public.search_text($7)
               OR public.search_text(COALESCE(mobile, '')) LIKE public.search_text($7))
    "#;
    let total: i64 = sqlx::query_scalar(&format!("SELECT COUNT(*) FROM public.partner {where_sql}"))
        .bind(tenant)
        .bind(&query.person_type)
        .bind(query.is_customer)
        .bind(query.is_supplier)
        .bind(query.active)
        .bind(&q)
        .bind(&pat)
        .fetch_one(&state.db)
        .await?;

    let rows: Vec<PartnerRow> = sqlx::query_as(&format!(
        "SELECT {PARTNER_COLS} FROM public.partner {where_sql} ORDER BY name, id LIMIT $8 OFFSET $9"
    ))
    .bind(tenant)
    .bind(&query.person_type)
    .bind(query.is_customer)
    .bind(query.is_supplier)
    .bind(query.active)
    .bind(&q)
    .bind(&pat)
    .bind(size)
    .bind(page * size)
    .fetch_all(&state.db)
    .await?;

    let ids: Vec<Uuid> = rows.iter().map(|r| r.id).collect();
    let mut conn = state.db.acquire().await?;
    let (mut addrs, mut contacts) = load_partner_children(&mut conn, tenant, &ids).await?;
    let items = rows
        .into_iter()
        .map(|r| {
            let a = addrs.remove(&r.id).unwrap_or_default();
            let c = contacts.remove(&r.id).unwrap_or_default();
            r.into_view(a, c)
        })
        .collect();

    Ok(PageResponse {
        items,
        page,
        size,
        total,
        base_path: "/v1/partners".to_string(),
    })
}

#[utoipa::path(
    get,
    path = "/v1/partners/lookup",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(LookupDocumentQuery),
    responses((status = 200, description = "Parceiro por CPF ou CNPJ", body = PartnerView))
)]
pub async fn lookup_partner(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<LookupDocumentQuery>,
) -> AppResult<Json<PartnerView>> {
    let tenant = caller.allow("partners.read")?;
    let raw = query.document.unwrap_or_default();
    let doc = normalize_cnpj(&raw);
    if doc.is_empty() {
        return Err(AppError::invalid("document", "Informe o documento."));
    }
    let row: PartnerRow = sqlx::query_as(&format!(
        "SELECT {PARTNER_COLS} FROM public.partner WHERE tenant_id = $1 AND document = $2 LIMIT 1"
    ))
    .bind(tenant)
    .bind(&doc)
    .fetch_optional(&state.db)
    .await?
    .ok_or_else(AppError::not_found)?;

    let mut conn = state.db.acquire().await?;
    let (mut addrs, mut contacts) = load_partner_children(&mut conn, tenant, &[row.id]).await?;
    let a = addrs.remove(&row.id).unwrap_or_default();
    let c = contacts.remove(&row.id).unwrap_or_default();
    Ok(Json(row.into_view(a, c)))
}

#[utoipa::path(
    get,
    path = "/v1/partners/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do parceiro")),
    responses((status = 200, description = "Parceiro encontrado", body = PartnerView))
)]
pub async fn get_partner(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<PartnerView>> {
    let tenant = caller.allow("partners.read")?;
    let row: PartnerRow = sqlx::query_as(&format!(
        "SELECT {PARTNER_COLS} FROM public.partner WHERE tenant_id = $1 AND id = $2"
    ))
    .bind(tenant)
    .bind(id)
    .fetch_optional(&state.db)
    .await?
    .ok_or_else(AppError::not_found)?;

    let mut conn = state.db.acquire().await?;
    let (mut addrs, mut contacts) = load_partner_children(&mut conn, tenant, &[id]).await?;
    Ok(Json(row.into_view(
        addrs.remove(&id).unwrap_or_default(),
        contacts.remove(&id).unwrap_or_default(),
    )))
}

#[utoipa::path(
    post,
    path = "/v1/partners",
    tag = "registers",
    security(("bearerAuth" = [])),
    request_body = PartnerRequest,
    responses((status = 201, description = "Parceiro criado", body = PartnerView))
)]
pub async fn create_partner(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<PartnerRequest>,
) -> AppResult<Response> {
    let tenant = caller.allow("partners.create")?;
    caller.require_writable()?;

    let id = match req.id {
        Some(client_id) => {
            if !is_v7(client_id) {
                return Err(AppError::invalid("id", "O id deve ser um UUIDv7 válido."));
            }
            // Idempotent offline sync: return existing partner if already created.
            let existing: Option<PartnerRow> = sqlx::query_as(&format!(
                "SELECT {PARTNER_COLS} FROM public.partner WHERE tenant_id = $1 AND id = $2"
            ))
            .bind(tenant)
            .bind(client_id)
            .fetch_optional(&state.db)
            .await?;
            if let Some(ex) = existing {
                let mut conn = state.db.acquire().await?;
                let (mut a, mut c) = load_partner_children(&mut conn, tenant, &[ex.id]).await?;
                let view = ex.into_view(
                    a.remove(&client_id).unwrap_or_default(),
                    c.remove(&client_id).unwrap_or_default(),
                );
                return Ok((StatusCode::OK, Json(view)).into_response());
            }
            client_id
        }
        None => new_id(),
    };

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let v = validate_partner(&mut tx, tenant, &req).await?;

    let row: PartnerRow = sqlx::query_as(&format!(
        r#"
        INSERT INTO public.partner (
            tenant_id, id, code, person_type, document, name, trade_name, state_registration,
            ie_indicator, municipal_registration, birth_date, email, phone, mobile, whatsapp,
            is_customer, is_supplier, credit_limit, default_payment_term_id, notes, tags, active,
            created_at, created_by, updated_at, updated_by
        )
        VALUES (
            $1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17,$18,$19,$20,$21,$22,$23,$24,$23,$24
        )
        RETURNING {PARTNER_COLS}
        "#
    ))
    .bind(tenant)
    .bind(id)
    .bind(&v.code)
    .bind(&v.person_type)
    .bind(&v.document)
    .bind(&v.name)
    .bind(&v.trade_name)
    .bind(&v.state_registration)
    .bind(&v.ie_indicator)
    .bind(&v.municipal_registration)
    .bind(v.birth_date)
    .bind(&v.email)
    .bind(&v.phone)
    .bind(&v.mobile)
    .bind(&v.whatsapp)
    .bind(v.is_customer)
    .bind(v.is_supplier)
    .bind(v.credit_limit)
    .bind(v.default_payment_term_id)
    .bind(&v.notes)
    .bind(&v.tags)
    .bind(v.active)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    let (addrs, contacts) = sync_partner_children(
        &mut tx,
        tenant,
        id,
        caller.user_id,
        now,
        &v.addresses,
        &v.contacts,
    )
    .await?;
    let view = row.into_view(addrs, contacts);
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        PARTNER_ENTITY,
        view.id,
        REV_ADD,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;

    let mut res = (StatusCode::CREATED, Json(view)).into_response();
    if let Ok(loc) = HeaderValue::from_str(&format!("/v1/partners/{id}")) {
        res.headers_mut().insert(header::LOCATION, loc);
    }
    Ok(res)
}

#[utoipa::path(
    put,
    path = "/v1/partners/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do parceiro")),
    request_body = PartnerRequest,
    responses((status = 200, description = "Parceiro atualizado", body = PartnerView))
)]
pub async fn update_partner(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
    Json(req): Json<PartnerRequest>,
) -> AppResult<Json<PartnerView>> {
    let tenant = caller.allow("partners.update")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let exists: bool = sqlx::query_scalar(
        "SELECT EXISTS (SELECT 1 FROM public.partner WHERE tenant_id = $1 AND id = $2)",
    )
    .bind(tenant)
    .bind(id)
    .fetch_one(&mut *tx)
    .await?;
    if !exists {
        return Err(AppError::not_found());
    }

    let v = validate_partner(&mut tx, tenant, &req).await?;
    let row: PartnerRow = sqlx::query_as(&format!(
        r#"
        UPDATE public.partner
        SET code=$3, person_type=$4, document=$5, name=$6, trade_name=$7, state_registration=$8,
            ie_indicator=$9, municipal_registration=$10, birth_date=$11, email=$12, phone=$13,
            mobile=$14, whatsapp=$15, is_customer=$16, is_supplier=$17, credit_limit=$18,
            default_payment_term_id=$19, notes=$20, tags=$21, active=$22, updated_at=$23, updated_by=$24
        WHERE tenant_id=$1 AND id=$2
        RETURNING {PARTNER_COLS}
        "#
    ))
    .bind(tenant)
    .bind(id)
    .bind(&v.code)
    .bind(&v.person_type)
    .bind(&v.document)
    .bind(&v.name)
    .bind(&v.trade_name)
    .bind(&v.state_registration)
    .bind(&v.ie_indicator)
    .bind(&v.municipal_registration)
    .bind(v.birth_date)
    .bind(&v.email)
    .bind(&v.phone)
    .bind(&v.mobile)
    .bind(&v.whatsapp)
    .bind(v.is_customer)
    .bind(v.is_supplier)
    .bind(v.credit_limit)
    .bind(v.default_payment_term_id)
    .bind(&v.notes)
    .bind(&v.tags)
    .bind(v.active)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    let (addrs, contacts) = sync_partner_children(
        &mut tx,
        tenant,
        id,
        caller.user_id,
        now,
        &v.addresses,
        &v.contacts,
    )
    .await?;
    let view = row.into_view(addrs, contacts);
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        PARTNER_ENTITY,
        view.id,
        REV_MOD,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    delete,
    path = "/v1/partners/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do parceiro")),
    responses((status = 204, description = "Parceiro excluído"))
)]
pub async fn delete_partner(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("partners.delete")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let row: PartnerRow = sqlx::query_as(&format!(
        "SELECT {PARTNER_COLS} FROM public.partner WHERE tenant_id = $1 AND id = $2 FOR UPDATE"
    ))
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    let (mut addrs, mut contacts) = load_partner_children(&mut tx, tenant, &[id]).await?;
    let view = row.into_view(
        addrs.remove(&id).unwrap_or_default(),
        contacts.remove(&id).unwrap_or_default(),
    );

    sqlx::query("DELETE FROM public.partner_address WHERE tenant_id = $1 AND partner_id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;
    sqlx::query("DELETE FROM public.partner_contact WHERE tenant_id = $1 AND partner_id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;
    sqlx::query("DELETE FROM public.partner WHERE tenant_id = $1 AND id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;

    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        PARTNER_ENTITY,
        view.id,
        REV_DEL,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    get,
    path = "/v1/partners/trash",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(PageQuery),
    responses((status = 200, description = "Parceiros na lixeira", body = [RevisionView]))
)]
pub async fn trash_partners(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<PageQuery>,
) -> AppResult<PageResponse<RevisionView>> {
    let tenant = caller.allow("partners.trash")?;
    let (page, size) = query.paging()?;
    let (items, total) = list_trash(&state.db, tenant, PARTNER_ENTITY, page, size).await?;
    Ok(PageResponse {
        items,
        page,
        size,
        total,
        base_path: "/v1/partners/trash".to_string(),
    })
}

#[utoipa::path(
    post,
    path = "/v1/partners/{id}/restore",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do parceiro")),
    responses((status = 200, description = "Parceiro restaurado", body = PartnerView))
)]
pub async fn restore_partner(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<PartnerView>> {
    let tenant = caller.allow("partners.trash")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let last: Option<(i16, Value)> = sqlx::query_as(
        r#"
        SELECT rev_type, data FROM public.audit_record
        WHERE tenant_id = $1 AND entity_type = $2 AND entity_id = $3
        ORDER BY revision_id DESC LIMIT 1
        "#,
    )
    .bind(tenant)
    .bind(PARTNER_ENTITY)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;
    let Some((rev_type, d)) = last else {
        return Err(AppError::not_found());
    };
    if rev_type != REV_DEL {
        return Err(AppError::conflict("conflict", "Este registro não está na lixeira."));
    }

    let gs = |k: &str| d.get(k).and_then(|v| v.as_str()).map(ToOwned::to_owned);
    let gu = |k: &str| gs(k).and_then(|s| Uuid::parse_str(&s).ok());
    let gd = |k: &str| gs(k).and_then(|s| s.parse::<Decimal>().ok());
    let bd = gs("birthDate").and_then(|s| NaiveDate::parse_from_str(&s, "%Y-%m-%d").ok());
    let tags: Vec<String> = d
        .get("tags")
        .and_then(|v| v.as_array())
        .map(|a| a.iter().filter_map(|x| x.as_str().map(ToOwned::to_owned)).collect())
        .unwrap_or_default();

    let row: PartnerRow = sqlx::query_as(&format!(
        r#"
        INSERT INTO public.partner (
            tenant_id, id, code, person_type, document, name, trade_name, state_registration,
            ie_indicator, municipal_registration, birth_date, email, phone, mobile, whatsapp,
            is_customer, is_supplier, credit_limit, default_payment_term_id, notes, tags, active,
            created_at, created_by, updated_at, updated_by
        )
        VALUES (
            $1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17,$18,$19,$20,$21,$22,$23,$24,$23,$24
        )
        RETURNING {PARTNER_COLS}
        "#
    ))
    .bind(tenant)
    .bind(id)
    .bind(gs("code"))
    .bind(gs("personType").unwrap_or_else(|| "individual".to_string()))
    .bind(gs("document"))
    .bind(gs("name").unwrap_or_default())
    .bind(gs("tradeName"))
    .bind(gs("stateRegistration"))
    .bind(gs("ieIndicator").unwrap_or_else(|| "non_contributor".to_string()))
    .bind(gs("municipalRegistration"))
    .bind(bd)
    .bind(gs("email"))
    .bind(gs("phone"))
    .bind(gs("mobile"))
    .bind(gs("whatsapp"))
    .bind(d.get("isCustomer").and_then(|v| v.as_bool()).unwrap_or(true))
    .bind(d.get("isSupplier").and_then(|v| v.as_bool()).unwrap_or(false))
    .bind(gd("creditLimit").unwrap_or(Decimal::ZERO))
    .bind(gu("defaultPaymentTermId"))
    .bind(gs("notes"))
    .bind(&tags)
    .bind(d.get("active").and_then(|v| v.as_bool()).unwrap_or(true))
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    let addrs: Vec<PartnerAddressView> = d
        .get("addresses")
        .and_then(|v| serde_json::from_value(v.clone()).ok())
        .unwrap_or_default();
    let contacts: Vec<PartnerContactView> = d
        .get("contacts")
        .and_then(|v| serde_json::from_value(v.clone()).ok())
        .unwrap_or_default();

    for a in &addrs {
        sqlx::query(
            r#"
            INSERT INTO public.partner_address (
                tenant_id, id, partner_id, kind, zip_code, street, number, complement, district,
                city, city_ibge_code, state, country, is_default, created_at, created_by, updated_at, updated_by
            )
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$15,$16)
            "#,
        )
        .bind(tenant)
        .bind(a.id)
        .bind(id)
        .bind(&a.kind)
        .bind(&a.zip_code)
        .bind(&a.street)
        .bind(&a.number)
        .bind(&a.complement)
        .bind(&a.district)
        .bind(&a.city)
        .bind(&a.city_ibge_code)
        .bind(&a.state)
        .bind(&a.country)
        .bind(a.is_default)
        .bind(now)
        .bind(caller.user_id)
        .execute(&mut *tx)
        .await?;
    }
    for c in &contacts {
        sqlx::query(
            r#"
            INSERT INTO public.partner_contact (
                tenant_id, id, partner_id, name, role, email, phone, notes,
                created_at, created_by, updated_at, updated_by
            )
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$9,$10)
            "#,
        )
        .bind(tenant)
        .bind(c.id)
        .bind(id)
        .bind(&c.name)
        .bind(&c.role)
        .bind(&c.email)
        .bind(&c.phone)
        .bind(&c.notes)
        .bind(now)
        .bind(caller.user_id)
        .execute(&mut *tx)
        .await?;
    }

    let view = row.into_view(addrs, contacts);
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        PARTNER_ENTITY,
        view.id,
        REV_ADD,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    get,
    path = "/v1/partners/{id}/revisions",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do parceiro")),
    responses((status = 200, description = "Histórico do parceiro", body = [RevisionView]))
)]
pub async fn partner_revisions(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("partners.audit")?;
    let revs = list_revisions(&state.db, tenant, PARTNER_ENTITY, id).await?;
    if revs.is_empty() {
        return Err(AppError::not_found());
    }
    Ok(Json(revs))
}

#[utoipa::path(
    get,
    path = "/v1/partners/{id}/summary",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do parceiro")),
    responses((status = 200, description = "Resumo operacional e financeiro do parceiro", body = PartnerSummaryView))
)]
pub async fn partner_summary(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<PartnerSummaryView>> {
    let tenant = caller.allow("partners.read")?;
    let exists: bool = sqlx::query_scalar(
        "SELECT EXISTS (SELECT 1 FROM public.partner WHERE tenant_id = $1 AND id = $2)",
    )
    .bind(tenant)
    .bind(id)
    .fetch_one(&state.db)
    .await?;
    if !exists {
        return Err(AppError::not_found());
    }

    let scope: Option<Vec<Uuid>> = caller.store_scope().map(|s| s.to_vec());
    let mut sold: Option<Decimal> = None;
    let mut sales_count: i64 = 0;
    let mut last_sale_at: Option<DateTime<Utc>> = None;

    if caller.can("sales.read") {
        let seller_filter = if caller.can("sales.view_all") {
            None
        } else {
            Some(caller.user_id)
        };
        let row: (Option<Decimal>, i64, Option<DateTime<Utc>>) = sqlx::query_as(
            r#"
            SELECT SUM(total), COUNT(*), MAX(completed_at)
            FROM public.sales_order
            WHERE tenant_id = $1 AND customer_id = $2 AND status = 'completed'
              AND ($3::uuid IS NULL OR seller_id = $3)
              AND ($4::uuid[] IS NULL OR store_id = ANY($4))
            "#,
        )
        .bind(tenant)
        .bind(id)
        .bind(seller_filter)
        .bind(&scope)
        .fetch_one(&state.db)
        .await?;
        sold = row.0;
        sales_count = row.1;
        last_sale_at = row.2;
    }

    let mut purchased: Option<Decimal> = None;
    let mut receipts_count: i64 = 0;
    if caller.can("purchase_receipts.read") {
        let row: (Option<Decimal>, i64) = sqlx::query_as(
            r#"
            SELECT SUM(total), COUNT(*)
            FROM public.purchase_receipt
            WHERE tenant_id = $1 AND supplier_id = $2 AND status = 'confirmed'
              AND ($3::uuid[] IS NULL OR store_id = ANY($3))
            "#,
        )
        .bind(tenant)
        .bind(id)
        .bind(&scope)
        .fetch_one(&state.db)
        .await?;
        purchased = row.0;
        receipts_count = row.1;
    }

    let mut open_receivable: Option<Decimal> = None;
    let mut overdue_receivable: Option<Decimal> = None;
    let mut open_payable: Option<Decimal> = None;
    if caller.can("financial_titles.read") {
        let row: (Option<Decimal>, Option<Decimal>, Option<Decimal>) = sqlx::query_as(
            r#"
            SELECT
                SUM(i.amount - i.paid_amount) FILTER (WHERE t.kind = 'receivable'),
                SUM(i.amount - i.paid_amount) FILTER (WHERE t.kind = 'receivable' AND i.due_date < $3),
                SUM(i.amount - i.paid_amount) FILTER (WHERE t.kind = 'payable')
            FROM public.financial_installment i
            JOIN public.financial_title t ON t.tenant_id = i.tenant_id AND t.id = i.title_id
            WHERE i.tenant_id = $1 AND t.partner_id = $2 AND i.status IN ('open', 'partial')
            "#,
        )
        .bind(tenant)
        .bind(id)
        .bind(today_brt())
        .fetch_one(&state.db)
        .await?;
        open_receivable = row.0;
        overdue_receivable = row.1;
        open_payable = row.2;
    }

    let mut open_service_orders: i64 = 0;
    if caller.can("service_orders.read") {
        let user_filter = if caller.can("service_orders.view_all") {
            None
        } else {
            Some(caller.user_id)
        };
        open_service_orders = sqlx::query_scalar(
            r#"
            SELECT COUNT(*) FROM public.service_order
            WHERE tenant_id = $1 AND customer_id = $2 AND status NOT IN ('delivered', 'cancelled')
              AND ($3::uuid IS NULL OR technician_id = $3 OR attendant_id = $3)
              AND ($4::uuid[] IS NULL OR store_id = ANY($4))
            "#,
        )
        .bind(tenant)
        .bind(id)
        .bind(user_filter)
        .bind(&scope)
        .fetch_one(&state.db)
        .await?;
    }

    let money = |d: Option<Decimal>| format!("{:.2}", d.unwrap_or(Decimal::ZERO).round_dp(2));
    Ok(Json(PartnerSummaryView {
        partner_id: id.to_string(),
        total_sold: money(sold),
        sales_count,
        last_sale_at,
        total_purchased: money(purchased),
        receipts_count,
        open_receivable: money(open_receivable),
        overdue_receivable: money(overdue_receivable),
        open_payable: money(open_payable),
        open_service_orders,
    }))
}
