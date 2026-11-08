//! How sales are paid (03 §8): payment methods (cash, PIX, cards, ...: the account the money
//! goes to, the fee, the days to settle) and payment terms ('30/60/90': due days and the
//! percent of each installment)

use entity::{payment_method, payment_term};
use rust_decimal::Decimal;
use sea_orm::ActiveValue::Set;
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use uuid::Uuid;
use validator::{Validate, ValidationError};

use crate::categories::check_account;
use crate::crud::{Resource, Tx};
use crate::error::{Error, Result};
use crate::filters::{Column, Kind, col};
use crate::rules::{self, not_blank};

// ---- payment methods

pub struct PaymentMethods;

const KINDS: [&str; 9] = ["cash", "pix", "debit_card", "credit_card", "bank_slip", "bank_transfer", "store_credit", "voucher", "other"];

fn method_kind(value: &str) -> std::result::Result<(), ValidationError> {
    if KINDS.contains(&value) {
        return Ok(());
    }
    Err(rules::error("pattern", format!("deve corresponder a \"{}\"", KINDS.join("|"))))
}

fn settle_days(v: i32) -> std::result::Result<(), ValidationError> {
    rules::between(&v, 0, 365)
}

fn installment_count(v: i16) -> std::result::Result<(), ValidationError> {
    rules::between(&v, 1, 48)
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PaymentMethodBody {
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub name: Option<String>,
    #[validate(required(message = "não deve ser nulo"), custom(function = "method_kind"))]
    pub kind: Option<String>,
    /// Account where the money goes
    pub financial_account_id: Option<Uuid>,
    /// Fee of the card operator
    #[validate(custom(function = "rules::percent"))]
    pub fee_percent: Option<Decimal>,
    /// D+N
    #[validate(custom(function = "settle_days"))]
    pub days_to_settle: Option<i32>,
    #[validate(custom(function = "installment_count"))]
    pub max_installments: Option<i16>,
    /// Store credit and bank slip: the sale leaves an open receivable
    pub generates_receivable: Option<bool>,
    /// Cash: the payment may be larger, with change
    pub allows_change: Option<bool>,
    pub available_in_pos: Option<bool>,
    pub sort_order: Option<i32>,
    pub active: Option<bool>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PaymentMethodView {
    pub id: Uuid,
    pub name: String,
    pub kind: String,
    pub financial_account_id: Option<Uuid>,
    pub fee_percent: String,
    pub days_to_settle: i32,
    pub max_installments: i16,
    pub generates_receivable: bool,
    pub allows_change: bool,
    pub available_in_pos: bool,
    pub sort_order: i32,
    pub active: bool,
}

impl Resource for PaymentMethods {
    type Entity = payment_method::Entity;
    type Model = payment_method::Model;
    type Active = payment_method::ActiveModel;
    type Body = PaymentMethodBody;
    type View = PaymentMethodView;

    const ENTITY: &'static str = "PaymentMethod";
    const PERMISSION: &'static str = "payment_methods";
    const COLUMNS: &'static [Column] = &[
        col("name", "name", Kind::Text, false),
        col("kind", "kind", Kind::Text, false),
        col("financialAccountId", "financial_account_id", Kind::Uuid, true),
        col("feePercent", "fee_percent", Kind::Decimal, false),
        col("daysToSettle", "days_to_settle", Kind::Int, false),
        col("maxInstallments", "max_installments", Kind::Int, false),
        col("generatesReceivable", "generates_receivable", Kind::Bool, false),
        col("allowsChange", "allows_change", Kind::Bool, false),
        col("availableInPos", "available_in_pos", Kind::Bool, false),
        col("sortOrder", "sort_order", Kind::Int, false),
        col("active", "active", Kind::Bool, false),
    ];
    const SEARCH: &'static [&'static str] = &["name"];

    fn view(m: &payment_method::Model) -> PaymentMethodView {
        PaymentMethodView {
            id: m.id, name: m.name.clone(), kind: m.kind.clone(), financial_account_id: m.financial_account_id,
            fee_percent: crate::json::scaled(m.fee_percent, 4), days_to_settle: m.days_to_settle, max_installments: m.max_installments,
            generates_receivable: m.generates_receivable, allows_change: m.allows_change, available_in_pos: m.available_in_pos,
            sort_order: m.sort_order, active: m.active,
        }
    }

    fn fill(body: &PaymentMethodBody, active: &mut payment_method::ActiveModel, _: Option<&payment_method::Model>) {
        let mut fee = body.fee_percent.unwrap_or_default().round_dp(4);
        fee.rescale(4);
        active.name = Set(body.name.clone().unwrap_or_default());
        active.kind = Set(body.kind.clone().unwrap_or_default());
        active.financial_account_id = Set(body.financial_account_id);
        active.fee_percent = Set(fee);
        active.days_to_settle = Set(body.days_to_settle.unwrap_or(0));
        active.max_installments = Set(body.max_installments.unwrap_or(1));
        active.generates_receivable = Set(body.generates_receivable.unwrap_or(false));
        active.allows_change = Set(body.allows_change.unwrap_or(false));
        active.available_in_pos = Set(body.available_in_pos.unwrap_or(true));
        active.sort_order = Set(body.sort_order.unwrap_or(0));
        active.active = Set(body.active.unwrap_or(true));
    }

    async fn validate(tx: &mut Tx<'_>, body: &mut PaymentMethodBody, _: Option<&payment_method::Model>) -> Result<()> {
        check_account(tx, body.financial_account_id).await
    }
}

// ---- payment terms

pub struct PaymentTerms;

/// An installment of a term as sent: the days and percent are numbers or strings
#[derive(Debug, Clone, Deserialize, Serialize, Validate, utoipa::ToSchema)]
#[schema(as = PaymentTermInstallmentBody)]
pub struct InstallmentBody {
    #[validate(required(message = "não deve ser nulo"), custom(function = "due_days"))]
    pub days: Option<Value>,
    #[validate(required(message = "não deve ser nulo"), custom(function = "share"))]
    pub percent: Option<Value>,
}

fn days_of(v: &Value) -> Option<i64> {
    match v {
        Value::Number(n) => n.as_i64(),
        Value::String(s) => s.trim().parse().ok(),
        _ => None,
    }
}

fn percent_of(v: &Value) -> Option<Decimal> {
    match v {
        Value::Number(n) => n.to_string().parse().ok().or_else(|| n.as_f64().and_then(|f| Decimal::try_from(f).ok())),
        Value::String(s) => s.trim().parse().ok(),
        _ => None,
    }
}

fn due_days(v: &Value) -> std::result::Result<(), ValidationError> {
    match days_of(v) {
        Some(d) => rules::between(&d, 0, 3650),
        None => Err(rules::error("not_null", rules::NULL)),
    }
}

fn share(v: &Value) -> std::result::Result<(), ValidationError> {
    let Some(p) = percent_of(v) else { return Err(rules::error("not_null", rules::NULL)) };
    if p <= Decimal::ZERO {
        return Err(rules::error("range", "deve ser maior que 0"));
    }
    if p > Decimal::ONE_HUNDRED {
        return Err(rules::error("range", "deve ser menor que ou igual à 100"));
    }
    rules::digits(&p, 3, 4)
}

fn installment_list(list: &[InstallmentBody]) -> std::result::Result<(), ValidationError> {
    rules::not_empty(list)?;
    if list.len() > 48 {
        return Err(rules::error("length", "tamanho deve ser entre 0 e 48"));
    }
    Ok(())
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PaymentTermBody {
    /// '30/60/90'
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub name: Option<String>,
    /// [{days, percent}]: due days after the date, whose percents add to 100
    #[validate(custom(function = "installment_list"), nested)]
    #[serde(default)]
    pub installments: Vec<InstallmentBody>,
    pub active: Option<bool>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
pub struct PaymentTermView {
    pub id: Uuid,
    pub name: String,
    pub installments: Value,
    pub active: bool,
}

impl Resource for PaymentTerms {
    type Entity = payment_term::Entity;
    type Model = payment_term::Model;
    type Active = payment_term::ActiveModel;
    type Body = PaymentTermBody;
    type View = PaymentTermView;

    const ENTITY: &'static str = "PaymentTerm";
    const PERMISSION: &'static str = "payment_terms";
    const COLUMNS: &'static [Column] = &[
        col("name", "name", Kind::Text, false),
        col("installments", "installments", Kind::List, false),
        col("active", "active", Kind::Bool, false),
    ];
    const SEARCH: &'static [&'static str] = &["name"];

    fn view(m: &payment_term::Model) -> PaymentTermView {
        PaymentTermView { id: m.id, name: m.name.clone(), installments: m.installments.clone(), active: m.active }
    }

    fn fill(body: &PaymentTermBody, active: &mut payment_term::ActiveModel, _: Option<&payment_term::Model>) {
        active.name = Set(body.name.clone().unwrap_or_default());
        active.installments = Set(serde_json::to_value(&body.installments).unwrap_or(Value::Array(Vec::new())));
        active.active = Set(body.active.unwrap_or(true));
    }

    /// Percents add to exactly 100 and days go up (04 §8); kept as {days: n, percent: "p"}
    async fn validate(_: &mut Tx<'_>, body: &mut PaymentTermBody, _: Option<&payment_term::Model>) -> Result<()> {
        let parsed: Vec<(Option<i64>, Option<Decimal>)> = body
            .installments
            .iter()
            .map(|i| (i.days.as_ref().and_then(days_of), i.percent.as_ref().and_then(percent_of)))
            .collect();
        let total: Decimal = parsed.iter().filter_map(|(_, p)| *p).sum();
        if total != Decimal::ONE_HUNDRED {
            return Err(Error::invalid("installments", format!("A soma dos percentuais deve ser 100 (hoje {total}).")));
        }
        for i in 1..parsed.len() {
            if parsed[i].0 <= parsed[i - 1].0 {
                return Err(Error::invalid(&format!("installments[{i}].days"), "Os prazos devem ser crescentes."));
            }
        }
        body.installments = parsed
            .into_iter()
            .map(|(d, p)| InstallmentBody { days: d.map(|d| json!(d)), percent: p.map(|p| json!(p.to_string())) })
            .collect();
        Ok(())
    }
}
