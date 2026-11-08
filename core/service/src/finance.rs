//! The finance of the company (04 §10): cost centers, accounts, the chart of accounts, titles
//! receivable and payable with their installments, and transfers between accounts. Every move
//! of money goes through the ledger (`crate::ledger`).

use std::collections::HashSet;

use chrono::NaiveDate;
use entity::{cost_center, financial_account, financial_category, financial_installment, financial_title, financial_transfer};
use rust_decimal::Decimal;
use sea_orm::ActiveValue::Set;
use sea_orm::sea_query::Expr;
use sea_orm::{ColumnTrait, Condition, ConnectionTrait, DatabaseConnection, DatabaseTransaction, EntityTrait, QueryFilter, QueryOrder};
use serde::{Deserialize, Serialize};
use uuid::Uuid;
use validator::{Validate, ValidationError};

use crate::categories::{TreeNode, tree};
use crate::clock::{self, Instant};
use crate::crud::{self, Actor, Child, Resource, Tx};
use crate::error::{Error, Result};
use crate::filters::{self, Column, Kind, col};
use crate::json::scaled;
use crate::ledger::{self, CREDIT, DEBIT, Due};
use crate::partners::Partners;
use crate::registers::Stores;
use crate::rules::{self, not_blank};
use crate::stock::{scale, stmt};
use crate::tenant;

pub fn check_money(v: &Decimal) -> std::result::Result<(), ValidationError> {
    if *v <= Decimal::ZERO {
        return Err(rules::error("range", "deve ser maior que 0"));
    }
    rules::digits(v, 13, 2)
}
fn check_balance(v: &Decimal) -> std::result::Result<(), ValidationError> {
    rules::digits(v, 13, 2)
}
fn check_account_kind(v: &str) -> std::result::Result<(), ValidationError> {
    rules::one_of(v, "cash|checking|savings|digital_wallet|card_receivables|investment")
}
fn check_bank_code(v: &str) -> std::result::Result<(), ValidationError> {
    if v.len() == 3 && v.bytes().all(|b| b.is_ascii_digit()) {
        return Ok(());
    }
    Err(rules::error("pattern", "deve corresponder a \"[0-9]{3}\""))
}
fn check_color(v: &str) -> std::result::Result<(), ValidationError> {
    let hex = v.strip_prefix('#').unwrap_or("");
    if v.starts_with('#') && (hex.len() == 3 || hex.len() == 6) && hex.bytes().all(|b| b.is_ascii_hexdigit()) {
        return Ok(());
    }
    Err(rules::error("pattern", "deve corresponder a \"#([0-9a-fA-F]{3}|[0-9a-fA-F]{6})\""))
}
fn check_category_kind(v: &str) -> std::result::Result<(), ValidationError> {
    rules::one_of(v, "income|expense")
}
fn check_dre_group(v: &str) -> std::result::Result<(), ValidationError> {
    rules::one_of(v, "gross_revenue|deductions|cogs|operating_expenses|financial_income|financial_expenses|other")
}
fn check_title_kind(v: &str) -> std::result::Result<(), ValidationError> {
    rules::one_of(v, "receivable|payable")
}
fn at_most_48<T>(list: &[T]) -> std::result::Result<(), ValidationError> {
    rules::at_most(list, 48)
}

/// 422 on the field when the id is given and the company has no such record
pub(crate) async fn require<R: Resource>(tx: &Tx<'_>, id: Option<Uuid>, field: &str, message: &str) -> Result<()> {
    match id {
        Some(id) if !crud::exists::<R>(&tx.txn, tx.tenant(), id).await? => Err(Error::invalid(field, message)),
        _ => Ok(()),
    }
}

// ---- Cost centers ----

pub struct CostCenters;

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CostCenterBody {
    #[validate(length(max = 50, message = "tamanho deve ser entre 0 e 50"))]
    pub code: Option<String>,
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub name: Option<String>,
    pub active: Option<bool>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
pub struct CostCenterView {
    pub id: Uuid,
    pub code: Option<String>,
    pub name: String,
    pub active: bool,
}

impl Resource for CostCenters {
    type Entity = cost_center::Entity;
    type Model = cost_center::Model;
    type Active = cost_center::ActiveModel;
    type Body = CostCenterBody;
    type View = CostCenterView;

    const ENTITY: &'static str = "CostCenter";
    const PERMISSION: &'static str = "cost_centers";
    const COLUMNS: &'static [Column] = &[
        col("code", "code", Kind::Text, true),
        col("name", "name", Kind::Text, false),
        col("active", "active", Kind::Bool, false),
    ];
    const SEARCH: &'static [&'static str] = &["code", "name"];

    fn view(m: &cost_center::Model) -> CostCenterView {
        CostCenterView { id: m.id, code: m.code.clone(), name: m.name.clone(), active: m.active }
    }

    fn fill(b: &CostCenterBody, a: &mut cost_center::ActiveModel, _: Option<&cost_center::Model>) {
        a.code = Set(b.code.clone());
        a.name = Set(b.name.clone().unwrap_or_default());
        a.active = Set(b.active.unwrap_or(true));
    }
}

// ---- Accounts ----

pub struct Accounts;

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = FinancialAccountBody)]
#[serde(rename_all = "camelCase")]
pub struct AccountBody {
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub name: Option<String>,
    #[validate(required(message = "não deve ser nulo"), custom(function = "check_account_kind"))]
    pub kind: Option<String>,
    /// Optional store of the account (the cash of a store)
    pub store_id: Option<Uuid>,
    /// COMPE code of the bank
    #[validate(custom(function = "check_bank_code"))]
    pub bank_code: Option<String>,
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub bank_name: Option<String>,
    #[validate(length(max = 20, message = "tamanho deve ser entre 0 e 20"))]
    pub agency: Option<String>,
    #[validate(length(max = 30, message = "tamanho deve ser entre 0 e 30"))]
    pub account_number: Option<String>,
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub pix_key: Option<String>,
    #[validate(custom(function = "check_balance"))]
    pub opening_balance: Option<Decimal>,
    pub opening_date: Option<NaiveDate>,
    #[validate(custom(function = "check_color"))]
    pub color: Option<String>,
    pub active: Option<bool>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = FinancialAccount)]
#[serde(rename_all = "camelCase")]
pub struct AccountView {
    pub id: Uuid,
    pub name: String,
    pub kind: String,
    pub store_id: Option<Uuid>,
    pub bank_code: Option<String>,
    pub bank_name: Option<String>,
    pub agency: Option<String>,
    pub account_number: Option<String>,
    pub pix_key: Option<String>,
    pub opening_balance: String,
    pub opening_date: NaiveDate,
    /// Kept by the financial transactions; the statement is its history
    pub current_balance: String,
    pub color: Option<String>,
    pub active: bool,
}

impl Resource for Accounts {
    type Entity = financial_account::Entity;
    type Model = financial_account::Model;
    type Active = financial_account::ActiveModel;
    type Body = AccountBody;
    type View = AccountView;

    const ENTITY: &'static str = "FinancialAccount";
    const PERMISSION: &'static str = "financial_accounts";
    const COLUMNS: &'static [Column] = &[
        col("name", "name", Kind::Text, false),
        col("kind", "kind", Kind::Text, false),
        col("storeId", "store_id", Kind::Uuid, true),
        col("bankCode", "bank_code", Kind::Text, true),
        col("bankName", "bank_name", Kind::Text, true),
        col("agency", "agency", Kind::Text, true),
        col("accountNumber", "account_number", Kind::Text, true),
        col("pixKey", "pix_key", Kind::Text, true),
        col("openingBalance", "opening_balance", Kind::Decimal, false),
        col("openingDate", "opening_date", Kind::Date, false),
        col("currentBalance", "current_balance", Kind::Decimal, false),
        col("color", "color", Kind::Text, true),
        col("active", "active", Kind::Bool, false),
    ];
    const SEARCH: &'static [&'static str] = &["name", "bank_name"];

    fn view(m: &financial_account::Model) -> AccountView {
        AccountView {
            id: m.id, name: m.name.clone(), kind: m.kind.clone(), store_id: m.store_id, bank_code: m.bank_code.clone(),
            bank_name: m.bank_name.clone(), agency: m.agency.clone(), account_number: m.account_number.clone(),
            pix_key: m.pix_key.clone(), opening_balance: scaled(m.opening_balance, 2), opening_date: m.opening_date,
            current_balance: scaled(m.current_balance, 2), color: m.color.clone(), active: m.active,
        }
    }

    /// The current balance starts at the opening balance and moves with the transactions
    fn fill(b: &AccountBody, a: &mut financial_account::ActiveModel, existing: Option<&financial_account::Model>) {
        let opening = scale(b.opening_balance.unwrap_or_default(), 2);
        a.name = Set(b.name.clone().unwrap_or_default());
        a.kind = Set(b.kind.clone().unwrap_or_default());
        a.store_id = Set(b.store_id);
        a.bank_code = Set(b.bank_code.clone());
        a.bank_name = Set(b.bank_name.clone());
        a.agency = Set(b.agency.clone());
        a.account_number = Set(b.account_number.clone());
        a.pix_key = Set(b.pix_key.clone());
        a.opening_balance = Set(opening);
        a.opening_date = Set(b.opening_date.unwrap_or_else(clock::today));
        a.current_balance = Set(match existing {
            Some(e) => scale(e.current_balance + opening - e.opening_balance, 2),
            None => opening,
        });
        a.color = Set(b.color.clone());
        a.active = Set(b.active.unwrap_or(true));
    }

    /// The opening balance only changes while the account has no transactions
    async fn validate(tx: &mut Tx<'_>, b: &mut AccountBody, existing: Option<&financial_account::Model>) -> Result<()> {
        require::<Stores>(tx, b.store_id, "storeId", "Loja não encontrada.").await?;
        if let Some(e) = existing
            && scale(b.opening_balance.unwrap_or_default(), 2) != e.opening_balance {
                let used = tx.txn.query_one_raw(stmt(
                    "select exists (select 1 from financial_transaction where tenant_id = $1 and account_id = $2)",
                    vec![tx.tenant().into(), e.id.into()],
                )).await?.map(|r| r.try_get_by_index::<bool>(0)).transpose()?.unwrap_or(false);
                if used {
                    return Err(Error::invalid("openingBalance", "A conta já tem lançamentos: o saldo inicial não pode mais mudar."));
                }
            }
        Ok(())
    }
}

// ---- The chart of accounts ----

pub struct FinancialCategories;

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct FinancialCategoryBody {
    /// The API checks it exists and has the same kind
    pub parent_id: Option<Uuid>,
    /// '1.01'
    #[validate(length(max = 50, message = "tamanho deve ser entre 0 e 50"))]
    pub code: Option<String>,
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub name: Option<String>,
    #[validate(required(message = "não deve ser nulo"), custom(function = "check_category_kind"))]
    pub kind: Option<String>,
    #[validate(custom(function = "check_dre_group"))]
    pub dre_group: Option<String>,
    pub active: Option<bool>,
}

#[derive(Debug, Clone, Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct FinancialCategoryView {
    pub id: Uuid,
    pub parent_id: Option<Uuid>,
    pub code: Option<String>,
    pub name: String,
    pub kind: String,
    pub dre_group: Option<String>,
    /// The categories of the tenant seed (02 §11): they cannot be deleted
    pub is_system: bool,
    pub active: bool,
}

impl Resource for FinancialCategories {
    type Entity = financial_category::Entity;
    type Model = financial_category::Model;
    type Active = financial_category::ActiveModel;
    type Body = FinancialCategoryBody;
    type View = FinancialCategoryView;

    const ENTITY: &'static str = "FinancialCategory";
    const PERMISSION: &'static str = "financial_categories";
    const COLUMNS: &'static [Column] = &[
        col("parentId", "parent_id", Kind::Uuid, true),
        col("code", "code", Kind::Text, true),
        col("name", "name", Kind::Text, false),
        col("kind", "kind", Kind::Text, false),
        col("dreGroup", "dre_group", Kind::Text, true),
        col("isSystem", "is_system", Kind::Bool, false),
        col("active", "active", Kind::Bool, false),
    ];
    const SEARCH: &'static [&'static str] = &["code", "name"];

    fn view(m: &financial_category::Model) -> FinancialCategoryView {
        FinancialCategoryView {
            id: m.id, parent_id: m.parent_id, code: m.code.clone(), name: m.name.clone(), kind: m.kind.clone(),
            dre_group: m.dre_group.clone(), is_system: m.is_system, active: m.active,
        }
    }

    fn fill(b: &FinancialCategoryBody, a: &mut financial_category::ActiveModel, existing: Option<&financial_category::Model>) {
        a.parent_id = Set(b.parent_id);
        a.code = Set(b.code.clone());
        a.name = Set(b.name.clone().unwrap_or_default());
        a.kind = Set(b.kind.clone().unwrap_or_default());
        a.dre_group = Set(b.dre_group.clone());
        a.is_system = Set(existing.is_some_and(|e| e.is_system));
        a.active = Set(b.active.unwrap_or(true));
    }

    /// The parent has the same kind; a category is never under itself
    async fn validate(tx: &mut Tx<'_>, b: &mut FinancialCategoryBody, existing: Option<&financial_category::Model>) -> Result<()> {
        let Some(parent) = b.parent_id else { return Ok(()) };
        let Some(found) = crud::find::<FinancialCategories>(&tx.txn, tx.tenant(), parent, false).await? else {
            return Err(Error::invalid("parentId", "Categoria pai não encontrada."));
        };
        if Some(&found.kind) != b.kind.as_ref() {
            return Err(Error::invalid("parentId", "A categoria pai deve ser do mesmo tipo."));
        }
        let Some(me) = existing.map(|e| e.id) else { return Ok(()) };
        let mut seen = HashSet::new();
        let mut each = Some(parent);
        while let Some(id) = each {
            if id == me {
                return Err(Error::invalid("parentId", "A categoria não pode ficar abaixo dela mesma."));
            }
            if !seen.insert(id) {
                break;
            }
            each = crud::find::<FinancialCategories>(&tx.txn, tx.tenant(), id, false).await?.and_then(|c| c.parent_id);
        }
        Ok(())
    }

    async fn before_delete(_: &mut Tx<'_>, m: &financial_category::Model) -> Result<()> {
        if m.is_system {
            return Err(Error::Conflict("system_record", "As categorias padrão não podem ser excluídas.".into()));
        }
        Ok(())
    }
}

/// Every category, as a tree ordered by code and name
pub async fn category_tree(db: &DatabaseConnection, actor: &Actor) -> Result<Vec<TreeNode<FinancialCategoryView>>> {
    actor.require(&FinancialCategories::action("read"))?;
    let txn = tenant::read(db, &actor.tenant).await?;
    let models = financial_category::Entity::find()
        .filter(financial_category::Column::TenantId.eq(&actor.tenant))
        .order_by_asc(Expr::cust("code is null"))
        .order_by_asc(financial_category::Column::Code)
        .order_by_asc(financial_category::Column::Name)
        .order_by_asc(financial_category::Column::Id)
        .all(&txn)
        .await?;
    let nodes: Vec<_> = models.iter().map(|m| (m.id, m.parent_id, FinancialCategories::view(m))).collect();
    Ok(tree(&nodes))
}

/// 422 on the field unless the category exists and, when the kind is given, is of it
pub async fn require_category(tx: &Tx<'_>, id: Option<Uuid>, kind: Option<&str>, field: &str) -> Result<()> {
    let found = match id {
        Some(id) => crud::find::<FinancialCategories>(&tx.txn, tx.tenant(), id, false).await?,
        None => None,
    };
    let Some(category) = found else { return Err(Error::invalid(field, "Categoria financeira não encontrada.")) };
    match kind {
        Some(k) if category.kind != k && k == "income" => Err(Error::invalid(field, "Informe uma categoria de receita.")),
        Some(k) if category.kind != k => Err(Error::invalid(field, "Informe uma categoria de despesa.")),
        _ => Ok(()),
    }
}

// ---- Titles ----

pub struct Titles;
pub struct Installments;

#[derive(Debug, Clone, Deserialize, Serialize, Validate, utoipa::ToSchema)]
#[schema(as = FinancialTitleInstallmentBody)]
#[serde(rename_all = "camelCase")]
pub struct InstallmentBody {
    pub id: Option<Uuid>,
    #[validate(required(message = "não deve ser nulo"))]
    pub due_date: Option<NaiveDate>,
    #[validate(required(message = "não deve ser nulo"), custom(function = "check_money"))]
    pub amount: Option<Decimal>,
    pub payment_method_id: Option<Uuid>,
    #[validate(length(max = 100, message = "tamanho deve ser entre 0 e 100"))]
    pub bar_code: Option<String>,
    #[validate(length(max = 1000, message = "tamanho deve ser entre 0 e 1000"))]
    pub pix_copy_paste: Option<String>,
    /// Given by the API, in the order of the due dates
    #[serde(skip)]
    pub number: i16,
    #[serde(skip)]
    pub count: i16,
}

impl InstallmentBody {
    /// A new installment of the due
    pub fn of(due: &Due, payment_method: Option<Uuid>) -> Self {
        InstallmentBody {
            id: None, due_date: Some(due.due_date), amount: Some(scale(due.amount, 2)), payment_method_id: payment_method,
            bar_code: None, pix_copy_paste: None, number: 0, count: 0,
        }
    }
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = FinancialTitleInstallment)]
#[serde(rename_all = "camelCase")]
pub struct InstallmentView {
    pub id: Uuid,
    pub installment_number: i16,
    pub installments_count: i16,
    pub due_date: NaiveDate,
    pub amount: String,
    /// Principal settled so far (with what the discounts waived)
    pub paid_amount: String,
    pub interest_amount: String,
    pub fine_amount: String,
    pub discount_amount: String,
    /// Card fee of a sale
    pub fee_amount: String,
    /// open, partial, paid or cancelled; overdue is computed
    pub status: String,
    pub payment_method_id: Option<Uuid>,
    pub paid_at: Option<NaiveDate>,
    pub bar_code: Option<String>,
    pub pix_copy_paste: Option<String>,
    pub remaining: String,
    pub overdue: bool,
}

/// What a title keeps that its body does not carry
#[derive(Debug, Default, Clone)]
pub struct TitleKept {
    pub number: Option<i64>,
    pub code: Option<String>,
    pub status: Option<String>,
    pub source_type: Option<String>,
    pub source_id: Option<Uuid>,
    pub cancelled_at: Option<Instant>,
    pub cancel_reason: Option<String>,
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = FinancialTitleBody)]
#[serde(rename_all = "camelCase")]
pub struct TitleBody {
    #[validate(required(message = "não deve ser nulo"), custom(function = "check_title_kind"))]
    pub kind: Option<String>,
    pub partner_id: Option<Uuid>,
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub description: Option<String>,
    #[validate(required(message = "não deve ser nulo"))]
    pub category_id: Option<Uuid>,
    pub cost_center_id: Option<Uuid>,
    pub store_id: Option<Uuid>,
    pub issue_date: Option<NaiveDate>,
    /// Accrual date (DRE); the issue date when not given
    pub competence_date: Option<NaiveDate>,
    #[validate(required(message = "não deve ser nulo"), custom(function = "check_money"))]
    pub total_amount: Option<Decimal>,
    #[validate(length(max = 60, message = "tamanho deve ser entre 0 e 60"))]
    pub document_number: Option<String>,
    #[validate(length(max = 5000, message = "tamanho deve ser entre 0 e 5000"))]
    pub notes: Option<String>,
    #[validate(custom(function = "at_most_48"), nested)]
    #[serde(default)]
    pub installments: Vec<InstallmentBody>,
    /// Instead of the installments, the term that splits the total (from firstDueDate)
    pub payment_term_id: Option<Uuid>,
    pub first_due_date: Option<NaiveDate>,
    #[serde(skip)]
    pub kept: TitleKept,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = FinancialTitle)]
#[serde(rename_all = "camelCase")]
pub struct TitleView {
    pub id: Uuid,
    pub number: i64,
    /// TIT-000001
    pub code: String,
    pub kind: String,
    pub partner_id: Option<Uuid>,
    pub description: String,
    pub category_id: Uuid,
    pub cost_center_id: Option<Uuid>,
    pub store_id: Option<Uuid>,
    pub issue_date: NaiveDate,
    pub competence_date: NaiveDate,
    pub total_amount: String,
    pub paid_amount: String,
    /// open, partial, paid or cancelled
    pub status: String,
    pub document_number: Option<String>,
    /// manual, sales_order, purchase_receipt or service_order
    pub source_type: String,
    pub source_id: Option<Uuid>,
    pub notes: Option<String>,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub cancelled_at: Option<Instant>,
    pub cancel_reason: Option<String>,
    pub installments: Vec<InstallmentView>,
}

impl Child for Installments {
    type Entity = financial_installment::Entity;
    type Model = financial_installment::Model;
    type Active = financial_installment::ActiveModel;
    type Body = InstallmentBody;
    type View = InstallmentView;
    const PARENT: &'static str = "title_id";

    fn id(b: &InstallmentBody) -> Option<Uuid> {
        b.id
    }

    /// A written installment is open, without settlements
    fn fill(b: &InstallmentBody, a: &mut financial_installment::ActiveModel) {
        let zero = Decimal::new(0, 2);
        a.installment_number = Set(b.number);
        a.installments_count = Set(b.count);
        a.due_date = Set(b.due_date.unwrap_or_default());
        a.amount = Set(scale(b.amount.unwrap_or_default(), 2));
        a.paid_amount = Set(zero);
        a.interest_amount = Set(zero);
        a.fine_amount = Set(zero);
        a.discount_amount = Set(zero);
        a.fee_amount = Set(zero);
        a.status = Set("open".into());
        a.payment_method_id = Set(b.payment_method_id);
        a.paid_at = Set(None);
        a.bar_code = Set(b.bar_code.clone());
        a.pix_copy_paste = Set(b.pix_copy_paste.clone());
    }

    fn view(m: &financial_installment::Model) -> InstallmentView {
        let open = m.status == "open" || m.status == "partial";
        InstallmentView {
            id: m.id, installment_number: m.installment_number, installments_count: m.installments_count, due_date: m.due_date,
            amount: scaled(m.amount, 2), paid_amount: scaled(m.paid_amount, 2), interest_amount: scaled(m.interest_amount, 2),
            fine_amount: scaled(m.fine_amount, 2), discount_amount: scaled(m.discount_amount, 2), fee_amount: scaled(m.fee_amount, 2),
            status: m.status.clone(), payment_method_id: m.payment_method_id, paid_at: m.paid_at, bar_code: m.bar_code.clone(),
            pix_copy_paste: m.pix_copy_paste.clone(), remaining: scaled(m.amount - m.paid_amount, 2),
            overdue: open && m.due_date < clock::today(),
        }
    }
}

fn from_document(code: &str, source: &str) -> Error {
    Error::Conflict("source_document", format!("O título {code} é de um documento ({source}): mude o documento."))
}

async fn has_settlements(tx: &Tx<'_>, title: Uuid) -> Result<bool> {
    Ok(ledger::installments_of(tx, title).await?.iter().any(|i| i.paid_amount > Decimal::ZERO))
}

/// The installments of the title get their number and count, in their order
pub fn number_installments(list: &mut [InstallmentBody]) {
    let count = list.len() as i16;
    for (i, item) in list.iter_mut().enumerate() {
        item.number = i as i16 + 1;
        item.count = count;
    }
}

impl Resource for Titles {
    type Entity = financial_title::Entity;
    type Model = financial_title::Model;
    type Active = financial_title::ActiveModel;
    type Body = TitleBody;
    type View = TitleView;

    const ENTITY: &'static str = "FinancialTitle";
    const PERMISSION: &'static str = "financial_titles";
    const COLUMNS: &'static [Column] = &[
        col("number", "number", Kind::Int, false),
        col("code", "code", Kind::Text, false),
        col("kind", "kind", Kind::Text, false),
        col("partnerId", "partner_id", Kind::Uuid, true),
        col("description", "description", Kind::Text, false),
        col("categoryId", "category_id", Kind::Uuid, false),
        col("costCenterId", "cost_center_id", Kind::Uuid, true),
        col("storeId", "store_id", Kind::Uuid, true),
        col("issueDate", "issue_date", Kind::Date, false),
        col("competenceDate", "competence_date", Kind::Date, false),
        col("totalAmount", "total_amount", Kind::Decimal, false),
        col("paidAmount", "paid_amount", Kind::Decimal, false),
        col("status", "status", Kind::Text, false),
        col("documentNumber", "document_number", Kind::Text, true),
        col("sourceType", "source_type", Kind::Text, false),
        col("sourceId", "source_id", Kind::Uuid, true),
        col("notes", "notes", Kind::Text, true),
        col("cancelledAt", "cancelled_at", Kind::Instant, true),
        col("cancelReason", "cancel_reason", Kind::Text, true),
    ];
    const SEARCH: &'static [&'static str] = &["code", "description", "document_number"];
    const EXTRA: &'static [&'static str] = &["dueFrom", "dueTo", "overdue"];

    fn view(m: &financial_title::Model) -> TitleView {
        TitleView {
            id: m.id, number: m.number, code: m.code.clone(), kind: m.kind.clone(), partner_id: m.partner_id,
            description: m.description.clone(), category_id: m.category_id, cost_center_id: m.cost_center_id, store_id: m.store_id,
            issue_date: m.issue_date, competence_date: m.competence_date, total_amount: scaled(m.total_amount, 2),
            paid_amount: scaled(m.paid_amount, 2), status: m.status.clone(), document_number: m.document_number.clone(),
            source_type: m.source_type.clone(), source_id: m.source_id, notes: m.notes.clone(), cancelled_at: m.cancelled_at,
            cancel_reason: m.cancel_reason.clone(), installments: Vec::new(),
        }
    }

    /// Titles with an installment in the dates (or overdue)
    fn filter(params: &[(String, String)]) -> Result<Condition> {
        let from = filters::date_param(params, "dueFrom")?;
        let to = filters::date_param(params, "dueTo")?;
        let overdue = filters::flag(params, "overdue");
        if from.is_none() && to.is_none() && !overdue {
            return Ok(Condition::all());
        }
        let mut sql = "exists (select 1 from financial_installment i where i.tenant_id = financial_title.tenant_id \
            and i.title_id = financial_title.id".to_string();
        let mut values: Vec<sea_orm::Value> = Vec::new();
        for (date, op) in [(from, ">="), (to, "<=")] {
            if let Some(d) = date {
                values.push(d.into());
                sql.push_str(&format!(" and i.due_date {op} ${}", values.len()));
            }
        }
        if overdue {
            values.push(clock::today().into());
            sql.push_str(&format!(" and i.due_date < ${} and i.status in ('open', 'partial')", values.len()));
        }
        sql.push(')');
        Ok(Condition::all().add(Expr::cust_with_values(sql, values)))
    }

    fn restore(b: &mut TitleBody, s: &serde_json::Value) {
        b.kept = TitleKept {
            number: s["number"].as_i64(),
            code: s["code"].as_str().map(str::to_string),
            status: s["status"].as_str().map(str::to_string),
            source_type: s["sourceType"].as_str().map(str::to_string),
            source_id: s["sourceId"].as_str().and_then(|t| Uuid::parse_str(t).ok()),
            cancelled_at: s["cancelledAt"].as_str().and_then(|t| chrono::DateTime::parse_from_rfc3339(t).ok()),
            cancel_reason: s["cancelReason"].as_str().map(str::to_string),
        };
        b.payment_term_id = None;
    }

    fn fill(b: &TitleBody, a: &mut financial_title::ActiveModel, existing: Option<&financial_title::Model>) {
        let k = &b.kept;
        match existing {
            Some(e) => {
                a.number = Set(e.number);
                a.code = Set(e.code.clone());
                a.status = Set(e.status.clone());
                a.source_type = Set(e.source_type.clone());
                a.source_id = Set(e.source_id);
                a.cancelled_at = Set(e.cancelled_at);
                a.cancel_reason = Set(e.cancel_reason.clone());
            }
            None => {
                a.number = Set(k.number.unwrap_or_default());
                a.code = Set(k.code.clone().unwrap_or_default());
                a.status = Set(k.status.clone().unwrap_or_else(|| "open".into()));
                a.source_type = Set(k.source_type.clone().unwrap_or_else(|| "manual".into()));
                a.source_id = Set(k.source_id);
                a.cancelled_at = Set(k.cancelled_at);
                a.cancel_reason = Set(k.cancel_reason.clone());
            }
        }
        let issue = b.issue_date.unwrap_or_else(clock::today);
        a.kind = Set(b.kind.clone().unwrap_or_default());
        a.partner_id = Set(b.partner_id);
        a.description = Set(b.description.clone().unwrap_or_default());
        a.category_id = Set(b.category_id.unwrap_or_default());
        a.cost_center_id = Set(b.cost_center_id);
        a.store_id = Set(b.store_id);
        a.issue_date = Set(issue);
        a.competence_date = Set(b.competence_date.unwrap_or(issue));
        a.total_amount = Set(scale(b.total_amount.unwrap_or_default(), 2));
        a.paid_amount = Set(Decimal::new(0, 2));
        a.document_number = Set(b.document_number.clone());
        a.notes = Set(b.notes.clone());
    }

    /// A manual title gives its installments, or a paymentTermId (with firstDueDate) to split
    /// the total; it changes only while open and without settlements
    async fn validate(tx: &mut Tx<'_>, b: &mut TitleBody, existing: Option<&financial_title::Model>) -> Result<()> {
        match existing {
            Some(e) => {
                crud::require_editable(&e.status, &["open"])?;
                if e.source_type != "manual" {
                    return Err(from_document(&e.code, &e.source_type));
                }
            }
            None if b.kept.number.is_none() => {
                let (number, code) = crud::next_number(tx, "financial_title").await?;
                b.kept = TitleKept { number: Some(number), code: Some(code), status: Some("open".into()),
                    source_type: Some("manual".into()), ..Default::default() };
            }
            None => {}
        }
        let kind = if b.kind.as_deref() == Some("receivable") { "income" } else { "expense" };
        require_category(tx, b.category_id, Some(kind), "categoryId").await?;
        require::<Partners>(tx, b.partner_id, "partnerId", "Parceiro não encontrado.").await?;
        require::<CostCenters>(tx, b.cost_center_id, "costCenterId", "Centro de custo não encontrado.").await?;
        require::<Stores>(tx, b.store_id, "storeId", "Loja não encontrada.").await?;
        if let Some(e) = existing
            && has_settlements(tx, e.id).await? {
                return Err(Error::Conflict("title_has_settlements", "O título tem baixas: estorne-as antes de alterar.".into()));
            }
        let issue = *b.issue_date.get_or_insert_with(clock::today);
        b.competence_date.get_or_insert(issue);
        let first = b.first_due_date.unwrap_or(issue);
        let total = b.total_amount.unwrap_or_default();
        if let Some(term) = b.payment_term_id {
            let Some(terms) = ledger::term_installments(tx, term).await? else {
                return Err(Error::invalid("paymentTermId", "Condição de pagamento não encontrada."));
            };
            b.installments = ledger::split(total, &terms, first)?.iter().map(|d| InstallmentBody::of(d, None)).collect();
        } else if b.installments.is_empty() {
            b.installments = vec![InstallmentBody::of(&Due { due_date: first, amount: total }, None)];
        } else {
            let sum: Decimal = b.installments.iter().map(|i| i.amount.unwrap_or_default()).sum();
            if sum != total {
                return Err(Error::invalid("installments", format!("A soma das parcelas ({}) deve ser igual ao total.", sum.normalize())));
            }
            b.installments.sort_by_key(|i| i.due_date);
        }
        number_installments(&mut b.installments);
        Ok(())
    }

    async fn before_delete(tx: &mut Tx<'_>, m: &financial_title::Model) -> Result<()> {
        if m.source_type != "manual" {
            return Err(from_document(&m.code, &m.source_type));
        }
        crud::require_editable(&m.status, &["open"])?;
        if has_settlements(tx, m.id).await? {
            return Err(Error::Conflict("title_has_settlements", "O título tem baixas: estorne-as antes de excluir.".into()));
        }
        Ok(())
    }

    async fn load_children(txn: &DatabaseTransaction, tenant: &str, views: &mut [TitleView]) -> Result<()> {
        let ids: Vec<Uuid> = views.iter().map(|v| v.id).collect();
        let mut items = crud::children_of::<Installments>(txn, tenant, &ids).await?;
        for v in views {
            v.installments = items.remove(&v.id).unwrap_or_default();
            v.installments.sort_by_key(|i| i.installment_number);
        }
        Ok(())
    }

    async fn write_children(tx: &mut Tx<'_>, parent: Uuid, b: &TitleBody) -> Result<()> {
        crud::sync_children::<Installments>(tx, parent, &b.installments).await
    }
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = FinancialTitleCancelRequest)]
pub struct CancelRequest {
    pub reason: Option<String>,
}

/// Cancels a manual title, only without settlements (reverse them first)
pub async fn cancel_title(db: &DatabaseConnection, actor: &Actor, id: Uuid, request: CancelRequest) -> Result<TitleView> {
    let reason = request.reason.as_deref().map(str::trim).unwrap_or_default().to_string();
    if reason.is_empty() {
        return Err(Error::invalid("reason", rules::BLANK));
    }
    if reason.chars().count() > 1000 {
        return Err(Error::invalid("reason", "tamanho deve ser entre 0 e 1000"));
    }
    crud::act::<Titles>(db, actor, "financial_titles.cancel", id, async |tx, title| {
        if title.status == "cancelled" {
            return Err(crud::invalid_status(&title.status, "cancelar"));
        }
        if title.source_type != "manual" {
            return Err(from_document(&title.code, &title.source_type));
        }
        ledger::cancelled(tx, title, Some(reason)).await
    })
    .await
}

// ---- Transfers between accounts ----

pub struct FinancialTransfers;

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct FinancialTransferBody {
    #[validate(required(message = "não deve ser nulo"))]
    pub from_account_id: Option<Uuid>,
    #[validate(required(message = "não deve ser nulo"))]
    pub to_account_id: Option<Uuid>,
    #[validate(required(message = "não deve ser nulo"), custom(function = "check_money"))]
    pub amount: Option<Decimal>,
    pub transfer_date: Option<NaiveDate>,
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub description: Option<String>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct FinancialTransferView {
    pub id: Uuid,
    pub from_account_id: Uuid,
    pub to_account_id: Uuid,
    pub amount: String,
    pub transfer_date: NaiveDate,
    pub description: Option<String>,
}

/// Creating a transfer posts the debit and the credit; deleting it reverses both. A transfer
/// is not changed: delete it and make another.
impl Resource for FinancialTransfers {
    type Entity = financial_transfer::Entity;
    type Model = financial_transfer::Model;
    type Active = financial_transfer::ActiveModel;
    type Body = FinancialTransferBody;
    type View = FinancialTransferView;

    const ENTITY: &'static str = "FinancialTransfer";
    const PERMISSION: &'static str = "financial_transfers";
    const COLUMNS: &'static [Column] = &[
        col("fromAccountId", "from_account_id", Kind::Uuid, false),
        col("toAccountId", "to_account_id", Kind::Uuid, false),
        col("amount", "amount", Kind::Decimal, false),
        col("transferDate", "transfer_date", Kind::Date, false),
        col("description", "description", Kind::Text, true),
    ];
    const SEARCH: &'static [&'static str] = &["description"];

    fn view(m: &financial_transfer::Model) -> FinancialTransferView {
        FinancialTransferView {
            id: m.id, from_account_id: m.from_account_id, to_account_id: m.to_account_id, amount: scaled(m.amount, 2),
            transfer_date: m.transfer_date, description: m.description.clone(),
        }
    }

    fn fill(b: &FinancialTransferBody, a: &mut financial_transfer::ActiveModel, _: Option<&financial_transfer::Model>) {
        a.from_account_id = Set(b.from_account_id.unwrap_or_default());
        a.to_account_id = Set(b.to_account_id.unwrap_or_default());
        a.amount = Set(scale(b.amount.unwrap_or_default(), 2));
        a.transfer_date = Set(b.transfer_date.unwrap_or_else(clock::today));
        a.description = Set(b.description.clone());
    }

    async fn validate(tx: &mut Tx<'_>, b: &mut FinancialTransferBody, existing: Option<&financial_transfer::Model>) -> Result<()> {
        if existing.is_some() {
            return Err(Error::Conflict("immutable", "Uma transferência não é alterada: exclua-a e faça outra.".into()));
        }
        ledger::require_account(tx, b.from_account_id, "fromAccountId").await?;
        ledger::require_account(tx, b.to_account_id, "toAccountId").await?;
        if b.from_account_id == b.to_account_id {
            return Err(Error::invalid("toAccountId", "O destino deve ser outra conta."));
        }
        if b.transfer_date.is_some_and(|d| d > clock::today()) {
            return Err(Error::invalid("transferDate", "A data não pode ser futura."));
        }
        Ok(())
    }

    async fn after_create(tx: &mut Tx<'_>, m: &financial_transfer::Model) -> Result<()> {
        let description = m.description.as_deref().map(str::trim).filter(|d| !d.is_empty()).unwrap_or("Transferência").to_string();
        for (account, direction) in [(m.from_account_id, DEBIT), (m.to_account_id, CREDIT)] {
            let mut t = ledger::NewTransaction::new(account, direction, m.amount, "transfer", &description);
            t.transaction_date = Some(m.transfer_date);
            t.transfer_id = Some(m.id);
            ledger::post(tx, t).await?;
        }
        Ok(())
    }

    async fn before_delete(tx: &mut Tx<'_>, m: &financial_transfer::Model) -> Result<()> {
        let rows = tx.txn.query_all_raw(stmt(
            "select id from financial_transaction where tenant_id = $1 and transfer_id = $2 and kind = 'transfer' \
             and reversed_at is null order by id",
            vec![tx.tenant().into(), m.id.into()],
        )).await?;
        for row in rows {
            let id: Uuid = row.try_get_by_index(0)?;
            if let Some(original) = ledger::lock_transaction(tx, id).await? {
                ledger::reverse(tx, &original, "").await?;
            }
        }
        Ok(())
    }
}
