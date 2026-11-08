//! The catalog of 04 §12.2, in its order, and the query of each report

use std::collections::{BTreeMap, HashMap, HashSet};

use chrono::NaiveDate;
use rust_decimal::Decimal;
use uuid::Uuid;

use super::format::{brl, cell_text, day};
use super::{Access, Cell, Column, Context, Data, Get, Kind, Param, Report, Row, Type, VIEW_COST, without};
use crate::cash::{self, CashSessions};
use crate::clock::{self, Instant};
use crate::crud;
use crate::enums;
use crate::error::{Error, Result};
use crate::stock::scale;

const SALES_VIEW_ALL: &str = "sales.view_all";

const fn col(key: &'static str, label: &'static str) -> Column {
    Column { key, label, kind: Type::Text, sum: false }
}
const fn typed(key: &'static str, label: &'static str, kind: Type) -> Column {
    Column { key, label, kind, sum: false }
}
const fn money(key: &'static str, label: &'static str) -> Column {
    Column { key, label, kind: Type::Money, sum: true }
}
const fn summed(key: &'static str, label: &'static str, kind: Type) -> Column {
    Column { key, label, kind, sum: true }
}

const fn param(name: &'static str, label: &'static str, kind: Kind, required: bool, default: Option<&'static str>) -> Param {
    Param { name, label, kind, required, default, list: &[], enumeration: None }
}
const fn of(name: &'static str, label: &'static str, kind: Kind) -> Param {
    param(name, label, kind, false, None)
}
const fn need(name: &'static str, label: &'static str, kind: Kind) -> Param {
    param(name, label, kind, true, None)
}
const fn choice(name: &'static str, label: &'static str, default: &'static str, list: &'static [&'static str]) -> Param {
    Param { list, ..param(name, label, Kind::Enum, false, Some(default)) }
}
const fn list(name: &'static str, label: &'static str, required: bool, list: &'static [&'static str]) -> Param {
    Param { list, ..param(name, label, Kind::Enum, required, None) }
}
const fn flag(name: &'static str, label: &'static str, default: bool) -> Param {
    param(name, label, Kind::Boolean, false, Some(if default { "true" } else { "false" }))
}
const fn number(name: &'static str, label: &'static str, default: &'static str) -> Param {
    param(name, label, Kind::Decimal, false, Some(default))
}
const fn enumerated(name: &'static str, label: &'static str, enumeration: &'static str) -> Param {
    Param { enumeration: Some(enumeration), ..param(name, label, Kind::Enum, false, None) }
}

const fn report(id: &'static str, title: &'static str, description: &'static str, file_name: &'static str, access: Access,
    columns: &'static [Column], params: &'static [Param]) -> Report {
    Report { id, title, description, file_name, access, landscape: false, columns, params, group: None }
}

pub static REPORTS: &[Report] = &[
    Report { group: Some("Categoria"), ..report("price-list", "Lista de preços", "Preços de venda e promocionais por categoria", "lista-de-precos",
        Access::Permission("products.read"),
        &[col("sku", "SKU"), col("barcode", "Código de barras"), col("name", "Produto"), col("unit", "Un."),
            typed("salePrice", "Preço", Type::Money), typed("promoPrice", "Promoção", Type::Money),
            typed("available", "Disponível", Type::Quantity), typed("cost", "Custo médio", Type::Money), typed("margin", "Margem %", Type::Percent)],
        &[of("categoryId", "Categoria", Kind::Uuid), of("brandId", "Marca", Kind::Uuid), choice("kind", "Tipo", "all", &["product", "service", "all"]),
            flag("activeOnly", "Somente ativos", true), flag("withStock", "Com estoque", false), of("storeId", "Loja (estoque)", Kind::Uuid),
            flag("withCost", "Com custo", false), choice("orderBy", "Ordem", "name", &["name", "sku", "category"])]) },
    Report { landscape: true, ..report("stock-position", "Posição de estoque", "Físico, reservado e disponível por depósito", "posicao-de-estoque",
        Access::Permission("reports.stock"),
        &[col("sku", "SKU"), col("name", "Produto"), col("unit", "Un."), col("warehouse", "Depósito"), typed("quantity", "Físico", Type::Quantity),
            typed("reserved", "Reservado", Type::Quantity), typed("available", "Disponível", Type::Quantity),
            typed("minStock", "Mínimo", Type::Quantity), col("location", "Localização")],
        &[of("warehouseId", "Depósito", Kind::Uuid), of("categoryId", "Categoria", Kind::Uuid), flag("nonZero", "Sem saldo zero", true),
            flag("belowMin", "Abaixo do mínimo", false)]) },
    Report { group: Some("Categoria"), ..report("stock-valuation", "Valorização do estoque", "Estoque ao custo médio, por categoria",
        "valorizacao-do-estoque", Access::WithCost("reports.stock"),
        &[col("sku", "SKU"), col("name", "Produto"), col("unit", "Un."), typed("quantity", "Quantidade", Type::Quantity),
            typed("averageCost", "Custo médio", Type::Money), money("total", "Total")],
        &[of("warehouseId", "Depósito", Kind::Uuid), of("categoryId", "Categoria", Kind::Uuid)]) },
    Report { landscape: true, group: Some("Produto · depósito"), ..report("stock-movements", "Movimentação de estoque (kardex)",
        "Saldo inicial, movimentos e saldo final", "movimentacao-de-estoque", Access::Permission("reports.stock"),
        &[typed("occurredAt", "Data", Type::DateTime), col("reason", "Motivo"), col("document", "Documento"), col("notes", "Observação"),
            typed("in", "Entrada", Type::Quantity), typed("out", "Saída", Type::Quantity), typed("balance", "Saldo", Type::Quantity),
            typed("averageCost", "Custo médio", Type::Money)],
        &[of("productId", "Produto", Kind::Uuid), of("warehouseId", "Depósito", Kind::Uuid), need("dateFrom", "De", Kind::Date),
            need("dateTo", "Até", Kind::Date), enumerated("reason", "Motivo", "stockMovementReason")]) },
    report("low-stock", "Estoque baixo", "Abaixo do mínimo, com sugestão de compra", "estoque-baixo", Access::Permission("reports.stock"),
        &[col("sku", "SKU"), col("name", "Produto"), col("unit", "Un."), typed("available", "Disponível", Type::Quantity),
            typed("minStock", "Mínimo", Type::Quantity), typed("maxStock", "Máximo", Type::Quantity), typed("suggestion", "Comprar", Type::Quantity)],
        &[of("warehouseId", "Depósito", Kind::Uuid)]),
    report("inventory-count-sheet", "Folha de contagem", "Itens do inventário para a contagem manual", "folha-de-contagem",
        Access::Permission("stock.inventory"),
        &[col("sku", "SKU"), col("barcode", "Código de barras"), col("name", "Produto"), col("unit", "Un."), col("location", "Localização"),
            col("counted", "Contado")],
        &[need("countId", "Inventário", Kind::Uuid)]),
    Report { landscape: true, ..report("abc-curve", "Curva ABC", "Produtos por faturamento, quantidade ou margem, nas classes A, B e C", "curva-abc",
        Access::Permission("reports.sales"),
        &[typed("rank", "#", Type::Integer), col("sku", "SKU"), col("name", "Produto"), summed("quantity", "Quantidade", Type::Quantity),
            money("revenue", "Faturamento"), money("margin", "Margem"), typed("percent", "%", Type::Percent),
            typed("cumulative", "% acumulado", Type::Percent), col("abcClass", "Classe")],
        &[need("dateFrom", "De", Kind::Date), need("dateTo", "Até", Kind::Date), choice("criterion", "Critério", "revenue", &["revenue", "quantity", "margin"]),
            of("storeId", "Loja", Kind::Uuid), of("categoryId", "Categoria", Kind::Uuid), number("thresholdA", "Limite A (%)", "80"),
            number("thresholdB", "Limite B (%)", "95"), flag("includeZero", "Incluir sem venda", false)]) },
    Report { landscape: true, ..report("sales", "Vendas", "Vendas concluídas agregadas por dia, produto, vendedor e outros", "vendas",
        Access::Permission("reports.sales"),
        &[col("label", "Descrição"), summed("count", "Vendas", Type::Integer), typed("quantity", "Quantidade", Type::Quantity), money("total", "Total"),
            money("cost", "Custo"), money("margin", "Margem"), typed("marginPercent", "Margem %", Type::Percent)],
        &[need("dateFrom", "De", Kind::Date), need("dateTo", "Até", Kind::Date),
            choice("groupBy", "Agrupar por", "day", &["day", "product", "category", "seller", "customer", "payment_method"]),
            of("storeId", "Loja", Kind::Uuid)]) },
    Report { landscape: true, ..report("sales-orders", "Vendas detalhadas", "Cada venda com cliente, vendedor e pagamentos", "vendas-detalhadas",
        Access::Permission("reports.sales"),
        &[col("code", "Número"), typed("issueDate", "Data", Type::Date), col("customer", "Cliente"), col("seller", "Vendedor"),
            col("status", "Situação"), col("methods", "Pagamento"), money("discount", "Desconto"), money("total", "Total")],
        &[need("dateFrom", "De", Kind::Date), need("dateTo", "Até", Kind::Date), enumerated("status", "Situação", "salesOrderStatus"),
            of("sellerId", "Vendedor", Kind::Uuid), of("customerId", "Cliente", Kind::Uuid), of("storeId", "Loja", Kind::Uuid)]) },
    report("commissions", "Comissões", "Comissões de vendedores e técnicos no período", "comissoes", Access::Permission("reports.sales"),
        &[col("person", "Nome"), col("role", "Função"), summed("documents", "Documentos", Type::Integer), money("base", "Base"),
            typed("percent", "% médio", Type::Percent), money("commission", "Comissão")],
        &[need("dateFrom", "De", Kind::Date), need("dateTo", "Até", Kind::Date), of("userId", "Vendedor ou técnico", Kind::Uuid)]),
    report("service-orders", "Ordens de serviço", "OS por situação, tempo médio e faturamento", "ordens-de-servico",
        Access::Permission("reports.sales"),
        &[col("status", "Situação"), summed("count", "Quantidade", Type::Integer), money("total", "Valor")],
        &[need("dateFrom", "De", Kind::Date), need("dateTo", "Até", Kind::Date), of("technicianId", "Técnico", Kind::Uuid)]),
    Report { landscape: true, group: Some("Situação"), ..report("financial-titles", "Contas a pagar e receber",
        "Parcelas por vencimento, com totais por situação", "contas", Access::Permission("reports.financial"),
        &[typed("dueDate", "Vencimento", Type::Date), col("partner", "Parceiro"), col("code", "Título"), col("document", "Documento"),
            col("description", "Descrição"), money("amount", "Valor"), money("paid", "Pago"), money("remaining", "Saldo")],
        &[list("kind", "Tipo", true, &["receivable", "payable"]), need("dateFrom", "De", Kind::Date), need("dateTo", "Até", Kind::Date),
            list("status", "Situação", false, &["open", "partial", "paid", "cancelled"]), of("partnerId", "Parceiro", Kind::Uuid)]) },
    report("cash-flow", "Fluxo de caixa", "Entradas, saídas e saldo por dia", "fluxo-de-caixa", Access::Permission("reports.financial"),
        &[typed("date", "Data", Type::Date), money("inflow", "Entradas"), money("outflow", "Saídas"), money("net", "Resultado"),
            typed("balance", "Saldo", Type::Money)],
        &[need("dateFrom", "De", Kind::Date), need("dateTo", "Até", Kind::Date), of("accountId", "Conta", Kind::Uuid),
            choice("mode", "Modo", "realized", &["realized", "projected"])]),
    report("dre", "DRE simplificado", "Demonstração do resultado por competência", "dre", Access::Permission("reports.financial"),
        &[col("line", "Conta"), typed("amount", "Valor", Type::Money), typed("percent", "% da receita", Type::Percent)],
        &[of("month", "Mês", Kind::Month), of("dateFrom", "De", Kind::Date), of("dateTo", "Até", Kind::Date)]),
    report("aging", "Vencidos por faixa", "Saldo vencido por parceiro, por dias de atraso", "vencidos-por-faixa",
        Access::Permission("reports.financial"),
        &[col("partner", "Parceiro"), money("days30", "1–30 dias"), money("days60", "31–60 dias"), money("days90", "61–90 dias"),
            money("over90", "Mais de 90"), money("total", "Total")],
        &[list("kind", "Tipo", true, &["receivable", "payable"])]),
    report("cash-session", "Fechamento de caixa", "Vendas por forma de pagamento e conferência do dinheiro", "fechamento-de-caixa",
        Access::CashSession, &[col("method", "Forma de pagamento"), money("amount", "Valor")], &[need("sessionId", "Sessão de caixa", Kind::Uuid)]),
];

fn columns(id: &str) -> Vec<Column> {
    REPORTS.iter().find(|r| r.id == id).map(|r| r.columns.to_vec()).unwrap_or_default()
}

fn label(name: &str, value: Option<&str>) -> Option<String> {
    value.map(|v| enums::label(name, v))
}

fn hundred() -> Decimal {
    Decimal::ONE_HUNDRED
}

fn zero2() -> Decimal {
    Decimal::new(0, 2)
}

/// The query of a report
pub(super) async fn run(report: &Report, c: &mut Context<'_>) -> Result<Data> {
    match report.id {
        "price-list" => price_list(c).await,
        "stock-position" => stock_position(c).await,
        "stock-valuation" => stock_valuation(c).await,
        "stock-movements" => stock_movements(c).await,
        "low-stock" => low_stock(c).await,
        "inventory-count-sheet" => count_sheet(c).await,
        "abc-curve" => abc_curve(c).await,
        "sales" => sales(c).await,
        "sales-orders" => sales_orders(c).await,
        "commissions" => commissions(c).await,
        "service-orders" => service_orders(c).await,
        "financial-titles" => financial_titles(c).await,
        "cash-flow" => cash_flow(c).await,
        "dre" => dre(c).await,
        "aging" => aging(c).await,
        "cash-session" => cash_session(c).await,
        _ => Err(Error::NotFound),
    }
}

/// Completed in the period, in the store; without sales.view_all, only the user's own sales
fn completed_sales(c: &Context, sql: &mut super::Sql) {
    let seller = (!c.can(SALES_VIEW_ALL)).then(|| c.user());
    sql.and("o.completed_at >= ?", Some(c.start())).and("o.completed_at < ?", Some(c.end()))
        .and("o.store_id = ?", c.uuid("storeId")).and("o.seller_id = ?", seller);
}

/// The products by category with the price in force; with withStock, what is available in
/// the store; with withCost (products.view_cost), the average cost and the margin over the
/// price
async fn price_list(c: &mut Context<'_>) -> Result<Data> {
    let category = c.name_of("product_category", "categoryId").await?;
    c.filter("Categoria", category);
    let brand = c.name_of("brand", "brandId").await?;
    c.filter("Marca", brand);
    let store = c.name_of("store", "storeId").await?;
    let with_stock = c.flag("withStock");
    let with_cost = c.flag("withCost") && c.can(VIEW_COST);
    if with_stock {
        c.filter("Estoque", Some(store.unwrap_or_else(|| "todas as lojas".into())));
    }
    let kind = c.string_or("kind", "all");
    let kind_arg = (kind != "all").then(|| kind.clone());
    if kind_arg.is_some() {
        c.filter("Tipo", Some(if kind == "service" { "serviços" } else { "produtos" }));
    }
    let cats = c.categories().await?;
    let mut sql = c.sql("select c.name, p.sku, p.barcode, p.name, u.code, p.sale_price, \
        case when p.promo_price is not null and (p.promo_starts_at is null or p.promo_starts_at <= now()) \
            and (p.promo_ends_at is null or p.promo_ends_at > now()) then p.promo_price else p.sale_price end, \
        p.kind, p.average_cost, p.id \
        from product p left join product_category c on c.tenant_id = p.tenant_id and c.id = p.category_id \
        left join unit u on u.tenant_id = p.tenant_id and u.id = p.unit_id where p.tenant_id = $1");
    sql.and_in("p.category_id", cats.as_deref()).and("p.brand_id = ?", c.uuid("brandId")).and("p.kind = ?", kind_arg)
        .when(c.flag("activeOnly"), "p.active");
    let order = if c.string_or("orderBy", "") == "sku" { "p.sku" } else { "p.name" };
    sql.push(&format!(" order by c.name is null, c.name collate \"C\", {order} collate \"C\""));
    let found = c.rows(&sql).await?;
    let stock_of = if with_stock { available(c, c.uuid("storeId")).await? } else { HashMap::new() };
    let mut rows = Vec::new();
    for each in found {
        let (sale, price): (Decimal, Decimal) = (each.at(5)?, each.at(6)?);
        let mut r = Row::new().with("group", each.at::<Option<String>>(0)?.unwrap_or_else(|| "Sem categoria".into()))
            .with("sku", each.at::<String>(1)?).with("barcode", each.at::<Option<String>>(2)?).with("name", each.at::<String>(3)?)
            .with("unit", each.at::<Option<String>>(4)?).with("salePrice", sale).with("promoPrice", (price != sale).then_some(price));
        if with_stock {
            let value = (each.at::<String>(7)? != "service")
                .then(|| each.at::<Uuid>(9).map(|id| stock_of.get(&id).copied().unwrap_or(Decimal::ZERO))).transpose()?;
            r.set("available", value);
        }
        if with_cost {
            let cost: Decimal = each.at(8)?;
            r.set("cost", cost);
            r.set("margin", (!price.is_zero()).then(|| scale((price - cost) * hundred() / price, 2)));
        }
        rows.push(r);
    }
    let mut hidden = Vec::new();
    if !with_stock {
        hidden.push("available");
    }
    if !with_cost {
        hidden.extend(["cost", "margin"]);
    }
    Ok(Data::new(without(&columns("price-list"), &hidden), rows))
}

/// Physical less reserved, in the warehouses of the store (or all)
async fn available(c: &Context<'_>, store: Option<Uuid>) -> Result<HashMap<Uuid, Decimal>> {
    let mut sql = c.sql("select b.product_id, sum(b.quantity - b.reserved_quantity) from stock_balance b \
        join warehouse w on w.tenant_id = b.tenant_id and w.id = b.warehouse_id where b.tenant_id = $1");
    sql.and("w.store_id = ?", store).push(" group by b.product_id");
    c.rows(&sql).await?.iter().map(|r| Ok((r.at(0)?, r.at(1)?))).collect()
}

/// By product and warehouse, the physical, reserved and available quantities against the
/// minimum
async fn stock_position(c: &mut Context<'_>) -> Result<Data> {
    let warehouse = c.name_of("warehouse", "warehouseId").await?;
    c.filter("Depósito", warehouse);
    let category = c.name_of("product_category", "categoryId").await?;
    c.filter("Categoria", category);
    if c.flag("belowMin") {
        c.filter("Situação", Some("abaixo do mínimo"));
    }
    let cats = c.categories().await?;
    let mut sql = c.sql("select p.sku, p.name, u.code, w.name, b.quantity, b.reserved_quantity, p.min_stock, p.location \
        from stock_balance b join product p on p.tenant_id = b.tenant_id and p.id = b.product_id \
        join warehouse w on w.tenant_id = b.tenant_id and w.id = b.warehouse_id \
        left join unit u on u.tenant_id = p.tenant_id and u.id = p.unit_id where b.tenant_id = $1");
    sql.and("b.warehouse_id = ?", c.uuid("warehouseId")).and_in("p.category_id", cats.as_deref())
        .when(c.flag("nonZero"), "b.quantity <> 0")
        .when(c.flag("belowMin"), "p.min_stock > 0 and b.quantity - b.reserved_quantity < p.min_stock")
        .push(" order by p.name, w.name");
    let mut rows = Vec::new();
    for each in c.rows(&sql).await? {
        let (quantity, reserved): (Decimal, Decimal) = (each.at(4)?, each.at(5)?);
        rows.push(Row::new().with("sku", each.at::<String>(0)?).with("name", each.at::<String>(1)?).with("unit", each.at::<Option<String>>(2)?)
            .with("warehouse", each.at::<String>(3)?).with("quantity", quantity).with("reserved", reserved)
            .with("available", quantity - reserved).with("minStock", each.at::<Decimal>(6)?).with("location", each.at::<Option<String>>(7)?));
    }
    Ok(Data::new(columns("stock-position"), rows))
}

/// quantity × average cost by product, with subtotals by category and the total. Being all
/// cost, it needs products.view_cost too
async fn stock_valuation(c: &mut Context<'_>) -> Result<Data> {
    let warehouse = c.name_of("warehouse", "warehouseId").await?;
    c.filter("Depósito", warehouse);
    let category = c.name_of("product_category", "categoryId").await?;
    c.filter("Categoria", category);
    let cats = c.categories().await?;
    // The cost of each warehouse's balance, so a product in two warehouses has their mean
    let mut sql = c.sql("select c.name, p.sku, p.name, u.code, sum(b.quantity), sum(b.quantity * b.average_cost) \
        from stock_balance b join product p on p.tenant_id = b.tenant_id and p.id = b.product_id \
        left join product_category c on c.tenant_id = p.tenant_id and c.id = p.category_id \
        left join unit u on u.tenant_id = p.tenant_id and u.id = p.unit_id where b.tenant_id = $1 and b.quantity > 0");
    sql.and("b.warehouse_id = ?", c.uuid("warehouseId")).and_in("p.category_id", cats.as_deref())
        .push(" group by c.name, p.id, p.sku, p.name, u.code order by c.name nulls last, p.name");
    let mut rows = Vec::new();
    for each in c.rows(&sql).await? {
        let quantity: Decimal = each.at(4)?;
        let total = scale(each.at::<Decimal>(5)?, 2);
        rows.push(Row::new().with("group", each.at::<Option<String>>(0)?.unwrap_or_else(|| "Sem categoria".into()))
            .with("sku", each.at::<String>(1)?).with("name", each.at::<String>(2)?).with("unit", each.at::<Option<String>>(3)?)
            .with("quantity", quantity).with("averageCost", scale(total / quantity, 4)).with("total", total));
    }
    Ok(Data::new(columns("stock-valuation"), rows))
}

/// The table of each source type, for the code of its document
const DOCUMENTS: [&str; 5] = ["sales_order", "purchase_receipt", "service_order", "stock_transfer", "inventory_count"];

/// The kardex: by product and warehouse, the balance before the period, each movement with
/// its document and the balance after it, and the balance at the end
async fn stock_movements(c: &mut Context<'_>) -> Result<Data> {
    let product = c.name_of("product", "productId").await?;
    c.filter("Produto", product);
    let warehouse = c.name_of("warehouse", "warehouseId").await?;
    c.filter("Depósito", warehouse);
    let reason = label("stockMovementReason", c.string("reason").as_deref());
    c.filter("Motivo", reason);
    let cost = c.can(VIEW_COST);
    // 0 product, 1 warehouse, 2 direction, 3 reason, 4 quantity, 5 balance, 6 cost, 7 source
    // type, 8 source, 9 notes, 10 at, 11-13 names
    let mut sql = c.sql("select m.product_id, m.warehouse_id, m.direction, m.reason, m.quantity, m.balance_after, \
        m.average_cost_after, m.source_type, m.source_id, m.notes, m.occurred_at, p.sku, p.name, w.name \
        from stock_movement m join product p on p.tenant_id = m.tenant_id and p.id = m.product_id \
        join warehouse w on w.tenant_id = m.tenant_id and w.id = m.warehouse_id where m.tenant_id = $1");
    sql.and("m.product_id = ?", c.uuid("productId")).and("m.warehouse_id = ?", c.uuid("warehouseId"))
        .and("m.reason = ?", c.string("reason")).and("m.occurred_at >= ?", Some(c.start()))
        .and("m.occurred_at < ?", Some(c.end())).push(" order by p.name, w.name, m.occurred_at, m.id");
    let found = c.rows(&sql).await?;
    let mut codes: HashMap<(String, Uuid), String> = HashMap::new();
    for table in DOCUMENTS {
        let mut ids: Vec<Uuid> = Vec::new();
        for f in &found {
            if let (Some(t), Some(id)) = (f.at::<Option<String>>(7)?, f.at::<Option<Uuid>>(8)?)
                && t == table && !ids.contains(&id) {
                    ids.push(id);
                }
        }
        if ids.is_empty() {
            continue;
        }
        let mut query = c.sql(&format!("select id, code from {table} where tenant_id = $1 and id in "));
        query.list(&ids);
        for r in c.rows(&query).await? {
            codes.insert((table.to_string(), r.at(0)?), r.at(1)?);
        }
    }
    let mut before = c.sql("select distinct on (product_id, warehouse_id) product_id, warehouse_id, balance_after \
        from stock_movement where tenant_id = $1");
    before.and("occurred_at < ?", Some(c.start())).and("product_id = ?", c.uuid("productId"))
        .and("warehouse_id = ?", c.uuid("warehouseId")).push(" order by product_id, warehouse_id, occurred_at desc, id desc");
    let opening: HashMap<(Uuid, Uuid), Decimal> = c.rows(&before).await?.iter()
        .map(|r| Ok(((r.at(0)?, r.at(1)?), r.at(2)?))).collect::<Result<_>>()?;
    let mut rows = Vec::new();
    let mut current: Option<(String, Decimal)> = None;
    let close = |rows: &mut Vec<Row>, current: &Option<(String, Decimal)>| {
        if let Some((group, balance)) = current {
            rows.push(Row::new().with("group", group.clone()).with("reason", "Saldo final").with("balance", *balance));
        }
    };
    for each in found {
        let key: (Uuid, Uuid) = (each.at(0)?, each.at(1)?);
        let group = format!("{} — {} · {}", each.at::<String>(11)?, each.at::<String>(12)?, each.at::<String>(13)?);
        if current.as_ref().is_none_or(|(g, _)| *g != group) {
            close(&mut rows, &current);
            let balance = opening.get(&key).copied().unwrap_or(Decimal::ZERO);
            rows.push(Row::new().with("group", group.clone()).with("reason", "Saldo inicial").with("balance", balance));
        }
        let quantity: Decimal = each.at(4)?;
        let balance: Decimal = each.at(5)?;
        let input = each.at::<String>(2)? == "in";
        let document = match (each.at::<Option<String>>(7)?, each.at::<Option<Uuid>>(8)?) {
            (Some(t), Some(id)) => codes.get(&(t, id)).cloned(),
            _ => None,
        };
        let mut r = Row::new().with("group", group.clone()).with("occurredAt", each.at::<Instant>(10)?)
            .with("reason", enums::label("stockMovementReason", &each.at::<String>(3)?)).with("document", document)
            .with("notes", each.at::<Option<String>>(9)?).with("in", input.then_some(quantity)).with("out", (!input).then_some(quantity))
            .with("balance", balance);
        if cost {
            r.set("averageCost", each.at::<Decimal>(6)?);
        }
        rows.push(r);
        current = Some((group, balance));
    }
    close(&mut rows, &current);
    let cols = columns("stock-movements");
    Ok(Data::new(if cost { cols } else { without(&cols, &["averageCost"]) }, rows))
}

/// The products whose available quantity is below the minimum, with the suggested purchase
/// up to the maximum (or the minimum, without one)
async fn low_stock(c: &mut Context<'_>) -> Result<Data> {
    let warehouse = c.name_of("warehouse", "warehouseId").await?;
    c.filter("Depósito", warehouse);
    // Products without a balance have nothing available
    let mut sql = c.sql("select p.sku, p.name, u.code, p.min_stock, p.max_stock, coalesce((select sum(b.quantity - b.reserved_quantity) \
        from stock_balance b where b.tenant_id = $1 and b.product_id = p.id");
    sql.and("b.warehouse_id = ?", c.uuid("warehouseId")).push("), 0) from product p left join unit u on u.tenant_id = p.tenant_id \
        and u.id = p.unit_id where p.tenant_id = $1 and p.active and p.controls_stock and p.kind = 'product' and p.min_stock > 0 \
        order by p.name");
    let mut rows = Vec::new();
    for each in c.rows(&sql).await? {
        let (min, max, available): (Decimal, Option<Decimal>, Decimal) = (each.at(3)?, each.at(4)?, each.at(5)?);
        if available >= min {
            continue;
        }
        rows.push(Row::new().with("sku", each.at::<String>(0)?).with("name", each.at::<String>(1)?).with("unit", each.at::<Option<String>>(2)?)
            .with("available", available).with("minStock", min).with("maxStock", max)
            .with("suggestion", (max.unwrap_or(min) - available).max(Decimal::ZERO)));
    }
    Ok(Data::new(columns("low-stock"), rows))
}

/// The items of an inventory with a blank space for the quantity counted by hand. The
/// expected quantity is not printed, so the count is blind
async fn count_sheet(c: &mut Context<'_>) -> Result<Data> {
    let mut sql = c.sql("select c.id, c.code, w.name from inventory_count c left join warehouse w on w.tenant_id = c.tenant_id \
        and w.id = c.warehouse_id where c.tenant_id = $1 and c.id = ");
    sql.value(c.uuid("countId").unwrap_or_default());
    let found = c.rows(&sql).await?;
    let count = found.first().ok_or(Error::NotFound)?;
    let id: Uuid = count.at(0)?;
    c.filter("Inventário", Some(count.at::<String>(1)?));
    c.filter("Depósito", count.at::<Option<String>>(2)?);
    let mut items = c.sql("select p.sku, p.barcode, p.name, u.code, p.location from inventory_count_item i \
        join product p on p.tenant_id = i.tenant_id and p.id = i.product_id left join unit u on u.tenant_id = p.tenant_id and u.id = p.unit_id \
        where i.tenant_id = $1 and i.inventory_count_id = ");
    items.value(id).push(" order by p.location nulls last, p.name");
    let mut rows = Vec::new();
    for each in c.rows(&items).await? {
        rows.push(Row::new().with("sku", each.at::<String>(0)?).with("barcode", each.at::<Option<String>>(1)?).with("name", each.at::<String>(2)?)
            .with("unit", each.at::<Option<String>>(3)?).with("location", each.at::<Option<String>>(4)?).with("counted", "_______________"));
    }
    Ok(Data::new(columns("inventory-count-sheet"), rows))
}

struct Sold {
    sku: String,
    name: String,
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
    let value = if whole.is_zero() { zero2() } else { scale(part * hundred() / whole, 2) };
    format!("{value:.2}%").replace('.', ",")
}

/// 04 §12.3: the products of the completed sales of the period by the criterion, each with
/// its share and the accumulated one, classified A up to thresholdA, B up to thresholdB and
/// C after. The last product takes the rounding so the accumulated closes at 100,00%
async fn abc_curve(c: &mut Context<'_>) -> Result<Data> {
    let criterion = c.string_or("criterion", "revenue");
    let cost = c.can(VIEW_COST);
    if criterion == "margin" && !cost {
        return Err(Error::Forbidden("forbidden", "Permissão necessária: products.view_cost".into()));
    }
    let (limit_a, limit_b) = (c.decimal("thresholdA"), c.decimal("thresholdB"));
    if limit_a <= Decimal::ZERO || limit_a > limit_b || limit_b > hundred() {
        return Err(Error::invalid("thresholdB", "Use 0 < thresholdA ≤ thresholdB ≤ 100."));
    }
    c.filter("Critério", Some(match criterion.as_str() {
        "quantity" => "quantidade",
        "margin" => "margem",
        _ => "faturamento",
    }));
    let store = c.name_of("store", "storeId").await?;
    c.filter("Loja", store);
    let category = c.name_of("product_category", "categoryId").await?;
    c.filter("Categoria", category);
    c.filter("Classes", Some(format!("A até {limit_a}%, B até {limit_b}%")));
    let cats = c.categories().await?;
    let mut sql = c.sql("select p.id, p.sku, p.name, sum(i.quantity), sum(i.total - i.apportioned_discount), \
        sum(i.total - i.apportioned_discount - i.quantity * i.unit_cost) from sales_order o \
        join sales_order_item i on i.tenant_id = o.tenant_id and i.sales_order_id = o.id \
        join product p on p.tenant_id = i.tenant_id and p.id = i.product_id where o.tenant_id = $1 and o.status = 'completed'");
    sql.and("o.store_id = ?", c.uuid("storeId")).and_in("p.category_id", cats.as_deref())
        .and("o.completed_at >= ?", Some(c.start())).and("o.completed_at < ?", Some(c.end())).push(" group by p.id, p.sku, p.name");
    let mut products = Vec::new();
    let mut seen = HashSet::new();
    for each in c.rows(&sql).await? {
        seen.insert(each.at::<Uuid>(0)?);
        products.push(Sold { sku: each.at(1)?, name: each.at(2)?, quantity: each.at(3)?, revenue: each.at(4)?, margin: scale(each.at(5)?, 2) });
    }
    if c.flag("includeZero") {
        let mut others = c.sql("select p.id, p.sku, p.name from product p where p.tenant_id = $1 and p.active");
        others.and_in("p.category_id", cats.as_deref());
        for each in c.rows(&others).await? {
            if seen.insert(each.at::<Uuid>(0)?) {
                products.push(Sold { sku: each.at(1)?, name: each.at(2)?, quantity: Decimal::ZERO, revenue: Decimal::ZERO, margin: Decimal::ZERO });
            }
        }
    }
    products.sort_by(|a, b| b.by(&criterion).cmp(&a.by(&criterion)).then(b.quantity.cmp(&a.quantity))
        .then_with(|| a.name.to_lowercase().cmp(&b.name.to_lowercase())));
    let total: Decimal = products.iter().map(|s| s.by(&criterion)).sum();
    let mut counts: BTreeMap<&str, i64> = BTreeMap::new();
    let mut values: BTreeMap<&str, Decimal> = ["A", "B", "C"].into_iter().map(|k| (k, Decimal::ZERO)).collect();
    // The last product with a value takes the rounding (the ones without sale stay at zero)
    let mut last = products.len().saturating_sub(1);
    while last > 0 && products[last].by(&criterion).is_zero() {
        last -= 1;
    }
    let mut cumulative = Decimal::ZERO;
    let mut rows = Vec::new();
    for (i, each) in products.iter().enumerate() {
        let value = each.by(&criterion);
        let percent = if total.is_zero() || i > last {
            zero2()
        } else if i == last {
            Decimal::new(10000, 2) - cumulative
        } else {
            scale(value * hundred() / total, 2)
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
        *counts.entry(abc).or_default() += 1;
        *values.entry(abc).or_default() += value;
        let mut r = Row::new().with("rank", i as i64 + 1).with("sku", each.sku.clone()).with("name", each.name.clone())
            .with("quantity", each.quantity).with("revenue", each.revenue).with("percent", percent).with("cumulative", cumulative)
            .with("abcClass", abc);
        if cost {
            r.set("margin", each.margin);
        }
        rows.push(r);
    }
    let mut notes = Vec::new();
    if !products.is_empty() {
        for abc in ["A", "B", "C"] {
            let n = counts.get(abc).copied().unwrap_or_default();
            notes.push(format!("Classe {abc}: {n} {} ({} dos itens, {} do valor)", if n == 1 { "produto" } else { "produtos" },
                share(Decimal::from(n), Decimal::from(products.len() as i64)), share(values[abc], total)));
        }
    }
    let cols = columns("abc-curve");
    Ok(Data { columns: if cost { cols } else { without(&cols, &["margin"]) }, rows, notes })
}

struct Line {
    label: String,
    day: Option<NaiveDate>,
    count: i64,
    quantity: Option<Decimal>,
    total: Decimal,
    cost: Option<Decimal>,
}

/// The completed sales of the period aggregated by day, product, category, seller, customer
/// or payment method, with quantity, total, cost and margin. Without sales.view_all, only
/// the user's own sales
async fn sales(c: &mut Context<'_>) -> Result<Data> {
    let group_by = c.string_or("groupBy", "day");
    let (name, title) = match group_by.as_str() {
        "product" => ("produto", "Produto"),
        "category" => ("categoria", "Categoria"),
        "seller" => ("vendedor", "Vendedor"),
        "customer" => ("cliente", "Cliente"),
        "payment_method" => ("forma de pagamento", "Forma de pagamento"),
        _ => ("dia", "Dia"),
    };
    c.filter("Agrupamento", Some(name));
    let store = c.name_of("store", "storeId").await?;
    c.filter("Loja", store);
    let cost = c.can(VIEW_COST) && group_by != "payment_method";
    let mut lines: Vec<Line> = Vec::new();
    match group_by.as_str() {
        "product" | "category" => {
            let key = if group_by == "product" { "p.id, p.sku || ' — ' || p.name" } else { "c.id, coalesce(c.name, 'Sem categoria')" };
            let mut sql = c.sql(&format!("select {key}, count(distinct o.id), sum(i.quantity), sum(i.total - i.apportioned_discount), \
                sum(i.quantity * i.unit_cost) from sales_order o join sales_order_item i on i.tenant_id = o.tenant_id and i.sales_order_id = o.id \
                join product p on p.tenant_id = i.tenant_id and p.id = i.product_id \
                left join product_category c on c.tenant_id = p.tenant_id and c.id = p.category_id \
                where o.tenant_id = $1 and o.status = 'completed'"));
            completed_sales(c, &mut sql);
            sql.push(&format!(" group by {key}"));
            for each in c.rows(&sql).await? {
                lines.push(Line { label: each.at(1)?, day: None, count: each.at(2)?, quantity: Some(each.at(3)?), total: each.at(4)?,
                    cost: Some(scale(each.at(5)?, 2)) });
            }
        }
        "payment_method" => {
            let mut sql = c.sql("select m.id, m.name, count(distinct o.id), sum(pay.amount) from sales_order o \
                join sales_order_payment pay on pay.tenant_id = o.tenant_id and pay.sales_order_id = o.id \
                join payment_method m on m.tenant_id = pay.tenant_id and m.id = pay.payment_method_id \
                where o.tenant_id = $1 and o.status = 'completed'");
            completed_sales(c, &mut sql);
            sql.push(" group by m.id, m.name");
            for each in c.rows(&sql).await? {
                lines.push(Line { label: each.at(1)?, day: None, count: each.at(2)?, quantity: None, total: each.at(3)?, cost: None });
            }
        }
        _ => {
            let mut sql = c.sql("select o.completed_at, o.seller_id, o.customer_name, o.total, o.total_cost \
                from sales_order o where o.tenant_id = $1 and o.status = 'completed'");
            completed_sales(c, &mut sql);
            let mut index: HashMap<String, usize> = HashMap::new();
            for each in c.rows(&sql).await? {
                let at: Instant = each.at(0)?;
                let date = (at.with_timezone(&chrono::Utc) - chrono::Duration::hours(3)).date_naive();
                let seller: Option<Uuid> = each.at(1)?;
                let customer: Option<String> = each.at(2)?;
                let key = match group_by.as_str() {
                    "seller" => seller.map(|s| s.to_string()).unwrap_or_default(),
                    "customer" => customer.clone().unwrap_or_default(),
                    _ => date.to_string(),
                };
                let at = match index.get(&key) {
                    Some(i) => *i,
                    None => {
                        let text = match group_by.as_str() {
                            "seller" => match seller {
                                Some(_) => c.user_name(seller).await?.unwrap_or_default(),
                                None => "Sem vendedor".into(),
                            },
                            "customer" => customer.unwrap_or_else(|| "Consumidor final".into()),
                            _ => day(date),
                        };
                        lines.push(Line { label: text, day: Some(date), count: 0, quantity: None, total: Decimal::ZERO, cost: None });
                        index.insert(key, lines.len() - 1);
                        lines.len() - 1
                    }
                };
                let l = &mut lines[at];
                l.count += 1;
                l.total += each.at::<Decimal>(3)?;
                l.cost = Some(l.cost.unwrap_or(Decimal::ZERO) + each.at::<Decimal>(4)?);
            }
        }
    }
    if group_by == "day" {
        lines.sort_by_key(|l| l.day);
    } else {
        lines.sort_by_key(|l| std::cmp::Reverse(l.total));
    }
    let rows = lines.into_iter().map(|l| {
        let mut r = Row::new().with("label", l.label).with("count", l.count).with("quantity", l.quantity).with("total", l.total);
        if cost && let Some(spent) = l.cost {
            let margin = l.total - spent;
            r.set("cost", spent);
            r.set("margin", margin);
            r.set("marginPercent", (!l.total.is_zero()).then(|| scale(margin * hundred() / l.total, 2)));
        }
        r
    }).collect();
    let mut cols = columns("sales");
    if !cost {
        cols = without(&cols, &["cost", "margin", "marginPercent"]);
    }
    cols[0] = col("label", title);
    Ok(Data::new(cols, rows))
}

/// Each sale issued in the period with its customer, seller, payment methods, discount and
/// total. Without sales.view_all, only the user's own sales
async fn sales_orders(c: &mut Context<'_>) -> Result<Data> {
    let status = label("salesOrderStatus", c.string("status").as_deref());
    c.filter("Situação", status);
    let seller = c.user_name(c.uuid("sellerId")).await?;
    c.filter("Vendedor", seller);
    let customer = c.name_of("partner", "customerId").await?;
    c.filter("Cliente", customer);
    let store = c.name_of("store", "storeId").await?;
    c.filter("Loja", store);
    let seller_id = if c.can(SALES_VIEW_ALL) { c.uuid("sellerId") } else { Some(c.user()) };
    let mut sql = c.sql("select o.id, o.code, o.issue_date, o.customer_name, o.seller_id, o.status, o.discount_amount, o.total \
        from sales_order o where o.tenant_id = $1");
    sql.and("o.issue_date >= ?", c.date("dateFrom")).and("o.issue_date <= ?", c.date("dateTo"))
        .and("o.status = ?", c.string("status")).and("o.seller_id = ?", seller_id)
        .and("o.customer_id = ?", c.uuid("customerId")).and("o.store_id = ?", c.uuid("storeId"))
        .push(" order by o.issue_date, o.number");
    let orders = c.rows(&sql).await?;
    let mut methods: HashMap<Uuid, Vec<String>> = HashMap::new();
    if !orders.is_empty() {
        let ids: Vec<Uuid> = orders.iter().map(|o| o.at(0)).collect::<Result<_>>()?;
        let mut payments = c.sql("select p.sales_order_id, m.name from sales_order_payment p join payment_method m \
            on m.tenant_id = p.tenant_id and m.id = p.payment_method_id where p.tenant_id = $1 and p.sales_order_id in ");
        payments.list(&ids).push(" order by m.sort_order");
        for r in c.rows(&payments).await? {
            let names = methods.entry(r.at(0)?).or_default();
            let name: String = r.at(1)?;
            if !names.contains(&name) {
                names.push(name);
            }
        }
    }
    let mut rows = Vec::new();
    for order in orders {
        let seller = c.user_name(order.at(4)?).await?;
        let id: Uuid = order.at(0)?;
        rows.push(Row::new().with("code", order.at::<String>(1)?).with("issueDate", order.at::<NaiveDate>(2)?)
            .with("customer", order.at::<Option<String>>(3)?.unwrap_or_else(|| "Consumidor final".into())).with("seller", seller)
            .with("status", enums::label("salesOrderStatus", &order.at::<String>(5)?))
            .with("methods", methods.get(&id).map(|m| m.join(", ")).unwrap_or_default())
            .with("discount", order.at::<Decimal>(6)?).with("total", order.at::<Decimal>(7)?));
    }
    Ok(Data::new(columns("sales-orders"), rows))
}

struct Earned {
    person: String,
    role: &'static str,
    documents: HashSet<Uuid>,
    base: Decimal,
    commission: Decimal,
}

impl Earned {
    fn add(&mut self, document: Uuid, amount: Decimal, percent: Decimal) {
        self.documents.insert(document);
        self.base += amount;
        self.commission += scale(amount * percent / hundred(), 6);
    }
}

/// Of the sellers, over the net items of their completed sales (the item's percentage, or
/// the member's when the item has none); of the technicians, over the service items of the
/// orders delivered, with the member's percentage. Without sales.view_all, only the user's
/// own
async fn commissions(c: &mut Context<'_>) -> Result<Data> {
    let person = if c.can(SALES_VIEW_ALL) { c.uuid("userId") } else { Some(c.user()) };
    let name = c.user_name(c.uuid("userId")).await?;
    c.filter("Pessoa", name);
    let members = c.sql("select user_id, commission_percent from membership where tenant_id = $1");
    let percents: HashMap<Uuid, Decimal> = c.rows(&members).await?.iter().map(|r| Ok((r.at(0)?, r.at(1)?))).collect::<Result<_>>()?;
    let mut lines: Vec<Earned> = Vec::new();
    let mut index: HashMap<(&'static str, Uuid), usize> = HashMap::new();
    let mut sales = c.sql("select o.seller_id, o.id, i.total - i.apportioned_discount, i.commission_percent \
        from sales_order o join sales_order_item i on i.tenant_id = o.tenant_id and i.sales_order_id = o.id \
        where o.tenant_id = $1 and o.status = 'completed' and o.seller_id is not null");
    sales.and("o.completed_at >= ?", Some(c.start())).and("o.completed_at < ?", Some(c.end())).and("o.seller_id = ?", person);
    let mut earned = Vec::new();
    for each in c.rows(&sales).await? {
        let seller: Uuid = each.at(0)?;
        let percent: Decimal = each.at(3)?;
        let percent = if percent > Decimal::ZERO { percent } else { percents.get(&seller).copied().unwrap_or_default() };
        earned.push(("Vendedor", seller, each.at::<Uuid>(1)?, each.at::<Decimal>(2)?, percent));
    }
    let mut services = c.sql("select coalesce(i.technician_id, o.technician_id), o.id, i.total from service_order o \
        join service_order_item i on i.tenant_id = o.tenant_id and i.service_order_id = o.id where o.tenant_id = $1 \
        and o.status = 'delivered' and i.kind = 'service' and coalesce(i.technician_id, o.technician_id) is not null");
    services.and("o.delivered_at >= ?", Some(c.start())).and("o.delivered_at < ?", Some(c.end()))
        .and("coalesce(i.technician_id, o.technician_id) = ?", person);
    for each in c.rows(&services).await? {
        let technician: Uuid = each.at(0)?;
        earned.push(("Técnico", technician, each.at::<Uuid>(1)?, each.at::<Decimal>(2)?, percents.get(&technician).copied().unwrap_or_default()));
    }
    for (role, user, document, amount, percent) in earned {
        let at = match index.get(&(role, user)) {
            Some(i) => *i,
            None => {
                let person = c.user_name(Some(user)).await?.unwrap_or_default();
                lines.push(Earned { person, role, documents: HashSet::new(), base: Decimal::ZERO, commission: Decimal::ZERO });
                index.insert((role, user), lines.len() - 1);
                lines.len() - 1
            }
        };
        lines[at].add(document, amount, percent);
    }
    lines.sort_by(|a, b| a.person.cmp(&b.person).then(a.role.cmp(b.role)));
    let rows = lines.into_iter().map(|l| {
        let commission = scale(l.commission, 2);
        Row::new().with("person", l.person).with("role", l.role).with("documents", l.documents.len() as i64).with("base", l.base)
            .with("percent", (!l.base.is_zero()).then(|| scale(commission * hundred() / l.base, 2))).with("commission", commission)
    }).collect();
    Ok(Data::new(columns("commissions"), rows))
}

fn duration(seconds: i64) -> String {
    let hours = seconds / 3600;
    if hours >= 24 {
        return format!("{} d {} h", hours / 24, hours % 24);
    }
    format!("{hours} h {} min", (seconds % 3600) / 60)
}

/// The orders opened in the period by status, with their totals; the mean time from opening
/// to completion and the revenue of the delivered ones. Without service_orders.view_all,
/// only the technician's own orders
async fn service_orders(c: &mut Context<'_>) -> Result<Data> {
    let name = c.user_name(c.uuid("technicianId")).await?;
    c.filter("Técnico", name);
    let technician = if c.can("service_orders.view_all") { c.uuid("technicianId") } else { Some(c.user()) };
    let mut sql = c.sql("select o.status, o.total, o.opened_at, o.completed_at from service_order o where o.tenant_id = $1");
    sql.and("o.opened_at >= ?", Some(c.start())).and("o.opened_at < ?", Some(c.end())).and("o.technician_id = ?", technician);
    let statuses = enums::values("serviceOrderStatus");
    let mut counts = vec![0i64; statuses.len()];
    let mut totals = vec![Decimal::ZERO; statuses.len()];
    let (mut seconds, mut timed, mut delivered) = (0i64, 0i64, 0i64);
    let mut revenue = Decimal::ZERO;
    for each in c.rows(&sql).await? {
        let status: String = each.at(0)?;
        let total: Decimal = each.at(1)?;
        if let Some(i) = statuses.iter().position(|s| *s == status) {
            counts[i] += 1;
            totals[i] += total;
        }
        let opened: Instant = each.at(2)?;
        if let Some(completed) = each.at::<Option<Instant>>(3)? {
            seconds += (completed - opened).num_seconds();
            timed += 1;
        }
        if status == "delivered" {
            revenue += total;
            delivered += 1;
        }
    }
    let rows = statuses.iter().enumerate().filter(|(i, _)| counts[*i] > 0)
        .map(|(i, s)| Row::new().with("status", enums::label("serviceOrderStatus", s)).with("count", counts[i]).with("total", totals[i]))
        .collect();
    let mut notes = Vec::new();
    if timed > 0 {
        notes.push(format!("Tempo médio de atendimento (abertura à conclusão): {} em {timed} {}", duration(seconds / timed),
            if timed == 1 { "OS concluída" } else { "OS concluídas" }));
    }
    notes.push(format!("Faturamento das entregues: {} em {delivered} OS", brl(revenue)));
    Ok(Data { columns: columns("service-orders"), rows, notes })
}

/// The installments due in the period with partner, document, amount, paid and balance,
/// grouped by status with their subtotals. The cancelled ones only when asked for
async fn financial_titles(c: &mut Context<'_>) -> Result<Data> {
    let (kind, status) = (c.string("kind"), c.string("status"));
    c.filter("Tipo", label("financialTitleKind", kind.as_deref()));
    c.filter("Situação", label("financialInstallmentStatus", status.as_deref()));
    let partner = c.name_of("partner", "partnerId").await?;
    c.filter("Parceiro", partner);
    let mut sql = c.sql("select i.status, i.due_date, p.name, t.code, i.installment_number, i.installments_count, \
        t.document_number, t.description, i.amount, i.paid_amount from financial_title t \
        join financial_installment i on i.tenant_id = t.tenant_id and i.title_id = t.id \
        left join partner p on p.tenant_id = t.tenant_id and p.id = t.partner_id where t.tenant_id = $1");
    sql.and("t.kind = ?", kind).and("i.due_date >= ?", c.date("dateFrom")).and("i.due_date <= ?", c.date("dateTo"))
        .when(status.is_none(), "i.status <> 'cancelled'").and("i.status = ?", status)
        .and("t.partner_id = ?", c.uuid("partnerId"))
        .push(" order by case i.status when 'open' then 0 when 'partial' then 1 when 'paid' then 2 else 3 end, \
            i.due_date, t.number, i.installment_number");
    let mut rows = Vec::new();
    for each in c.rows(&sql).await? {
        let status: String = each.at(0)?;
        let (amount, paid): (Decimal, Decimal) = (each.at(8)?, each.at(9)?);
        let remaining = if status == "cancelled" { zero2() } else { amount - paid };
        rows.push(Row::new().with("group", enums::label("financialInstallmentStatus", &status)).with("dueDate", each.at::<NaiveDate>(1)?)
            .with("partner", each.at::<Option<String>>(2)?)
            .with("code", format!("{} {}/{}", each.at::<String>(3)?, each.at::<i16>(4)?, each.at::<i16>(5)?))
            .with("document", each.at::<Option<String>>(6)?).with("description", each.at::<String>(7)?)
            .with("amount", amount).with("paid", paid).with("remaining", remaining));
    }
    Ok(Data::new(columns("financial-titles"), rows))
}

fn transactions(sql: &mut super::Sql, account: Option<Uuid>) {
    sql.and("t.account_id = ?", account).when(account.is_none(), "t.kind <> 'transfer'");
}

/// Money in and out by day and the accumulated balance from the balance before the period.
/// realized takes the transactions; projected adds, from today on, the balances of the open
/// installments by their due dates. Without an account, the transfers between accounts are
/// left out (they cancel each other)
async fn cash_flow(c: &mut Context<'_>) -> Result<Data> {
    let account = c.uuid("accountId");
    let projected = c.string_or("mode", "") == "projected";
    let name = c.name_of("financial_account", "accountId").await?;
    c.filter("Conta", name);
    c.filter("Modo", Some(if projected { "projetado" } else { "realizado" }));
    let from = c.date("dateFrom").unwrap_or_else(clock::today);
    let to = c.date("dateTo").unwrap_or_else(clock::today);
    let mut accounts = c.sql("select coalesce(sum(a.opening_balance), 0) from financial_account a where a.tenant_id = $1");
    accounts.and("a.id = ?", account);
    let mut opening: Decimal = c.rows(&accounts).await?[0].at(0)?;
    let mut before = c.sql("select coalesce(sum(case when t.direction = 'credit' then t.amount else -t.amount end), 0) \
        from financial_transaction t where t.tenant_id = $1");
    transactions(&mut before, account);
    before.and("t.transaction_date < ?", Some(from));
    opening += c.rows(&before).await?[0].at::<Decimal>(0)?;
    let mut days: BTreeMap<NaiveDate, (Decimal, Decimal)> = BTreeMap::new();
    let mut add = |day: NaiveDate, inflow: Decimal, outflow: Decimal| {
        let f = days.entry(day).or_insert((zero2(), zero2()));
        f.0 += inflow;
        f.1 += outflow;
    };
    let mut period = c.sql("select t.transaction_date, sum(case when t.direction = 'credit' then t.amount else 0 end), \
        sum(case when t.direction = 'debit' then t.amount else 0 end) from financial_transaction t where t.tenant_id = $1");
    transactions(&mut period, account);
    period.and("t.transaction_date >= ?", Some(from)).and("t.transaction_date <= ?", Some(to)).push(" group by t.transaction_date");
    for each in c.rows(&period).await? {
        add(each.at(0)?, each.at(1)?, each.at(2)?);
    }
    let today = clock::today();
    let mut expected = None;
    if projected && to >= today {
        let start = from.max(today);
        let mut open = c.sql("select i.due_date, t.kind, sum(i.amount - i.paid_amount) from financial_title t \
            join financial_installment i on i.tenant_id = t.tenant_id and i.title_id = t.id where t.tenant_id = $1 \
            and i.status in ('open', 'partial')");
        open.and("i.due_date >= ?", Some(start)).and("i.due_date <= ?", Some(to)).push(" group by i.due_date, t.kind");
        for each in c.rows(&open).await? {
            let remaining: Decimal = each.at(2)?;
            if each.at::<String>(1)? == "receivable" {
                add(each.at(0)?, remaining, Decimal::ZERO);
            } else {
                add(each.at(0)?, Decimal::ZERO, remaining);
            }
        }
        expected = Some(format!("parcelas em aberto a partir de {}", day(start)));
    }
    c.filter("Previsto", expected);
    let mut balance = opening;
    let rows = days.into_iter().map(|(d, (inflow, outflow))| {
        let net = inflow - outflow;
        balance += net;
        Row::new().with("date", d).with("inflow", inflow).with("outflow", outflow).with("net", net).with("balance", balance)
    }).collect();
    Ok(Data { columns: columns("cash-flow"), rows, notes: vec![format!("Saldo inicial: {}", brl(opening)), format!("Saldo final: {}", brl(balance))] })
}

/// The groups in the order of the statement, with their label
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
    (!gross.is_zero()).then(|| scale(amount * hundred() / gross, 2))
}

fn dre_line(label: &str, amount: Decimal, gross: Decimal) -> Row {
    Row::new().with("line", label).with("amount", amount).with("percent", percent_of(amount, gross))
}

/// The simplified income statement, by competence: the titles not cancelled whose
/// competence date is in the period, plus the transactions with a category that do not
/// settle a title (manual ones, card fees), each by its category's dre_group. Expenses come
/// negative; the percentages are over the gross revenue
async fn dre(c: &mut Context<'_>) -> Result<Data> {
    let month = c.date("month");
    let (from, to) = match month {
        Some(m) => (Some(m), Some(crate::ledger::add_months(m, 1) - chrono::Duration::days(1))),
        None => (c.date("dateFrom"), c.date("dateTo")),
    };
    let (Some(from), Some(to)) = (from, to) else {
        return Err(Error::invalid("month", "Informe o mês ou o período (dateFrom e dateTo)."));
    };
    if let Some(m) = month {
        c.filter("Mês", Some(m.format("%m/%Y").to_string()));
    }
    let categories = c.rows(&c.sql("select id, code, name, kind, dre_group from financial_category \
        where tenant_id = $1 and parent_id is not null order by code")).await?;
    // The amount of each category, positive in its own sense (income in, expense out)
    let mut amounts: HashMap<Uuid, Decimal> = HashMap::new();
    let mut titles = c.sql("select category_id, sum(total_amount) from financial_title where tenant_id = $1 \
        and status <> 'cancelled' and coalesce(competence_date, issue_date) between ");
    titles.value(from).push(" and ").value(to).push(" group by category_id");
    for each in c.rows(&titles).await? {
        *amounts.entry(each.at(0)?).or_default() += each.at::<Decimal>(1)?;
    }
    let mut moves = c.sql("select t.category_id, c.kind, sum(case when t.direction = 'credit' then t.amount else -t.amount end) \
        from financial_transaction t join financial_category c on c.tenant_id = t.tenant_id and c.id = t.category_id \
        where t.tenant_id = $1 and t.kind <> 'settlement' \
        and not exists (select 1 from financial_transaction r where r.tenant_id = t.tenant_id and r.id = t.reversal_of and r.kind = 'settlement') \
        and t.transaction_date between ");
    moves.value(from).push(" and ").value(to).push(" group by t.category_id, c.kind");
    for each in c.rows(&moves).await? {
        let signed: Decimal = each.at(2)?;
        let signed = if each.at::<String>(1)? == "income" { signed } else { -signed };
        *amounts.entry(each.at(0)?).or_default() += signed;
    }
    let mut totals: HashMap<&str, Decimal> = GROUPS.iter().map(|g| (g.0, zero2())).collect();
    let mut lines: HashMap<&str, Vec<Row>> = HashMap::new();
    for category in &categories {
        let id: Uuid = category.at(0)?;
        let Some(amount) = amounts.get(&id).copied().filter(|a| !a.is_zero()) else { continue };
        let dre_group: Option<String> = category.at(4)?;
        let group = GROUPS.iter().find(|g| Some(g.0) == dre_group.as_deref()).map_or("other", |g| g.0);
        let value = if category.at::<String>(3)? == "income" { amount } else { -amount };
        *totals.get_mut(group).expect("group") += value;
        lines.entry(group).or_default().push(Row::new()
            .with("line", format!("    {} {}", category.at::<Option<String>>(1)?.unwrap_or_default(), category.at::<String>(2)?)).with("amount", value));
    }
    let gross = totals["gross_revenue"];
    let mut rows = Vec::new();
    let mut result = zero2();
    for (group, title) in GROUPS {
        rows.push(dre_line(title, totals[group], gross));
        for mut each in lines.remove(group).unwrap_or_default() {
            let amount = each.get("amount").number().unwrap_or_default();
            each.set("percent", percent_of(amount, gross));
            rows.push(each);
        }
        result += totals[group];
        match group {
            "deductions" => rows.push(dre_line("= Receita líquida", result, gross)),
            "cogs" => rows.push(dre_line("= Lucro bruto", result, gross)),
            "operating_expenses" => rows.push(dre_line("= Resultado operacional", result, gross)),
            _ => {}
        }
    }
    rows.push(dre_line("= Resultado líquido", result, gross));
    Ok(Data::new(columns("dre"), rows))
}

const RANGES: [&str; 4] = ["days30", "days60", "days90", "over90"];

/// By partner, the balance of the installments past due today in the ranges 1–30, 31–60,
/// 61–90 and over 90 days
async fn aging(c: &mut Context<'_>) -> Result<Data> {
    let kind = c.string_or("kind", "receivable");
    let today = clock::today();
    c.filter("Tipo", label("financialTitleKind", Some(&kind)));
    c.filter("Posição em", Some(day(today)));
    let mut sql = c.sql("select coalesce(p.name, 'Sem parceiro'), i.due_date, i.amount - i.paid_amount from financial_title t \
        join financial_installment i on i.tenant_id = t.tenant_id and i.title_id = t.id \
        left join partner p on p.tenant_id = t.tenant_id and p.id = t.partner_id \
        where t.tenant_id = $1 and i.status in ('open', 'partial') and t.kind = ");
    sql.value(kind).push(" and i.due_date < ").value(today);
    let mut partners: Vec<Row> = Vec::new();
    let mut index: HashMap<String, usize> = HashMap::new();
    for each in c.rows(&sql).await? {
        let due: NaiveDate = each.at(1)?;
        let days = (today - due).num_days();
        let bucket = match days {
            ..=30 => "days30",
            31..=60 => "days60",
            61..=90 => "days90",
            _ => "over90",
        };
        let remaining: Decimal = each.at(2)?;
        let name: String = each.at(0)?;
        let at = *index.entry(name.clone()).or_insert_with(|| {
            let mut r = Row::new().with("partner", name).with("total", zero2());
            for key in RANGES {
                r.set(key, zero2());
            }
            partners.push(r);
            partners.len() - 1
        });
        let r = &mut partners[at];
        let (value, total) = (r.get(bucket).number().unwrap_or_default(), r.get("total").number().unwrap_or_default());
        r.set(bucket, value + remaining);
        r.set("total", total + remaining);
    }
    partners.sort_by_key(|p| std::cmp::Reverse(p.get("total").number()));
    Ok(Data::new(columns("aging"), partners))
}

/// The sales of a session by payment method, and the opening, withdrawals, supplies,
/// expected, declared and difference. The operator of the session, or whoever has
/// cash_sessions.read_all
async fn cash_session(c: &mut Context<'_>) -> Result<Data> {
    let id = c.uuid("sessionId").unwrap_or_default();
    let session = crud::find_visible::<CashSessions>(c.txn, c.actor, id, false).await?.ok_or(Error::NotFound)?;
    let (summary, _) = cash::summary_of(c.txn, c.tenant(), &session).await?;
    let operator = c.user_name(Some(session.operator_id)).await?;
    c.filter("Operador", operator);
    c.filter("Aberto em", Some(cell_text(&Cell::Instant(session.opened_at))));
    c.filter("Fechado em", Some(session.closed_at.map_or_else(|| "em aberto".to_string(), |at| cell_text(&Cell::Instant(at)))));
    let amount = |text: &str| text.parse::<Decimal>().unwrap_or_default();
    let rows = summary.methods.iter().map(|m| Row::new().with("method", m.name.clone()).with("amount", amount(&m.amount))).collect();
    let mut notes = vec![
        format!("Abertura: {}", brl(amount(&summary.opening_amount))),
        format!("Vendas em dinheiro: {}", brl(amount(&summary.cash_sales))),
        format!("Suprimentos: {}", brl(amount(&summary.supplies))),
        format!("Sangrias: {}", brl(amount(&summary.withdrawals))),
        format!("Esperado em dinheiro: {}", brl(amount(&summary.expected))),
    ];
    if let Some(declared) = session.closing_amount_declared {
        notes.push(format!("Declarado: {}", brl(declared)));
        notes.push(format!("Diferença: {}", brl(session.difference.unwrap_or_default())));
    }
    Ok(Data { columns: columns("cash-session"), rows, notes })
}
