//! Service orders (04 §9, §11.4): open, diagnosed, approved by the customer, worked on,
//! completed (parts out of the stock) and delivered (money in), or cancelled. The order
//! changes (header, equipments, items) until it is completed; the status moves by the
//! actions, each one recorded in the history. Without service_orders.view_all a user sees
//! only the orders assigned to or opened by them.

use crate::core::db;
use crate::core::db::sql::*;
use crate::entities::company::{
    membership, partner, product as products, service_order,
    service_order_status_history as status_history, warehouse,
};
use sea_orm::sea_query::{Asterisk, Func, NullOrdering, WindowStatement};
use sea_orm::{ConnectionTrait, FromQueryResult};
use std::collections::HashMap;

use async_trait::async_trait;
use axum::Router;
use axum::extract::{Path, State};
use axum::response::Response;
use axum::routing::{get, post, put};
use base64::Engine;
use base64::engine::general_purpose::STANDARD;
use chrono::Days;
use rust_decimal::Decimal;
use serde::Deserialize;
use serde_json::{Map, Value, json};
use uuid::Uuid;

use crate::core::access::Caller;
use crate::core::audit::Tx;
use crate::core::document;
use crate::core::filters::escape_like;
use crate::core::http::{self, JsonBody, Origin};
use crate::core::ids;
use crate::core::images::Upload;
use crate::core::json::instant;
use crate::core::model::{Child, Default, Kind, Mode, Record, Val, field};
use crate::core::problem::{ApiResult, Errors, Problem};
use crate::core::resource::{self, Hooks, Spec};
use crate::core::validation::{self, Rule, max};
use crate::finance::service::{SALES_CATEGORY, SERVICES_CATEGORY};
use crate::registers::STORE;
use crate::registers::catalog::PAYMENT_TERM;
use crate::sales::charges::{self, Charge, Payment};
use crate::sales::print;
use crate::state::AppState;
use crate::stock::service::{self as stock, IN, Line, OUT, Source, scale};

pub const VIEW_ALL: &str = "service_orders.view_all";
pub const VIEW_COST: &str = "products.view_cost";
const DONE: [&str; 3] = ["completed", "delivered", "cancelled"];
const EDITABLE: [&str; 6] = [
    "open",
    "diagnosing",
    "awaiting_approval",
    "approved",
    "in_progress",
    "awaiting_parts",
];
const BOARD: [&str; 7] = [
    "open",
    "diagnosing",
    "awaiting_approval",
    "approved",
    "in_progress",
    "awaiting_parts",
    "completed",
];

/// What POST /status may do; approved, completed and delivered have their own actions
fn transitions(from: &str) -> &'static [&'static str] {
    match from {
        "open" => &["diagnosing", "in_progress", "cancelled"],
        "diagnosing" => &["awaiting_approval", "in_progress", "cancelled"],
        "awaiting_approval" => &["cancelled"],
        "approved" => &["in_progress", "cancelled"],
        "in_progress" => &["awaiting_parts", "cancelled"],
        "awaiting_parts" => &["in_progress", "cancelled"],
        "completed" => &["in_progress", "cancelled"],
        _ => &[],
    }
}

const MONEY: &[Rule] = &[
    Rule::NotNull,
    Rule::DecimalMin("0", true),
    Rule::Digits(13, 2),
];
const OPTIONAL_MONEY: &[Rule] = &[Rule::DecimalMin("0", true), Rule::Digits(13, 2)];

pub static ORDER: Spec = Spec {
    entity: "ServiceOrder",
    table: "service_order",
    permission: "service_orders",
    trash_permission: None,
    guard: None,
    fields: &[
        field("number", "number", Kind::BigInt).mode(Mode::ReadOnly),
        // OS-000001
        field("code", "code", Kind::Text).mode(Mode::ReadOnly),
        // open, diagnosing, awaiting_approval, approved, in_progress, awaiting_parts, completed,
        // delivered, cancelled
        field("status", "status", Kind::Text)
            .mode(Mode::ReadOnly)
            .or(Default::Text("open")),
        field("priority", "priority", Kind::Text)
            .rules(&[Rule::NotNull, Rule::Pattern("low|normal|high|urgent", None)])
            .or(Default::Text("normal")),
        field("customerId", "customer_id", Kind::Uuid).rules(&[Rule::NotNull]),
        field("contactName", "contact_name", Kind::Text).rules(&[max(255)]),
        field("contactPhone", "contact_phone", Kind::Text).rules(&[max(20)]),
        field("storeId", "store_id", Kind::Uuid).rules(&[Rule::NotNull]),
        // The default warehouse of the store when not given
        field("warehouseId", "warehouse_id", Kind::Uuid),
        // Assigned with POST /assign (or on create)
        field("technicianId", "technician_id", Kind::Uuid),
        // Who opened it when not given
        field("attendantId", "attendant_id", Kind::Uuid),
        field("serviceLocation", "service_location", Kind::Text)
            .rules(&[
                Rule::NotNull,
                Rule::Pattern("in_store|on_site|remote", None),
            ])
            .or(Default::Text("in_store")),
        field("serviceAddress", "service_address", Kind::Json),
        field("openedAt", "opened_at", Kind::Instant).mode(Mode::ReadOnly),
        field("promisedAt", "promised_at", Kind::Instant),
        field("startedAt", "started_at", Kind::Instant).mode(Mode::ReadOnly),
        field("completedAt", "completed_at", Kind::Instant).mode(Mode::ReadOnly),
        field("deliveredAt", "delivered_at", Kind::Instant).mode(Mode::ReadOnly),
        field("cancelledAt", "cancelled_at", Kind::Instant).mode(Mode::ReadOnly),
        field("cancelReason", "cancel_reason", Kind::Text).mode(Mode::ReadOnly),
        // What the customer reported
        field("reportedIssue", "reported_issue", Kind::Text).rules(&[Rule::NotBlank, max(5000)]),
        // Technical report
        field("diagnosis", "diagnosis", Kind::Text).rules(&[max(5000)]),
        // The work done
        field("solution", "solution", Kind::Text).rules(&[max(5000)]),
        field("internalNotes", "internal_notes", Kind::Text).rules(&[max(5000)]),
        // Printed
        field("customerNotes", "customer_notes", Kind::Text).rules(&[max(5000)]),
        // pending (awaiting the customer), approved or rejected
        field("approvalStatus", "approval_status", Kind::Text).mode(Mode::ReadOnly),
        field("approvedAt", "approved_at", Kind::Instant).mode(Mode::ReadOnly),
        field("approvedByName", "approved_by_name", Kind::Text).mode(Mode::ReadOnly),
        // presencial, whatsapp, telefone, email
        field("approvalChannel", "approval_channel", Kind::Text).mode(Mode::ReadOnly),
        field("warrantyDays", "warranty_days", Kind::Int)
            .rules(&[Rule::NotNull, Rule::Min(0), Rule::Max(3650)])
            .or(Default::Int(90)),
        field("warrantyUntil", "warranty_until", Kind::Date).mode(Mode::ReadOnly),
        // Σ totals of the parts and of the services
        field("subtotalProducts", "subtotal_products", Kind::Decimal(2))
            .mode(Mode::ReadOnly)
            .value(Default::Decimal("0.00")),
        field("subtotalServices", "subtotal_services", Kind::Decimal(2))
            .mode(Mode::ReadOnly)
            .value(Default::Decimal("0.00")),
        // General discount
        field("discountAmount", "discount_amount", Kind::Decimal(2))
            .rules(MONEY)
            .or(Default::Decimal("0.00")),
        field("otherAmount", "other_amount", Kind::Decimal(2))
            .rules(MONEY)
            .or(Default::Decimal("0.00")),
        // subtotalProducts + subtotalServices − discountAmount + otherAmount
        field("total", "total", Kind::Decimal(2))
            .mode(Mode::ReadOnly)
            .value(Default::Decimal("0.00")),
        field("paidAmount", "paid_amount", Kind::Decimal(2))
            .mode(Mode::ReadOnly)
            .value(Default::Decimal("0.00")),
        // The parts are reserved while the work is on (in_progress, awaiting_parts)
        field("stockReserved", "stock_reserved", Kind::Bool)
            .mode(Mode::ReadOnly)
            .value(Default::Bool(false)),
        field(
            "customerSignaturePath",
            "customer_signature_path",
            Kind::Text,
        )
        .mode(Mode::ReadOnly),
        field(
            "technicianSignaturePath",
            "technician_signature_path",
            Kind::Text,
        )
        .mode(Mode::ReadOnly),
        // When invoiced as a sale (not made by the API yet)
        field("salesOrderId", "sales_order_id", Kind::Uuid).mode(Mode::ReadOnly),
        field("paymentTermId", "payment_term_id", Kind::Uuid),
    ],
    children: &[
        // An equipment left for the service
        Child {
            name: "equipments",
            table: "service_order_equipment",
            parent_column: "service_order_id",
            order: "id",
            fields: &[
                // Notebook, Celular, Ar-condicionado...
                field("equipmentType", "equipment_type", Kind::Text)
                    .rules(&[Rule::NotBlank, max(100)]),
                field("brand", "brand", Kind::Text).rules(&[max(100)]),
                field("model", "model", Kind::Text).rules(&[max(100)]),
                field("serialNumber", "serial_number", Kind::Text).rules(&[max(100)]),
                field("imei", "imei", Kind::Text).rules(&[max(20)]),
                // "carregador, capa"
                field("accessories", "accessories", Kind::Text).rules(&[max(1000)]),
                // Condition when it came in
                field("condition", "condition", Kind::Text).rules(&[max(1000)]),
                // Unlock password or pattern: shown only to the technician (and view_all)
                field("passwordHint", "password_hint", Kind::Text).rules(&[max(255)]),
                field("notes", "notes", Kind::Text).rules(&[max(5000)]),
            ],
            rules: &[max(50)],
        },
        // A part (product) or a service; services are products of kind service
        Child {
            name: "items",
            table: "service_order_item",
            parent_column: "service_order_id",
            order: "line, id",
            fields: &[
                field("line", "line", Kind::SmallInt)
                    .mode(Mode::ReadOnly)
                    .value(Default::Int(0)),
                // product or service: the kind of the product
                field("kind", "kind", Kind::Text)
                    .mode(Mode::ReadOnly)
                    .value(Default::Text("product")),
                field("productId", "product_id", Kind::Uuid).rules(&[Rule::NotNull]),
                // Snapshot of the product name when blank
                field("description", "description", Kind::Text).rules(&[max(255)]),
                field("quantity", "quantity", Kind::Decimal(4)).rules(&[
                    Rule::NotNull,
                    Rule::DecimalMin("0", false),
                    Rule::Digits(11, 4),
                ]),
                // The current price of the product when not given
                field("unitPrice", "unit_price", Kind::Decimal(2)).rules(OPTIONAL_MONEY),
                field("discountAmount", "discount_amount", Kind::Decimal(2))
                    .rules(OPTIONAL_MONEY)
                    .value(Default::Decimal("0.00")),
                field("total", "total", Kind::Decimal(2))
                    .mode(Mode::ReadOnly)
                    .value(Default::Decimal("0.00")),
                // Average cost when the part went out
                field("unitCost", "unit_cost", Kind::Decimal(4))
                    .mode(Mode::ReadOnly)
                    .value(Default::Decimal("0.0000")),
                field("technicianId", "technician_id", Kind::Uuid),
                // The part already left the stock (on completion)
                field("stockApplied", "stock_applied", Kind::Bool)
                    .mode(Mode::ReadOnly)
                    .value(Default::Bool(false)),
            ],
            rules: &[max(500)],
        },
    ],
    // q is handled by the filter: it also looks in the customer and the equipments
    search: &[],
    extra: &[
        "q",
        "openedFrom",
        "openedTo",
        "promisedFrom",
        "promisedTo",
        "overdue",
    ],
    hooks: &OrderHooks,
};

fn equipments() -> &'static Child {
    &ORDER.children[0]
}

fn items() -> &'static Child {
    &ORDER.children[1]
}

fn status(order: &Record) -> String {
    order.text("status").unwrap_or("").to_string()
}

fn money(order: &Record, name: &str) -> Decimal {
    order.get(name).as_decimal().unwrap_or_default()
}

fn warehouse(order: &Record) -> Uuid {
    order.uuid("warehouseId").unwrap_or_default()
}

fn zero(places: u32) -> Val {
    Val::Decimal(scale(Decimal::ZERO, places))
}

/// The parts (products) not yet out of the stock
fn parts(order: &Record) -> Vec<Line> {
    let child = items();
    order.children[1]
        .iter()
        .filter(|row| {
            row.get(child, "kind").as_text() == Some("product")
                && row.get(child, "stockApplied").as_bool() != Some(true)
        })
        .map(|row| {
            Line::new(
                row.get(child, "productId").as_uuid().unwrap_or_default(),
                Some(row.decimal(child, "quantity")),
            )
        })
        .collect()
}

async fn require_member(tx: &mut Tx, user: Uuid, field: &str) -> ApiResult<()> {
    let active = exists(
        membership::Entity::find()
            .filter(membership::Column::UserId.eq(user))
            .filter(membership::Column::Status.eq("active")),
        tx.db(),
    )
    .await?;
    if !active {
        return Err(Problem::field(field, "O usuário não é um membro ativo da empresa.").into());
    }
    Ok(())
}

// Item total = round2(quantity × price) − discount; subtotals by kind; total less the general discount
async fn totals(tx: &mut Tx, order: &mut Record) -> ApiResult<()> {
    let child = items();
    let (mut products, mut services) = (Decimal::ZERO, Decimal::ZERO);
    for i in 0..order.children[1].len() {
        let field = format!("items[{i}]");
        let product = order.children[1][i].get(child, "productId").as_uuid();
        let found: Option<(String, String, Decimal, bool)> = match product {
            Some(id) => {
                products::Entity::find_by_id(id)
                    .select_only()
                    .columns([
                        products::Column::Kind,
                        products::Column::Name,
                        products::Column::SalePrice,
                        products::Column::Active,
                    ])
                    .into_tuple()
                    .one(tx.db())
                    .await?
            }
            None => None,
        };
        let Some((kind, name, price, true)) = found else {
            return Err(Problem::field(
                format!("{field}.productId"),
                "Produto não encontrado ou inativo.",
            )
            .into());
        };
        if let Some(technician) = order.children[1][i].get(child, "technicianId").as_uuid() {
            require_member(tx, technician, &format!("{field}.technicianId")).await?;
        }
        let row = &mut order.children[1][i];
        row.set(child, "line", Val::Int(i as i64 + 1));
        let kind = if kind == "service" {
            "service"
        } else {
            "product"
        };
        row.set(child, "kind", Val::Text(kind.into()));
        let description = match row.get(child, "description").as_text().map(str::trim) {
            Some(text) if !text.is_empty() => text.to_string(),
            _ => name,
        };
        row.set(child, "description", Val::Text(description));
        let price = row.get(child, "unitPrice").as_decimal().unwrap_or(price);
        row.set(child, "unitPrice", Val::Decimal(scale(price, 2)));
        let discount = scale(row.decimal(child, "discountAmount"), 2);
        row.set(child, "discountAmount", Val::Decimal(discount));
        let gross = scale(row.decimal(child, "quantity") * price, 2);
        if discount > gross {
            return Err(Problem::field(
                format!("{field}.discountAmount"),
                "O desconto não pode ser maior que o valor do item.",
            )
            .into());
        }
        let total = gross - discount;
        row.set(child, "total", Val::Decimal(scale(total, 2)));
        if kind == "service" {
            services += total;
        } else {
            products += total;
        }
    }
    let discount = money(order, "discountAmount");
    if discount > products + services {
        return Err(Problem::field(
            "discountAmount",
            "O desconto não pode ser maior que os itens.",
        )
        .into());
    }
    let total = products + services - discount + money(order, "otherAmount");
    order.set("subtotalProducts", Val::Decimal(scale(products, 2)));
    order.set("subtotalServices", Val::Decimal(scale(services, 2)));
    order.set("total", Val::Decimal(scale(total, 2)));
    Ok(())
}

/// Records a change of status
async fn history(
    tx: &mut Tx,
    order: Uuid,
    from: Option<&str>,
    to: &str,
    notes: Option<&str>,
) -> ApiResult<()> {
    let (now, actor) = (tx.now, tx.actor);
    let notes = notes.map(str::trim).filter(|n| !n.is_empty());
    status_history::Entity::insert(status_history::ActiveModel {
        id: Set(ids::new_id()),
        created_at: Set(now),
        created_by: Set(Some(actor)),
        service_order_id: Set(order),
        from_status: Set(from.map(str::to_string)),
        to_status: Set(to.to_string()),
        notes: Set(notes.map(str::to_string)),
        changed_at: Set(now),
    })
    .exec_without_returning(tx.db())
    .await?;
    Ok(())
}

// Moves the status, recording it
async fn move_to(tx: &mut Tx, order: &mut Record, to: &str, notes: Option<&str>) -> ApiResult<()> {
    let from = status(order);
    order.set("status", Val::Text(to.into()));
    history(tx, order.id(), Some(&from), to, notes).await
}

struct OrderHooks;

#[async_trait]
impl Hooks for OrderHooks {
    async fn validate(
        &self,
        tx: &mut Tx,
        caller: &Caller,
        record: &mut Record,
        existing: Option<&Record>,
    ) -> ApiResult<()> {
        let state = tx.state.clone();
        if let Some(existing) = existing {
            document::require_editable(existing, &EDITABLE)?;
            record.set("attendantId", existing.get("attendantId").clone());
            // The technician changes by /assign
            record.set("technicianId", existing.get("technicianId").clone());
        } else if document::number(tx, record, "service_order").await? {
            record.set("status", Val::Text("open".into()));
            if record.uuid("attendantId").is_none() || !caller.can(&state, VIEW_ALL).await? {
                record.set("attendantId", Val::Uuid(caller.user_id));
            }
            if record.uuid("technicianId").is_some() {
                caller.require(&state, "service_orders.assign").await?;
            }
            record.set("openedAt", Val::Instant(tx.now));
            for name in [
                "startedAt",
                "approvalStatus",
                "approvedAt",
                "approvedByName",
                "approvalChannel",
                "customerSignaturePath",
                "technicianSignaturePath",
                "salesOrderId",
            ] {
                record.set(name, Val::Null);
            }
            record.set("stockReserved", Val::Bool(false));
        }
        for name in [
            "completedAt",
            "deliveredAt",
            "cancelledAt",
            "cancelReason",
            "warrantyUntil",
        ] {
            record.set(name, Val::Null);
        }
        record.set("paidAmount", zero(2));
        for row in record.children[1].iter_mut() {
            row.set(items(), "unitCost", zero(4));
            row.set(items(), "stockApplied", Val::Bool(false));
        }
        let customer: Option<(String, bool)> = match record.uuid("customerId") {
            Some(id) => {
                partner::Entity::find_by_id(id)
                    .select_only()
                    .columns([partner::Column::Name, partner::Column::Active])
                    .into_tuple()
                    .one(tx.db())
                    .await?
            }
            None => None,
        };
        let Some((name, true)) = customer else {
            return Err(Problem::field("customerId", "Cliente não encontrado.").into());
        };
        if record
            .text("contactName")
            .is_none_or(|n| n.trim().is_empty())
        {
            record.set("contactName", Val::Text(name));
        }
        let store = record.uuid("storeId").unwrap_or_default();
        if !resource::exists(tx.db(), &STORE, store).await? {
            return Err(Problem::field("storeId", "Loja não encontrada.").into());
        }
        if record.uuid("warehouseId").is_none() {
            let default: Option<Uuid> = warehouse::Entity::find()
                .select_only()
                .column(warehouse::Column::Id)
                .filter(warehouse::Column::StoreId.eq(store))
                .filter(warehouse::Column::IsDefault.eq(true))
                .order_by_asc(warehouse::Column::Id)
                .into_tuple()
                .one(tx.db())
                .await?;
            let default = default
                .ok_or_else(|| Problem::field("warehouseId", "A loja não tem depósito padrão."))?;
            record.set("warehouseId", Val::Uuid(default));
        }
        stock::require_warehouse(tx, record.uuid("warehouseId"), "warehouseId").await?;
        let of_store: Uuid =
            warehouse::Entity::find_by_id(record.uuid("warehouseId").unwrap_or_default())
                .select_only()
                .column(warehouse::Column::StoreId)
                .into_tuple()
                .one(tx.db())
                .await?
                .ok_or_else(|| Problem::field("warehouseId", "Depósito não encontrado."))?;
        if of_store != store {
            return Err(Problem::field("warehouseId", "O depósito deve ser da loja da OS.").into());
        }
        if let Some(technician) = record.uuid("technicianId") {
            require_member(tx, technician, "technicianId").await?;
        }
        if let Some(term) = record.uuid("paymentTermId")
            && !resource::exists(tx.db(), &PAYMENT_TERM, term).await?
        {
            return Err(
                Problem::field("paymentTermId", "Condição de pagamento não encontrada.").into(),
            );
        }
        totals(tx, record).await?;
        // While the work is on, the reservation follows the parts
        if let Some(existing) = existing
            && existing.bool("stockReserved")
        {
            stock::release(tx, warehouse(existing), &parts(existing)).await?;
            stock::reserve(tx, warehouse(record), &parts(record)).await?;
        }
        Ok(())
    }

    async fn after_create(&self, tx: &mut Tx, record: &Record) -> ApiResult<()> {
        history(tx, record.id(), None, "open", None).await
    }

    async fn before_delete(&self, _: &mut Tx, record: &Record) -> ApiResult<()> {
        if record.text("status") != Some("open") {
            return Err(Problem::conflict(
                "invalid_status",
                "Só uma OS aberta é excluída; cancele as demais.",
            )
            .into());
        }
        Ok(())
    }

    // Passwords only for the technician; costs need view_cost; the history and the signatures
    async fn present(
        &self,
        state: &AppState,
        caller: &Caller,
        record: &Record,
        view: &mut Map<String, Value>,
    ) -> ApiResult<()> {
        let technician = record.uuid("technicianId") == Some(caller.user_id)
            || caller.can(state, VIEW_ALL).await?;
        let view_cost = caller.can(state, VIEW_COST).await?;
        for (list, name, hide) in [
            ("equipments", "passwordHint", !technician),
            ("items", "unitCost", !view_cost),
        ] {
            if !hide {
                continue;
            }
            if let Some(Value::Array(rows)) = view.get_mut(list) {
                for row in rows.iter_mut().filter_map(Value::as_object_mut) {
                    row.insert(name.into(), Value::Null);
                }
            }
        }
        for (path, url) in [
            ("customerSignaturePath", "customerSignatureUrl"),
            ("technicianSignaturePath", "technicianSignatureUrl"),
        ] {
            view.insert(url.into(), json!(state.images.url(record.text(path))));
        }
        let overdue = matches!(record.get("promisedAt"), Val::Instant(at) if *at < ids::now())
            && !DONE.contains(&status(record).as_str());
        view.insert("overdue".into(), json!(overdue));
        let rows: Vec<HistoryRow> = status_history::Entity::find()
            .filter(status_history::Column::ServiceOrderId.eq(record.id()))
            .order_by_asc(status_history::Column::ChangedAt)
            .order_by_asc(status_history::Column::Id)
            .into_model()
            .all(&*state.db.read(caller.company()?).await?)
            .await?;
        view.insert(
            "history".into(),
            Value::Array(rows.iter().map(HistoryRow::to_json).collect()),
        );
        Ok(())
    }

    async fn owner(
        &self,
        state: &AppState,
        caller: &Caller,
    ) -> ApiResult<Option<&'static [&'static str]>> {
        Ok((!caller.can(state, VIEW_ALL).await?).then_some(&["technicianId", "attendantId"]))
    }

    fn filter(&self, origin: &Origin, query: &mut Conditions) -> Result<(), Problem> {
        for (name, column, from) in [
            ("openedFrom", "opened_at", true),
            ("openedTo", "opened_at", false),
            ("promisedFrom", "promised_at", true),
            ("promisedTo", "promised_at", false),
        ] {
            if let Some(date) = origin.date(name)? {
                query.and(if from {
                    db::col(column).gte(ids::start_of_day(date))
                } else {
                    db::col(column).lt(ids::start_of_day(date + Days::new(1)))
                });
            }
        }
        if origin.flag("overdue") {
            query
                .and(db::col("promised_at").lt(ids::now()))
                .and(db::col("status").is_not_in(["completed", "delivered", "cancelled"]));
        }
        if let Some(q) = origin.param("q").map(str::trim).filter(|q| !q.is_empty()) {
            let pattern = format!("%{}%", escape_like(&q.to_lowercase()));
            let mut any = Condition::any();
            for column in ["code", "contact_name", "reported_issue"] {
                any = any.add(crate::core::filters::like(column, pattern.clone()));
            }
            use crate::core::filters::like_expr;
            use crate::entities::company::service_order_equipment as equipment;
            any = any.add(
                Expr::col(service_order::Column::CustomerId).in_subquery(
                    Query::select()
                        .column(partner::Column::Id)
                        .from(partner::Entity)
                        .and_where(like_expr(Expr::col(partner::Column::Name), pattern.clone()))
                        .to_owned(),
                ),
            );
            let mut matches = Condition::any();
            for column in [
                equipment::Column::SerialNumber,
                equipment::Column::Imei,
                equipment::Column::Model,
                equipment::Column::EquipmentType,
            ] {
                matches = matches.add(like_expr(
                    Expr::col((equipment::Entity, column)),
                    pattern.clone(),
                ));
            }
            any = any.add(Expr::exists(
                Query::select()
                    .expr(Expr::val(1))
                    .from(equipment::Entity)
                    .and_where(
                        Expr::col((equipment::Entity, equipment::Column::ServiceOrderId))
                            .equals((service_order::Entity, service_order::Column::Id)),
                    )
                    .cond_where(matches)
                    .to_owned(),
            ));
            query.and(any);
        }
        Ok(())
    }
}

#[derive(sea_orm::FromQueryResult)]
struct HistoryRow {
    id: Uuid,
    created_at: chrono::DateTime<chrono::Utc>,
    created_by: Option<Uuid>,
    service_order_id: Uuid,
    from_status: Option<String>,
    to_status: String,
    notes: Option<String>,
    changed_at: chrono::DateTime<chrono::Utc>,
}

impl HistoryRow {
    fn to_json(&self) -> Value {
        json!({
            "id": self.id,
            "createdAt": instant(&self.created_at),
            "createdBy": self.created_by,
            "serviceOrderId": self.service_order_id,
            "fromStatus": self.from_status,
            "toStatus": self.to_status,
            "notes": self.notes,
            "changedAt": instant(&self.changed_at),
        })
    }
}

/// An action on an order the caller can see: (the transaction, the stored order locked, a copy)
async fn begin(
    state: &AppState,
    caller: &Caller,
    id: &str,
    permission: &str,
) -> ApiResult<(Tx, Record, Record)> {
    let (tx, existing, order) = document::begin(state, caller, &ORDER, id, permission).await?;
    resource::require_visible(state, caller, &existing).await?;
    Ok((tx, existing, order))
}

// Changes a part of the order with the checks of a PUT
async fn replace(
    state: AppState,
    caller: Caller,
    id: String,
    child: usize,
    rows: Vec<crate::core::model::ChildRecord>,
) -> ApiResult<Response> {
    let (mut tx, existing, mut order) =
        begin(&state, &caller, &id, "service_orders.update").await?;
    let current = status(&order);
    if !EDITABLE.contains(&current.as_str()) {
        return Err(document::invalid_status(&current, "alterar").into());
    }
    let before = parts(&order);
    order.children[child] = rows;
    totals(&mut tx, &mut order).await?;
    if order.bool("stockReserved") {
        stock::release(&mut tx, warehouse(&order), &before).await?;
        stock::reserve(&mut tx, warehouse(&order), &parts(&order)).await?;
    }
    document::finish(&state, &caller, tx, existing, order).await
}

async fn replace_items(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
    body: JsonBody,
) -> ApiResult<Response> {
    let body = body.required("items")?;
    let rows = items().replacing(body.get("items"))?;
    replace(state, caller, id, 1, rows).await
}

async fn replace_equipments(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
    body: JsonBody,
) -> ApiResult<Response> {
    let body = body.required("equipments")?;
    let rows = equipments().replacing(body.get("equipments"))?;
    replace(state, caller, id, 0, rows).await
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct AssignRequest {
    technician_id: Option<Uuid>,
}

async fn assign(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
    body: JsonBody,
) -> ApiResult<Response> {
    let request: AssignRequest = body.parse("assign")?;
    let Some(technician) = request.technician_id else {
        return Err(Problem::field("technicianId", "não deve ser nulo").into());
    };
    let (mut tx, existing, mut order) =
        document::begin(&state, &caller, &ORDER, &id, "service_orders.assign").await?;
    let current = status(&order);
    if current == "delivered" || current == "cancelled" {
        return Err(document::invalid_status(&current, "atribuir").into());
    }
    require_member(&mut tx, technician, "technicianId").await?;
    order.set("technicianId", Val::Uuid(technician));
    document::finish(&state, &caller, tx, existing, order).await
}

// The parts that left the stock come back at the cost they left with
async fn return_parts(tx: &mut Tx, order: &mut Record) -> ApiResult<()> {
    let child = items();
    let applied: Vec<Line> = order.children[1]
        .iter()
        .filter(|row| row.get(child, "stockApplied").as_bool() == Some(true))
        .map(|row| Line {
            unit_cost: row.get(child, "unitCost").as_decimal(),
            ..Line::new(
                row.get(child, "productId").as_uuid().unwrap_or_default(),
                Some(row.decimal(child, "quantity")),
            )
        })
        .collect();
    let source = Source::of("service_order_return", "service_order", order.id());
    stock::move_lines(tx, warehouse(order), IN, source, &applied, false).await?;
    for row in order.children[1].iter_mut() {
        row.set(child, "stockApplied", Val::Bool(false));
    }
    Ok(())
}

#[derive(Deserialize, Default)]
#[serde(default)]
struct StatusRequest {
    status: Option<String>,
    notes: Option<String>,
}

/// The transitions of 04 §11.4 that need no data: into in_progress the parts are reserved
/// (and startedAt set the first time); reopening a completed order brings its parts back to
/// the stock and needs service_orders.complete; cancelled is /cancel
async fn move_status(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
    body: JsonBody,
) -> ApiResult<Response> {
    let request: StatusRequest = body.parse("status")?;
    let mut errors = Errors::new();
    let pattern = Rule::Pattern(
        "diagnosing|awaiting_approval|in_progress|awaiting_parts|cancelled",
        None,
    );
    validation::text(
        &mut errors,
        "status",
        &request.status,
        &[Rule::NotNull, pattern],
    );
    validation::text(&mut errors, "notes", &request.notes, &[max(1000)]);
    errors.check()?;
    let to = request.status.unwrap_or_default();
    if to == "cancelled" {
        let reason = request
            .notes
            .filter(|n| !n.trim().is_empty())
            .unwrap_or_else(|| "Cancelada".into());
        return cancel(&state, &caller, &id, &reason).await;
    }
    let (mut tx, existing, mut order) =
        begin(&state, &caller, &id, "service_orders.update").await?;
    let from = status(&order);
    if !transitions(&from).contains(&to.as_str()) {
        return Err(Problem::conflict(
            "invalid_transition",
            format!("A OS não vai de {from} para {to}."),
        )
        .into());
    }
    if from == "completed" {
        caller.require(&state, "service_orders.complete").await?;
        return_parts(&mut tx, &mut order).await?;
        order.set("completedAt", Val::Null);
        order.set("warrantyUntil", Val::Null);
    }
    if to == "in_progress" {
        if order.get("startedAt").is_null() {
            order.set("startedAt", Val::Instant(tx.now));
        }
        if !order.bool("stockReserved") {
            stock::reserve(&mut tx, warehouse(&order), &parts(&order)).await?;
            order.set("stockReserved", Val::Bool(true));
        }
    }
    if to == "awaiting_approval" {
        order.set("approvalStatus", Val::Text("pending".into()));
    }
    move_to(&mut tx, &mut order, &to, request.notes.as_deref()).await?;
    document::finish(&state, &caller, tx, existing, order).await
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct ApprovalRequest {
    approved: Option<bool>,
    approved_by_name: Option<String>,
    channel: Option<String>,
}

// The customer's answer to the quote
async fn approval(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
    body: JsonBody,
) -> ApiResult<Response> {
    let request: ApprovalRequest = body.parse("approval")?;
    let mut errors = Errors::new();
    if request.approved.is_none() {
        errors.add("approved", "não deve ser nulo");
    }
    validation::text(
        &mut errors,
        "approvedByName",
        &request.approved_by_name,
        &[max(255)],
    );
    let channel = Rule::Pattern("presencial|whatsapp|telefone|email", None);
    validation::text(&mut errors, "channel", &request.channel, &[channel]);
    errors.check()?;
    let (mut tx, existing, mut order) =
        begin(&state, &caller, &id, "service_orders.update").await?;
    let current = status(&order);
    if current != "awaiting_approval" {
        return Err(document::invalid_status(&current, "aprovar").into());
    }
    let approved = request.approved == Some(true);
    order.set(
        "approvalStatus",
        Val::Text(if approved { "approved" } else { "rejected" }.into()),
    );
    order.set("approvedAt", Val::Instant(tx.now));
    order.set(
        "approvedByName",
        request
            .approved_by_name
            .clone()
            .map(Val::Text)
            .unwrap_or(Val::Null),
    );
    order.set(
        "approvalChannel",
        request.channel.map(Val::Text).unwrap_or(Val::Null),
    );
    // Rejected, it stays waiting: it is completed with what was done (the diagnosis fee)
    if approved {
        let notes = format!(
            "Aprovada por {}",
            request.approved_by_name.as_deref().unwrap_or("cliente")
        );
        move_to(&mut tx, &mut order, "approved", Some(&notes)).await?;
    } else {
        history(
            &mut tx,
            order.id(),
            Some(&current),
            &current,
            Some("Orçamento recusado"),
        )
        .await?;
    }
    document::finish(&state, &caller, tx, existing, order).await
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct CompleteRequest {
    diagnosis: Option<String>,
    solution: Option<String>,
    warranty_days: Option<i64>,
}

// Parts out of the stock: -> completed
async fn complete(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
    body: JsonBody,
) -> ApiResult<Response> {
    let request: CompleteRequest = body.parse("complete")?;
    let mut errors = Errors::new();
    validation::text(&mut errors, "diagnosis", &request.diagnosis, &[max(5000)]);
    validation::text(&mut errors, "solution", &request.solution, &[max(5000)]);
    let days = request.warranty_days.map(Val::Int).unwrap_or(Val::Null);
    validation::check(
        &mut errors,
        "warrantyDays",
        &days,
        &[Rule::Min(0), Rule::Max(3650)],
    );
    errors.check()?;
    let (mut tx, existing, mut order) =
        begin(&state, &caller, &id, "service_orders.complete").await?;
    let current = status(&order);
    let rejected =
        current == "awaiting_approval" && order.text("approvalStatus") == Some("rejected");
    if current != "in_progress" && !rejected {
        return Err(document::invalid_status(&current, "concluir").into());
    }
    if let Some(diagnosis) = request.diagnosis {
        order.set("diagnosis", Val::Text(diagnosis));
    }
    if let Some(solution) = request.solution {
        order.set("solution", Val::Text(solution));
    }
    if let Some(days) = request.warranty_days {
        order.set("warrantyDays", Val::Int(days));
    }
    let blank = |name: &str| order.text(name).is_none_or(|t| t.trim().is_empty());
    if blank("diagnosis") && blank("solution") {
        return Err(Problem::field("solution", "Informe o diagnóstico ou a solução.").into());
    }
    if order.bool("stockReserved") {
        stock::release(&mut tx, warehouse(&order), &parts(&order)).await?;
        order.set("stockReserved", Val::Bool(false));
    }
    let child = items();
    let pieces: Vec<usize> = (0..order.children[1].len())
        .filter(|i| {
            let row = &order.children[1][*i];
            row.get(child, "kind").as_text() == Some("product")
                && row.get(child, "stockApplied").as_bool() != Some(true)
        })
        .collect();
    let lines = parts(&order);
    let source = Source::of("service_order", "service_order", order.id());
    let moved = stock::move_lines(&mut tx, warehouse(&order), OUT, source, &lines, false).await?;
    for (i, moved) in pieces.into_iter().zip(moved) {
        let unit_cost = match moved {
            Some(moved) => moved.unit_cost,
            None => {
                let product = order.children[1][i].get(child, "productId").as_uuid();
                let cost: Option<Decimal> =
                    products::Entity::find_by_id(product.unwrap_or_default())
                        .select_only()
                        .column(products::Column::AverageCost)
                        .into_tuple()
                        .one(tx.db())
                        .await?;
                cost.unwrap_or_default()
            }
        };
        let row = &mut order.children[1][i];
        row.set(child, "unitCost", Val::Decimal(scale(unit_cost, 4)));
        row.set(child, "stockApplied", Val::Bool(true));
    }
    order.set("completedAt", Val::Instant(tx.now));
    let days = Ord::max(order.get("warrantyDays").as_int().unwrap_or_default(), 0) as u64;
    order.set("warrantyUntil", Val::Date(ids::today() + Days::new(days)));
    move_to(&mut tx, &mut order, "completed", None).await?;
    document::finish(&state, &caller, tx, existing, order).await
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct DeliverRequest {
    payment_term_id: Option<Uuid>,
    // PNG of the customer's signature, in base64
    signature: Option<String>,
}

/// Delivers a completed order: payments covering the total or a payment term (one
/// receivable), with the rules of the sale (04 §11.3), in the category of what weighs more
/// (services or parts)
async fn deliver_work(
    tx: &mut Tx,
    order: &mut Record,
    term: Option<Uuid>,
    payments: &[Payment],
) -> ApiResult<()> {
    let current = status(order);
    if current != "completed" {
        return Err(document::invalid_status(&current, "entregar").into());
    }
    let services = money(order, "subtotalServices") >= money(order, "subtotalProducts");
    let total = money(order, "total");
    let charge = Charge {
        source_type: "service_order",
        source_id: order.id(),
        label: format!("OS {}", order.text("code").unwrap_or("")),
        customer: order.uuid("customerId"),
        store: order.uuid("storeId").unwrap_or_default(),
        issue_date: ids::today(),
        payment_term: term.or(order.uuid("paymentTermId")),
        total,
        category_code: if services {
            SERVICES_CATEGORY
        } else {
            SALES_CATEGORY
        },
    };
    if payments.is_empty() && total > Decimal::ZERO {
        let installments = match charge.payment_term {
            Some(id) => charges::term(tx, id).await?,
            None => None,
        };
        let installments = installments.ok_or_else(|| {
            Problem::field(
                "payments",
                "Informe os pagamentos ou a condição de pagamento.",
            )
        })?;
        charges::receivable(tx, &charge, &installments).await?;
    } else if !payments.is_empty() {
        let checked = charges::check(tx, &charge, payments).await?;
        charges::collect(tx, &charge, payments, &checked).await?;
    }
    order.set("paidAmount", Val::Decimal(scale(total, 2)));
    order.set("deliveredAt", Val::Instant(tx.now));
    move_to(tx, order, "delivered", None).await
}

/// The order of the locked transaction, for the signature swaps
async fn lock(state: &AppState, caller: &Caller, tx: &mut Tx, id: Uuid) -> ApiResult<Record> {
    let order = resource::find(tx.db(), &ORDER, id, true)
        .await?
        .ok_or_else(Problem::not_found)?;
    resource::require_visible(state, caller, &order).await?;
    Ok(order)
}

async fn deliver(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
    body: JsonBody,
) -> ApiResult<Response> {
    let body = body.required("deliver")?;
    let request: DeliverRequest = http::from_value(body.clone())?;
    let rows = crate::sales::payments_child().read(body.get("payments"))?;
    let mut errors = Errors::new();
    let child = crate::sales::payments_child();
    child.check(&rows, &mut errors);
    errors.check()?;
    let mut order_like = Record::empty(&crate::sales::ORDER);
    order_like.children[1] = rows;
    let payments = crate::sales::payments_of(&order_like);
    let id = http::path_id(&id)?;
    caller.require(&state, "service_orders.complete").await?;
    let signature = match request
        .signature
        .as_deref()
        .map(str::trim)
        .filter(|s| !s.is_empty())
    {
        Some(text) => {
            let data = regex::Regex::new("^data:image/[a-z]+;base64,")
                .map(|r| r.replace(text, "").to_string());
            let bytes = data.ok().and_then(|data| STANDARD.decode(data).ok());
            Some(bytes.ok_or_else(|| {
                Problem::field(
                    "signature",
                    "A assinatura deve ser uma imagem PNG em base64.",
                )
            })?)
        }
        None => None,
    };
    let term = request.payment_term_id;
    match signature {
        None => {
            let mut tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
            let existing = lock(&state, &caller, &mut tx, id).await?;
            let mut order = existing.clone();
            deliver_work(&mut tx, &mut order, term, &payments).await?;
            document::finish(&state, &caller, tx, existing, order).await
        }
        Some(bytes) => {
            let prefix = format!("{}/service-orders/{id}/signature", caller.company()?);
            state
                .images
                .replace(&prefix, Some(bytes), |key| async {
                    let mut tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
                    let existing = lock(&state, &caller, &mut tx, id).await?;
                    let mut order = existing.clone();
                    deliver_work(&mut tx, &mut order, term, &payments).await?;
                    let previous = order.text("customerSignaturePath").map(str::to_string);
                    order.set(
                        "customerSignaturePath",
                        key.map(Val::Text).unwrap_or(Val::Null),
                    );
                    resource::write(&mut tx, &existing, &mut order).await?;
                    tx.commit().await?;
                    Ok(previous)
                })
                .await?;
            Ok(http::ok(
                resource::answer(&state, &caller, &ORDER, id).await?,
            ))
        }
    }
}

#[derive(Deserialize, Default)]
#[serde(default)]
struct CancelRequest {
    reason: Option<String>,
}

async fn cancel_order(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
    body: JsonBody,
) -> ApiResult<Response> {
    let request: CancelRequest = body.parse("cancel")?;
    let mut errors = Errors::new();
    validation::text(
        &mut errors,
        "reason",
        &request.reason,
        &[Rule::NotBlank, max(1000)],
    );
    errors.check()?;
    cancel(&state, &caller, &id, &request.reason.unwrap_or_default()).await
}

// Any status before delivered -> cancelled
async fn cancel(state: &AppState, caller: &Caller, id: &str, reason: &str) -> ApiResult<Response> {
    let (mut tx, existing, mut order) = begin(state, caller, id, "service_orders.cancel").await?;
    let current = status(&order);
    if current == "delivered" || current == "cancelled" {
        return Err(document::invalid_status(&current, "cancelar").into());
    }
    if order.bool("stockReserved") {
        stock::release(&mut tx, warehouse(&order), &parts(&order)).await?;
        order.set("stockReserved", Val::Bool(false));
    }
    return_parts(&mut tx, &mut order).await?;
    let reason = reason.trim().to_string();
    order.set("cancelledAt", Val::Instant(tx.now));
    order.set("cancelReason", Val::Text(reason.clone()));
    move_to(&mut tx, &mut order, "cancelled", Some(&reason)).await?;
    document::finish(state, caller, tx, existing, order).await
}

// PNG of the customer's or the technician's signature
async fn signature(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
    Upload(bytes, fields): Upload,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, "service_orders.update").await?;
    let field = match fields.get("kind").map(String::as_str) {
        Some("customer") => "customerSignaturePath",
        Some("technician") => "technicianSignaturePath",
        _ => return Err(Problem::field("kind", "Informe customer ou technician.").into()),
    };
    let prefix = format!("{}/service-orders/{id}/signature", caller.company()?);
    state
        .images
        .replace(&prefix, Some(bytes), |key| async {
            let mut tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
            let existing = lock(&state, &caller, &mut tx, id).await?;
            if existing.text("status") == Some("cancelled") {
                return Err(document::invalid_status("cancelled", "assinar").into());
            }
            let previous = existing.text(field).map(str::to_string);
            let mut order = existing.clone();
            order.set(field, key.map(Val::Text).unwrap_or(Val::Null));
            resource::write(&mut tx, &existing, &mut order).await?;
            tx.commit().await?;
            Ok(previous)
        })
        .await?;
    Ok(http::ok(
        resource::answer(&state, &caller, &ORDER, id).await?,
    ))
}

#[derive(sea_orm::FromQueryResult)]
struct Card {
    id: Uuid,
    code: String,
    priority: String,
    customer_id: Uuid,
    customer_name: Option<String>,
    technician_id: Option<Uuid>,
    promised_at: Option<chrono::DateTime<chrono::Utc>>,
    status: String,
    total: Decimal,
}

// The open orders by status, with the counts
async fn board(State(state): State<AppState>, caller: Caller) -> ApiResult<Response> {
    caller.require(&state, &ORDER.action("read")).await?;
    let all = caller.can(&state, VIEW_ALL).await?;
    use service_order::Column as O;
    let mine = || {
        let mut condition = Condition::all();
        if !all {
            condition = condition.add(
                Condition::any()
                    .add(Expr::col((service_order::Entity, O::TechnicianId)).eq(caller.user_id))
                    .add(Expr::col((service_order::Entity, O::AttendantId)).eq(caller.user_id)),
            );
        }
        condition
    };
    let conn = state.db.read(caller.company()?).await?;
    let counts: HashMap<String, i64> = service_order::Entity::find()
        .select_only()
        .column(O::Status)
        .expr(Expr::col(Asterisk).count())
        .filter(mine())
        .group_by(O::Status)
        .into_tuple::<(String, i64)>()
        .all(&*conn)
        .await?
        .into_iter()
        .collect();
    // The first 50 of each status, by the promised date (without one last) and number
    let mut window = WindowStatement::partition_by((service_order::Entity, O::Status));
    window
        .order_by_with_nulls(
            (service_order::Entity, O::PromisedAt),
            Order::Asc,
            NullOrdering::Last,
        )
        .order_by((service_order::Entity, O::Number), Order::Asc);
    let ranked = Query::select()
        .columns([
            (service_order::Entity, O::Id),
            (service_order::Entity, O::Code),
            (service_order::Entity, O::Priority),
            (service_order::Entity, O::CustomerId),
            (service_order::Entity, O::TechnicianId),
            (service_order::Entity, O::PromisedAt),
            (service_order::Entity, O::Status),
            (service_order::Entity, O::Total),
            (service_order::Entity, O::Number),
        ])
        .expr_as(
            Expr::col((partner::Entity, partner::Column::Name)),
            "customer_name",
        )
        .expr_window_as(Func::cust("row_number"), window, "position")
        .from(service_order::Entity)
        .left_join(
            partner::Entity,
            Expr::col((partner::Entity, partner::Column::Id))
                .equals((service_order::Entity, O::CustomerId)),
        )
        .cond_where(mine())
        .to_owned();
    let ranked_alias = Alias::new("ranked");
    let select = Query::select()
        .column(Asterisk)
        .from_subquery(ranked, ranked_alias)
        .and_where(Expr::col("position").lte(50))
        .order_by_with_nulls("promised_at", Order::Asc, NullOrdering::Last)
        .order_by("number", Order::Asc)
        .to_owned();
    let cards = conn
        .query_all(&select)
        .await?
        .iter()
        .map(|row| Card::from_query_result(row, ""))
        .collect::<Result<Vec<_>, _>>()?;
    drop(conn);
    let now = ids::now();
    let columns: Vec<Value> = BOARD
        .iter()
        .map(|status| {
            let orders: Vec<Value> = cards
                .iter()
                .filter(|card| card.status == *status)
                .map(|card| {
                    json!({
                        "id": card.id,
                        "code": card.code,
                        "priority": card.priority,
                        "customerId": card.customer_id,
                        "customerName": card.customer_name,
                        "technicianId": card.technician_id,
                        "promisedAt": card.promised_at.map(|at| instant(&at)),
                        "overdue": card.promised_at.is_some_and(|at| at < now) && !DONE.contains(&card.status.as_str()),
                        "total": crate::core::json::decimal(&card.total, 2),
                    })
                })
                .collect();
            json!({"status": status, "count": counts.get(*status).copied().unwrap_or(0), "orders": orders})
        })
        .collect();
    Ok(http::ok(Value::Array(columns)))
}

type Contact = (String, Option<String>, Option<String>, Option<String>);

// The data of the printed order (entry and delivery)
async fn print_order(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, &ORDER.action("read")).await?;
    let tenant = caller.company()?.to_string();
    let conn = state.db.read(caller.company()?).await?;
    let order = resource::find(&conn, &ORDER, id, false)
        .await?
        .ok_or_else(Problem::not_found)?;
    resource::require_visible(&state, &caller, &order).await?;
    let partner: Option<Contact> =
        partner::Entity::find_by_id(order.uuid("customerId").unwrap_or_default())
            .select_only()
            .columns([
                partner::Column::Name,
                partner::Column::Document,
                partner::Column::Email,
                partner::Column::Phone,
            ])
            .into_tuple()
            .one(&*conn)
            .await?;
    let customer = partner.map_or(Value::Null, |(name, document, email, phone)| {
        let phone = order.text("contactPhone").map(str::to_string).or(phone);
        json!({"name": name, "document": document, "email": email, "phone": phone, "address": null})
    });
    let company = print::company_party(&conn, &tenant).await?;
    let store = print::store_party(&conn, order.uuid("storeId")).await?;
    drop(conn);
    Ok(http::ok(json!({
        "company": company,
        "store": store,
        "customer": customer,
        "order": resource::present(&state, &caller, &order).await?,
        "totalInWords": print::in_words(money(&order, "total")),
    })))
}

pub fn routes() -> Router<AppState> {
    let orders = Router::new()
        .route("/board", get(board))
        .route("/{id}/items", put(replace_items))
        .route("/{id}/equipments", put(replace_equipments))
        .route("/{id}/assign", post(assign))
        .route("/{id}/status", post(move_status))
        .route("/{id}/approval", post(approval))
        .route("/{id}/complete", post(complete))
        .route("/{id}/deliver", post(deliver))
        .route("/{id}/cancel", post(cancel_order))
        .route("/{id}/signature", put(signature))
        .route("/{id}/print", get(print_order))
        .merge(resource::routes(&ORDER));
    Router::new().nest("/v1/service-orders", orders)
}
