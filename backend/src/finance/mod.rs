//! The finance (04 §10): accounts and their statement, the chart of accounts, cost centers,
//! titles receivable and payable with their installments and settlements, entries paid on
//! the spot, reversals and transfers between accounts. Every move of money goes through
//! the finance service.

pub mod service;

use crate::core::db::sql::*;
use crate::entities::company::{
    financial_category, financial_installment, financial_title, financial_transaction, partner,
    payment_term,
};
use async_trait::async_trait;
use axum::Router;
use axum::extract::{Path, State};
use axum::response::Response;
use axum::routing::{get, post};
use chrono::{Days, NaiveDate};
use rust_decimal::Decimal;
use serde::Deserialize;
use serde_json::{Map, Value, json};
use uuid::Uuid;

use self::service::{Settlement, Transaction};
use crate::core::access::Caller;
use crate::core::audit::Tx;
use crate::core::document;
use crate::core::http::{self, JsonBody, Origin};
use crate::core::ids;
use crate::core::json::{decimal, parse_date};
use crate::core::model::{
    Child, ChildRecord, Default, Kind, Mode, Record, Val, bad_json, field, parse_uuid,
};
use crate::core::problem::{ApiResult, Errors, Problem};
use crate::core::resource::{self, Hooks, NoHooks, Spec};
use crate::core::validation::{self, Rule, max};
use crate::registers::STORE;
use crate::registers::catalog::PAYMENT_METHOD;
use crate::registers::partners::PARTNER;
use crate::state::AppState;
use crate::stock::service::{plain, scale};

const MONEY: &[Rule] = &[
    Rule::NotNull,
    Rule::DecimalMin("0", false),
    Rule::Digits(13, 2),
];

pub static COST_CENTER: Spec = Spec {
    entity: "CostCenter",
    table: "cost_center",
    permission: "cost_centers",
    trash_permission: None,
    guard: None,
    fields: &[
        field("code", "code", Kind::Text).rules(&[max(50)]),
        field("name", "name", Kind::Text).rules(&[Rule::NotBlank, max(255)]),
        field("active", "active", Kind::Bool).value(Default::Bool(true)),
    ],
    children: &[],
    search: &["code", "name"],
    extra: &[],
    hooks: &NoHooks,
};

pub static ACCOUNT: Spec = Spec {
    entity: "FinancialAccount",
    table: "financial_account",
    permission: "financial_accounts",
    trash_permission: None,
    guard: None,
    fields: &[
        field("name", "name", Kind::Text).rules(&[Rule::NotBlank, max(255)]),
        field("kind", "kind", Kind::Text).rules(&[
            Rule::NotNull,
            Rule::Pattern(
                "cash|checking|savings|digital_wallet|card_receivables|investment",
                None,
            ),
        ]),
        // Optional store of the account (the cash of a store)
        field("storeId", "store_id", Kind::Uuid),
        // COMPE code of the bank
        field("bankCode", "bank_code", Kind::Text).rules(&[Rule::Pattern("[0-9]{3}", None)]),
        field("bankName", "bank_name", Kind::Text).rules(&[max(255)]),
        field("agency", "agency", Kind::Text).rules(&[max(20)]),
        field("accountNumber", "account_number", Kind::Text).rules(&[max(30)]),
        field("pixKey", "pix_key", Kind::Text).rules(&[max(255)]),
        field("openingBalance", "opening_balance", Kind::Decimal(2))
            .rules(&[Rule::Digits(13, 2)])
            .value(Default::Decimal("0.00")),
        field("openingDate", "opening_date", Kind::Date).value(Default::Today),
        // Kept by the financial transactions; the statement is its history
        field("currentBalance", "current_balance", Kind::Decimal(2))
            .mode(Mode::Derived)
            .value(Default::Decimal("0.00")),
        field("color", "color", Kind::Text)
            .rules(&[Rule::Pattern("#([0-9a-fA-F]{3}|[0-9a-fA-F]{6})", None)]),
        field("active", "active", Kind::Bool).value(Default::Bool(true)),
    ],
    children: &[],
    search: &["name", "bankName"],
    extra: &[],
    hooks: &AccountHooks,
};

struct AccountHooks;

#[async_trait]
impl Hooks for AccountHooks {
    // The current balance starts at the opening balance and moves with the transactions;
    // the opening balance only changes while the account has none
    async fn validate(
        &self,
        tx: &mut Tx,
        _: &Caller,
        record: &mut Record,
        existing: Option<&Record>,
    ) -> ApiResult<()> {
        if let Some(store) = record.uuid("storeId")
            && !resource::exists(tx.db(), &STORE, store).await?
        {
            return Err(Problem::field("storeId", "Loja não encontrada.").into());
        }
        let opening = scale(
            record
                .get("openingBalance")
                .as_decimal()
                .unwrap_or_default(),
            2,
        );
        record.set("openingBalance", Val::Decimal(opening));
        let Some(existing) = existing else {
            record.set("currentBalance", Val::Decimal(opening));
            return Ok(());
        };
        let was = existing
            .get("openingBalance")
            .as_decimal()
            .unwrap_or_default();
        if opening != was {
            let used = exists(
                financial_transaction::Entity::find()
                    .filter(financial_transaction::Column::AccountId.eq(existing.id())),
                tx.db(),
            )
            .await?;
            if used {
                return Err(Problem::field(
                    "openingBalance",
                    "A conta já tem lançamentos: o saldo inicial não pode mais mudar.",
                )
                .into());
            }
        }
        let current = existing
            .get("currentBalance")
            .as_decimal()
            .unwrap_or_default();
        record.set(
            "currentBalance",
            Val::Decimal(scale(current + opening - was, 2)),
        );
        Ok(())
    }
}

pub static CATEGORY: Spec = Spec {
    entity: "FinancialCategory",
    table: "financial_category",
    permission: "financial_categories",
    trash_permission: None,
    guard: None,
    fields: &[
        // The API checks it exists and has the same kind
        field("parentId", "parent_id", Kind::Uuid),
        // '1.01'
        field("code", "code", Kind::Text).rules(&[max(50)]),
        field("name", "name", Kind::Text).rules(&[Rule::NotBlank, max(255)]),
        field("kind", "kind", Kind::Text).rules(&[Rule::NotNull, Rule::Pattern("income|expense", None)]),
        field("dreGroup", "dre_group", Kind::Text).rules(&[Rule::Pattern(
            "gross_revenue|deductions|cogs|operating_expenses|financial_income|financial_expenses|other",
            None,
        )]),
        // The categories of the tenant seed (02 §11): they cannot be deleted
        field("isSystem", "is_system", Kind::Bool).mode(Mode::ReadOnly).value(Default::Bool(false)),
        field("active", "active", Kind::Bool).value(Default::Bool(true)),
    ],
    children: &[],
    search: &["code", "name"],
    extra: &[],
    hooks: &CategoryHooks,
};

struct CategoryHooks;

#[async_trait]
impl Hooks for CategoryHooks {
    // The parent has the same kind; a category is never under itself
    async fn validate(
        &self,
        tx: &mut Tx,
        _: &Caller,
        record: &mut Record,
        existing: Option<&Record>,
    ) -> ApiResult<()> {
        record.set(
            "isSystem",
            Val::Bool(existing.is_some_and(|e| e.bool("isSystem"))),
        );
        let Some(parent) = record.uuid("parentId") else {
            return Ok(());
        };
        let found = resource::find(tx.db(), &CATEGORY, parent, false)
            .await?
            .ok_or_else(|| Problem::field("parentId", "Categoria pai não encontrada."))?;
        if found.text("kind") != record.text("kind") {
            return Err(
                Problem::field("parentId", "A categoria pai deve ser do mesmo tipo.").into(),
            );
        }
        let mut each = Some(parent);
        while let Some(current) = each {
            if Some(current) == record.id {
                return Err(Problem::field(
                    "parentId",
                    "A categoria não pode ficar abaixo dela mesma.",
                )
                .into());
            }
            each = financial_category::Entity::find_by_id(current)
                .select_only()
                .column(financial_category::Column::ParentId)
                .into_tuple::<Option<Uuid>>()
                .one(tx.db())
                .await?
                .flatten();
        }
        Ok(())
    }

    async fn before_delete(&self, _: &mut Tx, record: &Record) -> ApiResult<()> {
        if record.bool("isSystem") {
            return Err(Problem::conflict(
                "system_record",
                "As categorias padrão não podem ser excluídas.",
            )
            .into());
        }
        Ok(())
    }
}

// Every category, as a tree ordered by code and name
async fn category_tree(State(state): State<AppState>, caller: Caller) -> ApiResult<Response> {
    caller.require(&state, &CATEGORY.action("read")).await?;
    let conn = state.db.read(caller.company()?).await?;
    let records = resource::records(&conn, &CATEGORY, |q| {
        q.order_by_expr(col("code").is_null(), Order::Asc)
            .order_by(Alias::new("code"), Order::Asc)
            .order_by(Alias::new("name"), Order::Asc)
            .order_by(Alias::new("id"), Order::Asc);
    })
    .await?;
    drop(conn);
    let mut nodes = vec![];
    for record in &records {
        nodes.push((
            record.id(),
            record.uuid("parentId"),
            resource::present(&state, &caller, record).await?,
        ));
    }
    Ok(http::ok(Value::Array(
        crate::registers::catalog::build_tree(&nodes, None),
    )))
}

/// Account receivable or payable: the status follows the installments (04 §11.6); the
/// titles of sales and purchase receipts are made by them (sourceType)
pub static TITLE: Spec = Spec {
    entity: "FinancialTitle",
    table: "financial_title",
    permission: "financial_titles",
    trash_permission: None,
    guard: None,
    fields: &[
        field("number", "number", Kind::BigInt).mode(Mode::ReadOnly),
        // TIT-000001
        field("code", "code", Kind::Text).mode(Mode::ReadOnly),
        field("kind", "kind", Kind::Text)
            .rules(&[Rule::NotNull, Rule::Pattern("receivable|payable", None)]),
        field("partnerId", "partner_id", Kind::Uuid),
        field("description", "description", Kind::Text).rules(&[Rule::NotBlank, max(255)]),
        field("categoryId", "category_id", Kind::Uuid).rules(&[Rule::NotNull]),
        field("costCenterId", "cost_center_id", Kind::Uuid),
        field("storeId", "store_id", Kind::Uuid),
        field("issueDate", "issue_date", Kind::Date).value(Default::Today),
        // Accrual date (DRE); the issue date when not given
        field("competenceDate", "competence_date", Kind::Date),
        field("totalAmount", "total_amount", Kind::Decimal(2)).rules(MONEY),
        field("paidAmount", "paid_amount", Kind::Decimal(2))
            .mode(Mode::ReadOnly)
            .value(Default::Decimal("0.00")),
        // open, partial, paid or cancelled
        field("status", "status", Kind::Text)
            .mode(Mode::ReadOnly)
            .or(Default::Text("open")),
        field("documentNumber", "document_number", Kind::Text).rules(&[max(60)]),
        // manual, sales_order, purchase_receipt or service_order
        field("sourceType", "source_type", Kind::Text)
            .mode(Mode::ReadOnly)
            .or(Default::Text("manual")),
        field("sourceId", "source_id", Kind::Uuid).mode(Mode::ReadOnly),
        field("notes", "notes", Kind::Text).rules(&[max(5000)]),
        field("cancelledAt", "cancelled_at", Kind::Instant).mode(Mode::ReadOnly),
        field("cancelReason", "cancel_reason", Kind::Text).mode(Mode::ReadOnly),
    ],
    // Instead of the installments the body may give paymentTermId (and firstDueDate) to
    // split the total by the term
    children: &[Child {
        name: "installments",
        table: "financial_installment",
        parent_column: "title_id",
        order: "installment_number, id",
        fields: &[
            field("installmentNumber", "installment_number", Kind::SmallInt)
                .mode(Mode::ReadOnly)
                .value(Default::Int(0)),
            field("installmentsCount", "installments_count", Kind::SmallInt)
                .mode(Mode::ReadOnly)
                .value(Default::Int(0)),
            field("dueDate", "due_date", Kind::Date).rules(&[Rule::NotNull]),
            field("amount", "amount", Kind::Decimal(2)).rules(MONEY),
            // Principal settled so far (with what the discounts waived)
            field("paidAmount", "paid_amount", Kind::Decimal(2))
                .mode(Mode::ReadOnly)
                .value(Default::Decimal("0.00")),
            field("interestAmount", "interest_amount", Kind::Decimal(2))
                .mode(Mode::ReadOnly)
                .value(Default::Decimal("0.00")),
            field("fineAmount", "fine_amount", Kind::Decimal(2))
                .mode(Mode::ReadOnly)
                .value(Default::Decimal("0.00")),
            field("discountAmount", "discount_amount", Kind::Decimal(2))
                .mode(Mode::ReadOnly)
                .value(Default::Decimal("0.00")),
            // Card fee of a sale
            field("feeAmount", "fee_amount", Kind::Decimal(2))
                .mode(Mode::ReadOnly)
                .value(Default::Decimal("0.00")),
            // open, partial, paid or cancelled; overdue is computed
            field("status", "status", Kind::Text)
                .mode(Mode::ReadOnly)
                .or(Default::Text("open")),
            field("paymentMethodId", "payment_method_id", Kind::Uuid),
            field("paidAt", "paid_at", Kind::Date).mode(Mode::ReadOnly),
            field("barCode", "bar_code", Kind::Text).rules(&[max(100)]),
            field("pixCopyPaste", "pix_copy_paste", Kind::Text).rules(&[max(1000)]),
        ],
        rules: &[max(48)],
    }],
    search: &["code", "description", "documentNumber"],
    extra: &["dueFrom", "dueTo", "overdue"],
    hooks: &TitleHooks,
};

fn from_document(title: &Record) -> Problem {
    Problem::conflict(
        "source_document",
        format!(
            "O título {} é de um documento ({}): mude o documento.",
            title.text("code").unwrap_or(""),
            title.text("sourceType").unwrap_or("")
        ),
    )
}

fn has_settlements(title: &Record) -> bool {
    title.children[0]
        .iter()
        .any(|row| service::money(row, "paidAmount") > Decimal::ZERO)
}

/// A field of the body the record does not keep: 400 when it is not of the kind
fn body_value<T>(
    record: &Record,
    name: &str,
    kind: Kind,
    read: impl Fn(&str) -> Option<T>,
) -> ApiResult<Option<T>> {
    match record.body.as_ref().and_then(|body| body.get(name)) {
        None | Some(Value::Null) => Ok(None),
        Some(value) => value
            .as_str()
            .and_then(read)
            .map(Some)
            .ok_or_else(|| bad_json(name, kind)),
    }
}

async fn require(
    tx: &mut Tx,
    spec: &'static Spec,
    id: Option<Uuid>,
    field: &str,
    message: &str,
) -> ApiResult<()> {
    if let Some(id) = id
        && !resource::exists(tx.db(), spec, id).await?
    {
        return Err(Problem::field(field, message).into());
    }
    Ok(())
}

struct TitleHooks;

#[async_trait]
impl Hooks for TitleHooks {
    // A manual title gives its installments, or a paymentTermId (with firstDueDate) to split
    // the total; it changes only while open and without settlements
    async fn validate(
        &self,
        tx: &mut Tx,
        _: &Caller,
        record: &mut Record,
        existing: Option<&Record>,
    ) -> ApiResult<()> {
        if let Some(existing) = existing {
            document::require_editable(existing, &["open"])?;
            if existing.text("sourceType") != Some("manual") {
                return Err(from_document(existing).into());
            }
        } else if document::number(tx, record, "financial_title").await? {
            record.set("status", Val::Text("open".into()));
            record.set("sourceType", Val::Text("manual".into()));
            for name in ["sourceId", "cancelledAt", "cancelReason"] {
                record.set(name, Val::Null);
            }
        }
        record.set("paidAmount", Val::Decimal(scale(Decimal::ZERO, 2)));
        for row in record.children[0].iter_mut() {
            for name in [
                "paidAmount",
                "interestAmount",
                "fineAmount",
                "discountAmount",
                "feeAmount",
            ] {
                service::set(row, name, Val::Decimal(scale(Decimal::ZERO, 2)));
            }
            service::set(row, "status", Val::Text("open".into()));
            service::set(row, "paidAt", Val::Null);
        }
        let kind = if record.text("kind") == Some("receivable") {
            "income"
        } else {
            "expense"
        };
        service::require_category(tx, record.uuid("categoryId"), Some(kind), "categoryId").await?;
        require(
            tx,
            &PARTNER,
            record.uuid("partnerId"),
            "partnerId",
            "Parceiro não encontrado.",
        )
        .await?;
        require(
            tx,
            &COST_CENTER,
            record.uuid("costCenterId"),
            "costCenterId",
            "Centro de custo não encontrado.",
        )
        .await?;
        require(
            tx,
            &STORE,
            record.uuid("storeId"),
            "storeId",
            "Loja não encontrada.",
        )
        .await?;
        if existing.is_some_and(has_settlements) {
            return Err(Problem::conflict(
                "title_has_settlements",
                "O título tem baixas: estorne-as antes de alterar.",
            )
            .into());
        }
        let issue = match record.get("issueDate") {
            Val::Date(date) => *date,
            _ => ids::today(),
        };
        if record.get("competenceDate").is_null() {
            record.set("competenceDate", Val::Date(issue));
        }
        let term = body_value(record, "paymentTermId", Kind::Uuid, parse_uuid)?;
        let first = body_value(record, "firstDueDate", Kind::Date, parse_date)?.unwrap_or(issue);
        let total = record.get("totalAmount").as_decimal().unwrap_or_default();
        if let Some(term) = term {
            let installments: Option<Value> = payment_term::Entity::find_by_id(term)
                .select_only()
                .column(payment_term::Column::Installments)
                .into_tuple()
                .one(tx.db())
                .await?;
            let installments = installments.ok_or_else(|| {
                Problem::field("paymentTermId", "Condição de pagamento não encontrada.")
            })?;
            let dues = service::split(total, &installments, first)?;
            record.children[0] = dues.into_iter().map(fresh).collect();
        } else if record.children[0].is_empty() {
            record.children[0] = vec![fresh(service::Due {
                due_date: first,
                amount: total,
            })];
        } else {
            let sum: Decimal = record.children[0]
                .iter()
                .map(|row| service::money(row, "amount"))
                .sum();
            if sum != total {
                let message = format!(
                    "A soma das parcelas ({}) deve ser igual ao total.",
                    plain(sum)
                );
                return Err(Problem::field("installments", message).into());
            }
            // Stable, as Java's List.sort
            record.children[0].sort_by_key(|row| match service::value(row, "dueDate") {
                Val::Date(date) => *date,
                _ => NaiveDate::MIN,
            });
        }
        service::number_installments(record);
        Ok(())
    }

    async fn before_delete(&self, _: &mut Tx, record: &Record) -> ApiResult<()> {
        if record.text("sourceType") != Some("manual") {
            return Err(from_document(record).into());
        }
        document::require_editable(record, &["open"])?;
        if has_settlements(record) {
            return Err(Problem::conflict(
                "title_has_settlements",
                "O título tem baixas: estorne-as antes de excluir.",
            )
            .into());
        }
        Ok(())
    }

    // remaining and overdue of each installment
    async fn present(
        &self,
        _: &AppState,
        _: &Caller,
        record: &Record,
        view: &mut Map<String, Value>,
    ) -> ApiResult<()> {
        if let Some(Value::Array(items)) = view.get_mut("installments") {
            for (item, row) in items.iter_mut().zip(&record.children[0]) {
                let (remaining, overdue) = remaining_and_overdue(row);
                if let Some(item) = item.as_object_mut() {
                    item.insert("remaining".into(), remaining);
                    item.insert("overdue".into(), json!(overdue));
                }
            }
        }
        Ok(())
    }

    // Titles with an installment in the dates (or overdue)
    fn filter(&self, origin: &Origin, query: &mut Conditions) -> Result<(), Problem> {
        let (from, to, overdue) = (
            origin.date("dueFrom")?,
            origin.date("dueTo")?,
            origin.flag("overdue"),
        );
        if from.is_none() && to.is_none() && !overdue {
            return Ok(());
        }
        // An installment of the title in the dates (and overdue, when asked)
        let mut installment = Query::select()
            .expr(Expr::val(1))
            .from(financial_installment::Entity)
            .and_where(
                Expr::col((
                    financial_installment::Entity,
                    financial_installment::Column::TitleId,
                ))
                .equals((financial_title::Entity, financial_title::Column::Id)),
            )
            .to_owned();
        if let Some(from) = from {
            installment.and_where(financial_installment::Column::DueDate.gte(from));
        }
        if let Some(to) = to {
            installment.and_where(financial_installment::Column::DueDate.lte(to));
        }
        if overdue {
            installment
                .and_where(financial_installment::Column::DueDate.lt(ids::today()))
                .and_where(financial_installment::Column::Status.is_in(["open", "partial"]));
        }
        query.and(Expr::exists(installment));
        Ok(())
    }
}

/// A new installment of the body (the API numbers it)
fn fresh(due: service::Due) -> ChildRecord {
    let mut row = service::installment(due, None);
    row.id = None;
    row
}

fn remaining_and_overdue(row: &ChildRecord) -> (Value, bool) {
    let amount = service::value(row, "amount").as_decimal();
    let remaining = amount
        .map(|a| json!(decimal(&(a - service::money(row, "paidAmount")), 2)))
        .unwrap_or(Value::Null);
    let open = matches!(service::text(row, "status"), "open" | "partial");
    let overdue =
        open && matches!(service::value(row, "dueDate"), Val::Date(due) if *due < ids::today());
    (remaining, overdue)
}

#[derive(Deserialize, Default)]
#[serde(default)]
struct CancelRequest {
    reason: Option<String>,
}

// Only without settlements (reverse them first)
async fn cancel_title(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
    body: JsonBody,
) -> ApiResult<Response> {
    let cancel: CancelRequest = body.parse("cancel")?;
    let mut errors = Errors::new();
    validation::text(
        &mut errors,
        "reason",
        &cancel.reason,
        &[Rule::NotBlank, max(1000)],
    );
    errors.check()?;
    let (tx, existing, mut title) =
        document::begin(&state, &caller, &TITLE, &id, "financial_titles.cancel").await?;
    let status = title.text("status").unwrap_or("").to_string();
    if status == "cancelled" {
        return Err(document::invalid_status(&status, "cancelar").into());
    }
    if title.text("sourceType") != Some("manual") {
        return Err(from_document(&title).into());
    }
    service::cancel(
        &mut title,
        cancel.reason.map(|r| r.trim().to_string()),
        tx.now,
    )?;
    document::finish(&state, &caller, tx, existing, title).await
}

/// The installments as an agenda of receivables and payables: with their title and partner
fn installments() -> sea_orm::Select<financial_installment::Entity> {
    financial_installment::Entity::find()
        .join(
            JoinType::InnerJoin,
            financial_installment::Relation::FinancialTitle.def(),
        )
        .join(JoinType::LeftJoin, financial_title::Relation::Partner.def())
}

/// The columns of an InstallmentRow
fn installment_columns(
    query: sea_orm::Select<financial_installment::Entity>,
) -> sea_orm::Selector<sea_orm::SelectModel<InstallmentRow>> {
    use financial_installment::Column as I;
    use financial_title::Column as T;
    query
        .select_only()
        .columns([
            I::Id,
            I::TitleId,
            I::InstallmentNumber,
            I::InstallmentsCount,
            I::DueDate,
            I::Amount,
            I::PaidAmount,
            I::Status,
            I::PaidAt,
            I::PaymentMethodId,
        ])
        .column_as(T::Code, "title_code")
        .columns([
            T::Kind,
            T::Description,
            T::PartnerId,
            T::CategoryId,
            T::SourceType,
            T::SourceId,
        ])
        .column_as(partner::Column::Name, "partner_name")
        .into_model()
}

#[derive(sea_orm::FromQueryResult)]
struct InstallmentRow {
    id: Uuid,
    title_id: Uuid,
    title_code: String,
    kind: String,
    description: String,
    partner_id: Option<Uuid>,
    partner_name: Option<String>,
    category_id: Uuid,
    installment_number: i16,
    installments_count: i16,
    due_date: NaiveDate,
    amount: Decimal,
    paid_amount: Decimal,
    status: String,
    paid_at: Option<NaiveDate>,
    payment_method_id: Option<Uuid>,
    source_type: String,
    source_id: Option<Uuid>,
}

impl InstallmentRow {
    fn to_json(&self) -> Value {
        let open = matches!(self.status.as_str(), "open" | "partial");
        json!({
            "id": self.id,
            "titleId": self.title_id,
            "titleCode": self.title_code,
            "kind": self.kind,
            "description": self.description,
            "partnerId": self.partner_id,
            "partnerName": self.partner_name,
            "categoryId": self.category_id,
            "installmentNumber": self.installment_number,
            "installmentsCount": self.installments_count,
            "dueDate": self.due_date.to_string(),
            "amount": decimal(&self.amount, 2),
            "paidAmount": decimal(&self.paid_amount, 2),
            "remaining": decimal(&(self.amount - self.paid_amount), 2),
            "status": self.status,
            "overdue": open && self.due_date < ids::today(),
            "paidAt": self.paid_at.map(|d| d.to_string()),
            "paymentMethodId": self.payment_method_id,
            "sourceType": self.source_type,
            "sourceId": self.source_id,
        })
    }
}

async fn installment_view(state: &AppState, caller: &Caller, id: Uuid) -> ApiResult<Value> {
    let row = installment_columns(installments().filter(financial_installment::Column::Id.eq(id)))
        .one(&*state.db.read(caller.company()?).await?)
        .await?;
    Ok(row.ok_or_else(Problem::not_found)?.to_json())
}

fn text_param(origin: &Origin, name: &str) -> Option<String> {
    origin
        .param(name)
        .filter(|t| !t.is_empty())
        .map(str::to_string)
}

// Installments by due date
async fn list_installments(
    State(state): State<AppState>,
    caller: Caller,
    origin: Origin,
) -> ApiResult<Response> {
    caller.require(&state, "financial_titles.read").await?;
    let (page, size) = http::paging(&origin)?;
    let (partner, category) = (origin.uuid("partnerId")?, origin.uuid("categoryId")?);
    let (from, to, overdue) = (
        origin.date("dueFrom")?,
        origin.date("dueTo")?,
        origin.flag("overdue"),
    );
    use financial_installment::Column as I;
    use financial_title::Column as T;
    let mut query = installments();
    for (column, name) in [
        (Expr::col((financial_title::Entity, T::Kind)), "kind"),
        (
            Expr::col((financial_installment::Entity, I::Status)),
            "status",
        ),
        (
            Expr::col((financial_title::Entity, T::SourceType)),
            "sourceType",
        ),
    ] {
        if let Some(value) = text_param(&origin, name) {
            query = query.filter(column.eq(value));
        }
    }
    if let Some(partner) = partner {
        query = query.filter(T::PartnerId.eq(partner));
    }
    if let Some(category) = category {
        query = query.filter(T::CategoryId.eq(category));
    }
    if let Some(from) = from {
        query = query.filter(I::DueDate.gte(from));
    }
    if let Some(to) = to {
        query = query.filter(I::DueDate.lte(to));
    }
    if let Some(q) = origin.param("q").map(str::trim).filter(|q| !q.is_empty()) {
        use crate::core::filters::{search_expr, search_pattern};
        let pattern = search_pattern(q);
        let matches = |column: Expr| search_expr(column, &pattern);
        query = query.filter(
            Condition::any()
                .add(matches(Expr::col((financial_title::Entity, T::Code))))
                .add(matches(Expr::col((
                    financial_title::Entity,
                    T::Description,
                ))))
                .add(matches(Expr::col((partner::Entity, partner::Column::Name)))),
        );
    }
    if overdue {
        query = query
            .filter(I::DueDate.lt(ids::today()))
            .filter(I::Status.is_in(["open", "partial"]));
    }
    let conn = state.db.read(caller.company()?).await?;
    let total = query.clone().total(&*conn).await? as i64;
    let rows = installment_columns(
        query
            .order_by_asc(I::DueDate)
            .order_by_asc(T::Number)
            .order_by_asc(I::InstallmentNumber)
            .limit(size as u64)
            .offset((page * size) as u64),
    )
    .all(&*conn)
    .await?;
    Ok(http::page(
        &origin,
        rows.iter().map(InstallmentRow::to_json).collect(),
        page,
        size,
        total,
    ))
}

async fn one_installment(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, "financial_titles.read").await?;
    Ok(http::ok(installment_view(&state, &caller, id).await?))
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct Settle {
    account_id: Option<Uuid>,
    payment_method_id: Option<Uuid>,
    paid_at: Option<NaiveDate>,
    amount: Option<Decimal>,
    interest: Option<Decimal>,
    fine: Option<Decimal>,
    discount: Option<Decimal>,
}

fn check_amounts(
    errors: &mut Errors,
    prefix: &str,
    amount: Option<Decimal>,
    others: [(&str, Option<Decimal>); 3],
) {
    let check = |errors: &mut Errors, name: &str, value: Option<Decimal>, rules: &[Rule]| {
        validation::check(
            errors,
            &format!("{prefix}{name}"),
            &value.map(Val::Decimal).unwrap_or(Val::Null),
            rules,
        );
    };
    check(
        errors,
        "amount",
        amount,
        &[Rule::DecimalMin("0", false), Rule::Digits(13, 2)],
    );
    for (name, value) in others {
        check(
            errors,
            name,
            value,
            &[Rule::DecimalMin("0", true), Rule::Digits(13, 2)],
        );
    }
}

/// Settles the installment in the transaction; field prefixes the errors of a batch item
async fn settle_installment(
    tx: &mut Tx,
    id: Uuid,
    settlement: Settlement,
    field: &str,
) -> ApiResult<()> {
    let Some((existing, mut title, at)) = service::find_title_of(tx, id).await? else {
        return Err(if field.is_empty() {
            Problem::not_found()
        } else {
            Problem::field(format!("{field}installmentId"), "Parcela não encontrada.")
        }
        .into());
    };
    if let Some(method) = settlement.payment_method
        && !resource::exists(tx.db(), &PAYMENT_METHOD, method).await?
    {
        return Err(Problem::field(
            format!("{field}paymentMethodId"),
            "Forma de pagamento não encontrada.",
        )
        .into());
    }
    service::settle(tx, &mut title, at, settlement, field).await?;
    resource::write(tx, &existing, &mut title).await
}

async fn settle_one(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
    body: JsonBody,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    let settle: Settle = body.parse("settle")?;
    let mut errors = Errors::new();
    if settle.account_id.is_none() {
        errors.add("accountId", "não deve ser nulo");
    }
    check_amounts(
        &mut errors,
        "",
        settle.amount,
        [
            ("interest", settle.interest),
            ("fine", settle.fine),
            ("discount", settle.discount),
        ],
    );
    errors.check()?;
    caller.require(&state, "financial_titles.settle").await?;
    let mut tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
    let settlement = Settlement {
        account: settle.account_id,
        payment_method: settle.payment_method_id,
        paid_at: settle.paid_at,
        amount: settle.amount,
        interest: settle.interest,
        fine: settle.fine,
        discount: settle.discount,
        cash_session: None,
    };
    settle_installment(&mut tx, id, settlement, "").await?;
    tx.commit().await?;
    Ok(http::ok(installment_view(&state, &caller, id).await?))
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct BatchItem {
    installment_id: Option<Uuid>,
    amount: Option<Decimal>,
    interest: Option<Decimal>,
    fine: Option<Decimal>,
    discount: Option<Decimal>,
}

// Every item in the same account, method and date; all or none
#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct SettleBatch {
    account_id: Option<Uuid>,
    payment_method_id: Option<Uuid>,
    paid_at: Option<NaiveDate>,
    items: Option<Vec<Option<BatchItem>>>,
}

async fn settle_batch(
    State(state): State<AppState>,
    caller: Caller,
    body: JsonBody,
) -> ApiResult<Response> {
    let batch: SettleBatch = body.parse("batch")?;
    let mut errors = Errors::new();
    if batch.account_id.is_none() {
        errors.add("accountId", "não deve ser nulo");
    }
    match batch.items.as_ref().map(Vec::len) {
        None | Some(0) => errors.add("items", "não deve estar vazio"),
        Some(n) if n > 200 => errors.add("items", "tamanho deve ser entre 0 e 200"),
        _ => {}
    }
    for (i, item) in batch.items.iter().flatten().enumerate() {
        let Some(item) = item else {
            errors.add(format!("items[{i}]"), "não deve ser nulo");
            continue;
        };
        if item.installment_id.is_none() {
            errors.add(format!("items[{i}].installmentId"), "não deve ser nulo");
        }
        let others = [
            ("interest", item.interest),
            ("fine", item.fine),
            ("discount", item.discount),
        ];
        check_amounts(&mut errors, &format!("items[{i}]."), item.amount, others);
    }
    errors.check()?;
    caller.require(&state, "financial_titles.settle").await?;
    let items: Vec<&BatchItem> = batch.items.iter().flatten().flatten().collect();
    let mut tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
    // Locks in id order, as the stock does
    let mut order: Vec<usize> = (0..items.len()).collect();
    order.sort_by_key(|i| items[*i].installment_id);
    for i in order {
        let item = items[i];
        let settlement = Settlement {
            account: batch.account_id,
            payment_method: batch.payment_method_id,
            paid_at: batch.paid_at,
            amount: item.amount,
            interest: item.interest,
            fine: item.fine,
            discount: item.discount,
            cash_session: None,
        };
        settle_installment(
            &mut tx,
            item.installment_id.unwrap_or_default(),
            settlement,
            &format!("items[{i}]."),
        )
        .await?;
    }
    tx.commit().await?;
    let mut views = vec![];
    for item in items {
        views.push(
            installment_view(&state, &caller, item.installment_id.unwrap_or_default()).await?,
        );
    }
    Ok(http::ok(Value::Array(views)))
}

async fn transaction(state: &AppState, caller: &Caller, id: Uuid) -> ApiResult<Transaction> {
    let found = financial_transaction::Entity::find_by_id(id)
        .into_model::<Transaction>()
        .one(&*state.db.read(caller.company()?).await?)
        .await?;
    Ok(found.ok_or_else(Problem::not_found)?)
}

// Entries, newest first
async fn list_transactions(
    State(state): State<AppState>,
    caller: Caller,
    origin: Origin,
) -> ApiResult<Response> {
    caller
        .require(&state, "financial_transactions.read")
        .await?;
    let (page, size) = http::paging(&origin)?;
    let (account, category, session) = (
        origin.uuid("accountId")?,
        origin.uuid("categoryId")?,
        origin.uuid("cashSessionId")?,
    );
    let (from, to) = (origin.date("dateFrom")?, origin.date("dateTo")?);
    use financial_transaction::Column as C;
    let mut query = financial_transaction::Entity::find();
    for (column, value) in [
        (C::AccountId, account),
        (C::CategoryId, category),
        (C::CashSessionId, session),
    ] {
        if let Some(value) = value {
            query = query.filter(column.eq(value));
        }
    }
    for (column, name) in [(C::Direction, "direction"), (C::Kind, "kind")] {
        if let Some(value) = text_param(&origin, name) {
            query = query.filter(column.eq(value));
        }
    }
    if let Some(from) = from {
        query = query.filter(C::TransactionDate.gte(from));
    }
    if let Some(to) = to {
        query = query.filter(C::TransactionDate.lte(to));
    }
    let conn = state.db.read(caller.company()?).await?;
    let total = query.clone().total(&*conn).await? as i64;
    let rows: Vec<Transaction> = query
        .order_by_desc(C::TransactionDate)
        .order_by_desc(C::Id)
        .limit(size as u64)
        .offset((page * size) as u64)
        .into_model()
        .all(&*conn)
        .await?;
    Ok(http::page(
        &origin,
        rows.iter().map(Transaction::to_json).collect(),
        page,
        size,
        total,
    ))
}

async fn one_transaction(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller
        .require(&state, "financial_transactions.read")
        .await?;
    Ok(http::ok(transaction(&state, &caller, id).await?.to_json()))
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct Entry {
    account_id: Option<Uuid>,
    direction: Option<String>,
    amount: Option<Decimal>,
    transaction_date: Option<NaiveDate>,
    description: Option<String>,
    category_id: Option<Uuid>,
    cost_center_id: Option<Uuid>,
    partner_id: Option<Uuid>,
}

// Income or expense paid on the spot
async fn create_transaction(
    State(state): State<AppState>,
    caller: Caller,
    origin: Origin,
    body: JsonBody,
) -> ApiResult<Response> {
    let entry: Entry = body.parse("entry")?;
    let mut errors = Errors::new();
    if entry.account_id.is_none() {
        errors.add("accountId", "não deve ser nulo");
    }
    validation::text(
        &mut errors,
        "direction",
        &entry.direction,
        &[Rule::NotNull, Rule::Pattern("credit|debit", None)],
    );
    validation::check(
        &mut errors,
        "amount",
        &entry.amount.map(Val::Decimal).unwrap_or(Val::Null),
        MONEY,
    );
    validation::text(
        &mut errors,
        "description",
        &entry.description,
        &[Rule::NotBlank, max(255)],
    );
    if entry.category_id.is_none() {
        errors.add("categoryId", "não deve ser nulo");
    }
    errors.check()?;
    caller
        .require(&state, "financial_transactions.create")
        .await?;
    let mut tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
    service::require_account(&mut tx, entry.account_id, "accountId").await?;
    let credit = entry.direction.as_deref() == Some(service::CREDIT);
    let kind = if credit { "income" } else { "expense" };
    service::require_category(&mut tx, entry.category_id, Some(kind), "categoryId").await?;
    require(
        &mut tx,
        &COST_CENTER,
        entry.cost_center_id,
        "costCenterId",
        "Centro de custo não encontrado.",
    )
    .await?;
    require(
        &mut tx,
        &PARTNER,
        entry.partner_id,
        "partnerId",
        "Parceiro não encontrado.",
    )
    .await?;
    if entry
        .transaction_date
        .is_some_and(|date| date > ids::today())
    {
        return Err(Problem::field("transactionDate", "A data não pode ser futura.").into());
    }
    let posted = service::post(
        &mut tx,
        Transaction {
            transaction_date: entry.transaction_date.unwrap_or_default(),
            category_id: entry.category_id,
            cost_center_id: entry.cost_center_id,
            partner_id: entry.partner_id,
            ..Transaction::new(
                entry.account_id.unwrap_or_default(),
                if credit {
                    service::CREDIT
                } else {
                    service::DEBIT
                },
                entry.amount.unwrap_or_default(),
                "manual",
                entry.description.as_deref().unwrap_or("").trim(),
            )
        },
    )
    .await?;
    tx.commit().await?;
    let location = format!("{}/{}", origin.url().trim_end_matches('/'), posted.id);
    Ok(http::created(
        transaction(&state, &caller, posted.id).await?.to_json(),
        &location,
    ))
}

#[derive(Deserialize, Default)]
#[serde(default)]
struct ReverseRequest {
    description: Option<String>,
}

const CASH_KINDS: [&str; 5] = [
    "transfer",
    "cash_opening",
    "cash_withdrawal",
    "cash_supply",
    "cash_closing_adjustment",
];

// Transfers are reversed by deleting them, and the cash session by its own actions
async fn reverse_transaction(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
    body: JsonBody,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    let reverse: ReverseRequest = body.parse_optional()?.unwrap_or_default();
    let mut errors = Errors::new();
    validation::text(
        &mut errors,
        "description",
        &reverse.description,
        &[max(255)],
    );
    errors.check()?;
    caller
        .require(&state, "financial_transactions.reverse")
        .await?;
    let mut tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
    let original = service::lock_transaction(&mut tx, id)
        .await?
        .ok_or_else(Problem::not_found)?;
    if CASH_KINDS.contains(&original.kind.as_str()) {
        let message = if original.kind == "transfer" {
            "Exclua a transferência para estorná-la."
        } else {
            "Lançamentos do caixa não são estornados aqui."
        };
        return Err(Problem::conflict("not_reversible", message).into());
    }
    let description = reverse
        .description
        .map(|d| d.trim().to_string())
        .filter(|d| !d.is_empty());
    let reversal = service::reverse(&mut tx, &original, description).await?;
    tx.commit().await?;
    Ok(http::ok(
        transaction(&state, &caller, reversal.id).await?.to_json(),
    ))
}

// The statement of the days (the last 30 by default): the balance before them, the entries
// by date and the balance at the end
async fn statement(
    State(state): State<AppState>,
    caller: Caller,
    origin: Origin,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    let (date_from, date_to) = (origin.date("dateFrom")?, origin.date("dateTo")?);
    caller
        .require(&state, "financial_transactions.read")
        .await?;
    let conn = state.db.read(caller.company()?).await?;
    let account = resource::find(&conn, &ACCOUNT, id, false)
        .await?
        .ok_or_else(Problem::not_found)?;
    let to = date_to.unwrap_or_else(ids::today);
    let from = date_from.unwrap_or_else(|| to - Days::new(29));
    if from > to {
        return Err(Problem::field("dateFrom", "A data inicial deve ser até a final.").into());
    }
    // The balance before the period: the credits less the debits
    let signed = Expr::case(
        financial_transaction::Column::Direction.eq("credit"),
        Expr::col(financial_transaction::Column::Amount),
    )
    .finally(Expr::col(financial_transaction::Column::Amount).mul(-1));
    let before: Option<Decimal> = financial_transaction::Entity::find()
        .select_only()
        .expr(Expr::expr(signed).sum())
        .filter(financial_transaction::Column::AccountId.eq(id))
        .filter(financial_transaction::Column::TransactionDate.lt(from))
        .into_tuple::<Option<Decimal>>()
        .one(&*conn)
        .await?
        .flatten();
    let transactions = financial_transaction::Entity::find()
        .filter(financial_transaction::Column::AccountId.eq(id))
        .filter(financial_transaction::Column::TransactionDate.gte(from))
        .filter(financial_transaction::Column::TransactionDate.lte(to))
        .order_by_asc(financial_transaction::Column::TransactionDate)
        .order_by_asc(financial_transaction::Column::Id)
        .into_model::<Transaction>()
        .all(&*conn)
        .await?;
    let sum = |credit: bool| -> Decimal {
        transactions
            .iter()
            .filter(|t| (t.direction == service::CREDIT) == credit)
            .map(|t| t.amount)
            .sum()
    };
    let (credits, debits) = (scale(sum(true), 2), scale(sum(false), 2));
    let opening = account
        .get("openingBalance")
        .as_decimal()
        .unwrap_or_default();
    let opening = scale(opening + before.unwrap_or_default(), 2);
    Ok(http::ok(json!({
        "accountId": id,
        "name": account.text("name"),
        "dateFrom": from.to_string(),
        "dateTo": to.to_string(),
        "openingBalance": decimal(&opening, 2),
        "credits": decimal(&credits, 2),
        "debits": decimal(&debits, 2),
        "closingBalance": decimal(&scale(opening + credits - debits, 2), 2),
        "transactions": transactions.iter().map(Transaction::to_json).collect::<Vec<_>>(),
    })))
}

/// Transfers between accounts: creating one posts the debit and the credit; deleting it
/// reverses both. A transfer is not changed: delete it and make another.
pub static TRANSFER: Spec = Spec {
    entity: "FinancialTransfer",
    table: "financial_transfer",
    permission: "financial_transfers",
    trash_permission: None,
    guard: None,
    fields: &[
        field("fromAccountId", "from_account_id", Kind::Uuid).rules(&[Rule::NotNull]),
        field("toAccountId", "to_account_id", Kind::Uuid).rules(&[Rule::NotNull]),
        field("amount", "amount", Kind::Decimal(2)).rules(MONEY),
        field("transferDate", "transfer_date", Kind::Date).value(Default::Today),
        field("description", "description", Kind::Text).rules(&[max(255)]),
    ],
    children: &[],
    search: &["description"],
    extra: &[],
    hooks: &TransferHooks,
};

struct TransferHooks;

#[async_trait]
impl Hooks for TransferHooks {
    async fn validate(
        &self,
        tx: &mut Tx,
        _: &Caller,
        record: &mut Record,
        existing: Option<&Record>,
    ) -> ApiResult<()> {
        if existing.is_some() {
            return Err(Problem::conflict(
                "immutable",
                "Uma transferência não é alterada: exclua-a e faça outra.",
            )
            .into());
        }
        let (from, to) = (record.uuid("fromAccountId"), record.uuid("toAccountId"));
        service::require_account(tx, from, "fromAccountId").await?;
        service::require_account(tx, to, "toAccountId").await?;
        if from == to {
            return Err(Problem::field("toAccountId", "O destino deve ser outra conta.").into());
        }
        if matches!(record.get("transferDate"), Val::Date(date) if *date > ids::today()) {
            return Err(Problem::field("transferDate", "A data não pode ser futura.").into());
        }
        Ok(())
    }

    async fn after_create(&self, tx: &mut Tx, record: &Record) -> ApiResult<()> {
        let description = record
            .text("description")
            .map(str::trim)
            .filter(|d| !d.is_empty())
            .unwrap_or("Transferência")
            .to_string();
        let amount = record.get("amount").as_decimal().unwrap_or_default();
        let date = match record.get("transferDate") {
            Val::Date(date) => *date,
            _ => ids::today(),
        };
        for (account, direction) in [
            ("fromAccountId", service::DEBIT),
            ("toAccountId", service::CREDIT),
        ] {
            let transaction = Transaction {
                transaction_date: date,
                transfer_id: record.id,
                ..Transaction::new(
                    record.uuid(account).unwrap_or_default(),
                    direction,
                    amount,
                    "transfer",
                    &description,
                )
            };
            service::post(tx, transaction).await?;
        }
        Ok(())
    }

    async fn before_delete(&self, tx: &mut Tx, record: &Record) -> ApiResult<()> {
        let ids: Vec<Uuid> = financial_transaction::Entity::find()
            .select_only()
            .column(financial_transaction::Column::Id)
            .filter(financial_transaction::Column::TransferId.eq(record.id()))
            .filter(financial_transaction::Column::Kind.eq("transfer"))
            .filter(financial_transaction::Column::ReversedAt.is_null())
            .order_by_asc(financial_transaction::Column::Id)
            .into_tuple()
            .all(tx.db())
            .await?;
        for id in ids {
            if let Some(original) = service::lock_transaction(tx, id).await? {
                service::reverse(tx, &original, None).await?;
            }
        }
        Ok(())
    }
}

pub fn routes() -> Router<AppState> {
    let accounts = Router::new()
        .route("/{id}/statement", get(statement))
        .merge(resource::routes(&ACCOUNT));
    let categories = Router::new()
        .route("/tree", get(category_tree))
        .merge(resource::routes(&CATEGORY));
    let titles = Router::new()
        .route("/{id}/cancel", post(cancel_title))
        .merge(resource::routes(&TITLE));
    let installments = Router::new()
        .route("/", get(list_installments))
        .route("/settle-batch", post(settle_batch))
        .route("/{id}", get(one_installment))
        .route("/{id}/settle", post(settle_one));
    let transactions = Router::new()
        .route("/", get(list_transactions).post(create_transaction))
        .route("/{id}", get(one_transaction))
        .route("/{id}/reverse", post(reverse_transaction));
    Router::new()
        .nest("/v1/cost-centers", resource::routes(&COST_CENTER))
        .nest("/v1/financial-accounts", accounts)
        .nest("/v1/financial-categories", categories)
        .nest("/v1/financial-titles", titles)
        .nest("/v1/financial-installments", installments)
        .nest("/v1/financial-transactions", transactions)
        .nest("/v1/financial-transfers", resource::routes(&TRANSFER))
}
