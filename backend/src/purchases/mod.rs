//! Purchases (04 §7, §11.1, §11.5): orders to suppliers and receipts of goods. The totals
//! are always computed by the server: item total = round2(quantity × unitCost) − discount;
//! document total = subtotal − discounts + freight + other costs. Confirming a receipt
//! moves the stock in at the cost of each item with its share of freight and other costs,
//! updates the product costs (and the sale price when asked), the received quantities of
//! the order and makes the payable.

use async_trait::async_trait;
use axum::Router;
use axum::extract::{Path, State};
use axum::response::Response;
use axum::routing::post;
use rust_decimal::{Decimal, RoundingStrategy};
use serde::Deserialize;
use serde_json::Value;
use uuid::Uuid;

use crate::core::access::Caller;
use crate::core::audit::Tx;
use crate::core::document;
use crate::core::http::{self, JsonBody, Origin};
use crate::core::ids;
use crate::core::model::{Child, Default, Kind, Mode, Record, Transform, Val, field};
use crate::core::problem::{ApiResult, Errors, Problem};
use crate::core::resource::{self, Hooks, Spec};
use crate::core::validation::{self, Rule, max};
use crate::finance::service::{self as finance, Due, NewTitle};
use crate::finance::{CATEGORY as FINANCIAL_CATEGORY, TITLE};
use crate::registers::STORE;
use crate::registers::catalog::PAYMENT_TERM;
use crate::registers::partners::PARTNER;
use crate::registers::products::PRODUCT;
use crate::state::AppState;
use crate::stock::service::{self as stock, IN, Line, OUT, Source, plain, scale};

const MONEY: &[Rule] = &[
    Rule::NotNull,
    Rule::DecimalMin("0", true),
    Rule::Digits(13, 2),
];
const QUANTITY: &[Rule] = &[
    Rule::NotNull,
    Rule::DecimalMin("0", false),
    Rule::Digits(11, 4),
];
const COST: &[Rule] = &[
    Rule::NotNull,
    Rule::DecimalMin("0", true),
    Rule::Digits(11, 4),
];

pub static ORDER: Spec = Spec {
    entity: "PurchaseOrder",
    table: "purchase_order",
    permission: "purchase_orders",
    trash_permission: None,
    guard: None,
    fields: &[
        field("number", "number", Kind::BigInt).mode(Mode::ReadOnly),
        // PC-000001
        field("code", "code", Kind::Text).mode(Mode::ReadOnly),
        field("supplierId", "supplier_id", Kind::Uuid).rules(&[Rule::NotNull]),
        field("storeId", "store_id", Kind::Uuid).rules(&[Rule::NotNull]),
        // Where the goods go; the default warehouse of the store when not given
        field("warehouseId", "warehouse_id", Kind::Uuid),
        // draft, sent, partially_received, received or cancelled
        field("status", "status", Kind::Text)
            .mode(Mode::ReadOnly)
            .or(Default::Text("draft")),
        field("issueDate", "issue_date", Kind::Date).value(Default::Today),
        field("expectedDate", "expected_date", Kind::Date),
        field("paymentTermId", "payment_term_id", Kind::Uuid),
        // Σ round2(quantity × unitCost)
        field("subtotal", "subtotal", Kind::Decimal(2))
            .mode(Mode::ReadOnly)
            .value(Default::Decimal("0.00")),
        // Σ discount of the items
        field("discountAmount", "discount_amount", Kind::Decimal(2))
            .mode(Mode::ReadOnly)
            .value(Default::Decimal("0.00")),
        field("freightAmount", "freight_amount", Kind::Decimal(2))
            .rules(MONEY)
            .or(Default::Decimal("0.00")),
        field("otherCosts", "other_costs", Kind::Decimal(2))
            .rules(MONEY)
            .or(Default::Decimal("0.00")),
        // subtotal − discountAmount + freightAmount + otherCosts
        field("total", "total", Kind::Decimal(2))
            .mode(Mode::ReadOnly)
            .value(Default::Decimal("0.00")),
        field("notes", "notes", Kind::Text).rules(&[max(5000)]),
        field("internalNotes", "internal_notes", Kind::Text).rules(&[max(5000)]),
        field("sentAt", "sent_at", Kind::Instant).mode(Mode::ReadOnly),
        field("cancelledAt", "cancelled_at", Kind::Instant).mode(Mode::ReadOnly),
        field("cancelReason", "cancel_reason", Kind::Text).mode(Mode::ReadOnly),
    ],
    children: &[Child {
        name: "items",
        table: "purchase_order_item",
        parent_column: "purchase_order_id",
        order: "line, id",
        fields: &[
            // 1, 2, ...: the position in the order
            field("line", "line", Kind::SmallInt)
                .mode(Mode::ReadOnly)
                .value(Default::Int(0)),
            field("productId", "product_id", Kind::Uuid).rules(&[Rule::NotNull]),
            // Snapshot of the product name when blank
            field("description", "description", Kind::Text).rules(&[max(255)]),
            field("supplierSku", "supplier_sku", Kind::Text).rules(&[max(60)]),
            field("quantity", "quantity", Kind::Decimal(4)).rules(QUANTITY),
            // Accumulated by the confirmed receipts
            field("receivedQuantity", "received_quantity", Kind::Decimal(4))
                .mode(Mode::ReadOnly)
                .value(Default::Decimal("0.0000")),
            field("unitCost", "unit_cost", Kind::Decimal(4)).rules(COST),
            field("discountAmount", "discount_amount", Kind::Decimal(2))
                .rules(MONEY)
                .or(Default::Decimal("0.00")),
            // round2(quantity × unitCost) − discountAmount
            field("total", "total", Kind::Decimal(2))
                .mode(Mode::ReadOnly)
                .value(Default::Decimal("0.00")),
        ],
        rules: &[Rule::NotEmpty, max(500)],
    }],
    search: &["code", "notes"],
    extra: &[],
    hooks: &OrderHooks,
};

pub static RECEIPT: Spec = Spec {
    entity: "PurchaseReceipt",
    table: "purchase_receipt",
    permission: "purchase_receipts",
    trash_permission: None,
    guard: None,
    fields: &[
        field("number", "number", Kind::BigInt).mode(Mode::ReadOnly),
        // REC-000001
        field("code", "code", Kind::Text).mode(Mode::ReadOnly),
        // null: a receipt without an order
        field("purchaseOrderId", "purchase_order_id", Kind::Uuid),
        field("supplierId", "supplier_id", Kind::Uuid).rules(&[Rule::NotNull]),
        field("warehouseId", "warehouse_id", Kind::Uuid).rules(&[Rule::NotNull]),
        // draft, confirmed or cancelled
        field("status", "status", Kind::Text)
            .mode(Mode::ReadOnly)
            .or(Default::Text("draft")),
        // Invoice (NF-e) of the supplier
        field("invoiceNumber", "invoice_number", Kind::Text).rules(&[max(20)]),
        field("invoiceSeries", "invoice_series", Kind::Text).rules(&[max(5)]),
        field("invoiceKey", "invoice_key", Kind::Text)
            .rules(&[Rule::Pattern(
                "[0-9]{44}",
                Some("A chave de acesso tem 44 dígitos."),
            )])
            .transform(Transform::Digits),
        field("invoiceDate", "invoice_date", Kind::Date),
        field("receivedAt", "received_at", Kind::Instant).mode(Mode::ReadOnly),
        field("subtotal", "subtotal", Kind::Decimal(2))
            .mode(Mode::ReadOnly)
            .value(Default::Decimal("0.00")),
        field("discountAmount", "discount_amount", Kind::Decimal(2))
            .mode(Mode::ReadOnly)
            .value(Default::Decimal("0.00")),
        field("freightAmount", "freight_amount", Kind::Decimal(2))
            .rules(MONEY)
            .or(Default::Decimal("0.00")),
        field("otherCosts", "other_costs", Kind::Decimal(2))
            .rules(MONEY)
            .or(Default::Decimal("0.00")),
        field("total", "total", Kind::Decimal(2))
            .mode(Mode::ReadOnly)
            .value(Default::Decimal("0.00")),
        // On confirm, a payable title with the installments of paymentTermId
        field("generatePayable", "generate_payable", Kind::Bool)
            .rules(&[Rule::NotNull])
            .or(Default::Bool(true)),
        field("paymentTermId", "payment_term_id", Kind::Uuid),
        // Category of the payable; "Compras de mercadorias" when not given
        field("financialCategoryId", "financial_category_id", Kind::Uuid),
        field("notes", "notes", Kind::Text).rules(&[max(5000)]),
    ],
    children: &[Child {
        name: "items",
        table: "purchase_receipt_item",
        parent_column: "receipt_id",
        order: "id",
        fields: &[
            // The item of the order it receives, when the receipt is of an order
            field("purchaseOrderItemId", "purchase_order_item_id", Kind::Uuid),
            field("productId", "product_id", Kind::Uuid).rules(&[Rule::NotNull]),
            // Snapshot of the product name when blank
            field("description", "description", Kind::Text).rules(&[max(255)]),
            field("quantity", "quantity", Kind::Decimal(4)).rules(QUANTITY),
            field("unitCost", "unit_cost", Kind::Decimal(4)).rules(COST),
            field("discountAmount", "discount_amount", Kind::Decimal(2))
                .rules(MONEY)
                .or(Default::Decimal("0.00")),
            // Share of the freight and other costs, by the value of the item
            field("apportionedCosts", "apportioned_costs", Kind::Decimal(2))
                .mode(Mode::ReadOnly)
                .value(Default::Decimal("0.00")),
            field("total", "total", Kind::Decimal(2))
                .mode(Mode::ReadOnly)
                .value(Default::Decimal("0.00")),
            // On confirm, the product gets newSalePrice
            field("updateSalePrice", "update_sale_price", Kind::Bool)
                .rules(&[Rule::NotNull])
                .or(Default::Bool(false)),
            field("newSalePrice", "new_sale_price", Kind::Decimal(2))
                .rules(&[Rule::DecimalMin("0", true), Rule::Digits(13, 2)]),
        ],
        rules: &[Rule::NotEmpty, max(500)],
    }],
    search: &["code", "invoiceNumber", "invoiceKey"],
    extra: &[],
    hooks: &ReceiptHooks,
};

fn order_items() -> &'static Child {
    &ORDER.children[0]
}

fn receipt_items() -> &'static Child {
    &RECEIPT.children[0]
}

async fn require_supplier(tx: &mut Tx, id: Option<Uuid>) -> ApiResult<()> {
    let tenant = tx.tenant.clone();
    let found = match id {
        Some(id) => resource::find(tx.db(), &PARTNER, &tenant, id, false).await?,
        None => None,
    };
    match found {
        None => Err(Problem::field("supplierId", "Fornecedor não encontrado.").into()),
        Some(p) if !p.bool("isSupplier") || !p.bool("active") => {
            Err(Problem::field("supplierId", "O parceiro não é um fornecedor ativo.").into())
        }
        Some(_) => Ok(()),
    }
}

/// The name of the product of the item, 422 when there is none
async fn product_name(tx: &mut Tx, id: Option<Uuid>, index: usize) -> ApiResult<String> {
    let tenant = tx.tenant.clone();
    let name: Option<String> = match id {
        Some(id) => {
            sqlx::query_scalar("select name from product where tenant_id = $1 and id = $2")
                .bind(&tenant)
                .bind(id)
                .fetch_optional(tx.db())
                .await?
        }
        None => None,
    };
    name.ok_or_else(|| {
        Problem::field(
            format!("items[{index}].productId"),
            "Produto não encontrado.",
        )
        .into()
    })
}

async fn require_term(tx: &mut Tx, id: Option<Uuid>) -> ApiResult<()> {
    let tenant = tx.tenant.clone();
    if let Some(id) = id
        && !resource::exists(tx.db(), &PAYMENT_TERM, &tenant, id).await?
    {
        return Err(
            Problem::field("paymentTermId", "Condição de pagamento não encontrada.").into(),
        );
    }
    Ok(())
}

fn gross(quantity: Decimal, unit_cost: Decimal) -> Decimal {
    scale(quantity * unit_cost, 2)
}

fn item_total(
    index: usize,
    quantity: Decimal,
    unit_cost: Decimal,
    discount: Decimal,
) -> ApiResult<Decimal> {
    let gross = gross(quantity, unit_cost);
    if discount > gross {
        return Err(Problem::field(
            format!("items[{index}].discountAmount"),
            "O desconto não pode ser maior que o valor do item.",
        )
        .into());
    }
    Ok(scale(gross - discount, 2))
}

/// The item totals of the document, and its subtotal, discount and total
fn totals(record: &mut Record, child: &Child) -> ApiResult<()> {
    let (mut subtotal, mut discount) = (scale(Decimal::ZERO, 2), scale(Decimal::ZERO, 2));
    for (i, row) in record.children[0].iter_mut().enumerate() {
        let (quantity, cost) = (
            row.decimal(child, "quantity"),
            row.decimal(child, "unitCost"),
        );
        let item_discount = row.decimal(child, "discountAmount");
        row.set(
            child,
            "total",
            Val::Decimal(item_total(i, quantity, cost, item_discount)?),
        );
        subtotal += gross(quantity, cost);
        discount += item_discount;
    }
    let money = |name: &str| record.get(name).as_decimal().unwrap_or_default();
    let total = subtotal - discount + money("freightAmount") + money("otherCosts");
    record.set("subtotal", Val::Decimal(scale(subtotal, 2)));
    record.set("discountAmount", Val::Decimal(scale(discount, 2)));
    record.set("total", Val::Decimal(scale(total, 2)));
    Ok(())
}

/// Splits amount between the items in proportion to their totals (by quantity when every
/// total is zero); the last item gets the cents left by the rounding
pub fn apportion(amount: Decimal, totals: &[Decimal], quantities: &[Decimal]) -> Vec<Decimal> {
    let by_total = totals.iter().sum::<Decimal>() > Decimal::ZERO;
    let weights = if by_total { totals } else { quantities };
    let base: Decimal = weights.iter().sum();
    let mut given = Decimal::ZERO;
    let mut shares = Vec::with_capacity(weights.len());
    for (i, weight) in weights.iter().enumerate() {
        let share = if i == weights.len() - 1 {
            amount - given
        } else if base.is_zero() {
            scale(Decimal::ZERO, 2)
        } else {
            scale(amount * weight / base, 2)
        };
        given += share;
        shares.push(share);
    }
    shares
}

/// The totals of a receipt, with the share of freight and other costs of each item
fn receipt_totals(receipt: &mut Record) -> ApiResult<()> {
    let child = receipt_items();
    totals(receipt, child)?;
    let money = |name: &str| receipt.get(name).as_decimal().unwrap_or_default();
    let costs = money("freightAmount") + money("otherCosts");
    let rows = &receipt.children[0];
    let item_totals: Vec<Decimal> = rows.iter().map(|row| row.decimal(child, "total")).collect();
    let quantities: Vec<Decimal> = rows
        .iter()
        .map(|row| row.decimal(child, "quantity"))
        .collect();
    let shares = apportion(costs, &item_totals, &quantities);
    for (row, share) in receipt.children[0].iter_mut().zip(shares) {
        row.set(child, "apportionedCosts", Val::Decimal(scale(share, 2)));
    }
    Ok(())
}

// Cost of each unit received: (item total + its share of freight and other costs) / quantity
fn entry_cost(total: Decimal, apportioned: Decimal, quantity: Decimal) -> Decimal {
    scale(
        ((total + apportioned) / quantity)
            .round_dp_with_strategy(4, RoundingStrategy::MidpointAwayFromZero),
        4,
    )
}

/// What the document keeps on a create (number, status) or from the stored one
async fn keep_document(
    tx: &mut Tx,
    record: &mut Record,
    existing: Option<&Record>,
    key: &str,
    nulls: &[&str],
) -> ApiResult<()> {
    if let Some(existing) = existing {
        document::require_editable(existing, &["draft"])?;
    } else if document::number(tx, record, key).await? {
        record.set("status", Val::Text("draft".into()));
        for name in nulls {
            record.set(name, Val::Null);
        }
    }
    Ok(())
}

struct OrderHooks;

#[async_trait]
impl Hooks for OrderHooks {
    async fn validate(
        &self,
        tx: &mut Tx,
        _: &Caller,
        record: &mut Record,
        existing: Option<&Record>,
    ) -> ApiResult<()> {
        keep_document(
            tx,
            record,
            existing,
            "purchase_order",
            &["sentAt", "cancelledAt", "cancelReason"],
        )
        .await?;
        require_supplier(tx, record.uuid("supplierId")).await?;
        let tenant = tx.tenant.clone();
        let store = record.uuid("storeId").unwrap_or_default();
        if !resource::exists(tx.db(), &STORE, &tenant, store).await? {
            return Err(Problem::field("storeId", "Loja não encontrada.").into());
        }
        if record.uuid("warehouseId").is_none() {
            let default: Option<Uuid> = sqlx::query_scalar(
                "select id from warehouse where tenant_id = $1 and store_id = $2 and is_default order by id limit 1",
            )
            .bind(&tenant)
            .bind(store)
            .fetch_optional(tx.db())
            .await?;
            let default = default
                .ok_or_else(|| Problem::field("warehouseId", "A loja não tem depósito padrão."))?;
            record.set("warehouseId", Val::Uuid(default));
        }
        let warehouse = record.uuid("warehouseId");
        stock::require_warehouse(tx, warehouse, "warehouseId").await?;
        let of_store: bool =
            sqlx::query_scalar("select exists (select 1 from warehouse where tenant_id = $1 and id = $2 and store_id = $3)")
                .bind(&tenant)
                .bind(warehouse)
                .bind(store)
                .fetch_one(tx.db())
                .await?;
        if !of_store {
            return Err(
                Problem::field("warehouseId", "O depósito deve ser da loja do pedido.").into(),
            );
        }
        require_term(tx, record.uuid("paymentTermId")).await?;
        if let (Val::Date(expected), Val::Date(issue)) =
            (record.get("expectedDate"), record.get("issueDate"))
            && expected < issue
        {
            return Err(
                Problem::field("expectedDate", "A previsão deve ser depois da emissão.").into(),
            );
        }
        let child = order_items();
        for i in 0..record.children[0].len() {
            let product = record.children[0][i].get(child, "productId").as_uuid();
            let name = product_name(tx, product, i).await?;
            let row = &mut record.children[0][i];
            row.set(child, "line", Val::Int(i as i64 + 1));
            if row
                .get(child, "description")
                .as_text()
                .is_none_or(|d| d.trim().is_empty())
            {
                row.set(child, "description", Val::Text(name));
            }
            row.set(
                child,
                "receivedQuantity",
                Val::Decimal(scale(Decimal::ZERO, 4)),
            );
        }
        totals(record, child)
    }

    async fn before_delete(&self, _: &mut Tx, record: &Record) -> ApiResult<()> {
        document::require_editable(record, &["draft"])
    }
}

// draft -> sent
async fn send(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let (tx, existing, mut order) =
        document::begin(&state, &caller, &ORDER, &id, "purchase_orders.approve").await?;
    let status = order.text("status").unwrap_or("").to_string();
    if status != "draft" {
        return Err(document::invalid_status(&status, "enviar").into());
    }
    order.set("status", Val::Text("sent".into()));
    order.set("sentAt", Val::Instant(tx.now));
    document::finish(&state, &caller, tx, existing, order).await
}

#[derive(Deserialize, Default)]
#[serde(default)]
struct CancelRequest {
    reason: Option<String>,
}

// Only without confirmed receipts; its draft receipts can no longer be confirmed
async fn cancel_order(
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
    let (tx, existing, mut order) =
        document::begin(&state, &caller, &ORDER, &id, "purchase_orders.approve").await?;
    let status = order.text("status").unwrap_or("").to_string();
    if status != "draft" && status != "sent" {
        return Err(document::invalid_status(&status, "cancelar").into());
    }
    order.set("status", Val::Text("cancelled".into()));
    order.set("cancelledAt", Val::Instant(tx.now));
    order.set(
        "cancelReason",
        Val::Text(cancel.reason.unwrap_or_default().trim().to_string()),
    );
    document::finish(&state, &caller, tx, existing, order).await
}

// A draft receipt of what is still to be received, in the order's warehouse; the freight
// and other costs of the order come with the first receipt
async fn receive(
    State(state): State<AppState>,
    caller: Caller,
    origin: Origin,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let (mut tx, _, order) =
        document::begin(&state, &caller, &ORDER, &id, "purchase_receipts.create").await?;
    let status = order.text("status").unwrap_or("").to_string();
    if status != "sent" && status != "partially_received" {
        return Err(document::invalid_status(&status, "receber").into());
    }
    let tenant = tx.tenant.clone();
    let confirmed: bool = sqlx::query_scalar(
        "select exists (select 1 from purchase_receipt where tenant_id = $1 and purchase_order_id = $2 and status = 'confirmed')",
    )
    .bind(&tenant)
    .bind(order.id())
    .fetch_one(tx.db())
    .await?;
    let mut receipt = Record::empty(&RECEIPT);
    receipt.id = Some(ids::new_id());
    document::number(&mut tx, &mut receipt, "purchase_receipt").await?;
    receipt.set("purchaseOrderId", Val::Uuid(order.id()));
    for name in ["supplierId", "warehouseId", "paymentTermId"] {
        receipt.set(name, order.get(name).clone());
    }
    for name in ["freightAmount", "otherCosts"] {
        let value = if confirmed {
            scale(Decimal::ZERO, 2)
        } else {
            order.get(name).as_decimal().unwrap_or_default()
        };
        receipt.set(name, Val::Decimal(value));
    }
    let (from, to) = (order_items(), receipt_items());
    for item in &order.children[0] {
        let quantity = item.decimal(from, "quantity");
        let left = quantity - item.decimal(from, "receivedQuantity");
        if left <= Decimal::ZERO {
            continue;
        }
        let mut row = to.row();
        row.id = Some(ids::new_id());
        row.set(
            to,
            "purchaseOrderItemId",
            item.id.map(Val::Uuid).unwrap_or(Val::Null),
        );
        for name in ["productId", "description", "unitCost"] {
            row.set(to, name, item.get(from, name).clone());
        }
        row.set(to, "quantity", Val::Decimal(scale(left, 4)));
        // The discount of the order item, in proportion to what is left
        let discount = scale(item.decimal(from, "discountAmount") * left / quantity, 2);
        row.set(to, "discountAmount", Val::Decimal(discount));
        receipt.children[0].push(row);
    }
    receipt_totals(&mut receipt)?;
    resource::insert(&mut tx, &mut receipt).await?;
    tx.commit().await?;
    let location = format!("{}/v1/purchase-receipts/{}", origin.base(), receipt.id());
    Ok(http::created(
        resource::answer(&state, &caller, &RECEIPT, receipt.id()).await?,
        &location,
    ))
}

struct ReceiptHooks;

#[async_trait]
impl Hooks for ReceiptHooks {
    async fn validate(
        &self,
        tx: &mut Tx,
        _: &Caller,
        record: &mut Record,
        existing: Option<&Record>,
    ) -> ApiResult<()> {
        keep_document(tx, record, existing, "purchase_receipt", &["receivedAt"]).await?;
        require_supplier(tx, record.uuid("supplierId")).await?;
        stock::require_warehouse(tx, record.uuid("warehouseId"), "warehouseId").await?;
        require_term(tx, record.uuid("paymentTermId")).await?;
        let tenant = tx.tenant.clone();
        if let Some(category) = record.uuid("financialCategoryId") {
            let found =
                resource::find(tx.db(), &FINANCIAL_CATEGORY, &tenant, category, false).await?;
            if found.is_none_or(|c| c.text("kind") != Some("expense")) {
                return Err(Problem::field(
                    "financialCategoryId",
                    "Informe uma categoria de despesa.",
                )
                .into());
            }
        }
        let order = match record.uuid("purchaseOrderId") {
            Some(id) => {
                let order = resource::find(tx.db(), &ORDER, &tenant, id, false)
                    .await?
                    .ok_or_else(|| {
                        Problem::field("purchaseOrderId", "Pedido de compra não encontrado.")
                    })?;
                if order.uuid("supplierId") != record.uuid("supplierId") {
                    return Err(
                        Problem::field("supplierId", "O fornecedor deve ser o do pedido.").into(),
                    );
                }
                Some(order)
            }
            None => None,
        };
        let child = receipt_items();
        for i in 0..record.children[0].len() {
            let product = record.children[0][i].get(child, "productId").as_uuid();
            let name = product_name(tx, product, i).await?;
            let row = &mut record.children[0][i];
            if row
                .get(child, "description")
                .as_text()
                .is_none_or(|d| d.trim().is_empty())
            {
                row.set(child, "description", Val::Text(name));
            }
            if let Some(order_item) = row.get(child, "purchaseOrderItemId").as_uuid() {
                let matches = order.as_ref().is_some_and(|order| {
                    order.children[0].iter().any(|each| {
                        each.id == Some(order_item)
                            && each.get(order_items(), "productId").as_uuid() == product
                    })
                });
                if !matches {
                    return Err(Problem::field(
                        format!("items[{i}].purchaseOrderItemId"),
                        "Item do pedido não encontrado para este produto.",
                    )
                    .into());
                }
            }
            if row.get(child, "updateSalePrice").as_bool() == Some(true)
                && row.get(child, "newSalePrice").is_null()
            {
                return Err(Problem::field(
                    format!("items[{i}].newSalePrice"),
                    "Informe o novo preço de venda.",
                )
                .into());
            }
        }
        receipt_totals(record)
    }

    async fn before_delete(&self, _: &mut Tx, record: &Record) -> ApiResult<()> {
        document::require_editable(record, &["draft"])
    }
}

/// The order of the receipt, locked: (as stored, a copy to change)
async fn lock_order(tx: &mut Tx, receipt: &Record) -> ApiResult<Option<(Record, Record)>> {
    let Some(id) = receipt.uuid("purchaseOrderId") else {
        return Ok(None);
    };
    let tenant = tx.tenant.clone();
    Ok(resource::find(tx.db(), &ORDER, &tenant, id, true)
        .await?
        .map(|order| (order.clone(), order)))
}

/// Adds (sign 1) or takes back (sign -1) the received quantities of the order and updates
/// its status
fn receive_quantities(order: &mut Record, receipt: &Record, sign: i64) -> ApiResult<()> {
    let (from, items) = (receipt_items(), order_items());
    for (i, row) in receipt.children[0].iter().enumerate() {
        let Some(order_item) = row.get(from, "purchaseOrderItemId").as_uuid() else {
            continue;
        };
        let Some(item) = order.children[0]
            .iter_mut()
            .find(|each| each.id == Some(order_item))
        else {
            continue;
        };
        let (quantity, received) = (
            item.decimal(items, "quantity"),
            item.decimal(items, "receivedQuantity"),
        );
        let next = received + row.decimal(from, "quantity") * Decimal::from(sign);
        if next > quantity {
            let message = format!(
                "Recebimento maior que o saldo do pedido ({}).",
                plain(quantity - received)
            );
            return Err(Problem::field(format!("items[{i}].quantity"), message).into());
        }
        item.set(
            items,
            "receivedQuantity",
            Val::Decimal(scale(next.max(Decimal::ZERO), 4)),
        );
    }
    let rows = &order.children[0];
    let all = rows
        .iter()
        .all(|row| row.decimal(items, "receivedQuantity") >= row.decimal(items, "quantity"));
    let any = rows
        .iter()
        .any(|row| row.decimal(items, "receivedQuantity") > Decimal::ZERO);
    order.set(
        "status",
        Val::Text(
            if all {
                "received"
            } else if any {
                "partially_received"
            } else {
                "sent"
            }
            .into(),
        ),
    );
    Ok(())
}

// Stock in, costs and the order: draft -> confirmed
async fn confirm(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let (mut tx, existing, mut receipt) =
        document::begin(&state, &caller, &RECEIPT, &id, "purchase_receipts.confirm").await?;
    let status = receipt.text("status").unwrap_or("").to_string();
    if status != "draft" {
        return Err(document::invalid_status(&status, "confirmar").into());
    }
    let order = lock_order(&mut tx, &receipt).await?;
    if let Some((stored, _)) = &order {
        let status = stored.text("status").unwrap_or("");
        if status != "sent" && status != "partially_received" {
            let code = stored.text("code").unwrap_or("");
            return Err(Problem::conflict(
                "invalid_status",
                format!("O pedido {code} está em {status} e não pode ser recebido."),
            )
            .into());
        }
    }
    stock::require_warehouse(&mut tx, receipt.uuid("warehouseId"), "warehouseId").await?;
    receipt_totals(&mut receipt)?;
    if let Some((stored, mut changed)) = order {
        receive_quantities(&mut changed, &receipt, 1)?;
        resource::write(&mut tx, &stored, &mut changed).await?;
    }
    let tenant = tx.tenant.clone();
    let child = receipt_items();
    let mut lines = vec![];
    for row in &receipt.children[0] {
        let quantity = row.decimal(child, "quantity");
        let cost = entry_cost(
            row.decimal(child, "total"),
            row.decimal(child, "apportionedCosts"),
            quantity,
        );
        let product = row.get(child, "productId").as_uuid().unwrap_or_default();
        lines.push(Line {
            unit_cost: Some(cost),
            ..Line::new(product, Some(quantity))
        });
        if let Some(stored) = resource::find(tx.db(), &PRODUCT, &tenant, product, true).await? {
            let mut changed = stored.clone();
            changed.set("costPrice", Val::Decimal(cost));
            if row.get(child, "updateSalePrice").as_bool() == Some(true) {
                changed.set("salePrice", row.get(child, "newSalePrice").clone());
            }
            resource::write(&mut tx, &stored, &mut changed).await?;
        }
    }
    let warehouse = receipt.uuid("warehouseId").unwrap_or_default();
    stock::move_lines(
        &mut tx,
        warehouse,
        IN,
        Source::of("purchase", "purchase_receipt", receipt.id()),
        &lines,
        false,
    )
    .await?;
    if receipt.get("generatePayable").as_bool() == Some(true) {
        payable(&mut tx, &receipt).await?;
    }
    receipt.set("status", Val::Text("confirmed".into()));
    receipt.set("receivedAt", Val::Instant(tx.now));
    document::finish(&state, &caller, tx, existing, receipt).await
}

// The payable of the receipt (04 §11.5): installments by the term from the invoice date (or
// today), in the category given or "Compras de mercadorias"
async fn payable(tx: &mut Tx, receipt: &Record) -> ApiResult<()> {
    let category = match receipt.uuid("financialCategoryId") {
        Some(category) => Some(category),
        None => finance::category_by_code(tx, finance::PURCHASES_CATEGORY).await?,
    };
    let category = category.ok_or_else(|| {
        Problem::field(
            "financialCategoryId",
            "Informe a categoria da conta a pagar.",
        )
    })?;
    let total = receipt.get("total").as_decimal().unwrap_or_default();
    if total <= Decimal::ZERO {
        return Ok(());
    }
    let start = match receipt.get("invoiceDate") {
        Val::Date(date) => *date,
        _ => ids::today(),
    };
    let tenant = tx.tenant.clone();
    let term: Option<Value> = match receipt.uuid("paymentTermId") {
        Some(term) => {
            sqlx::query_scalar(
                "select installments from payment_term where tenant_id = $1 and id = $2",
            )
            .bind(&tenant)
            .bind(term)
            .fetch_optional(tx.db())
            .await?
        }
        None => None,
    };
    let dues = match term {
        Some(installments) => finance::split(total, &installments, start)?,
        None => vec![Due {
            due_date: start,
            amount: total,
        }],
    };
    let code = receipt.text("code").unwrap_or("");
    let invoice = receipt.text("invoiceNumber").map(str::to_string);
    let description = match &invoice {
        Some(number) => format!("Compra {code} (NF {number})"),
        None => format!("Compra {code}"),
    };
    let store: Option<Uuid> =
        sqlx::query_scalar("select store_id from warehouse where tenant_id = $1 and id = $2")
            .bind(&tenant)
            .bind(receipt.uuid("warehouseId"))
            .fetch_optional(tx.db())
            .await?;
    let new = NewTitle {
        kind: "payable",
        partner: receipt.uuid("supplierId"),
        description,
        category: Some(category),
        store,
        source_type: "purchase_receipt",
        source_id: receipt.id(),
        dues,
        payment_method: None,
        document_number: invoice,
    };
    finance::create_title(tx, new).await?;
    Ok(())
}

// A confirmed receipt takes its goods back out (409 insufficient_stock when they were used)
async fn cancel_receipt(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let (mut tx, existing, mut receipt) =
        document::begin(&state, &caller, &RECEIPT, &id, "purchase_receipts.confirm").await?;
    let status = receipt.text("status").unwrap_or("").to_string();
    if status == "confirmed" {
        if let Some((stored, mut changed)) = lock_order(&mut tx, &receipt).await? {
            receive_quantities(&mut changed, &receipt, -1)?;
            resource::write(&mut tx, &stored, &mut changed).await?;
        }
        let code = receipt.text("code").unwrap_or("").to_string();
        let child = receipt_items();
        // Exits take the current average cost (04 §11.2)
        let lines: Vec<Line> = receipt.children[0]
            .iter()
            .map(|row| Line {
                notes: Some(format!("Cancelamento de {code}")),
                ..Line::new(
                    row.get(child, "productId").as_uuid().unwrap_or_default(),
                    Some(row.decimal(child, "quantity")),
                )
            })
            .collect();
        let warehouse = receipt.uuid("warehouseId").unwrap_or_default();
        let source = Source::of("reversal", "purchase_receipt", receipt.id());
        stock::move_lines(&mut tx, warehouse, OUT, source, &lines, false).await?;
        // The payable goes with it, unless something was paid (reverse it first)
        let tenant = tx.tenant.clone();
        let receipt_id = receipt.id();
        let titles = resource::records(tx.db(), &TITLE, &tenant, |q| {
            q.push(" and source_type = 'purchase_receipt' and source_id = ")
                .push_bind(receipt_id)
                .push(" order by id for update");
        })
        .await?;
        for stored in titles {
            let mut title = stored.clone();
            finance::cancel(&mut title, Some(format!("Cancelamento de {code}")), tx.now)?;
            resource::write(&mut tx, &stored, &mut title).await?;
        }
    } else if status != "draft" {
        return Err(document::invalid_status(&status, "cancelar").into());
    }
    receipt.set("status", Val::Text("cancelled".into()));
    document::finish(&state, &caller, tx, existing, receipt).await
}

pub fn routes() -> Router<AppState> {
    let orders = Router::new()
        .route("/{id}/send", post(send))
        .route("/{id}/cancel", post(cancel_order))
        .route("/{id}/receive", post(receive))
        .merge(resource::routes(&ORDER));
    let receipts = Router::new()
        .route("/{id}/confirm", post(confirm))
        .route("/{id}/cancel", post(cancel_receipt))
        .merge(resource::routes(&RECEIPT));
    Router::new()
        .nest("/v1/purchase-orders", orders)
        .nest("/v1/purchase-receipts", receipts)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn d(text: &str) -> Decimal {
        text.parse().unwrap()
    }

    #[test]
    fn the_last_item_takes_the_cents_of_the_apportionment() {
        let shares = apportion(
            d("10"),
            &[d("1"), d("1"), d("1")],
            &[d("1"), d("1"), d("1")],
        );
        assert_eq!(
            shares.iter().map(|s| s.to_string()).collect::<Vec<_>>(),
            ["3.33", "3.33", "3.34"]
        );
        // By quantity when every total is zero
        let shares = apportion(d("9"), &[d("0"), d("0")], &[d("1"), d("2")]);
        assert_eq!(
            shares.iter().map(|s| s.to_string()).collect::<Vec<_>>(),
            ["3.00", "6.00"]
        );
        assert_eq!(entry_cost(d("12"), d("10"), d("4")).to_string(), "5.5000");
    }
}
