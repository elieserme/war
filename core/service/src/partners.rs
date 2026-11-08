//! Customers and/or suppliers, person (CPF) or company (CNPJ), with their addresses and
//! contacts (03 §4). The document is optional, unique and kept without punctuation. Also the
//! lookup by document and the summary of what the company did with the partner (04 §5).

use chrono::NaiveDate;
use entity::{partner, partner_address, partner_contact};
use rust_decimal::Decimal;
use sea_orm::ActiveValue::Set;
use sea_orm::{ColumnTrait, DatabaseConnection, DatabaseTransaction, DbBackend, EntityTrait, QueryFilter, Statement};
use serde::{Deserialize, Serialize};
use uuid::Uuid;
use validator::{Validate, ValidationError};

use crate::crud::{self, Actor, Child, Resource, Tx};
use crate::documents;
use crate::error::{Error, Result};
use crate::filters::{Column, Kind, col};
use crate::payments::PaymentTerms;
use crate::rules::{self, email, not_blank, trim_upper};
use crate::tenant;

const STATES: &str = "AC|AL|AP|AM|BA|CE|DF|ES|GO|MA|MT|MS|MG|PA|PB|PR|PE|PI|RJ|RN|RS|RO|RR|SC|SP|SE|TO";

pub struct Partners;
pub struct Addresses;
pub struct Contacts;

fn check_person_type(v: &str) -> std::result::Result<(), ValidationError> {
    rules::one_of(v, "individual|company")
}
fn check_ie_indicator(v: &str) -> std::result::Result<(), ValidationError> {
    rules::one_of(v, "contributor|exempt|non_contributor")
}
fn check_credit(v: &Decimal) -> std::result::Result<(), ValidationError> {
    if v.is_sign_negative() && !v.is_zero() {
        return Err(rules::error("range", "deve ser maior que ou igual à 0"));
    }
    rules::digits(v, 13, 2)
}
fn check_tags(list: &[String]) -> std::result::Result<(), ValidationError> {
    rules::elements(list, 50)
}
fn check_fifty<T>(list: &[T]) -> std::result::Result<(), ValidationError> {
    rules::at_most(list, 50)
}
fn check_address_kind(v: &str) -> std::result::Result<(), ValidationError> {
    rules::one_of(v, "main|billing|shipping|other")
}
fn check_zip(v: &str) -> std::result::Result<(), ValidationError> {
    if v.len() == 8 && v.bytes().all(|b| b.is_ascii_digit()) { Ok(()) } else { Err(rules::error("pattern", "CEP deve ter 8 dígitos.")) }
}
fn check_ibge(v: &str) -> std::result::Result<(), ValidationError> {
    if v.len() == 7 && v.bytes().all(|b| b.is_ascii_digit()) { Ok(()) } else { Err(rules::error("pattern", "deve corresponder a \"[0-9]{7}\"")) }
}
fn check_uf(v: &str) -> std::result::Result<(), ValidationError> {
    if STATES.split('|').any(|s| s == v) { Ok(()) } else { Err(rules::error("pattern", "UF inválida.")) }
}
fn check_country(v: &str) -> std::result::Result<(), ValidationError> {
    if v.len() == 2 && v.bytes().all(|b| b.is_ascii_uppercase()) { Ok(()) } else { Err(rules::error("pattern", "deve corresponder a \"[A-Z]{2}\"")) }
}

#[derive(Debug, Deserialize, Serialize, Validate, utoipa::ToSchema)]
#[schema(as = PartnerAddressBody)]
#[serde(rename_all = "camelCase")]
pub struct AddressBody {
    pub id: Option<Uuid>,
    #[validate(required(message = "não deve ser nulo"), custom(function = "check_address_kind"))]
    pub kind: Option<String>,
    #[validate(custom(function = "check_zip"))]
    pub zip_code: Option<String>,
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub street: Option<String>,
    #[validate(length(max = 20, message = "tamanho deve ser entre 0 e 20"))]
    pub number: Option<String>,
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub complement: Option<String>,
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub district: Option<String>,
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub city: Option<String>,
    #[validate(custom(function = "check_ibge"))]
    pub city_ibge_code: Option<String>,
    #[validate(required(message = "não deve ser nulo"), custom(function = "check_uf"))]
    pub state: Option<String>,
    #[validate(required(message = "não deve ser nulo"), custom(function = "check_country"))]
    pub country: Option<String>,
    pub is_default: Option<bool>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = PartnerAddresse)]
#[serde(rename_all = "camelCase")]
pub struct AddressView {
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

#[derive(Debug, Deserialize, Serialize, Validate, utoipa::ToSchema)]
#[schema(as = PartnerContactBody)]
#[serde(rename_all = "camelCase")]
pub struct ContactBody {
    pub id: Option<Uuid>,
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub name: Option<String>,
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub role: Option<String>,
    #[validate(custom(function = "rules::email_shape"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub email: Option<String>,
    #[validate(length(max = 20, message = "tamanho deve ser entre 0 e 20"))]
    pub phone: Option<String>,
    #[validate(length(max = 5000, message = "tamanho deve ser entre 0 e 5000"))]
    pub notes: Option<String>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = PartnerContact)]
pub struct ContactView {
    pub id: Uuid,
    pub name: String,
    pub role: Option<String>,
    pub email: Option<String>,
    pub phone: Option<String>,
    pub notes: Option<String>,
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PartnerBody {
    #[validate(length(max = 50, message = "tamanho deve ser entre 0 e 50"))]
    pub code: Option<String>,
    /// individual = PF (CPF), company = PJ (CNPJ)
    #[validate(required(message = "não deve ser nulo"), custom(function = "check_person_type"))]
    pub person_type: Option<String>,
    pub document: Option<String>,
    /// Name or legal name
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub name: Option<String>,
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub trade_name: Option<String>,
    #[validate(length(max = 30, message = "tamanho deve ser entre 0 e 30"))]
    pub state_registration: Option<String>,
    #[validate(required(message = "não deve ser nulo"), custom(function = "check_ie_indicator"))]
    pub ie_indicator: Option<String>,
    #[validate(length(max = 30, message = "tamanho deve ser entre 0 e 30"))]
    pub municipal_registration: Option<String>,
    #[validate(custom(function = "rules::past"))]
    pub birth_date: Option<NaiveDate>,
    #[validate(custom(function = "rules::email_shape"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub email: Option<String>,
    #[validate(length(max = 20, message = "tamanho deve ser entre 0 e 20"))]
    pub phone: Option<String>,
    #[validate(length(max = 20, message = "tamanho deve ser entre 0 e 20"))]
    pub mobile: Option<String>,
    #[validate(length(max = 20, message = "tamanho deve ser entre 0 e 20"))]
    pub whatsapp: Option<String>,
    pub is_customer: Option<bool>,
    pub is_supplier: Option<bool>,
    #[validate(custom(function = "check_credit"))]
    pub credit_limit: Option<Decimal>,
    pub default_payment_term_id: Option<Uuid>,
    #[validate(length(max = 5000, message = "tamanho deve ser entre 0 e 5000"))]
    pub notes: Option<String>,
    #[validate(custom(function = "check_tags"))]
    #[serde(default)]
    pub tags: Vec<String>,
    pub active: Option<bool>,
    /// Items without id are created, missing ones are deleted (04 §5)
    #[validate(custom(function = "check_fifty"), nested)]
    #[serde(default)]
    pub addresses: Vec<AddressBody>,
    #[validate(custom(function = "check_fifty"), nested)]
    #[serde(default)]
    pub contacts: Vec<ContactBody>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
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
    pub addresses: Vec<AddressView>,
    pub contacts: Vec<ContactView>,
}

impl Child for Addresses {
    type Entity = partner_address::Entity;
    type Model = partner_address::Model;
    type Active = partner_address::ActiveModel;
    type Body = AddressBody;
    type View = AddressView;
    const PARENT: &'static str = "partner_id";

    fn id(b: &AddressBody) -> Option<Uuid> {
        b.id
    }

    fn fill(b: &AddressBody, a: &mut partner_address::ActiveModel) {
        a.kind = Set(b.kind.clone().unwrap_or_default());
        a.zip_code = Set(b.zip_code.clone());
        a.street = Set(b.street.clone().unwrap_or_default());
        a.number = Set(b.number.clone());
        a.complement = Set(b.complement.clone());
        a.district = Set(b.district.clone());
        a.city = Set(b.city.clone().unwrap_or_default());
        a.city_ibge_code = Set(b.city_ibge_code.clone());
        a.state = Set(b.state.clone().unwrap_or_default());
        a.country = Set(b.country.clone().unwrap_or_default());
        a.is_default = Set(b.is_default.unwrap_or(false));
    }

    fn view(m: &partner_address::Model) -> AddressView {
        AddressView {
            id: m.id, kind: m.kind.clone(), zip_code: m.zip_code.clone(), street: m.street.clone(), number: m.number.clone(),
            complement: m.complement.clone(), district: m.district.clone(), city: m.city.clone(),
            city_ibge_code: m.city_ibge_code.clone(), state: m.state.clone(), country: m.country.clone(), is_default: m.is_default,
        }
    }
}

impl Child for Contacts {
    type Entity = partner_contact::Entity;
    type Model = partner_contact::Model;
    type Active = partner_contact::ActiveModel;
    type Body = ContactBody;
    type View = ContactView;
    const PARENT: &'static str = "partner_id";

    fn id(b: &ContactBody) -> Option<Uuid> {
        b.id
    }

    fn fill(b: &ContactBody, a: &mut partner_contact::ActiveModel) {
        a.name = Set(b.name.clone().unwrap_or_default());
        a.role = Set(b.role.clone());
        a.email = Set(b.email.clone());
        a.phone = Set(b.phone.clone());
        a.notes = Set(b.notes.clone());
    }

    fn view(m: &partner_contact::Model) -> ContactView {
        ContactView { id: m.id, name: m.name.clone(), role: m.role.clone(), email: m.email.clone(), phone: m.phone.clone(), notes: m.notes.clone() }
    }
}

impl Resource for Partners {
    type Entity = partner::Entity;
    type Model = partner::Model;
    type Active = partner::ActiveModel;
    type Body = PartnerBody;
    type View = PartnerView;

    const ENTITY: &'static str = "Partner";
    const PERMISSION: &'static str = "partners";
    const COLUMNS: &'static [Column] = &[
        col("code", "code", Kind::Text, true),
        col("personType", "person_type", Kind::Text, false),
        col("document", "document", Kind::Text, true),
        col("name", "name", Kind::Text, false),
        col("tradeName", "trade_name", Kind::Text, true),
        col("stateRegistration", "state_registration", Kind::Text, true),
        col("ieIndicator", "ie_indicator", Kind::Text, false),
        col("municipalRegistration", "municipal_registration", Kind::Text, true),
        col("birthDate", "birth_date", Kind::Date, true),
        col("email", "email", Kind::Text, true),
        col("phone", "phone", Kind::Text, true),
        col("mobile", "mobile", Kind::Text, true),
        col("whatsapp", "whatsapp", Kind::Text, true),
        col("isCustomer", "is_customer", Kind::Bool, false),
        col("isSupplier", "is_supplier", Kind::Bool, false),
        col("creditLimit", "credit_limit", Kind::Decimal, false),
        col("defaultPaymentTermId", "default_payment_term_id", Kind::Uuid, true),
        col("notes", "notes", Kind::Text, true),
        col("tags", "tags", Kind::List, false),
        col("active", "active", Kind::Bool, false),
    ];
    const SEARCH: &'static [&'static str] = &["name", "trade_name", "document", "email", "phone", "mobile"];

    fn view(m: &partner::Model) -> PartnerView {
        PartnerView {
            id: m.id, code: m.code.clone(), person_type: m.person_type.clone(), document: m.document.clone(), name: m.name.clone(),
            trade_name: m.trade_name.clone(), state_registration: m.state_registration.clone(), ie_indicator: m.ie_indicator.clone(),
            municipal_registration: m.municipal_registration.clone(), birth_date: m.birth_date, email: m.email.clone(),
            phone: m.phone.clone(), mobile: m.mobile.clone(), whatsapp: m.whatsapp.clone(), is_customer: m.is_customer,
            is_supplier: m.is_supplier, credit_limit: crate::json::scaled(m.credit_limit, 2),
            default_payment_term_id: m.default_payment_term_id, notes: m.notes.clone(), tags: m.tags.clone(), active: m.active,
            addresses: Vec::new(), contacts: Vec::new(),
        }
    }

    fn normalize(b: &mut PartnerBody) {
        b.document = b.document.take().and_then(|d| documents::document(&d));
        b.ie_indicator.get_or_insert_with(|| "non_contributor".into());
        email(&mut b.email);
        for a in &mut b.addresses {
            a.kind.get_or_insert_with(|| "main".into());
            a.country.get_or_insert_with(|| "BR".into());
            a.zip_code = a.zip_code.take().and_then(|z| documents::document(&z));
            trim_upper(&mut a.state);
        }
        for c in &mut b.contacts {
            email(&mut c.email);
        }
    }

    fn fill(b: &PartnerBody, a: &mut partner::ActiveModel, _: Option<&partner::Model>) {
        let mut limit = b.credit_limit.unwrap_or_default().round_dp(2);
        limit.rescale(2);
        a.code = Set(b.code.clone());
        a.person_type = Set(b.person_type.clone().unwrap_or_default());
        a.document = Set(b.document.clone());
        a.name = Set(b.name.clone().unwrap_or_default());
        a.trade_name = Set(b.trade_name.clone());
        a.state_registration = Set(b.state_registration.clone());
        a.ie_indicator = Set(b.ie_indicator.clone().unwrap_or_default());
        a.municipal_registration = Set(b.municipal_registration.clone());
        a.birth_date = Set(b.birth_date);
        a.email = Set(b.email.clone());
        a.phone = Set(b.phone.clone());
        a.mobile = Set(b.mobile.clone());
        a.whatsapp = Set(b.whatsapp.clone());
        a.is_customer = Set(b.is_customer.unwrap_or(true));
        a.is_supplier = Set(b.is_supplier.unwrap_or(false));
        a.credit_limit = Set(limit);
        a.default_payment_term_id = Set(b.default_payment_term_id);
        a.notes = Set(b.notes.clone());
        a.tags = Set(b.tags.clone());
        a.active = Set(b.active.unwrap_or(true));
    }

    async fn validate(tx: &mut Tx<'_>, b: &mut PartnerBody, _: Option<&partner::Model>) -> Result<()> {
        if !b.is_customer.unwrap_or(true) && !b.is_supplier.unwrap_or(false) {
            return Err(Error::invalid("isCustomer", "O parceiro deve ser cliente, fornecedor ou ambos."));
        }
        if let Some(document) = &b.document {
            let individual = b.person_type.as_deref() == Some("individual");
            if individual && !documents::is_valid_cpf(document) {
                return Err(Error::invalid("document", "CPF inválido."));
            }
            if !individual && !documents::is_valid_cnpj(document) {
                return Err(Error::invalid("document", "CNPJ inválido."));
            }
        }
        if let Some(term) = b.default_payment_term_id
            && !crud::exists::<PaymentTerms>(&tx.txn, tx.tenant(), term).await? {
                return Err(Error::invalid("defaultPaymentTermId", "Condição de pagamento não encontrada."));
            }
        if b.addresses.iter().filter(|a| a.is_default == Some(true)).count() > 1 {
            return Err(Error::invalid("addresses", "Só um endereço pode ser o padrão."));
        }
        Ok(())
    }

    /// The default address first
    async fn load_children(txn: &DatabaseTransaction, tenant: &str, views: &mut [PartnerView]) -> Result<()> {
        let ids: Vec<Uuid> = views.iter().map(|v| v.id).collect();
        let mut addresses = crud::children_of::<Addresses>(txn, tenant, &ids).await?;
        let mut contacts = crud::children_of::<Contacts>(txn, tenant, &ids).await?;
        for v in views {
            v.addresses = addresses.remove(&v.id).unwrap_or_default();
            v.addresses.sort_by_key(|a| !a.is_default);
            v.contacts = contacts.remove(&v.id).unwrap_or_default();
        }
        Ok(())
    }

    async fn write_children(tx: &mut Tx<'_>, parent: Uuid, b: &PartnerBody) -> Result<()> {
        crud::sync_children::<Addresses>(tx, parent, &b.addresses).await?;
        crud::sync_children::<Contacts>(tx, parent, &b.contacts).await
    }
}

/// The partner of a CPF or CNPJ, with or without punctuation
pub async fn lookup(db: &DatabaseConnection, actor: &Actor, raw: Option<&str>) -> Result<PartnerView> {
    actor.require(&Partners::action("read"))?;
    let document = raw.and_then(documents::document).ok_or_else(|| Error::invalid("document", "Informe o documento."))?;
    let txn = tenant::read(db, &actor.tenant).await?;
    let found = partner::Entity::find()
        .filter(partner::Column::TenantId.eq(&actor.tenant))
        .filter(partner::Column::Document.eq(document))
        .one(&txn)
        .await?
        .ok_or(Error::NotFound)?;
    let view = crud::present::<Partners>(&txn, &actor.tenant, &[found]).await?.pop().ok_or(Error::NotFound)?;
    Ok(view)
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = PartnerSummary)]
#[serde(rename_all = "camelCase")]
pub struct Summary {
    pub partner_id: Uuid,
    pub total_sold: String,
    pub sales_count: i64,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub last_sale_at: Option<crate::clock::Instant>,
    pub total_purchased: String,
    pub receipts_count: i64,
    pub open_receivable: String,
    pub overdue_receivable: String,
    pub open_payable: String,
    pub open_service_orders: i64,
}

#[derive(Debug, sea_orm::FromQueryResult)]
struct Totals {
    sold: Option<Decimal>,
    sales: i64,
    last_sale: Option<crate::clock::Instant>,
    purchased: Option<Decimal>,
    receipts: i64,
    receivable: Option<Decimal>,
    overdue: Option<Decimal>,
    payable: Option<Decimal>,
    services: i64,
}

/// What the company did with the partner: completed sales, confirmed receipts, what is
/// still to receive and pay (and how much is overdue), and the service orders not yet delivered
pub async fn summary(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<Summary> {
    use sea_orm::FromQueryResult;
    actor.require(&Partners::action("read"))?;
    let txn = tenant::read(db, &actor.tenant).await?;
    if !crud::exists::<Partners>(&txn, &actor.tenant, id).await? {
        return Err(Error::NotFound);
    }
    let t = Totals::find_by_statement(Statement::from_sql_and_values(DbBackend::Postgres, "
        select s.sold, s.sales, s.last_sale, r.purchased, r.receipts, f.receivable, f.overdue, f.payable, o.services
        from (select sum(total) as sold, count(*) as sales, max(completed_at) as last_sale from sales_order
              where tenant_id = $1 and customer_id = $2 and status = 'completed') s,
             (select sum(total) as purchased, count(*) as receipts from purchase_receipt
              where tenant_id = $1 and supplier_id = $2 and status = 'confirmed') r,
             (select sum(i.amount - i.paid_amount) filter (where t.kind = 'receivable') as receivable,
                     sum(i.amount - i.paid_amount) filter (where t.kind = 'receivable' and i.due_date < $3) as overdue,
                     sum(i.amount - i.paid_amount) filter (where t.kind = 'payable') as payable
              from financial_installment i join financial_title t on t.tenant_id = i.tenant_id and t.id = i.title_id
              where i.tenant_id = $1 and t.partner_id = $2 and i.status in ('open', 'partial')) f,
             (select count(*) as services from service_order
              where tenant_id = $1 and customer_id = $2 and status not in ('delivered', 'cancelled')) o",
        [actor.tenant.clone().into(), id.into(), crate::clock::today().into()]))
        .one(&txn)
        .await?
        .ok_or(Error::NotFound)?;
    let money = |d: Option<Decimal>| crate::json::scaled(d.unwrap_or_default(), 2);
    Ok(Summary {
        partner_id: id, total_sold: money(t.sold), sales_count: t.sales, last_sale_at: t.last_sale,
        total_purchased: money(t.purchased), receipts_count: t.receipts, open_receivable: money(t.receivable),
        overdue_receivable: money(t.overdue), open_payable: money(t.payable), open_service_orders: t.services,
    })
}
