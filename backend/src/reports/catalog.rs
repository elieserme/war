//! The catalog of 04 §12.2, in its order

use std::collections::{BTreeMap, HashMap, HashSet};

use async_trait::async_trait;
use chrono::{Datelike, Days, Months, NaiveDate};
use rust_decimal::Decimal;
use uuid::Uuid;

use super::{
    Access, Cell, Column, Context, Data, Kind, Param, Query, Report, Row, Sql, Type, brl, col, day,
    day as dmy, money, summed, text, typed, without,
};
use crate::core::ids;
use crate::core::model::Val;
use crate::core::problem::{ApiResult, Problem};
use crate::core::resource;
use crate::row;
use crate::sales::cash;
use crate::stock::service::{plain, scale};
use crate::util::enums;

pub const SALES_VIEW_ALL: &str = "sales.view_all";
pub const CASH_READ_ALL: &str = cash::READ_ALL;
const VIEW_COST: &str = "products.view_cost";

pub fn all() -> &'static [Report] {
    &REPORTS
}

static REPORTS: [Report; 16] = [
    Report {
        id: "price-list",
        title: "Lista de preços",
        description: "Preços de venda e promocionais por categoria",
        file_name: "lista-de-precos",
        access: Access::Permission("products.read"),
        landscape: false,
        columns: &[
            col("sku", "SKU"),
            col("barcode", "Código de barras"),
            col("name", "Produto"),
            col("unit", "Un."),
            typed("salePrice", "Preço", Type::Money),
            typed("promoPrice", "Promoção", Type::Money),
            typed("available", "Disponível", Type::Quantity),
            typed("cost", "Custo médio", Type::Money),
            typed("margin", "Margem %", Type::Percent),
        ],
        params: &[
            Param::of("categoryId", "Categoria", Kind::Uuid),
            Param::of("brandId", "Marca", Kind::Uuid),
            Param::choice("kind", "Tipo", "all", &["product", "service", "all"]),
            Param::flag("activeOnly", "Somente ativos", true),
            Param::flag("withStock", "Com estoque", false),
            Param::of("storeId", "Loja (estoque)", Kind::Uuid),
            Param::flag("withCost", "Com custo", false),
            Param::choice("orderBy", "Ordem", "name", &["name", "sku", "category"]),
        ],
        group: Some("Categoria"),
        query: &PriceList,
    },
    Report {
        id: "stock-position",
        title: "Posição de estoque",
        description: "Físico, reservado e disponível por depósito",
        file_name: "posicao-de-estoque",
        access: Access::Permission("reports.stock"),
        landscape: true,
        columns: &[
            col("sku", "SKU"),
            col("name", "Produto"),
            col("unit", "Un."),
            col("warehouse", "Depósito"),
            typed("quantity", "Físico", Type::Quantity),
            typed("reserved", "Reservado", Type::Quantity),
            typed("available", "Disponível", Type::Quantity),
            typed("minStock", "Mínimo", Type::Quantity),
            col("location", "Localização"),
        ],
        params: &[
            Param::of("warehouseId", "Depósito", Kind::Uuid),
            Param::of("categoryId", "Categoria", Kind::Uuid),
            Param::flag("nonZero", "Sem saldo zero", true),
            Param::flag("belowMin", "Abaixo do mínimo", false),
        ],
        group: None,
        query: &StockPosition,
    },
    Report {
        id: "stock-valuation",
        title: "Valorização do estoque",
        description: "Estoque ao custo médio, por categoria",
        file_name: "valorizacao-do-estoque",
        access: Access::WithCost("reports.stock"),
        landscape: false,
        columns: &[
            col("sku", "SKU"),
            col("name", "Produto"),
            col("unit", "Un."),
            typed("quantity", "Quantidade", Type::Quantity),
            typed("averageCost", "Custo médio", Type::Money),
            money("total", "Total"),
        ],
        params: &[
            Param::of("warehouseId", "Depósito", Kind::Uuid),
            Param::of("categoryId", "Categoria", Kind::Uuid),
        ],
        group: Some("Categoria"),
        query: &StockValuation,
    },
    Report {
        id: "stock-movements",
        title: "Movimentação de estoque (kardex)",
        description: "Saldo inicial, movimentos e saldo final",
        file_name: "movimentacao-de-estoque",
        access: Access::Permission("reports.stock"),
        landscape: true,
        columns: &[
            typed("occurredAt", "Data", Type::DateTime),
            col("reason", "Motivo"),
            col("document", "Documento"),
            col("notes", "Observação"),
            typed("in", "Entrada", Type::Quantity),
            typed("out", "Saída", Type::Quantity),
            typed("balance", "Saldo", Type::Quantity),
            typed("averageCost", "Custo médio", Type::Money),
        ],
        params: &[
            Param::of("productId", "Produto", Kind::Uuid),
            Param::of("warehouseId", "Depósito", Kind::Uuid),
            Param::need("dateFrom", "De", Kind::Date),
            Param::need("dateTo", "Até", Kind::Date),
            Param::enumerated("reason", "Motivo", false, "stockMovementReason"),
        ],
        group: Some("Produto · depósito"),
        query: &StockMovements,
    },
    Report {
        id: "low-stock",
        title: "Estoque baixo",
        description: "Abaixo do mínimo, com sugestão de compra",
        file_name: "estoque-baixo",
        access: Access::Permission("reports.stock"),
        landscape: false,
        columns: &[
            col("sku", "SKU"),
            col("name", "Produto"),
            col("unit", "Un."),
            typed("available", "Disponível", Type::Quantity),
            typed("minStock", "Mínimo", Type::Quantity),
            typed("maxStock", "Máximo", Type::Quantity),
            typed("suggestion", "Comprar", Type::Quantity),
        ],
        params: &[Param::of("warehouseId", "Depósito", Kind::Uuid)],
        group: None,
        query: &LowStock,
    },
    Report {
        id: "inventory-count-sheet",
        title: "Folha de contagem",
        description: "Itens do inventário para a contagem manual",
        file_name: "folha-de-contagem",
        access: Access::Permission("stock.inventory"),
        landscape: false,
        columns: &[
            col("sku", "SKU"),
            col("barcode", "Código de barras"),
            col("name", "Produto"),
            col("unit", "Un."),
            col("location", "Localização"),
            col("counted", "Contado"),
        ],
        params: &[Param::need("countId", "Inventário", Kind::Uuid)],
        group: None,
        query: &CountSheet,
    },
    Report {
        id: "abc-curve",
        title: "Curva ABC",
        description: "Produtos por faturamento, quantidade ou margem, nas classes A, B e C",
        file_name: "curva-abc",
        access: Access::Permission("reports.sales"),
        landscape: true,
        columns: &[
            typed("rank", "#", Type::Integer),
            col("sku", "SKU"),
            col("name", "Produto"),
            summed("quantity", "Quantidade", Type::Quantity),
            money("revenue", "Faturamento"),
            money("margin", "Margem"),
            typed("percent", "%", Type::Percent),
            typed("cumulative", "% acumulado", Type::Percent),
            col("abcClass", "Classe"),
        ],
        params: &[
            Param::need("dateFrom", "De", Kind::Date),
            Param::need("dateTo", "Até", Kind::Date),
            Param::choice(
                "criterion",
                "Critério",
                "revenue",
                &["revenue", "quantity", "margin"],
            ),
            Param::of("storeId", "Loja", Kind::Uuid),
            Param::of("categoryId", "Categoria", Kind::Uuid),
            Param::number("thresholdA", "Limite A (%)", "80"),
            Param::number("thresholdB", "Limite B (%)", "95"),
            Param::flag("includeZero", "Incluir sem venda", false),
        ],
        group: None,
        query: &AbcCurve,
    },
    Report {
        id: "sales",
        title: "Vendas",
        description: "Vendas concluídas agregadas por dia, produto, vendedor e outros",
        file_name: "vendas",
        access: Access::Permission("reports.sales"),
        landscape: true,
        columns: &[
            col("label", "Descrição"),
            summed("count", "Vendas", Type::Integer),
            typed("quantity", "Quantidade", Type::Quantity),
            money("total", "Total"),
            money("cost", "Custo"),
            money("margin", "Margem"),
            typed("marginPercent", "Margem %", Type::Percent),
        ],
        params: &[
            Param::need("dateFrom", "De", Kind::Date),
            Param::need("dateTo", "Até", Kind::Date),
            Param::choice(
                "groupBy",
                "Agrupar por",
                "day",
                &[
                    "day",
                    "product",
                    "category",
                    "seller",
                    "customer",
                    "payment_method",
                ],
            ),
            Param::of("storeId", "Loja", Kind::Uuid),
        ],
        group: None,
        query: &Sales,
    },
    Report {
        id: "sales-orders",
        title: "Vendas detalhadas",
        description: "Cada venda com cliente, vendedor e pagamentos",
        file_name: "vendas-detalhadas",
        access: Access::Permission("reports.sales"),
        landscape: true,
        columns: &[
            col("code", "Número"),
            typed("issueDate", "Data", Type::Date),
            col("customer", "Cliente"),
            col("seller", "Vendedor"),
            col("status", "Situação"),
            col("methods", "Pagamento"),
            money("discount", "Desconto"),
            money("total", "Total"),
        ],
        params: &[
            Param::need("dateFrom", "De", Kind::Date),
            Param::need("dateTo", "Até", Kind::Date),
            Param::enumerated("status", "Situação", false, "salesOrderStatus"),
            Param::of("sellerId", "Vendedor", Kind::Uuid),
            Param::of("customerId", "Cliente", Kind::Uuid),
            Param::of("storeId", "Loja", Kind::Uuid),
        ],
        group: None,
        query: &SalesOrders,
    },
    Report {
        id: "commissions",
        title: "Comissões",
        description: "Comissões de vendedores e técnicos no período",
        file_name: "comissoes",
        access: Access::Permission("reports.sales"),
        landscape: false,
        columns: &[
            col("person", "Nome"),
            col("role", "Função"),
            summed("documents", "Documentos", Type::Integer),
            money("base", "Base"),
            typed("percent", "% médio", Type::Percent),
            money("commission", "Comissão"),
        ],
        params: &[
            Param::need("dateFrom", "De", Kind::Date),
            Param::need("dateTo", "Até", Kind::Date),
            Param::of("userId", "Vendedor ou técnico", Kind::Uuid),
        ],
        group: None,
        query: &Commissions,
    },
    Report {
        id: "service-orders",
        title: "Ordens de serviço",
        description: "OS por situação, tempo médio e faturamento",
        file_name: "ordens-de-servico",
        access: Access::Permission("reports.sales"),
        landscape: false,
        columns: &[
            col("status", "Situação"),
            summed("count", "Quantidade", Type::Integer),
            money("total", "Valor"),
        ],
        params: &[
            Param::need("dateFrom", "De", Kind::Date),
            Param::need("dateTo", "Até", Kind::Date),
            Param::of("technicianId", "Técnico", Kind::Uuid),
        ],
        group: None,
        query: &ServiceOrders,
    },
    Report {
        id: "financial-titles",
        title: "Contas a pagar e receber",
        description: "Parcelas por vencimento, com totais por situação",
        file_name: "contas",
        access: Access::Permission("reports.financial"),
        landscape: true,
        columns: &[
            typed("dueDate", "Vencimento", Type::Date),
            col("partner", "Parceiro"),
            col("code", "Título"),
            col("document", "Documento"),
            col("description", "Descrição"),
            money("amount", "Valor"),
            money("paid", "Pago"),
            money("remaining", "Saldo"),
        ],
        params: &[
            Param::list("kind", "Tipo", true, &["receivable", "payable"]),
            Param::need("dateFrom", "De", Kind::Date),
            Param::need("dateTo", "Até", Kind::Date),
            Param::list(
                "status",
                "Situação",
                false,
                &["open", "partial", "paid", "cancelled"],
            ),
            Param::of("partnerId", "Parceiro", Kind::Uuid),
        ],
        group: Some("Situação"),
        query: &FinancialTitles,
    },
    Report {
        id: "cash-flow",
        title: "Fluxo de caixa",
        description: "Entradas, saídas e saldo por dia",
        file_name: "fluxo-de-caixa",
        access: Access::Permission("reports.financial"),
        landscape: false,
        columns: &[
            typed("date", "Data", Type::Date),
            money("inflow", "Entradas"),
            money("outflow", "Saídas"),
            money("net", "Resultado"),
            typed("balance", "Saldo", Type::Money),
        ],
        params: &[
            Param::need("dateFrom", "De", Kind::Date),
            Param::need("dateTo", "Até", Kind::Date),
            Param::of("accountId", "Conta", Kind::Uuid),
            Param::choice("mode", "Modo", "realized", &["realized", "projected"]),
        ],
        group: None,
        query: &CashFlow,
    },
    Report {
        id: "dre",
        title: "DRE simplificado",
        description: "Demonstração do resultado por competência",
        file_name: "dre",
        access: Access::Permission("reports.financial"),
        landscape: false,
        columns: &[
            col("line", "Conta"),
            typed("amount", "Valor", Type::Money),
            typed("percent", "% da receita", Type::Percent),
        ],
        params: &[
            Param::of("month", "Mês", Kind::Month),
            Param::of("dateFrom", "De", Kind::Date),
            Param::of("dateTo", "Até", Kind::Date),
        ],
        group: None,
        query: &Dre,
    },
    Report {
        id: "aging",
        title: "Vencidos por faixa",
        description: "Saldo vencido por parceiro, por dias de atraso",
        file_name: "vencidos-por-faixa",
        access: Access::Permission("reports.financial"),
        landscape: false,
        columns: &[
            col("partner", "Parceiro"),
            money("days30", "1–30 dias"),
            money("days60", "31–60 dias"),
            money("days90", "61–90 dias"),
            money("over90", "Mais de 90"),
            money("total", "Total"),
        ],
        params: &[Param::list(
            "kind",
            "Tipo",
            true,
            &["receivable", "payable"],
        )],
        group: None,
        query: &Aging,
    },
    Report {
        id: "cash-session",
        title: "Fechamento de caixa",
        description: "Vendas por forma de pagamento e conferência do dinheiro",
        file_name: "fechamento-de-caixa",
        access: Access::CashSession,
        landscape: false,
        columns: &[
            col("method", "Forma de pagamento"),
            money("amount", "Valor"),
        ],
        params: &[Param::need("sessionId", "Sessão de caixa", Kind::Uuid)],
        group: None,
        query: &CashSession,
    },
];

fn columns(id: &str) -> &'static [Column] {
    REPORTS
        .iter()
        .find(|r| r.id == id)
        .map_or(&[], |r| r.columns)
}

fn label(name: &str, value: Option<&str>) -> Option<String> {
    value.map(|v| enums::label(name, v).to_string())
}

// The category of the parameter and its subcategories
async fn categories(context: &mut Context<'_>) -> ApiResult<Option<Vec<Uuid>>> {
    match context.uuid("categoryId") {
        Some(id) => Ok(Some(context.with_subcategories(id).await?)),
        None => Ok(None),
    }
}

/// Completed in the period, in the store; without sales.view_all, only the user's own sales
async fn completed_sales(context: &Context<'_>, sql: &mut Sql) -> ApiResult<()> {
    let seller = if context.can(SALES_VIEW_ALL).await? {
        None
    } else {
        Some(context.user_id())
    };
    sql.and("o.completed_at >= ?", Some(context.start()))
        .and("o.completed_at < ?", Some(context.end()))
        .and("o.store_id = ?", context.uuid("storeId"))
        .and("o.seller_id = ?", seller);
    Ok(())
}

/// Price list: the products by category with the price in force; with withStock, what is
/// available in the store; with withCost (products.view_cost), the average cost and the
/// margin over the price
struct PriceList;

#[async_trait]
impl Query for PriceList {
    async fn run(&self, context: &mut Context<'_>) -> ApiResult<Data> {
        let category = context.name_of("product_category", "categoryId").await?;
        context.filter("Categoria", category);
        let brand = context.name_of("brand", "brandId").await?;
        context.filter("Marca", brand);
        let store = context.name_of("store", "storeId").await?;
        let with_stock = context.flag("withStock");
        let with_cost = context.flag("withCost") && context.can(VIEW_COST).await?;
        if with_stock {
            context.filter("Estoque", Some(store.unwrap_or("todas as lojas".into())));
        }
        let kind = context.string("kind").unwrap_or("all").to_string();
        if kind != "all" {
            let shown = if kind == "service" {
                "serviços"
            } else {
                "produtos"
            };
            context.filter("Tipo", Some(shown));
        }
        let mut sql = Sql::new(
            "select c.name, p.sku, p.barcode, p.name, u.code, p.sale_price,
             case when p.promo_price is not null and (p.promo_starts_at is null or p.promo_starts_at <= now())
                  and (p.promo_ends_at is null or p.promo_ends_at > now()) then p.promo_price else p.sale_price end,
             p.kind, p.average_cost, p.id
             from product p left join product_category c on c.id = p.category_id left join unit u on u.id = p.unit_id
             where p.tenant_id = $1",
        );
        sql.and("p.category_id = any(?)", categories(context).await?)
            .and("p.brand_id = ?", context.uuid("brandId"))
            .and("p.kind = ?", (kind != "all").then_some(kind.as_str()))
            .when(context.flag("activeOnly"), "p.active");
        let order = if context.string("orderBy") == Some("sku") {
            "p.sku"
        } else {
            "p.name"
        };
        sql.push(&format!(
            " order by c.name is null, c.name collate \"C\", {order} collate \"C\""
        ));
        let found = context.rows(&sql).await?;
        let available = if with_stock {
            let store = context.uuid("storeId");
            available(context, store).await?
        } else {
            HashMap::new()
        };
        let mut rows = vec![];
        for each in found {
            let (sale, price) = (each[5].decimal(), each[6].decimal());
            let mut row = row![
                "group" => each[0].string().unwrap_or("Sem categoria".into()),
                "sku" => each[1].clone(), "barcode" => each[2].clone(), "name" => each[3].clone(),
                "unit" => each[4].clone(), "salePrice" => sale,
                "promoPrice" => (price != sale).then_some(price),
            ];
            if with_stock {
                let id = each[9].uuid().unwrap_or_default();
                let value = if each[7].text() == Some("service") {
                    Cell::Null
                } else {
                    Cell::Decimal(available.get(&id).copied().unwrap_or_default())
                };
                row.set("available", value);
            }
            if with_cost {
                let cost = each[8].number();
                row.set("cost", cost);
                let margin = (!price.is_zero()).then(|| {
                    scale(
                        (price - cost.unwrap_or_default()) * Decimal::from(100) / price,
                        2,
                    )
                });
                row.set("margin", margin);
            }
            rows.push(row);
        }
        let mut hidden = vec![];
        if !with_stock {
            hidden.push("available");
        }
        if !with_cost {
            hidden.extend(["cost", "margin"]);
        }
        Ok(Data::new(without(columns("price-list"), &hidden), rows))
    }
}

// Physical less reserved, in the warehouses of the store (or all)
async fn available(
    context: &mut Context<'_>,
    store: Option<Uuid>,
) -> ApiResult<HashMap<Uuid, Decimal>> {
    let mut sql = Sql::new(
        "select b.product_id, sum(b.quantity - b.reserved_quantity) from stock_balance b
         join warehouse w on w.id = b.warehouse_id where b.tenant_id = $1",
    );
    sql.and("w.store_id = ?", store)
        .push(" group by b.product_id");
    Ok(context
        .rows(&sql)
        .await?
        .iter()
        .filter_map(|r| Some((r[0].uuid()?, r[1].decimal())))
        .collect())
}

/// Stock position: by product and warehouse, the physical, reserved and available
/// quantities against the minimum
struct StockPosition;

#[async_trait]
impl Query for StockPosition {
    async fn run(&self, context: &mut Context<'_>) -> ApiResult<Data> {
        let warehouse = context.name_of("warehouse", "warehouseId").await?;
        context.filter("Depósito", warehouse);
        let category = context.name_of("product_category", "categoryId").await?;
        context.filter("Categoria", category);
        if context.flag("belowMin") {
            context.filter("Situação", Some("abaixo do mínimo"));
        }
        let mut sql = Sql::new(
            "select p.sku, p.name, u.code, w.name, b.quantity, b.reserved_quantity, p.min_stock, p.location
             from stock_balance b join product p on p.id = b.product_id join warehouse w on w.id = b.warehouse_id
             left join unit u on u.id = p.unit_id where b.tenant_id = $1",
        );
        sql.and("b.warehouse_id = ?", context.uuid("warehouseId"))
            .and("p.category_id = any(?)", categories(context).await?)
            .when(context.flag("nonZero"), "b.quantity <> 0")
            .when(
                context.flag("belowMin"),
                "p.min_stock > 0 and b.quantity - b.reserved_quantity < p.min_stock",
            )
            .push(" order by p.name, w.name");
        let rows = context
            .rows(&sql)
            .await?
            .into_iter()
            .map(|each| {
                let (quantity, reserved) = (each[4].decimal(), each[5].decimal());
                row![
                    "sku" => each[0].clone(), "name" => each[1].clone(), "unit" => each[2].clone(),
                    "warehouse" => each[3].clone(), "quantity" => quantity, "reserved" => reserved,
                    "available" => quantity - reserved, "minStock" => each[6].clone(),
                    "location" => each[7].clone(),
                ]
            })
            .collect();
        Ok(Data::new(columns("stock-position").to_vec(), rows))
    }
}

/// Stock valuation: quantity × average cost by product, with subtotals by category and the
/// total. Being all cost, it needs products.view_cost too
struct StockValuation;

#[async_trait]
impl Query for StockValuation {
    async fn run(&self, context: &mut Context<'_>) -> ApiResult<Data> {
        let warehouse = context.name_of("warehouse", "warehouseId").await?;
        context.filter("Depósito", warehouse);
        let category = context.name_of("product_category", "categoryId").await?;
        context.filter("Categoria", category);
        // The cost of each warehouse's balance, so a product in two warehouses has their mean
        let mut sql = Sql::new(
            "select c.name, p.sku, p.name, u.code, sum(b.quantity), sum(b.quantity * b.average_cost)
             from stock_balance b join product p on p.id = b.product_id
             left join product_category c on c.id = p.category_id left join unit u on u.id = p.unit_id
             where b.tenant_id = $1 and b.quantity > 0",
        );
        sql.and("b.warehouse_id = ?", context.uuid("warehouseId"))
            .and("p.category_id = any(?)", categories(context).await?)
            .push(
                " group by c.name, p.id, p.sku, p.name, u.code order by c.name nulls last, p.name",
            );
        let rows = context
            .rows(&sql)
            .await?
            .into_iter()
            .map(|each| {
                let quantity = each[4].decimal();
                let total = scale(each[5].decimal(), 2);
                row![
                    "group" => each[0].string().unwrap_or("Sem categoria".into()),
                    "sku" => each[1].clone(), "name" => each[2].clone(), "unit" => each[3].clone(),
                    "quantity" => quantity, "averageCost" => scale(total / quantity, 4), "total" => total,
                ]
            })
            .collect();
        Ok(Data::new(columns("stock-valuation").to_vec(), rows))
    }
}

/// Stock movements, the kardex: by product and warehouse, the balance before the period,
/// each movement with its document and the balance after it, and the balance at the end
struct StockMovements;

// The table of each source type, for the code of its document
const DOCUMENTS: [&str; 5] = [
    "sales_order",
    "purchase_receipt",
    "service_order",
    "stock_transfer",
    "inventory_count",
];

#[async_trait]
impl Query for StockMovements {
    async fn run(&self, context: &mut Context<'_>) -> ApiResult<Data> {
        let product = context.name_of("product", "productId").await?;
        context.filter("Produto", product);
        let warehouse = context.name_of("warehouse", "warehouseId").await?;
        context.filter("Depósito", warehouse);
        let reason = label("stockMovementReason", context.string("reason"));
        context.filter("Motivo", reason);
        let cost = context.can(VIEW_COST).await?;
        // 0 product, 1 warehouse, 2 direction, 3 reason, 4 quantity, 5 balance, 6 cost,
        // 7 source type, 8 source, 9 notes, 10 at, 11-13 names
        let mut sql = Sql::new(
            "select m.product_id, m.warehouse_id, m.direction, m.reason, m.quantity, m.balance_after,
             m.average_cost_after, m.source_type, m.source_id, m.notes, m.occurred_at, p.sku, p.name, w.name
             from stock_movement m join product p on p.id = m.product_id join warehouse w on w.id = m.warehouse_id
             where m.tenant_id = $1",
        );
        sql.and("m.product_id = ?", context.uuid("productId"))
            .and("m.warehouse_id = ?", context.uuid("warehouseId"))
            .and("m.reason = ?", context.string("reason"))
            .and("m.occurred_at >= ?", Some(context.start()))
            .and("m.occurred_at < ?", Some(context.end()))
            .push(" order by p.name, w.name, m.occurred_at, m.id");
        let found = context.rows(&sql).await?;
        let mut documents = HashMap::new();
        for table in DOCUMENTS {
            let ids: HashSet<Uuid> = found
                .iter()
                .filter(|f| f[7].text() == Some(table))
                .filter_map(|f| f[8].uuid())
                .collect();
            if ids.is_empty() {
                continue;
            }
            let mut codes = Sql::new(format!(
                "select id, code from {table} where tenant_id = $1 and id = any("
            ));
            codes.value(ids.into_iter().collect::<Vec<_>>()).push(")");
            for row in context.rows(&codes).await? {
                if let (Some(id), Some(code)) = (row[0].uuid(), row[1].string()) {
                    documents.insert(format!("{table}/{id}"), code);
                }
            }
        }
        let mut before = Sql::new(
            "select distinct on (product_id, warehouse_id) product_id, warehouse_id, balance_after
             from stock_movement where tenant_id = $1",
        );
        before
            .and("occurred_at < ?", Some(context.start()))
            .and("product_id = ?", context.uuid("productId"))
            .and("warehouse_id = ?", context.uuid("warehouseId"))
            .push(" order by product_id, warehouse_id, occurred_at desc, id desc");
        let opening: HashMap<String, Decimal> = context
            .rows(&before)
            .await?
            .iter()
            .map(|r| {
                let key = format!("{}/{}", text(&r[0]), text(&r[1]));
                (key, r[2].decimal())
            })
            .collect();
        let mut rows = vec![];
        let mut current: Option<String> = None;
        let mut last: Option<Row> = None;
        for each in found {
            let key = format!("{}/{}", text(&each[0]), text(&each[1]));
            let group = format!(
                "{} — {} · {}",
                text(&each[11]),
                text(&each[12]),
                text(&each[13])
            );
            if current.as_deref() != Some(group.as_str()) {
                closing(&mut rows, last.take());
                current = Some(group.clone());
                let balance = opening.get(&key).copied().unwrap_or_default();
                rows.push(row!["group" => group.clone(), "reason" => "Saldo inicial", "balance" => balance]);
            }
            let input = each[2].text() == Some("in");
            let document = format!("{}/{}", text(&each[7]), text(&each[8]));
            let reason = label("stockMovementReason", each[3].text());
            let mut row = row![
                "group" => group, "occurredAt" => each[10].clone(), "reason" => reason,
                "document" => documents.get(&document).cloned(), "notes" => each[9].clone(),
                "in" => if input { each[4].clone() } else { Cell::Null },
                "out" => if input { Cell::Null } else { each[4].clone() },
                "balance" => each[5].clone(),
            ];
            if cost {
                row.set("averageCost", each[6].clone());
            }
            if let Some(previous) = last.replace(row) {
                rows.push(previous);
            }
        }
        closing(&mut rows, last);
        let columns = if cost {
            columns("stock-movements").to_vec()
        } else {
            without(columns("stock-movements"), &["averageCost"])
        };
        Ok(Data::new(columns, rows))
    }
}

// The last movement of a group, then its final balance
fn closing(rows: &mut Vec<Row>, last: Option<Row>) {
    if let Some(last) = last {
        let closing = row![
            "group" => last.get("group").clone(), "reason" => "Saldo final",
            "balance" => last.get("balance").clone(),
        ];
        rows.push(last);
        rows.push(closing);
    }
}

/// Low stock: the products whose available quantity is below the minimum, with the
/// suggested purchase up to the maximum (or the minimum, without one)
struct LowStock;

#[async_trait]
impl Query for LowStock {
    async fn run(&self, context: &mut Context<'_>) -> ApiResult<Data> {
        let warehouse = context.name_of("warehouse", "warehouseId").await?;
        context.filter("Depósito", warehouse);
        // Products without a balance have nothing available
        let mut sql = Sql::new(
            "select p.sku, p.name, u.code, p.min_stock, p.max_stock, coalesce((select sum(b.quantity - b.reserved_quantity)
             from stock_balance b where b.tenant_id = $1 and b.product_id = p.id",
        );
        sql.and("b.warehouse_id = ?", context.uuid("warehouseId")).push(
            "), 0) from product p left join unit u on u.id = p.unit_id where p.tenant_id = $1 and p.active
             and p.controls_stock and p.kind = 'product' and p.min_stock > 0 order by p.name",
        );
        let mut rows = vec![];
        for each in context.rows(&sql).await? {
            let (min, available) = (each[3].decimal(), each[5].decimal());
            if available >= min {
                continue;
            }
            let target = each[4].number().unwrap_or(min);
            rows.push(row![
                "sku" => each[0].clone(), "name" => each[1].clone(), "unit" => each[2].clone(),
                "available" => available, "minStock" => min, "maxStock" => each[4].clone(),
                "suggestion" => (target - available).max(Decimal::ZERO),
            ]);
        }
        Ok(Data::new(columns("low-stock").to_vec(), rows))
    }
}

/// Count sheet: the items of an inventory with a blank space for the quantity counted by
/// hand. The expected quantity is not printed, so the count is blind
struct CountSheet;

#[async_trait]
impl Query for CountSheet {
    async fn run(&self, context: &mut Context<'_>) -> ApiResult<Data> {
        let mut sql = Sql::new(
            "select c.id, c.code, w.name from inventory_count c left join warehouse w on w.id = c.warehouse_id
             where c.tenant_id = $1 and c.id = ",
        );
        sql.value(context.uuid("countId").unwrap_or_default());
        let count = context
            .rows(&sql)
            .await?
            .into_iter()
            .next()
            .ok_or_else(Problem::not_found)?;
        context.filter("Inventário", count[1].text());
        context.filter("Depósito", count[2].text());
        let mut items = Sql::new(
            "select p.sku, p.barcode, p.name, u.code, p.location from inventory_count_item i
             join product p on p.id = i.product_id left join unit u on u.id = p.unit_id
             where i.tenant_id = $1 and i.inventory_count_id = ",
        );
        items
            .value(count[0].uuid().unwrap_or_default())
            .push(" order by p.location nulls last, p.name");
        let rows = context
            .rows(&items)
            .await?
            .into_iter()
            .map(|each| {
                row![
                    "sku" => each[0].clone(), "barcode" => each[1].clone(), "name" => each[2].clone(),
                    "unit" => each[3].clone(), "location" => each[4].clone(), "counted" => "_______________",
                ]
            })
            .collect();
        Ok(Data::new(columns("inventory-count-sheet").to_vec(), rows))
    }
}

/// ABC curve (04 §12.3): the products of the completed sales of the period by the
/// criterion, each with its share and the accumulated one, classified A up to thresholdA,
/// B up to thresholdB and C after. The last product takes the rounding so the accumulated
/// closes at 100,00%
struct AbcCurve;

struct Sold {
    sku: Cell,
    name: Cell,
    quantity: Decimal,
    revenue: Decimal,
    margin: Decimal,
}

impl Sold {
    fn by(&self, criterion: &str) -> Decimal {
        match criterion {
            "quantity" => self.quantity,
            "margin" => self.margin,
            _ => self.revenue,
        }
    }
}

fn share(part: Decimal, whole: Decimal) -> String {
    let value = if whole.is_zero() {
        scale(Decimal::ZERO, 2)
    } else {
        scale(part * Decimal::from(100) / whole, 2)
    };
    format!("{}%", value.to_string().replace('.', ","))
}

#[async_trait]
impl Query for AbcCurve {
    async fn run(&self, context: &mut Context<'_>) -> ApiResult<Data> {
        let criterion = context.string("criterion").unwrap_or("revenue").to_string();
        let cost = context.can(VIEW_COST).await?;
        if criterion == "margin" && !cost {
            return Err(Problem::forbidden(
                "forbidden",
                "Permissão necessária: products.view_cost",
            )
            .into());
        }
        let (limit_a, limit_b) = (context.decimal("thresholdA"), context.decimal("thresholdB"));
        if limit_a <= Decimal::ZERO || limit_a > limit_b || limit_b > Decimal::from(100) {
            return Err(
                Problem::field("thresholdB", "Use 0 < thresholdA ≤ thresholdB ≤ 100.").into(),
            );
        }
        let shown = match criterion.as_str() {
            "quantity" => "quantidade",
            "margin" => "margem",
            _ => "faturamento",
        };
        context.filter("Critério", Some(shown));
        let store = context.name_of("store", "storeId").await?;
        context.filter("Loja", store);
        let category = context.name_of("product_category", "categoryId").await?;
        context.filter("Categoria", category);
        let classes = format!("A até {}%, B até {}%", plain(limit_a), plain(limit_b));
        context.filter("Classes", Some(classes));
        let categories = categories(context).await?;
        let mut sql = Sql::new(
            "select p.id, p.sku, p.name, sum(i.quantity), sum(i.total - i.apportioned_discount),
             sum(i.total - i.apportioned_discount - i.quantity * i.unit_cost) from sales_order o
             join sales_order_item i on i.sales_order_id = o.id join product p on p.id = i.product_id
             where o.tenant_id = $1 and o.status = 'completed'",
        );
        sql.and("o.store_id = ?", context.uuid("storeId"))
            .and("p.category_id = any(?)", categories.clone())
            .and("o.completed_at >= ?", Some(context.start()))
            .and("o.completed_at < ?", Some(context.end()))
            .push(" group by p.id, p.sku, p.name");
        let mut sold: Vec<Sold> = vec![];
        let mut seen = HashSet::new();
        for each in context.rows(&sql).await? {
            seen.insert(each[0].uuid());
            sold.push(Sold {
                sku: each[1].clone(),
                name: each[2].clone(),
                quantity: each[3].decimal(),
                revenue: each[4].decimal(),
                margin: scale(each[5].decimal(), 2),
            });
        }
        if context.flag("includeZero") {
            let mut products = Sql::new(
                "select p.id, p.sku, p.name from product p where p.tenant_id = $1 and p.active",
            );
            products.and("p.category_id = any(?)", categories);
            for each in context.rows(&products).await? {
                if seen.insert(each[0].uuid()) {
                    sold.push(Sold {
                        sku: each[1].clone(),
                        name: each[2].clone(),
                        quantity: Decimal::ZERO,
                        revenue: Decimal::ZERO,
                        margin: Decimal::ZERO,
                    });
                }
            }
        }
        sold.sort_by(|a, b| {
            b.by(&criterion)
                .cmp(&a.by(&criterion))
                .then(b.quantity.cmp(&a.quantity))
                .then_with(|| {
                    text(&a.name)
                        .to_lowercase()
                        .cmp(&text(&b.name).to_lowercase())
                })
        });
        let total: Decimal = sold.iter().map(|s| s.by(&criterion)).sum();
        let mut counts: BTreeMap<&str, (i64, Decimal)> = [
            ("A", (0, Decimal::ZERO)),
            ("B", (0, Decimal::ZERO)),
            ("C", (0, Decimal::ZERO)),
        ]
        .into();
        // The last product with a value takes the rounding (the ones without sale stay at zero)
        let mut last = sold.len().saturating_sub(1);
        while last > 0 && sold[last].by(&criterion).is_zero() {
            last -= 1;
        }
        let hundred = scale(Decimal::from(100), 2);
        let mut cumulative = Decimal::ZERO;
        let mut rows = vec![];
        for (i, each) in sold.iter().enumerate() {
            let value = each.by(&criterion);
            let percent = if total.is_zero() || i > last {
                scale(Decimal::ZERO, 2)
            } else if i == last {
                hundred - cumulative
            } else {
                scale(value * Decimal::from(100) / total, 2)
            };
            cumulative += percent;
            let abc = if value.is_zero() {
                "C"
            } else if i == 0 || cumulative <= limit_a {
                "A"
            } else if cumulative <= limit_b {
                "B"
            } else {
                "C"
            };
            let class = counts.get_mut(abc).expect("a class");
            class.0 += 1;
            class.1 += value;
            let mut row = row![
                "rank" => i as i64 + 1, "sku" => each.sku.clone(), "name" => each.name.clone(),
                "quantity" => each.quantity, "revenue" => each.revenue, "percent" => percent,
                "cumulative" => cumulative, "abcClass" => abc,
            ];
            if cost {
                row.set("margin", each.margin);
            }
            rows.push(row);
        }
        let mut notes = vec![];
        if !sold.is_empty() {
            for (abc, (count, value)) in &counts {
                let noun = if *count == 1 { "produto" } else { "produtos" };
                notes.push(format!(
                    "Classe {abc}: {count} {noun} ({} dos itens, {} do valor)",
                    share(Decimal::from(*count), Decimal::from(sold.len() as i64)),
                    share(*value, total)
                ));
            }
        }
        let columns = if cost {
            columns("abc-curve").to_vec()
        } else {
            without(columns("abc-curve"), &["margin"])
        };
        Ok(Data {
            columns,
            rows,
            notes,
        })
    }
}

/// Sales: the completed sales of the period aggregated by day, product, category, seller,
/// customer or payment method, with quantity, total, cost and margin. Without
/// sales.view_all, only the user's own sales
struct Sales;

struct Line {
    label: String,
    day: Option<NaiveDate>,
    count: i64,
    quantity: Option<Decimal>,
    total: Decimal,
    cost: Option<Decimal>,
}

#[async_trait]
impl Query for Sales {
    async fn run(&self, context: &mut Context<'_>) -> ApiResult<Data> {
        let group_by = context.string("groupBy").unwrap_or("day").to_string();
        let (shown, title) = match group_by.as_str() {
            "product" => ("produto", "Produto"),
            "category" => ("categoria", "Categoria"),
            "seller" => ("vendedor", "Vendedor"),
            "customer" => ("cliente", "Cliente"),
            "payment_method" => ("forma de pagamento", "Forma de pagamento"),
            _ => ("dia", "Dia"),
        };
        context.filter("Agrupamento", Some(shown));
        let store = context.name_of("store", "storeId").await?;
        context.filter("Loja", store);
        let cost = context.can(VIEW_COST).await? && group_by != "payment_method";
        let mut lines: Vec<Line> = vec![];
        match group_by.as_str() {
            "product" | "category" => {
                let key = if group_by == "product" {
                    "p.id, p.sku || ' — ' || p.name"
                } else {
                    "c.id, coalesce(c.name, 'Sem categoria')"
                };
                let mut sql = Sql::new(format!(
                    "select {key}, count(distinct o.id), sum(i.quantity), sum(i.total - i.apportioned_discount),
                     sum(i.quantity * i.unit_cost) from sales_order o join sales_order_item i on i.sales_order_id = o.id
                     join product p on p.id = i.product_id left join product_category c on c.id = p.category_id
                     where o.tenant_id = $1 and o.status = 'completed'"
                ));
                completed_sales(context, &mut sql).await?;
                sql.push(&format!(" group by {key}"));
                for each in context.rows(&sql).await? {
                    lines.push(Line {
                        label: text(&each[1]),
                        day: None,
                        count: each[2].int(),
                        quantity: Some(each[3].decimal()),
                        total: each[4].decimal(),
                        cost: Some(scale(each[5].decimal(), 2)),
                    });
                }
            }
            "payment_method" => {
                let mut sql = Sql::new(
                    "select m.id, m.name, count(distinct o.id), sum(pay.amount) from sales_order o
                     join sales_order_payment pay on pay.sales_order_id = o.id
                     join payment_method m on m.id = pay.payment_method_id
                     where o.tenant_id = $1 and o.status = 'completed'",
                );
                completed_sales(context, &mut sql).await?;
                sql.push(" group by m.id, m.name");
                for each in context.rows(&sql).await? {
                    lines.push(Line {
                        label: text(&each[1]),
                        day: None,
                        count: each[2].int(),
                        quantity: None,
                        total: each[3].decimal(),
                        cost: None,
                    });
                }
            }
            _ => {
                let mut sql = Sql::new(
                    "select o.completed_at, o.seller_id, o.customer_name, o.total, o.total_cost
                     from sales_order o where o.tenant_id = $1 and o.status = 'completed'",
                );
                completed_sales(context, &mut sql).await?;
                let mut index: HashMap<String, usize> = HashMap::new();
                for each in context.rows(&sql).await? {
                    let day = ids::local(each[0].instant().unwrap_or_default()).date();
                    let key = match group_by.as_str() {
                        "seller" => text(&each[1]),
                        "customer" => text(&each[2]),
                        _ => day.to_string(),
                    };
                    let i = match index.get(&key) {
                        Some(i) => *i,
                        None => {
                            let label = match group_by.as_str() {
                                "seller" => match each[1].uuid() {
                                    Some(id) => {
                                        context.user_name(Some(id)).await?.unwrap_or_default()
                                    }
                                    None => "Sem vendedor".to_string(),
                                },
                                "customer" => each[2].string().unwrap_or("Consumidor final".into()),
                                _ => dmy(day),
                            };
                            lines.push(Line {
                                label,
                                day: Some(day),
                                count: 0,
                                quantity: None,
                                total: Decimal::ZERO,
                                cost: None,
                            });
                            index.insert(key, lines.len() - 1);
                            lines.len() - 1
                        }
                    };
                    let line = &mut lines[i];
                    line.count += 1;
                    line.total += each[3].decimal();
                    line.cost = Some(line.cost.unwrap_or_default() + each[4].decimal());
                }
            }
        }
        if group_by == "day" {
            lines.sort_by_key(|l| l.day);
        } else {
            lines.sort_by_key(|l| std::cmp::Reverse(l.total));
        }
        let rows = lines
            .into_iter()
            .map(|line| {
                let mut row = row![
                    "label" => line.label, "count" => line.count, "quantity" => line.quantity,
                    "total" => line.total,
                ];
                if cost && let Some(spent) = line.cost {
                    let margin = line.total - spent;
                    row.set("cost", spent);
                    row.set("margin", margin);
                    let percent = (!line.total.is_zero())
                        .then(|| scale(margin * Decimal::from(100) / line.total, 2));
                    row.set("marginPercent", percent);
                }
                row
            })
            .collect();
        let mut columns = if cost {
            columns("sales").to_vec()
        } else {
            without(columns("sales"), &["cost", "margin", "marginPercent"])
        };
        columns[0] = col("label", title);
        Ok(Data::new(columns, rows))
    }
}

/// Detailed sales: each sale issued in the period with its customer, seller, payment
/// methods, discount and total. Without sales.view_all, only the user's own sales
struct SalesOrders;

#[async_trait]
impl Query for SalesOrders {
    async fn run(&self, context: &mut Context<'_>) -> ApiResult<Data> {
        let status = label("salesOrderStatus", context.string("status"));
        context.filter("Situação", status);
        let seller = context.user_name(context.uuid("sellerId")).await?;
        context.filter("Vendedor", seller);
        let customer = context.name_of("partner", "customerId").await?;
        context.filter("Cliente", customer);
        let store = context.name_of("store", "storeId").await?;
        context.filter("Loja", store);
        let seller = if context.can(SALES_VIEW_ALL).await? {
            context.uuid("sellerId")
        } else {
            Some(context.user_id())
        };
        let mut sql = Sql::new(
            "select o.id, o.code, o.issue_date, o.customer_name, o.seller_id, o.status, o.discount_amount, o.total
             from sales_order o where o.tenant_id = $1",
        );
        sql.and("o.issue_date >= ?", context.date("dateFrom"))
            .and("o.issue_date <= ?", context.date("dateTo"))
            .and("o.status = ?", context.string("status"))
            .and("o.seller_id = ?", seller)
            .and("o.customer_id = ?", context.uuid("customerId"))
            .and("o.store_id = ?", context.uuid("storeId"))
            .push(" order by o.issue_date, o.number");
        let orders = context.rows(&sql).await?;
        let mut methods: HashMap<Uuid, Vec<String>> = HashMap::new();
        if !orders.is_empty() {
            let mut payments = Sql::new(
                "select p.sales_order_id, m.name from sales_order_payment p join payment_method m
                 on m.id = p.payment_method_id where p.tenant_id = $1 and p.sales_order_id = any(",
            );
            let ids: Vec<Uuid> = orders.iter().filter_map(|o| o[0].uuid()).collect();
            payments.value(ids).push(") order by m.sort_order");
            for row in context.rows(&payments).await? {
                let (Some(order), Some(name)) = (row[0].uuid(), row[1].string()) else {
                    continue;
                };
                let list = methods.entry(order).or_default();
                if !list.contains(&name) {
                    list.push(name);
                }
            }
        }
        let mut rows = vec![];
        for order in orders {
            let seller = context.user_name(order[4].uuid()).await?;
            let methods = order[0]
                .uuid()
                .and_then(|id| methods.get(&id))
                .map_or(String::new(), |m| m.join(", "));
            rows.push(row![
                "code" => order[1].clone(), "issueDate" => order[2].clone(),
                "customer" => order[3].string().unwrap_or("Consumidor final".into()),
                "seller" => seller, "status" => label("salesOrderStatus", order[5].text()),
                "methods" => methods, "discount" => order[6].clone(), "total" => order[7].clone(),
            ]);
        }
        Ok(Data::new(columns("sales-orders").to_vec(), rows))
    }
}

/// Commissions: of the sellers, over the net items of their completed sales (the item's
/// percentage, or the member's when the item has none); of the technicians, over the
/// service items of the orders delivered, with the member's percentage. Without
/// sales.view_all, only the user's own
struct Commissions;

struct Earned {
    person: String,
    role: &'static str,
    documents: HashSet<Uuid>,
    base: Decimal,
    commission: Decimal,
}

impl Earned {
    fn add(&mut self, document: Option<Uuid>, amount: Decimal, percent: Decimal) {
        self.documents.extend(document);
        self.base += amount;
        self.commission += scale(amount * percent / Decimal::from(100), 6);
    }
}

async fn earned<'a>(
    context: &mut Context<'_>,
    lines: &'a mut Vec<Earned>,
    index: &mut HashMap<String, usize>,
    role: &'static str,
    user: Uuid,
) -> ApiResult<&'a mut Earned> {
    let key = format!("{role}/{user}");
    let i = match index.get(&key) {
        Some(i) => *i,
        None => {
            let person = context.user_name(Some(user)).await?.unwrap_or_default();
            lines.push(Earned {
                person,
                role,
                documents: HashSet::new(),
                base: Decimal::ZERO,
                commission: Decimal::ZERO,
            });
            index.insert(key, lines.len() - 1);
            lines.len() - 1
        }
    };
    Ok(&mut lines[i])
}

#[async_trait]
impl Query for Commissions {
    async fn run(&self, context: &mut Context<'_>) -> ApiResult<Data> {
        let person = if context.can(SALES_VIEW_ALL).await? {
            context.uuid("userId")
        } else {
            Some(context.user_id())
        };
        let name = context.user_name(context.uuid("userId")).await?;
        context.filter("Pessoa", name);
        let percents: HashMap<Uuid, Decimal> = context
            .rows(&Sql::new(
                "select user_id, commission_percent from membership where tenant_id = $1",
            ))
            .await?
            .iter()
            .filter_map(|r| Some((r[0].uuid()?, r[1].decimal())))
            .collect();
        let (mut lines, mut index) = (vec![], HashMap::new());
        let mut sales = Sql::new(
            "select o.seller_id, o.id, i.total - i.apportioned_discount, i.commission_percent
             from sales_order o join sales_order_item i on i.sales_order_id = o.id
             where o.tenant_id = $1 and o.status = 'completed' and o.seller_id is not null",
        );
        sales
            .and("o.completed_at >= ?", Some(context.start()))
            .and("o.completed_at < ?", Some(context.end()))
            .and("o.seller_id = ?", person);
        for each in context.rows(&sales).await? {
            let seller = each[0].uuid().unwrap_or_default();
            let percent = match each[3].number() {
                Some(own) if own > Decimal::ZERO => own,
                _ => percents.get(&seller).copied().unwrap_or_default(),
            };
            earned(context, &mut lines, &mut index, "Vendedor", seller)
                .await?
                .add(each[1].uuid(), each[2].decimal(), percent);
        }
        let mut services = Sql::new(
            "select coalesce(i.technician_id, o.technician_id), o.id, i.total from service_order o
             join service_order_item i on i.service_order_id = o.id where o.tenant_id = $1
             and o.status = 'delivered' and i.kind = 'service' and coalesce(i.technician_id, o.technician_id) is not null",
        );
        services
            .and("o.delivered_at >= ?", Some(context.start()))
            .and("o.delivered_at < ?", Some(context.end()))
            .and("coalesce(i.technician_id, o.technician_id) = ?", person);
        for each in context.rows(&services).await? {
            let technician = each[0].uuid().unwrap_or_default();
            let percent = percents.get(&technician).copied().unwrap_or_default();
            earned(context, &mut lines, &mut index, "Técnico", technician)
                .await?
                .add(each[1].uuid(), each[2].decimal(), percent);
        }
        lines.sort_by(|a, b| a.person.cmp(&b.person).then(a.role.cmp(b.role)));
        let rows = lines
            .into_iter()
            .map(|line| {
                let commission = scale(line.commission, 2);
                let percent = (!line.base.is_zero())
                    .then(|| scale(commission * Decimal::from(100) / line.base, 2));
                row![
                    "person" => line.person, "role" => line.role,
                    "documents" => line.documents.len() as i64, "base" => line.base,
                    "percent" => percent, "commission" => commission,
                ]
            })
            .collect();
        Ok(Data::new(columns("commissions").to_vec(), rows))
    }
}

/// Service orders: the orders opened in the period by status, with their totals; the mean
/// time from opening to completion and the revenue of the delivered ones. Without
/// service_orders.view_all, only the technician's own orders
struct ServiceOrders;

fn duration(seconds: i64) -> String {
    let hours = seconds / 3600;
    if hours >= 24 {
        format!("{} d {} h", hours / 24, hours % 24)
    } else {
        format!("{hours} h {} min", (seconds % 3600) / 60)
    }
}

#[async_trait]
impl Query for ServiceOrders {
    async fn run(&self, context: &mut Context<'_>) -> ApiResult<Data> {
        let name = context.user_name(context.uuid("technicianId")).await?;
        context.filter("Técnico", name);
        let technician = if context.can("service_orders.view_all").await? {
            context.uuid("technicianId")
        } else {
            Some(context.user_id())
        };
        let mut sql = Sql::new(
            "select o.status, o.total, o.opened_at, o.completed_at from service_order o where o.tenant_id = $1",
        );
        sql.and("o.opened_at >= ?", Some(context.start()))
            .and("o.opened_at < ?", Some(context.end()))
            .and("o.technician_id = ?", technician);
        let statuses = enums::values("serviceOrderStatus");
        let mut by_status: Vec<(i64, Decimal)> = vec![(0, Decimal::ZERO); statuses.len()];
        let (mut seconds, mut timed, mut revenue, mut delivered) =
            (0_i64, 0_i64, Decimal::ZERO, 0_i64);
        for each in context.rows(&sql).await? {
            let status = each[0].text().unwrap_or("");
            let total = each[1].decimal();
            if let Some(i) = statuses.iter().position(|s| *s == status) {
                by_status[i].0 += 1;
                by_status[i].1 += total;
            }
            if let (Some(opened), Some(completed)) = (each[2].instant(), each[3].instant()) {
                seconds += (completed - opened).num_seconds();
                timed += 1;
            }
            if status == "delivered" {
                revenue += total;
                delivered += 1;
            }
        }
        let rows = statuses
            .iter()
            .zip(by_status)
            .filter(|(_, (count, _))| *count > 0)
            .map(|(status, (count, total))| {
                row![
                    "status" => enums::label("serviceOrderStatus", status), "count" => count,
                    "total" => total,
                ]
            })
            .collect();
        let mut notes = vec![];
        if timed > 0 {
            let noun = if timed == 1 {
                "OS concluída"
            } else {
                "OS concluídas"
            };
            notes.push(format!(
                "Tempo médio de atendimento (abertura à conclusão): {} em {timed} {noun}",
                duration(seconds / timed)
            ));
        }
        notes.push(format!(
            "Faturamento das entregues: {} em {delivered} OS",
            brl(revenue)
        ));
        Ok(Data {
            columns: columns("service-orders").to_vec(),
            rows,
            notes,
        })
    }
}

/// Payables or receivables: the installments due in the period with partner, document,
/// amount, paid and balance, grouped by status with their subtotals. The cancelled ones
/// only when asked for
struct FinancialTitles;

#[async_trait]
impl Query for FinancialTitles {
    async fn run(&self, context: &mut Context<'_>) -> ApiResult<Data> {
        let kind = context.string("kind").map(str::to_string);
        context.filter("Tipo", label("financialTitleKind", kind.as_deref()));
        let status = context.string("status").map(str::to_string);
        context.filter(
            "Situação",
            label("financialInstallmentStatus", status.as_deref()),
        );
        let partner = context.name_of("partner", "partnerId").await?;
        context.filter("Parceiro", partner);
        let mut sql = Sql::new(
            "select i.status, i.due_date, p.name, t.code, i.installment_number, i.installments_count,
             t.document_number, t.description, i.amount, i.paid_amount from financial_title t
             join financial_installment i on i.title_id = t.id left join partner p on p.id = t.partner_id
             where t.tenant_id = $1",
        );
        sql.and("t.kind = ?", kind)
            .and("i.due_date >= ?", context.date("dateFrom"))
            .and("i.due_date <= ?", context.date("dateTo"))
            .and("i.status = ?", status.clone())
            .when(status.is_none(), "i.status <> 'cancelled'")
            .and("t.partner_id = ?", context.uuid("partnerId"))
            .push(
                " order by case i.status when 'open' then 0 when 'partial' then 1 when 'paid' then 2 else 3 end,
                 i.due_date, t.number, i.installment_number",
            );
        let rows = context
            .rows(&sql)
            .await?
            .into_iter()
            .map(|each| {
                let (amount, paid) = (each[8].decimal(), each[9].decimal());
                let cancelled = each[0].text() == Some("cancelled");
                row![
                    "group" => label("financialInstallmentStatus", each[0].text()),
                    "dueDate" => each[1].clone(), "partner" => each[2].clone(),
                    "code" => format!("{} {}/{}", text(&each[3]), text(&each[4]), text(&each[5])),
                    "document" => each[6].clone(), "description" => each[7].clone(),
                    "amount" => amount, "paid" => paid,
                    "remaining" => if cancelled { scale(Decimal::ZERO, 2) } else { amount - paid },
                ]
            })
            .collect();
        Ok(Data::new(columns("financial-titles").to_vec(), rows))
    }
}

/// Cash flow: money in and out by day and the accumulated balance from the balance before
/// the period. realized takes the transactions; projected adds, from today on, the balances
/// of the open installments by their due dates. Without an account, the transfers between
/// accounts are left out (they cancel each other)
struct CashFlow;

fn transactions(sql: &mut Sql, account: Option<Uuid>) {
    sql.and("t.account_id = ?", account)
        .when(account.is_none(), "t.kind <> 'transfer'");
}

#[async_trait]
impl Query for CashFlow {
    async fn run(&self, context: &mut Context<'_>) -> ApiResult<Data> {
        let account = context.uuid("accountId");
        let projected = context.string("mode") == Some("projected");
        let name = context.name_of("financial_account", "accountId").await?;
        context.filter("Conta", name);
        context.filter(
            "Modo",
            Some(if projected { "projetado" } else { "realizado" }),
        );
        let from = context.date("dateFrom").unwrap_or_else(ids::today);
        let to = context.date("dateTo").unwrap_or_else(ids::today);
        let mut accounts = Sql::new(
            "select coalesce(sum(a.opening_balance), 0) from financial_account a where a.tenant_id = $1",
        );
        accounts.and("a.id = ?", account);
        let mut opening = context.scalar(&accounts).await?.decimal();
        let mut before = Sql::new(
            "select coalesce(sum(case when t.direction = 'credit' then t.amount else -t.amount end), 0)
             from financial_transaction t where t.tenant_id = $1",
        );
        transactions(&mut before, account);
        before.and("t.transaction_date < ?", Some(from));
        opening += context.scalar(&before).await?.decimal();
        let mut days: BTreeMap<NaiveDate, (Decimal, Decimal)> = BTreeMap::new();
        let mut add = |day: NaiveDate, input: Decimal, output: Decimal| {
            let entry = days
                .entry(day)
                .or_insert((scale(Decimal::ZERO, 2), scale(Decimal::ZERO, 2)));
            entry.0 += input;
            entry.1 += output;
        };
        let mut period = Sql::new(
            "select t.transaction_date, sum(case when t.direction = 'credit' then t.amount else 0 end),
             sum(case when t.direction = 'debit' then t.amount else 0 end) from financial_transaction t
             where t.tenant_id = $1",
        );
        transactions(&mut period, account);
        period
            .and("t.transaction_date >= ?", Some(from))
            .and("t.transaction_date <= ?", Some(to))
            .push(" group by t.transaction_date");
        for each in context.rows(&period).await? {
            if let Some(day) = each[0].date() {
                add(day, each[1].decimal(), each[2].decimal());
            }
        }
        let today = ids::today();
        if projected && to >= today {
            let start = from.max(today);
            let mut open = Sql::new(
                "select i.due_date, t.kind, sum(i.amount - i.paid_amount) from financial_title t
                 join financial_installment i on i.title_id = t.id where t.tenant_id = $1
                 and i.status in ('open', 'partial')",
            );
            open.and("i.due_date >= ?", Some(start))
                .and("i.due_date <= ?", Some(to))
                .push(" group by i.due_date, t.kind");
            for each in context.rows(&open).await? {
                let amount = each[2].decimal();
                let Some(day) = each[0].date() else { continue };
                if each[1].text() == Some("receivable") {
                    add(day, amount, Decimal::ZERO);
                } else {
                    add(day, Decimal::ZERO, amount);
                }
            }
            let note = format!("parcelas em aberto a partir de {}", dmy(start));
            context.filter("Previsto", Some(note));
        }
        let mut balance = opening;
        let rows = days
            .into_iter()
            .map(|(day, (input, output))| {
                let net = input - output;
                balance += net;
                row![
                    "date" => day, "inflow" => input, "outflow" => output, "net" => net,
                    "balance" => balance,
                ]
            })
            .collect();
        Ok(Data {
            columns: columns("cash-flow").to_vec(),
            rows,
            notes: vec![
                format!("Saldo inicial: {}", brl(opening)),
                format!("Saldo final: {}", brl(balance)),
            ],
        })
    }
}

/// Simplified income statement, by competence: the titles not cancelled whose competence
/// (or issue) date is in the period, plus the transactions with a category that do not
/// settle a title (manual ones, card fees), each by its category's dre_group. Expenses come
/// negative; the percentages are over the gross revenue
struct Dre;

// The groups in the order of the statement, with their label
const GROUPS: [(&str, &str); 7] = [
    ("gross_revenue", "Receita bruta"),
    ("deductions", "(−) Deduções"),
    ("cogs", "(−) Custo das mercadorias"),
    ("operating_expenses", "(−) Despesas operacionais"),
    ("financial_income", "(+) Receitas financeiras"),
    ("financial_expenses", "(−) Despesas financeiras"),
    ("other", "(±) Outras receitas e despesas"),
];

fn percent_of(amount: Decimal, gross: Decimal) -> Option<Decimal> {
    (!gross.is_zero()).then(|| scale(amount * Decimal::from(100) / gross, 2))
}

fn dre_line(label: &str, amount: Decimal, gross: Decimal) -> Row {
    row!["line" => label, "amount" => amount, "percent" => percent_of(amount, gross)]
}

#[async_trait]
impl Query for Dre {
    async fn run(&self, context: &mut Context<'_>) -> ApiResult<Data> {
        let month = context.month("month");
        let from = month.or(context.date("dateFrom"));
        let to = match month {
            Some(m) => (m + Months::new(1)).checked_sub_days(Days::new(1)),
            None => context.date("dateTo"),
        };
        let (Some(from), Some(to)) = (from, to) else {
            return Err(
                Problem::field("month", "Informe o mês ou o período (dateFrom e dateTo).").into(),
            );
        };
        if let Some(m) = month {
            context.filter("Mês", Some(format!("{:02}/{}", m.month(), m.year())));
        }
        let categories = context
            .rows(&Sql::new(
                "select id, code, name, kind, dre_group from financial_category
                 where tenant_id = $1 and parent_id is not null order by code",
            ))
            .await?;
        // The amount of each category, positive in its own sense (income in, expense out)
        let mut amounts: HashMap<Uuid, Decimal> = HashMap::new();
        let mut titles = Sql::new(
            "select category_id, sum(total_amount) from financial_title where tenant_id = $1
             and status <> 'cancelled' and coalesce(competence_date, issue_date) between ",
        );
        titles
            .value(from)
            .push(" and ")
            .value(to)
            .push(" group by category_id");
        for each in context.rows(&titles).await? {
            if let Some(id) = each[0].uuid() {
                *amounts.entry(id).or_default() += each[1].decimal();
            }
        }
        let mut moves = Sql::new(
            "select t.category_id, c.kind, sum(case when t.direction = 'credit' then t.amount else -t.amount end)
             from financial_transaction t join financial_category c on c.id = t.category_id
             where t.tenant_id = $1 and t.kind <> 'settlement'
             and not exists (select 1 from financial_transaction r where r.id = t.reversal_of and r.kind = 'settlement')
             and t.transaction_date between ",
        );
        moves
            .value(from)
            .push(" and ")
            .value(to)
            .push(" group by t.category_id, c.kind");
        for each in context.rows(&moves).await? {
            if let Some(id) = each[0].uuid() {
                let signed = each[2].decimal();
                let value = if each[1].text() == Some("income") {
                    signed
                } else {
                    -signed
                };
                *amounts.entry(id).or_default() += value;
            }
        }
        let zero = scale(Decimal::ZERO, 2);
        let mut totals: HashMap<&str, Decimal> = GROUPS.iter().map(|(g, _)| (*g, zero)).collect();
        let mut lines: HashMap<&str, Vec<Row>> = GROUPS.iter().map(|(g, _)| (*g, vec![])).collect();
        for category in &categories {
            let Some(amount) = category[0].uuid().and_then(|id| amounts.get(&id).copied()) else {
                continue;
            };
            if amount.is_zero() {
                continue;
            }
            let group = GROUPS
                .iter()
                .map(|(g, _)| *g)
                .find(|g| category[4].text() == Some(g))
                .unwrap_or("other");
            let value = if category[3].text() == Some("income") {
                amount
            } else {
                -amount
            };
            *totals.get_mut(group).expect("a group") += value;
            let name = format!("    {} {}", text(&category[1]), text(&category[2]));
            lines
                .get_mut(group)
                .expect("a group")
                .push(row!["line" => name, "amount" => value]);
        }
        let gross = totals["gross_revenue"];
        let mut rows = vec![];
        let mut result = zero;
        for (group, label) in GROUPS {
            rows.push(dre_line(label, totals[group], gross));
            for mut each in lines.remove(group).unwrap_or_default() {
                each.set("percent", percent_of(each.get("amount").decimal(), gross));
                rows.push(each);
            }
            result += totals[group];
            match group {
                "deductions" => rows.push(dre_line("= Receita líquida", result, gross)),
                "cogs" => rows.push(dre_line("= Lucro bruto", result, gross)),
                "operating_expenses" => {
                    rows.push(dre_line("= Resultado operacional", result, gross))
                }
                _ => {}
            }
        }
        rows.push(dre_line("= Resultado líquido", result, gross));
        Ok(Data::new(columns("dre").to_vec(), rows))
    }
}

/// Overdue by range: by partner, the balance of the installments past due today in the
/// ranges 1–30, 31–60, 61–90 and over 90 days
struct Aging;

const RANGES: [&str; 4] = ["days30", "days60", "days90", "over90"];

#[async_trait]
impl Query for Aging {
    async fn run(&self, context: &mut Context<'_>) -> ApiResult<Data> {
        let kind = context.string("kind").unwrap_or("receivable").to_string();
        let today = ids::today();
        context.filter("Tipo", label("financialTitleKind", Some(&kind)));
        context.filter("Posição em", Some(day(today)));
        let mut sql = Sql::new(
            "select coalesce(p.name, 'Sem parceiro'), i.due_date, i.amount - i.paid_amount from financial_title t
             join financial_installment i on i.title_id = t.id left join partner p on p.id = t.partner_id
             where t.tenant_id = $1 and i.status in ('open', 'partial') and t.kind = ",
        );
        sql.value(kind.as_str())
            .push(" and i.due_date < ")
            .value(today);
        let zero = scale(Decimal::ZERO, 2);
        let mut partners: Vec<Row> = vec![];
        let mut index: HashMap<String, usize> = HashMap::new();
        for each in context.rows(&sql).await? {
            let days = (today - each[1].date().unwrap_or(today)).num_days();
            let range = match days {
                ..=30 => "days30",
                31..=60 => "days60",
                61..=90 => "days90",
                _ => "over90",
            };
            let remaining = each[2].decimal();
            let name = text(&each[0]);
            let i = *index.entry(name.clone()).or_insert_with(|| {
                let mut row = row!["partner" => name, "total" => zero];
                for key in RANGES {
                    row.set(key, zero);
                }
                partners.push(row);
                partners.len() - 1
            });
            let row = &mut partners[i];
            let value = row.get(range).decimal() + remaining;
            row.set(range, value);
            let total = row.get("total").decimal() + remaining;
            row.set("total", total);
        }
        partners.sort_by_key(|r| std::cmp::Reverse(r.get("total").decimal()));
        Ok(Data::new(columns("aging").to_vec(), partners))
    }
}

/// Cash closing: the sales of a session by payment method, and the opening, withdrawals,
/// supplies, expected, declared and difference. The operator of the session, or whoever
/// has cash_sessions.read_all
struct CashSession;

#[async_trait]
impl Query for CashSession {
    async fn run(&self, context: &mut Context<'_>) -> ApiResult<Data> {
        let id = context.uuid("sessionId").unwrap_or_default();
        let tenant = context.tenant.clone();
        let read_all = context.can(CASH_READ_ALL).await?;
        let session = resource::find(context.conn(), &cash::CASH_SESSION, &tenant, id, false)
            .await?
            .filter(|s| read_all || s.uuid("operatorId") == Some(context.user_id()))
            .ok_or_else(Problem::not_found)?;
        let summary = cash::summary_of(context.conn(), &tenant, &session).await?;
        let operator = context.user_name(session.uuid("operatorId")).await?;
        context.filter("Operador", operator);
        let instant = |name: &str| match session.get(name) {
            Val::Instant(at) => Some(*at),
            _ => None,
        };
        let opened = text(&Cell::from(instant("openedAt")));
        context.filter("Aberto em", Some(opened));
        let closed = match instant("closedAt") {
            Some(at) => text(&Cell::Instant(at)),
            None => "em aberto".to_string(),
        };
        context.filter("Fechado em", Some(closed));
        let amount = |value: &serde_json::Value| -> Decimal {
            value
                .as_str()
                .and_then(|s| s.parse().ok())
                .unwrap_or_default()
        };
        let rows = summary["methods"]
            .as_array()
            .map(|methods| {
                methods
                    .iter()
                    .map(|m| {
                        row![
                            "method" => m["name"].as_str().unwrap_or(""),
                            "amount" => amount(&m["amount"]),
                        ]
                    })
                    .collect()
            })
            .unwrap_or_default();
        let mut notes = vec![
            format!("Abertura: {}", brl(amount(&summary["openingAmount"]))),
            format!("Vendas em dinheiro: {}", brl(amount(&summary["cashSales"]))),
            format!("Suprimentos: {}", brl(amount(&summary["supplies"]))),
            format!("Sangrias: {}", brl(amount(&summary["withdrawals"]))),
            format!(
                "Esperado em dinheiro: {}",
                brl(amount(&summary["expected"]))
            ),
        ];
        if let Some(declared) = session.get("closingAmountDeclared").as_decimal() {
            notes.push(format!("Declarado: {}", brl(declared)));
            let difference = session.get("difference").as_decimal().unwrap_or_default();
            notes.push(format!("Diferença: {}", brl(difference)));
        }
        Ok(Data {
            columns: columns("cash-session").to_vec(),
            rows,
            notes,
        })
    }
}
