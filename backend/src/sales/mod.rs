//! Sales (04 §8, §11.1, §11.3): draft, quote, confirmed (stock reserved), completed (stock
//! out, money in) or cancelled/expired. Items and payments change while draft, quote or
//! confirmed (the reservation follows); POST with "complete": true creates and completes it
//! at once (POS, mobile). Without sales.view_all a seller only sees their own sales.

pub mod cash;
pub mod charges;
pub mod print;

use crate::core::db::sql::*;
use crate::core::db::{self, Db};
use crate::entities::company::{
    partner, payment_method, product as products, sales_order, unit, warehouse,
};
use crate::entities::global::company;
use async_trait::async_trait;
use axum::Router;
use axum::extract::{Path, State};
use axum::response::Response;
use axum::routing::{get, post};
use chrono::{Days, Duration, NaiveDate};
use rust_decimal::Decimal;
use serde::Deserialize;
use serde_json::{Map, Value, json};
use uuid::Uuid;

use self::charges::{Charge, Payment};
use crate::core::access::Caller;
use crate::core::audit::Tx;
use crate::core::document;
use crate::core::http::{self, JsonBody, Origin};
use crate::core::ids;
use crate::core::model::{Child, Default, Kind, Mode, Record, Val, field};
use crate::core::problem::{ApiResult, Errors, Problem};
use crate::core::resource::{self, Hooks, Spec};
use crate::core::validation::{self, Rule, max};
use crate::finance::service::SALES_CATEGORY;
use crate::registers::STORE;
use crate::registers::catalog::PAYMENT_TERM;
use crate::state::AppState;
use crate::stock::service::{self as stock, IN, Line, OUT, Source, plain, scale};

pub const VIEW_ALL: &str = "sales.view_all";
pub const VIEW_COST: &str = "products.view_cost";
// Until the company settings exist (02 §11)
pub const MAX_DISCOUNT_PERCENT_WITHOUT_APPROVAL: Decimal = Decimal::TEN;
pub const QUOTE_VALIDITY_DAYS: u64 = 15;
pub const CANCEL_WINDOW_DAYS: i64 = 7;
const EDITABLE: [&str; 3] = ["draft", "quote", "confirmed"];

const MONEY: &[Rule] = &[
    Rule::NotNull,
    Rule::DecimalMin("0", true),
    Rule::Digits(13, 2),
];
const OPTIONAL_MONEY: &[Rule] = &[Rule::DecimalMin("0", true), Rule::Digits(13, 2)];
const PERCENT: &[Rule] = &[
    Rule::DecimalMin("0", true),
    Rule::DecimalMax("100", true),
    Rule::Digits(3, 4),
];

pub static ORDER: Spec = Spec {
    entity: "SalesOrder",
    table: "sales_order",
    permission: "sales",
    trash_permission: None,
    guard: None,
    fields: &[
        field("number", "number", Kind::BigInt).mode(Mode::ReadOnly),
        // PV-000001
        field("code", "code", Kind::Text).mode(Mode::ReadOnly),
        field("channel", "channel", Kind::Text)
            .rules(&[
                Rule::NotNull,
                Rule::Pattern("counter|pos|mobile|phone|online|field", None),
            ])
            .or(Default::Text("counter")),
        // On create draft (default) or quote; afterwards changed by the actions only
        field("status", "status", Kind::Text)
            .rules(&[Rule::Pattern(
                "draft|quote|confirmed|completed|cancelled|expired",
                None,
            )])
            .or(Default::Text("draft")),
        // null: the final consumer
        field("customerId", "customer_id", Kind::Uuid),
        field("customerName", "customer_name", Kind::Text).rules(&[max(255)]),
        field("customerDocument", "customer_document", Kind::Text).rules(&[Rule::Pattern(
            "[0-9]{11}|[0-9]{14}",
            Some("Informe o CPF ou o CNPJ com 11 ou 14 dígitos."),
        )]),
        field("storeId", "store_id", Kind::Uuid).rules(&[Rule::NotNull]),
        // The default warehouse of the store when not given
        field("warehouseId", "warehouse_id", Kind::Uuid),
        // The user who creates it when not given
        field("sellerId", "seller_id", Kind::Uuid),
        field("cashSessionId", "cash_session_id", Kind::Uuid).mode(Mode::ReadOnly),
        // When the sale comes from a service order
        field("serviceOrderId", "service_order_id", Kind::Uuid).mode(Mode::ReadOnly),
        field("issueDate", "issue_date", Kind::Date).value(Default::Today),
        // Of a quote: 15 days after it when not given
        field("validUntil", "valid_until", Kind::Date),
        field("deliveryDate", "delivery_date", Kind::Date),
        field("paymentTermId", "payment_term_id", Kind::Uuid),
        // Σ round2(quantity × unitPrice)
        field("subtotal", "subtotal", Kind::Decimal(2))
            .mode(Mode::ReadOnly)
            .value(Default::Decimal("0.00")),
        // General discount in percent of the items' total; gives generalDiscountAmount when set
        field("discountPercent", "discount_percent", Kind::Decimal(4))
            .rules(PERCENT)
            .value(Default::Decimal("0.0000")),
        // General discount (beyond the items'), apportioned between them
        field(
            "generalDiscountAmount",
            "general_discount_amount",
            Kind::Decimal(2),
        )
        .rules(OPTIONAL_MONEY)
        .value(Default::Decimal("0.00")),
        // Σ discount of the items + general discount
        field("discountAmount", "discount_amount", Kind::Decimal(2))
            .mode(Mode::ReadOnly)
            .value(Default::Decimal("0.00")),
        field("freightAmount", "freight_amount", Kind::Decimal(2))
            .rules(MONEY)
            .or(Default::Decimal("0.00")),
        field("otherAmount", "other_amount", Kind::Decimal(2))
            .rules(MONEY)
            .or(Default::Decimal("0.00")),
        // subtotal − discountAmount + freightAmount + otherAmount
        field("total", "total", Kind::Decimal(2))
            .mode(Mode::ReadOnly)
            .value(Default::Decimal("0.00")),
        // Σ quantity × unitCost, for the margin; null in the answer without products.view_cost
        field("totalCost", "total_cost", Kind::Decimal(2))
            .mode(Mode::ReadOnly)
            .value(Default::Decimal("0.00")),
        field("paidAmount", "paid_amount", Kind::Decimal(2))
            .mode(Mode::ReadOnly)
            .value(Default::Decimal("0.00")),
        field("changeAmount", "change_amount", Kind::Decimal(2))
            .mode(Mode::ReadOnly)
            .value(Default::Decimal("0.00")),
        field("shippingAddress", "shipping_address", Kind::Json),
        // Printed on the document
        field("notes", "notes", Kind::Text).rules(&[max(5000)]),
        field("internalNotes", "internal_notes", Kind::Text).rules(&[max(5000)]),
        field("approvedDiscountBy", "approved_discount_by", Kind::Uuid).mode(Mode::ReadOnly),
        field("confirmedAt", "confirmed_at", Kind::Instant).mode(Mode::ReadOnly),
        field("completedAt", "completed_at", Kind::Instant).mode(Mode::ReadOnly),
        field("cancelledAt", "cancelled_at", Kind::Instant).mode(Mode::ReadOnly),
        field("cancelReason", "cancel_reason", Kind::Text).mode(Mode::ReadOnly),
    ],
    // On create, "complete": true (write only) completes the sale with its payments
    children: &[
        Child {
            name: "items",
            table: "sales_order_item",
            parent_column: "sales_order_id",
            order: "line, id",
            fields: &[
                field("line", "line", Kind::SmallInt)
                    .mode(Mode::ReadOnly)
                    .value(Default::Int(0)),
                field("productId", "product_id", Kind::Uuid).rules(&[Rule::NotNull]),
                // Snapshot of the product name when blank
                field("description", "description", Kind::Text).rules(&[max(255)]),
                field("unitCode", "unit_code", Kind::Text).mode(Mode::ReadOnly),
                field("quantity", "quantity", Kind::Decimal(4)).rules(&[
                    Rule::NotNull,
                    Rule::DecimalMin("0", false),
                    Rule::Digits(11, 4),
                ]),
                // The current price of the product (the promotion while it runs) when not given
                field("unitPrice", "unit_price", Kind::Decimal(2)).rules(OPTIONAL_MONEY),
                // Gives discountAmount when set
                field("discountPercent", "discount_percent", Kind::Decimal(4))
                    .rules(PERCENT)
                    .value(Default::Decimal("0.0000")),
                field("discountAmount", "discount_amount", Kind::Decimal(2))
                    .rules(OPTIONAL_MONEY)
                    .value(Default::Decimal("0.00")),
                // Share of the general discount of the order (04 §11.1)
                field(
                    "apportionedDiscount",
                    "apportioned_discount",
                    Kind::Decimal(2),
                )
                .mode(Mode::ReadOnly)
                .value(Default::Decimal("0.00")),
                // round2(quantity × unitPrice) − discountAmount
                field("total", "total", Kind::Decimal(2))
                    .mode(Mode::ReadOnly)
                    .value(Default::Decimal("0.00")),
                // Average cost when the sale was completed
                field("unitCost", "unit_cost", Kind::Decimal(4))
                    .mode(Mode::ReadOnly)
                    .value(Default::Decimal("0.0000")),
                field("commissionPercent", "commission_percent", Kind::Decimal(4))
                    .rules(PERCENT)
                    .or(Default::Decimal("0.0000")),
                field("notes", "notes", Kind::Text).rules(&[max(5000)]),
            ],
            rules: &[Rule::NotEmpty, max(500)],
        },
        Child {
            name: "payments",
            table: "sales_order_payment",
            parent_column: "sales_order_id",
            order: "id",
            fields: &[
                field("paymentMethodId", "payment_method_id", Kind::Uuid).rules(&[Rule::NotNull]),
                field("amount", "amount", Kind::Decimal(2)).rules(&[
                    Rule::NotNull,
                    Rule::DecimalMin("0", false),
                    Rule::Digits(13, 2),
                ]),
                field("installments", "installments", Kind::SmallInt)
                    .rules(&[Rule::NotNull, Rule::Min(1), Rule::Max(48)])
                    .value(Default::Int(1)),
                // Cash handed over: the change is receivedAmount - amount
                field("receivedAmount", "received_amount", Kind::Decimal(2)).rules(OPTIONAL_MONEY),
                field("authorizationCode", "authorization_code", Kind::Text).rules(&[max(60)]),
                field("cardBrand", "card_brand", Kind::Text).rules(&[max(30)]),
                field("pixTxid", "pix_txid", Kind::Text).rules(&[max(100)]),
                // First due date of a receivable (store credit, bank slip); 30 days after the sale
                // when not given
                field("firstDueDate", "first_due_date", Kind::Date),
                field("notes", "notes", Kind::Text).rules(&[max(1000)]),
            ],
            rules: &[max(20)],
        },
    ],
    search: &["code", "customerName", "customerDocument"],
    extra: &["dateFrom", "dateTo"],
    hooks: &OrderHooks,
};

fn items() -> &'static Child {
    &ORDER.children[0]
}

pub fn payments_child() -> &'static Child {
    &ORDER.children[1]
}

fn decimal_of(record: &Record, name: &str) -> Decimal {
    record.get(name).as_decimal().unwrap_or_default()
}

fn date_of(record: &Record, name: &str) -> Option<NaiveDate> {
    match record.get(name) {
        Val::Date(date) => Some(*date),
        _ => None,
    }
}

fn status(record: &Record) -> String {
    record.text("status").unwrap_or("").to_string()
}

pub fn lines(order: &Record) -> Vec<Line> {
    let child = items();
    order.children[0]
        .iter()
        .map(|row| {
            Line::new(
                row.get(child, "productId").as_uuid().unwrap_or_default(),
                Some(row.decimal(child, "quantity")),
            )
        })
        .collect()
}

fn warehouse(order: &Record) -> Uuid {
    order.uuid("warehouseId").unwrap_or_default()
}

pub async fn reserve(tx: &mut Tx, order: &Record) -> ApiResult<()> {
    stock::reserve(tx, warehouse(order), &lines(order)).await
}

pub async fn release(tx: &mut Tx, order: &Record) -> ApiResult<()> {
    stock::release(tx, warehouse(order), &lines(order)).await
}

pub fn payments_of(order: &Record) -> Vec<Payment> {
    let child = payments_child();
    order.children[1]
        .iter()
        .map(|row| Payment {
            method: row.get(child, "paymentMethodId").as_uuid(),
            amount: row.decimal(child, "amount"),
            installments: row.get(child, "installments").as_int().unwrap_or(1),
            received: row.get(child, "receivedAmount").as_decimal(),
            first_due_date: match row.get(child, "firstDueDate") {
                Val::Date(date) => Some(*date),
                _ => None,
            },
        })
        .collect()
}

fn charge_of(order: &Record) -> Charge {
    Charge {
        source_type: "sales_order",
        source_id: order.id(),
        label: format!("Venda {}", order.text("code").unwrap_or("")),
        customer: order.uuid("customerId"),
        store: order.uuid("storeId").unwrap_or_default(),
        issue_date: date_of(order, "issueDate").unwrap_or_else(ids::today),
        payment_term: order.uuid("paymentTermId"),
        total: decimal_of(order, "total"),
        category_code: SALES_CATEGORY,
    }
}

fn quote_expired(order: &Record) -> Option<Problem> {
    let valid_until = date_of(order, "validUntil")?;
    (status(order) == "quote" && valid_until < ids::today()).then(|| {
        Problem::conflict(
            "quote_expired",
            format!("O orçamento venceu em {valid_until}."),
        )
    })
}

/// Completes the sale with its payments (charges): the stock goes out at the average cost,
/// and each payment becomes a receivable of the sale
pub async fn complete(tx: &mut Tx, order: &mut Record, was_confirmed: bool) -> ApiResult<()> {
    if let Some(problem) = quote_expired(order) {
        return Err(problem.into());
    }
    let charge = charge_of(order);
    let payments = payments_of(order);
    let checked = charges::check(tx, &charge, &payments).await?;
    order.set("changeAmount", Val::Decimal(checked.change));
    order.set(
        "cashSessionId",
        checked
            .session
            .map(|s| Val::Uuid(s.id))
            .unwrap_or(Val::Null),
    );
    if was_confirmed {
        release(tx, order).await?;
    }
    let source = Source::of("sale", "sales_order", order.id());
    let moved = stock::move_lines(tx, warehouse(order), OUT, source, &lines(order), false).await?;
    let child = items();
    let mut total_cost = Decimal::ZERO;
    for (i, moved) in moved.iter().enumerate() {
        let row = &order.children[0][i];
        let unit_cost = match moved {
            Some(moved) => moved.unit_cost,
            None => {
                let product = row.get(child, "productId").as_uuid();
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
        total_cost += row.decimal(child, "quantity") * unit_cost;
        order.children[0][i].set(child, "unitCost", Val::Decimal(scale(unit_cost, 4)));
    }
    order.set("totalCost", Val::Decimal(scale(total_cost, 2)));
    charges::collect(tx, &charge, &payments, &checked).await?;
    order.set(
        "paidAmount",
        Val::Decimal(scale(decimal_of(order, "total"), 2)),
    );
    order.set("status", Val::Text("completed".into()));
    order.set("completedAt", Val::Instant(tx.now));
    Ok(())
}

/// Cancels a completed sale within the window: the goods come back at the cost they left
/// with, the money paid at once is reversed and the titles are cancelled. A receivable
/// already (partly) paid stops it: reverse its settlements first.
async fn cancel_completed(tx: &mut Tx, order: &Record) -> ApiResult<()> {
    if let Val::Instant(completed) = order.get("completedAt")
        && *completed + Duration::days(CANCEL_WINDOW_DAYS) < ids::now()
    {
        return Err(Problem::conflict(
            "cancel_window",
            format!(
                "A venda só pode ser cancelada até {CANCEL_WINDOW_DAYS} dias depois de concluída."
            ),
        )
        .into());
    }
    let code = order.text("code").unwrap_or("");
    charges::undo(
        tx,
        "sales_order",
        order.id(),
        &format!("Cancelamento da venda {code}"),
    )
    .await?;
    let child = items();
    let back: Vec<Line> = order.children[0]
        .iter()
        .zip(lines(order))
        .map(|(row, line)| Line {
            unit_cost: row.get(child, "unitCost").as_decimal(),
            ..line
        })
        .collect();
    let source = Source::of("sale_return", "sales_order", order.id());
    stock::move_lines(tx, warehouse(order), IN, source, &back, false).await?;
    Ok(())
}

fn percent_of(value: Decimal, percent: Decimal) -> Decimal {
    scale(value * percent / Decimal::from(100), 2)
}

#[derive(sea_orm::FromQueryResult)]
struct SoldProduct {
    sku: String,
    name: String,
    active: bool,
    allow_fraction: bool,
    unit_code: Option<String>,
    sale_price: Decimal,
    promo_price: Option<Decimal>,
    promo_starts_at: Option<chrono::DateTime<chrono::Utc>>,
    promo_ends_at: Option<chrono::DateTime<chrono::Utc>>,
}

impl SoldProduct {
    // The promotional price while it runs, else the sale price
    fn current_price(&self) -> Decimal {
        let now = ids::now();
        match self.promo_price {
            Some(promo)
                if self.promo_starts_at.is_none_or(|at| at <= now)
                    && self.promo_ends_at.is_none_or(|at| at > now) =>
            {
                promo
            }
            _ => self.sale_price,
        }
    }
}

/// Totals of a sale (04 §11.1), always by the server: item total = round2(quantity × unit
/// price) − discount (the percent gives the discount); the general discount (percent of the
/// items' total, or an amount) is apportioned between the items by their totals, the last
/// taking the cents; total = subtotal − discounts + freight + other. Fills the snapshot of
/// each product (description, unit, current price).
pub async fn compute(tx: &mut Tx, order: &mut Record) -> ApiResult<()> {
    let child = items();
    let (mut subtotal, mut items_discount, mut items_total) =
        (Decimal::ZERO, Decimal::ZERO, Decimal::ZERO);
    for i in 0..order.children[0].len() {
        let field = format!("items[{i}]");
        let product_id = order.children[0][i].get(child, "productId").as_uuid();
        let product: Option<SoldProduct> = match product_id {
            Some(id) => {
                products::Entity::find_by_id(id)
                    .select_only()
                    .columns([
                        products::Column::Sku,
                        products::Column::Name,
                        products::Column::Active,
                        products::Column::AllowFraction,
                        products::Column::SalePrice,
                        products::Column::PromoPrice,
                        products::Column::PromoStartsAt,
                        products::Column::PromoEndsAt,
                    ])
                    .left_join(unit::Entity)
                    .column_as(unit::Column::Code, "unit_code")
                    .into_model::<SoldProduct>()
                    .one(tx.db())
                    .await?
            }
            None => None,
        };
        let product = product.ok_or_else(|| {
            Problem::field(format!("{field}.productId"), "Produto não encontrado.")
        })?;
        if !product.active {
            return Err(Problem::field(
                format!("{field}.productId"),
                format!("{} está inativo.", product.sku),
            )
            .into());
        }
        let row = &mut order.children[0][i];
        let quantity = row.decimal(child, "quantity");
        if !product.allow_fraction && quantity != quantity.trunc() {
            let message = format!("{} não é vendido fracionado.", product.sku);
            return Err(Problem::field(format!("{field}.quantity"), message).into());
        }
        row.set(child, "line", Val::Int(i as i64 + 1));
        let description = match row.get(child, "description").as_text().map(str::trim) {
            Some(text) if !text.is_empty() => text.to_string(),
            _ => product.name.clone(),
        };
        row.set(child, "description", Val::Text(description));
        row.set(
            child,
            "unitCode",
            product
                .unit_code
                .clone()
                .map(Val::Text)
                .unwrap_or(Val::Null),
        );
        let price = row
            .get(child, "unitPrice")
            .as_decimal()
            .unwrap_or_else(|| product.current_price());
        row.set(child, "unitPrice", Val::Decimal(scale(price, 2)));
        let gross = scale(quantity * price, 2);
        let percent = row
            .get(child, "discountPercent")
            .as_decimal()
            .unwrap_or_default();
        let discount = if percent > Decimal::ZERO {
            percent_of(gross, percent)
        } else {
            row.set(
                child,
                "discountPercent",
                Val::Decimal(scale(Decimal::ZERO, 4)),
            );
            scale(row.decimal(child, "discountAmount"), 2)
        };
        row.set(child, "discountAmount", Val::Decimal(discount));
        if discount > gross {
            return Err(Problem::field(
                format!("{field}.discountAmount"),
                "O desconto não pode ser maior que o valor do item.",
            )
            .into());
        }
        let total = gross - discount;
        row.set(child, "total", Val::Decimal(scale(total, 2)));
        subtotal += gross;
        items_discount += discount;
        items_total += total;
    }
    let percent = decimal_of(order, "discountPercent");
    let general = if percent > Decimal::ZERO {
        percent_of(items_total, percent)
    } else {
        order.set("discountPercent", Val::Decimal(scale(Decimal::ZERO, 4)));
        scale(decimal_of(order, "generalDiscountAmount"), 2)
    };
    order.set("generalDiscountAmount", Val::Decimal(general));
    if general > items_total {
        return Err(Problem::field(
            "generalDiscountAmount",
            "O desconto não pode ser maior que os itens.",
        )
        .into());
    }
    // The general discount by the totals of the items; the last one takes the cents
    let count = order.children[0].len();
    let mut given = Decimal::ZERO;
    for (i, row) in order.children[0].iter_mut().enumerate() {
        let share = if i == count - 1 {
            general - given
        } else if items_total.is_zero() {
            Decimal::ZERO
        } else {
            scale(general * row.decimal(child, "total") / items_total, 2)
        };
        given += share;
        row.set(child, "apportionedDiscount", Val::Decimal(scale(share, 2)));
    }
    let discount = items_discount + general;
    let total =
        subtotal - discount + decimal_of(order, "freightAmount") + decimal_of(order, "otherAmount");
    order.set("subtotal", Val::Decimal(scale(subtotal, 2)));
    order.set("discountAmount", Val::Decimal(scale(discount, 2)));
    order.set("total", Val::Decimal(scale(total, 2)));
    Ok(())
}

/// A discount above the limit needs sales.discount_override (04 §11.1); who grants it is
/// recorded. The manager's approval token is still to come.
async fn approve_discount(state: &AppState, caller: &Caller, order: &mut Record) -> ApiResult<()> {
    let subtotal = decimal_of(order, "subtotal");
    let percent = if subtotal.is_zero() {
        Decimal::ZERO
    } else {
        (decimal_of(order, "discountAmount") * Decimal::from(100) / subtotal).round_dp(4)
    };
    if percent <= MAX_DISCOUNT_PERCENT_WITHOUT_APPROVAL {
        order.set("approvedDiscountBy", Val::Null);
        return Ok(());
    }
    if !caller.can(state, "sales.discount_override").await? {
        return Err(Problem::forbidden(
            "discount_requires_approval",
            format!(
                "Desconto acima de {}% exige aprovação.",
                plain(MAX_DISCOUNT_PERCENT_WITHOUT_APPROVAL)
            ),
        )
        .into());
    }
    order.set("approvedDiscountBy", Val::Uuid(caller.user_id));
    Ok(())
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
        let view_all = caller.can(&state, VIEW_ALL).await?;
        // The number is taken last, right before the stock and the money: its sequence stays
        // locked until the commit, so the other sales of the company wait for this one
        let numbering = existing.is_none() && record.get("number").is_null();
        if let Some(existing) = existing {
            document::require_editable(existing, &EDITABLE)?;
            record.set("status", existing.get("status").clone());
            if !view_all || record.uuid("sellerId").is_none() {
                record.set("sellerId", existing.get("sellerId").clone());
            }
        } else if numbering {
            if record.text("status") != Some("quote") {
                record.set("status", Val::Text("draft".into()));
            }
            // Only who sees every sale sells in another's name
            if record.uuid("sellerId").is_none() || !view_all {
                record.set("sellerId", Val::Uuid(caller.user_id));
            }
            for name in [
                "cashSessionId",
                "serviceOrderId",
                "approvedDiscountBy",
                "confirmedAt",
            ] {
                record.set(name, Val::Null);
            }
        }
        for name in ["completedAt", "cancelledAt", "cancelReason"] {
            record.set(name, Val::Null);
        }
        for name in ["paidAmount", "changeAmount", "totalCost"] {
            record.set(name, Val::Decimal(scale(Decimal::ZERO, 2)));
        }
        for row in record.children[0].iter_mut() {
            row.set(items(), "unitCost", Val::Decimal(scale(Decimal::ZERO, 4)));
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
        let (of_store, allow_sale): (Uuid, bool) =
            warehouse::Entity::find_by_id(record.uuid("warehouseId").unwrap_or_default())
                .select_only()
                .columns([warehouse::Column::StoreId, warehouse::Column::AllowSale])
                .into_tuple()
                .one(tx.db())
                .await?
                .ok_or_else(|| Problem::field("warehouseId", "Depósito não encontrado."))?;
        if of_store != store {
            return Err(
                Problem::field("warehouseId", "O depósito deve ser da loja da venda.").into(),
            );
        }
        if !allow_sale {
            return Err(Problem::field("warehouseId", "O depósito não permite venda.").into());
        }
        if let Some(customer) = record.uuid("customerId") {
            let found: Option<(String, Option<String>, bool, bool)> =
                partner::Entity::find_by_id(customer)
                    .select_only()
                    .columns([
                        partner::Column::Name,
                        partner::Column::Document,
                        partner::Column::IsCustomer,
                        partner::Column::Active,
                    ])
                    .into_tuple()
                    .one(tx.db())
                    .await?;
            let Some((name, document, true, true)) = found else {
                return Err(
                    Problem::field("customerId", "O parceiro não é um cliente ativo.").into(),
                );
            };
            if record
                .text("customerName")
                .is_none_or(|n| n.trim().is_empty())
            {
                record.set("customerName", Val::Text(name));
            }
            if record.get("customerDocument").is_null()
                && let Some(document) = document
            {
                record.set("customerDocument", Val::Text(document));
            }
        }
        if let Some(term) = record.uuid("paymentTermId")
            && !resource::exists(tx.db(), &PAYMENT_TERM, term).await?
        {
            return Err(
                Problem::field("paymentTermId", "Condição de pagamento não encontrada.").into(),
            );
        }
        if record.text("status") == Some("quote")
            && record.get("validUntil").is_null()
            && let Some(issue) = date_of(record, "issueDate")
        {
            record.set(
                "validUntil",
                Val::Date(issue + Days::new(QUOTE_VALIDITY_DAYS)),
            );
        }
        compute(tx, record).await?;
        approve_discount(&state, caller, record).await?;
        // A confirmed sale moves its reservation to the new items
        if let Some(existing) = existing
            && existing.text("status") == Some("confirmed")
        {
            release(tx, existing).await?;
            reserve(tx, record).await?;
        }
        if numbering {
            document::number(tx, record, "sales_order").await?;
        }
        // POST with "complete": true (POS, mobile)
        let completing = record
            .body
            .as_ref()
            .and_then(|b| b.get("complete"))
            .and_then(Value::as_bool)
            == Some(true);
        if existing.is_none() && completing && record.text("status") != Some("completed") {
            caller.require(&state, "sales.complete").await?;
            record.id.get_or_insert_with(ids::new_id);
            complete(tx, record, false).await?;
        }
        Ok(())
    }

    async fn before_delete(&self, tx: &mut Tx, record: &Record) -> ApiResult<()> {
        document::require_editable(record, &EDITABLE)?;
        if record.text("status") == Some("confirmed") {
            release(tx, record).await?;
        }
        Ok(())
    }

    // Costs need products.view_cost
    async fn present(
        &self,
        state: &AppState,
        caller: &Caller,
        _: &Record,
        view: &mut Map<String, Value>,
    ) -> ApiResult<()> {
        if !caller.can(state, VIEW_COST).await? {
            hide_cost(view);
        }
        Ok(())
    }

    async fn owner(
        &self,
        state: &AppState,
        caller: &Caller,
    ) -> ApiResult<Option<&'static [&'static str]>> {
        Ok((!caller.can(state, VIEW_ALL).await?).then_some(&["sellerId"]))
    }

    fn filter(&self, origin: &Origin, query: &mut Conditions) -> Result<(), Problem> {
        if let Some(from) = origin.date("dateFrom")? {
            query.and(db::col("issue_date").gte(from));
        }
        if let Some(to) = origin.date("dateTo")? {
            query.and(db::col("issue_date").lte(to));
        }
        Ok(())
    }
}

fn hide_cost(view: &mut Map<String, Value>) {
    view.insert("totalCost".into(), Value::Null);
    if let Some(Value::Array(items)) = view.get_mut("items") {
        for item in items.iter_mut().filter_map(Value::as_object_mut) {
            item.insert("unitCost".into(), Value::Null);
        }
    }
}

/// An action on a sale the caller can see: (the transaction, the stored sale locked, a copy)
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

// draft -> quote
async fn quote(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let (tx, existing, mut order) = begin(&state, &caller, &id, "sales.update").await?;
    if status(&order) != "draft" {
        return Err(document::invalid_status(&status(&order), "orçar").into());
    }
    order.set("status", Val::Text("quote".into()));
    if order.get("validUntil").is_null() {
        order.set(
            "validUntil",
            Val::Date(ids::today() + Days::new(QUOTE_VALIDITY_DAYS)),
        );
    }
    document::finish(&state, &caller, tx, existing, order).await
}

// draft or quote -> confirmed, reserving the stock
async fn confirm(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let (mut tx, existing, mut order) = begin(&state, &caller, &id, "sales.update").await?;
    let current = status(&order);
    if current != "draft" && current != "quote" {
        return Err(document::invalid_status(&current, "confirmar").into());
    }
    if let Some(problem) = quote_expired(&order) {
        return Err(problem.into());
    }
    reserve(&mut tx, &order).await?;
    order.set("status", Val::Text("confirmed".into()));
    order.set("confirmedAt", Val::Instant(tx.now));
    document::finish(&state, &caller, tx, existing, order).await
}

// The payments given replace the sale's; without them, the sale's are used
async fn complete_order(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
    body: JsonBody,
) -> ApiResult<Response> {
    let given: Option<Value> = body.parse_optional()?;
    let (mut tx, existing, mut order) = begin(&state, &caller, &id, "sales.complete").await?;
    let current = status(&order);
    if !EDITABLE.contains(&current.as_str()) {
        return Err(document::invalid_status(&current, "concluir").into());
    }
    if let Some(given) = given {
        order.children[1] = payments_child().replacing(given.get("payments"))?;
    }
    complete(&mut tx, &mut order, current == "confirmed").await?;
    document::finish(&state, &caller, tx, existing, order).await
}

#[derive(Deserialize, Default)]
#[serde(default)]
struct CancelRequest {
    reason: Option<String>,
}

// -> cancelled, undoing the reservation or the completion
async fn cancel(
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
    let (mut tx, existing, mut order) = begin(&state, &caller, &id, "sales.cancel").await?;
    match status(&order).as_str() {
        "draft" | "quote" | "expired" => {}
        "confirmed" => release(&mut tx, &order).await?,
        "completed" => cancel_completed(&mut tx, &order).await?,
        other => return Err(document::invalid_status(other, "cancelar").into()),
    }
    order.set("status", Val::Text("cancelled".into()));
    order.set("cancelledAt", Val::Instant(tx.now));
    order.set(
        "cancelReason",
        Val::Text(request.reason.unwrap_or_default().trim().to_string()),
    );
    document::finish(&state, &caller, tx, existing, order).await
}

// A new draft with the items at the current prices
async fn duplicate(
    State(state): State<AppState>,
    caller: Caller,
    origin: Origin,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, "sales.create").await?;
    let mut tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
    let original = resource::find(tx.db(), &ORDER, id, false)
        .await?
        .ok_or_else(Problem::not_found)?;
    resource::require_visible(&state, &caller, &original).await?;
    let mut order = Record::empty(&ORDER);
    order.id = Some(ids::new_id());
    for name in [
        "channel",
        "customerId",
        "customerName",
        "customerDocument",
        "storeId",
        "warehouseId",
        "paymentTermId",
        "discountPercent",
        "generalDiscountAmount",
        "freightAmount",
        "otherAmount",
        "shippingAddress",
        "notes",
        "internalNotes",
    ] {
        order.set(name, original.get(name).clone());
    }
    if decimal_of(&original, "discountPercent") > Decimal::ZERO {
        order.set("generalDiscountAmount", Val::Null);
    }
    let child = items();
    for each in &original.children[0] {
        let mut row = child.row();
        row.id = Some(ids::new_id());
        for name in [
            "productId",
            "quantity",
            "discountPercent",
            "discountAmount",
            "commissionPercent",
            "notes",
        ] {
            row.set(child, name, each.get(child, name).clone());
        }
        if each.decimal(child, "discountPercent") > Decimal::ZERO {
            row.set(child, "discountAmount", Val::Null);
        }
        order.children[0].push(row);
    }
    ORDER
        .hooks
        .validate(&mut tx, &caller, &mut order, None)
        .await?;
    resource::insert(&mut tx, &mut order).await?;
    tx.commit().await?;
    let location = format!("{}/v1/sales-orders/{}", origin.base(), order.id());
    Ok(http::created(
        resource::answer(&state, &caller, &ORDER, order.id()).await?,
        &location,
    ))
}

// The cart of the POS: the totals of the sale, nothing saved
async fn calculate(
    State(state): State<AppState>,
    caller: Caller,
    body: JsonBody,
) -> ApiResult<Response> {
    let mut order = resource::read_body(&ORDER, body)?;
    caller.require(&state, "sales.create").await?;
    let mut tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
    compute(&mut tx, &mut order).await?;
    drop(tx);
    let mut view = order.view();
    if !caller.can(&state, VIEW_COST).await? {
        hide_cost(&mut view);
    }
    Ok(http::ok(Value::Object(view)))
}

// The data of the printed sale
async fn print_order(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, "sales.read").await?;
    let tenant = caller.company()?.to_string();
    let conn = state.db.read(caller.company()?).await?;
    let order = resource::find(&conn, &ORDER, id, false)
        .await?
        .ok_or_else(Problem::not_found)?;
    resource::require_visible(&state, &caller, &order).await?;
    let company = print::company_party(&conn, &tenant).await?;
    let store = print::store_party(&conn, order.uuid("storeId")).await?;
    let contact = print::contact(&conn, order.uuid("customerId")).await?;
    let customer = print::customer(
        order.text("customerName"),
        order.text("customerDocument"),
        contact,
    );
    let child = payments_child();
    let mut payments = vec![];
    for row in &order.children[1] {
        let method: Option<String> = payment_method::Entity::find_by_id(
            row.get(child, "paymentMethodId")
                .as_uuid()
                .unwrap_or_default(),
        )
        .select_only()
        .column(payment_method::Column::Name)
        .into_tuple()
        .one(&*conn)
        .await?;
        let money = |name: &str| {
            row.get(child, name)
                .as_decimal()
                .map(|d| crate::core::json::decimal(&d, 2))
        };
        payments.push(json!({
            "method": method,
            "amount": money("amount"),
            "installments": row.get(child, "installments").as_int(),
            "receivedAmount": money("receivedAmount"),
        }));
    }
    drop(conn);
    let total = decimal_of(&order, "total");
    Ok(http::ok(json!({
        "company": company,
        "store": store,
        "customer": customer,
        "order": resource::present(&state, &caller, &order).await?,
        "payments": payments,
        "totalInWords": print::in_words(total),
    })))
}

/// Quotes past their validity become expired (04 §11.3), every hour. A direct update: it
/// makes no revision, as a job of the system.
pub const EXPIRY_LOCK: i64 = 1_101;

/// The quotes past their date, in the schema of every company, by one instance at a time
pub async fn expire_quotes(db: &Db) -> Result<u64, sea_orm::DbErr> {
    let tx = db.global().await?;
    let mut expired = 0;
    if crate::core::mail::lock(&tx, EXPIRY_LOCK).await? {
        let companies: Vec<String> = company::Entity::find()
            .select_only()
            .column(company::Column::Id)
            .filter(company::Column::SchemaVersion.gt(0))
            .order_by_asc(company::Column::Id)
            .into_tuple()
            .all(&*tx)
            .await?;
        for company in companies {
            if db::use_company(&*tx, &company).await.is_err() {
                continue;
            }
            // As the day ends in São Paulo
            expired += sales_order::Entity::update_many()
                .col_expr(sales_order::Column::Status, Expr::val("expired"))
                .col_expr(sales_order::Column::UpdatedAt, Expr::current_timestamp())
                .filter(sales_order::Column::Status.eq("quote"))
                .filter(sales_order::Column::ValidUntil.lt(ids::today()))
                .exec(&*tx)
                .await?
                .rows_affected;
        }
    }
    tx.commit().await?;
    Ok(expired)
}

pub fn routes() -> Router<AppState> {
    let orders = Router::new()
        .route("/calculate", post(calculate))
        .route("/{id}/quote", post(quote))
        .route("/{id}/confirm", post(confirm))
        .route("/{id}/complete", post(complete_order))
        .route("/{id}/cancel", post(cancel))
        .route("/{id}/duplicate", post(duplicate))
        .route("/{id}/print", get(print_order))
        .merge(resource::routes(&ORDER));
    Router::new()
        .nest("/v1/sales-orders", orders)
        .merge(cash::routes())
}
