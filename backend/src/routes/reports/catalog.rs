use std::collections::HashMap;

use chrono::{DateTime, Duration, NaiveDate, Utc};
use rust_decimal::Decimal;
use sqlx::{FromRow, Postgres, QueryBuilder};
use uuid::Uuid;

use crate::catalog::enums;
use crate::core::{
    error::{AppError, AppResult},
    ids::{start_of_day_brt, today_brt},
};
use crate::routes::finance::service::{add_months, scale2};

use super::{
    CASH_READ_ALL, ColKind, Column, ParamDef, ParamKind, ReportAccess, ReportContext, ReportData,
    ReportDef, ReportRow, VIEW_COST,
};

const fn p_opt(name: &'static str, label: &'static str, kind: ParamKind) -> ParamDef {
    ParamDef {
        name,
        label,
        kind,
        required: false,
        default: None,
        list: &[],
        enum_name: None,
    }
}

const fn p_req(name: &'static str, label: &'static str, kind: ParamKind) -> ParamDef {
    ParamDef {
        name,
        label,
        kind,
        required: true,
        default: None,
        list: &[],
        enum_name: None,
    }
}

const fn p_choice(
    name: &'static str,
    label: &'static str,
    default: &'static str,
    list: &'static [&'static str],
) -> ParamDef {
    ParamDef {
        name,
        label,
        kind: ParamKind::Enum,
        required: false,
        default: Some(default),
        list,
        enum_name: None,
    }
}

const fn p_enum(
    name: &'static str,
    label: &'static str,
    required: bool,
    enum_name: &'static str,
) -> ParamDef {
    ParamDef {
        name,
        label,
        kind: ParamKind::Enum,
        required,
        default: None,
        list: &[],
        enum_name: Some(enum_name),
    }
}

const fn p_flag(name: &'static str, label: &'static str, default: &'static str) -> ParamDef {
    ParamDef {
        name,
        label,
        kind: ParamKind::Boolean,
        required: false,
        default: Some(default),
        list: &[],
        enum_name: None,
    }
}

const fn p_dec(name: &'static str, label: &'static str, default: &'static str) -> ParamDef {
    ParamDef {
        name,
        label,
        kind: ParamKind::Decimal,
        required: false,
        default: Some(default),
        list: &[],
        enum_name: None,
    }
}

// ---------------------------------------------------------------------------
// Static Catalog of all 16 reports
// ---------------------------------------------------------------------------

static REPORTS: &[ReportDef] = &[
    // 1. Price list
    ReportDef {
        id: "price-list",
        title: "Tabela de preços",
        description: "Produtos e serviços ativos com preço de venda e promocional.",
        file_name: "lista-de-precos",
        access: ReportAccess::Permission("reports.sales"),
        landscape: false,
        group: "",
        columns: &[
            Column::text("sku", "SKU"),
            Column::text("barcode", "Código de barras"),
            Column::text("name", "Produto"),
            Column::text("category", "Categoria"),
            Column::text("unit", "Unidade"),
            Column::typed("salePrice", "Preço de venda", ColKind::Money),
            Column::typed("promoPrice", "Promocional", ColKind::Money),
        ],
        params: &[
            p_opt("categoryId", "Categoria", ParamKind::Uuid),
            p_opt("brandId", "Marca", ParamKind::Uuid),
            p_enum("kind", "Tipo", false, "productKind"),
            p_flag("onlyActive", "Somente ativos", "true"),
        ],
    },
    // 2. Stock position
    ReportDef {
        id: "stock-position",
        title: "Posição de estoque",
        description: "Saldo atual, reservado e disponível por produto e depósito.",
        file_name: "posicao-de-estoque",
        access: ReportAccess::Permission("reports.stock"),
        landscape: true,
        group: "Depósito",
        columns: &[
            Column::text("sku", "SKU"),
            Column::text("name", "Produto"),
            Column::text("category", "Categoria"),
            Column::text("unit", "Un."),
            Column::summed("quantity", "Saldo", ColKind::Quantity),
            Column::summed("reserved", "Reservado", ColKind::Quantity),
            Column::summed("available", "Disponível", ColKind::Quantity),
            Column::typed("minStock", "Mínimo", ColKind::Quantity),
        ],
        params: &[
            p_opt("storeId", "Loja", ParamKind::Uuid),
            p_opt("warehouseId", "Depósito", ParamKind::Uuid),
            p_opt("categoryId", "Categoria", ParamKind::Uuid),
            p_flag("onlyPositive", "Somente com saldo", "false"),
        ],
    },
    // 3. Stock valuation
    ReportDef {
        id: "stock-valuation",
        title: "Valorização de estoque",
        description: "Valor do estoque a custo médio e a preço de venda.",
        file_name: "valorizacao-de-estoque",
        access: ReportAccess::WithCost("reports.stock"),
        landscape: true,
        group: "Depósito",
        columns: &[
            Column::text("sku", "SKU"),
            Column::text("name", "Produto"),
            Column::text("unit", "Un."),
            Column::summed("quantity", "Saldo", ColKind::Quantity),
            Column::typed("averageCost", "Custo médio", ColKind::Money),
            Column::money("totalCost", "Custo total"),
            Column::typed("salePrice", "Preço venda", ColKind::Money),
            Column::money("totalSale", "Valor venda"),
        ],
        params: &[
            p_opt("storeId", "Loja", ParamKind::Uuid),
            p_opt("warehouseId", "Depósito", ParamKind::Uuid),
            p_opt("categoryId", "Categoria", ParamKind::Uuid),
        ],
    },
    // 4. Stock movements
    ReportDef {
        id: "stock-movements",
        title: "Movimentações de estoque",
        description: "Entradas e saídas do estoque no período.",
        file_name: "movimentacoes-de-estoque",
        access: ReportAccess::Permission("reports.stock"),
        landscape: true,
        group: "",
        columns: &[
            Column::typed("occurredAt", "Data/Hora", ColKind::DateTime),
            Column::text("warehouse", "Depósito"),
            Column::text("sku", "SKU"),
            Column::text("product", "Produto"),
            Column::text("direction", "Tipo"),
            Column::text("reason", "Motivo"),
            Column::summed("quantity", "Quantidade", ColKind::Quantity),
            Column::typed("balanceAfter", "Saldo após", ColKind::Quantity),
            Column::money("totalCost", "Custo total"),
        ],
        params: &[
            p_req("dateFrom", "Data inicial", ParamKind::Date),
            p_req("dateTo", "Data final", ParamKind::Date),
            p_opt("storeId", "Loja", ParamKind::Uuid),
            p_opt("warehouseId", "Depósito", ParamKind::Uuid),
            p_opt("productId", "Produto", ParamKind::Uuid),
            p_enum("direction", "Tipo", false, "stockMovementDirection"),
            p_enum("reason", "Motivo", false, "stockMovementReason"),
        ],
    },
    // 5. Low stock
    ReportDef {
        id: "low-stock",
        title: "Produtos abaixo do estoque mínimo",
        description: "Produtos ativos com saldo disponível abaixo do mínimo cadastrado.",
        file_name: "estoque-minimo",
        access: ReportAccess::Permission("reports.stock"),
        landscape: false,
        group: "",
        columns: &[
            Column::text("sku", "SKU"),
            Column::text("name", "Produto"),
            Column::text("category", "Categoria"),
            Column::text("unit", "Un."),
            Column::typed("available", "Disponível", ColKind::Quantity),
            Column::typed("minStock", "Mínimo", ColKind::Quantity),
            Column::summed("shortage", "Falta", ColKind::Quantity),
        ],
        params: &[
            p_opt("storeId", "Loja", ParamKind::Uuid),
            p_opt("warehouseId", "Depósito", ParamKind::Uuid),
            p_opt("categoryId", "Categoria", ParamKind::Uuid),
        ],
    },
    // 6. Inventory count sheet
    ReportDef {
        id: "inventory-count-sheet",
        title: "Ficha de contagem de inventário",
        description: "Lista de produtos para conferência física de estoque.",
        file_name: "ficha-de-inventario",
        access: ReportAccess::Permission("reports.stock"),
        landscape: false,
        group: "",
        columns: &[
            Column::text("location", "Localização"),
            Column::text("sku", "SKU"),
            Column::text("barcode", "Código de barras"),
            Column::text("name", "Produto"),
            Column::text("unit", "Un."),
            Column::typed("systemQuantity", "Sistema", ColKind::Quantity),
            Column::text("counted", "Contagem"),
        ],
        params: &[
            p_req("warehouseId", "Depósito", ParamKind::Uuid),
            p_opt("categoryId", "Categoria", ParamKind::Uuid),
            p_flag("showSystem", "Mostrar saldo do sistema", "true"),
        ],
    },
    // 7. ABC curve
    ReportDef {
        id: "abc-curve",
        title: "Curva ABC de vendas",
        description: "Classificação dos produtos por participação no faturamento do período.",
        file_name: "curva-abc",
        access: ReportAccess::Permission("reports.sales"),
        landscape: true,
        group: "",
        columns: &[
            Column::text("class", "Classe"),
            Column::text("sku", "SKU"),
            Column::text("name", "Produto"),
            Column::summed("quantity", "Quantidade", ColKind::Quantity),
            Column::money("revenue", "Faturamento"),
            Column::typed("share", "Participação", ColKind::Percent),
            Column::typed("accumulated", "Acumulado", ColKind::Percent),
        ],
        params: &[
            p_req("dateFrom", "Data inicial", ParamKind::Date),
            p_req("dateTo", "Data final", ParamKind::Date),
            p_opt("storeId", "Loja", ParamKind::Uuid),
            p_opt("categoryId", "Categoria", ParamKind::Uuid),
            p_dec("cutA", "Corte A (%)", "80"),
            p_dec("cutB", "Corte B (%)", "95"),
        ],
    },
    // 8. Sales summary
    ReportDef {
        id: "sales",
        title: "Vendas por período",
        description: "Resumo de vendas concluídas agrupadas por dia, loja, vendedor, cliente ou forma de pagamento.",
        file_name: "vendas",
        access: ReportAccess::Permission("reports.sales"),
        landscape: true,
        group: "",
        columns: &[
            Column::text("label", "Agrupamento"),
            Column::summed("count", "Vendas", ColKind::Integer),
            Column::money("subtotal", "Subtotal"),
            Column::money("discount", "Desconto"),
            Column::money("total", "Total"),
            Column::typed("averageTicket", "Ticket médio", ColKind::Money),
            Column::money("cost", "Custo"),
            Column::money("margin", "Margem"),
        ],
        params: &[
            p_req("dateFrom", "Data inicial", ParamKind::Date),
            p_req("dateTo", "Data final", ParamKind::Date),
            p_opt("storeId", "Loja", ParamKind::Uuid),
            p_opt("sellerId", "Vendedor", ParamKind::Uuid),
            p_choice(
                "groupBy",
                "Agrupar por",
                "day",
                &["day", "store", "seller", "customer", "payment_method"],
            ),
        ],
    },
    // 9. Sales orders
    ReportDef {
        id: "sales-orders",
        title: "Pedidos de venda",
        description: "Listagem detalhada dos pedidos de venda no período.",
        file_name: "pedidos-de-venda",
        access: ReportAccess::Permission("reports.sales"),
        landscape: true,
        group: "",
        columns: &[
            Column::text("code", "Código"),
            Column::typed("issueDate", "Data", ColKind::Date),
            Column::text("status", "Status"),
            Column::text("store", "Loja"),
            Column::text("customer", "Cliente"),
            Column::text("seller", "Vendedor"),
            Column::money("discount", "Desconto"),
            Column::money("total", "Total"),
            Column::money("cost", "Custo"),
        ],
        params: &[
            p_req("dateFrom", "Data inicial", ParamKind::Date),
            p_req("dateTo", "Data final", ParamKind::Date),
            p_opt("storeId", "Loja", ParamKind::Uuid),
            p_opt("sellerId", "Vendedor", ParamKind::Uuid),
            p_opt("customerId", "Cliente", ParamKind::Uuid),
            p_enum("status", "Status", false, "salesOrderStatus"),
        ],
    },
    // 10. Commissions
    ReportDef {
        id: "commissions",
        title: "Comissões de vendedores",
        description: "Cálculo de comissões sobre vendas concluídas no período.",
        file_name: "comissoes",
        access: ReportAccess::Permission("reports.sales"),
        landscape: true,
        group: "Vendedor",
        columns: &[
            Column::text("code", "Venda"),
            Column::typed("completedAt", "Concluída em", ColKind::DateTime),
            Column::text("customer", "Cliente"),
            Column::money("baseAmount", "Base de cálculo"),
            Column::typed("rate", "Taxa", ColKind::Percent),
            Column::money("commission", "Comissão"),
        ],
        params: &[
            p_req("dateFrom", "Data inicial", ParamKind::Date),
            p_req("dateTo", "Data final", ParamKind::Date),
            p_opt("storeId", "Loja", ParamKind::Uuid),
            p_opt("sellerId", "Vendedor", ParamKind::Uuid),
        ],
    },
    // 11. Service orders
    ReportDef {
        id: "service-orders",
        title: "Ordens de serviço",
        description: "Listagem de ordens de serviço abertas no período.",
        file_name: "ordens-de-servico",
        access: ReportAccess::Permission("reports.sales"),
        landscape: true,
        group: "",
        columns: &[
            Column::text("code", "OS"),
            Column::typed("openedAt", "Abertura", ColKind::DateTime),
            Column::text("status", "Status"),
            Column::text("priority", "Prioridade"),
            Column::text("customer", "Cliente"),
            Column::text("technician", "Técnico"),
            Column::money("products", "Peças"),
            Column::money("services", "Serviços"),
            Column::money("total", "Total"),
        ],
        params: &[
            p_req("dateFrom", "Data inicial", ParamKind::Date),
            p_req("dateTo", "Data final", ParamKind::Date),
            p_opt("storeId", "Loja", ParamKind::Uuid),
            p_opt("technicianId", "Técnico", ParamKind::Uuid),
            p_enum("status", "Status", false, "serviceOrderStatus"),
        ],
    },
    // 12. Financial titles
    ReportDef {
        id: "financial-titles",
        title: "Contas a pagar e a receber",
        description: "Parcelas de títulos financeiros por vencimento ou competência.",
        file_name: "titulos-financeiros",
        access: ReportAccess::Permission("reports.financial"),
        landscape: true,
        group: "",
        columns: &[
            Column::text("kind", "Tipo"),
            Column::text("code", "Título"),
            Column::text("installment", "Parcela"),
            Column::text("partner", "Parceiro"),
            Column::text("category", "Categoria"),
            Column::typed("dueDate", "Vencimento", ColKind::Date),
            Column::text("status", "Status"),
            Column::money("amount", "Valor"),
            Column::money("paidAmount", "Pago"),
            Column::money("openAmount", "Em aberto"),
        ],
        params: &[
            p_req("dateFrom", "Vencimento inicial", ParamKind::Date),
            p_req("dateTo", "Vencimento final", ParamKind::Date),
            p_enum("kind", "Tipo", false, "titleKind"),
            p_enum("status", "Status", false, "installmentStatus"),
            p_opt("partnerId", "Parceiro", ParamKind::Uuid),
            p_opt("categoryId", "Categoria", ParamKind::Uuid),
            p_opt("storeId", "Loja", ParamKind::Uuid),
        ],
    },
    // 13. Cash flow
    ReportDef {
        id: "cash-flow",
        title: "Fluxo de caixa",
        description: "Entradas, saídas e saldo diário realizado e previsto.",
        file_name: "fluxo-de-caixa",
        access: ReportAccess::Permission("reports.financial"),
        landscape: true,
        group: "",
        columns: &[
            Column::typed("date", "Data", ColKind::Date),
            Column::money("realizedIn", "Entradas realiz."),
            Column::money("realizedOut", "Saídas realiz."),
            Column::money("projectedIn", "A receber"),
            Column::money("projectedOut", "A pagar"),
            Column::money("net", "Resultado"),
            Column::typed("balance", "Saldo acumulado", ColKind::Money),
        ],
        params: &[
            p_req("dateFrom", "Data inicial", ParamKind::Date),
            p_req("dateTo", "Data final", ParamKind::Date),
            p_opt("accountId", "Conta", ParamKind::Uuid),
            p_opt("storeId", "Loja", ParamKind::Uuid),
        ],
    },
    // 14. DRE
    ReportDef {
        id: "dre",
        title: "DRE simplificado",
        description: "Demonstrativo de resultado por categoria financeira no período.",
        file_name: "dre",
        access: ReportAccess::Permission("reports.financial"),
        landscape: false,
        group: "Tipo",
        columns: &[
            Column::text("code", "Código"),
            Column::text("category", "Categoria"),
            Column::money("amount", "Valor"),
            Column::typed("share", "% Receita", ColKind::Percent),
        ],
        params: &[
            p_req("dateFrom", "Data inicial", ParamKind::Date),
            p_req("dateTo", "Data final", ParamKind::Date),
            p_choice("regime", "Regime", "cash", &["cash", "accrual"]),
            p_opt("storeId", "Loja", ParamKind::Uuid),
            p_opt("costCenterId", "Centro de custo", ParamKind::Uuid),
        ],
    },
    // 15. Aging
    ReportDef {
        id: "aging",
        title: "Inadimplência por faixa de atraso",
        description: "Parcelas vencidas agrupadas por faixa de dias em atraso.",
        file_name: "inadimplencia",
        access: ReportAccess::Permission("reports.financial"),
        landscape: true,
        group: "Faixa",
        columns: &[
            Column::text("partner", "Parceiro"),
            Column::text("code", "Título"),
            Column::text("installment", "Parcela"),
            Column::typed("dueDate", "Vencimento", ColKind::Date),
            Column::typed("daysOverdue", "Dias atraso", ColKind::Integer),
            Column::money("openAmount", "Em aberto"),
        ],
        params: &[
            p_choice("kind", "Tipo", "receivable", &["receivable", "payable"]),
            p_opt("partnerId", "Parceiro", ParamKind::Uuid),
            p_opt("storeId", "Loja", ParamKind::Uuid),
        ],
    },
    // 16. Cash session closing
    ReportDef {
        id: "cash-session",
        title: "Fechamento de caixa",
        description: "Movimentação detalhada e conferência de uma sessão de caixa.",
        file_name: "fechamento-de-caixa",
        access: ReportAccess::CashSession,
        landscape: false,
        group: "",
        columns: &[
            Column::text("description", "Descrição"),
            Column::text("kind", "Tipo"),
            Column::money("amount", "Valor"),
        ],
        params: &[p_req("sessionId", "Sessão de caixa", ParamKind::Uuid)],
    },
];

pub fn all_reports() -> &'static [ReportDef] {
    REPORTS
}

pub async fn execute_report(id: &str, ctx: &mut ReportContext<'_>) -> AppResult<ReportData> {
    match id {
        "price-list" => run_price_list(ctx).await,
        "stock-position" => run_stock_position(ctx).await,
        "stock-valuation" => run_stock_valuation(ctx).await,
        "stock-movements" => run_stock_movements(ctx).await,
        "low-stock" => run_low_stock(ctx).await,
        "inventory-count-sheet" => run_inventory_count_sheet(ctx).await,
        "abc-curve" => run_abc_curve(ctx).await,
        "sales" => run_sales(ctx).await,
        "sales-orders" => run_sales_orders(ctx).await,
        "commissions" => run_commissions(ctx).await,
        "service-orders" => run_service_orders(ctx).await,
        "financial-titles" => run_financial_titles(ctx).await,
        "cash-flow" => run_cash_flow(ctx).await,
        "dre" => run_dre(ctx).await,
        "aging" => run_aging(ctx).await,
        "cash-session" => run_cash_session(ctx).await,
        _ => Err(AppError::not_found()),
    }
}

fn def_columns(id: &str) -> Vec<Column> {
    REPORTS
        .iter()
        .find(|r| r.id == id)
        .map(|r| r.columns.to_vec())
        .unwrap_or_default()
}

fn without_cols(cols: Vec<Column>, drop: &[&str]) -> Vec<Column> {
    cols.into_iter().filter(|c| !drop.contains(&c.key)).collect()
}

fn push_store_filter<'a>(
    qb: &mut QueryBuilder<'a, Postgres>,
    col: &str,
    store_param: Option<Uuid>,
    scope: Option<Vec<Uuid>>,
) {
    if let Some(sid) = store_param {
        qb.push(format!(" AND {col} = "));
        qb.push_bind(sid);
    } else if let Some(s) = scope {
        if !s.is_empty() {
            qb.push(format!(" AND {col} = ANY("));
            qb.push_bind(s);
            qb.push(")");
        }
    }
}

// ---------------------------------------------------------------------------
// 1. Price List
// ---------------------------------------------------------------------------
async fn run_price_list(ctx: &mut ReportContext<'_>) -> AppResult<ReportData> {
    let only_active = ctx.bool_val("onlyActive").unwrap_or(true);
    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(
        r#"
        SELECT p.sku, p.barcode, p.name, COALESCE(c.name, '') AS category, u.code AS unit,
               p.sale_price, p.promo_price
        FROM public.product p
        JOIN public.unit u ON u.tenant_id = p.tenant_id AND u.id = p.unit_id
        LEFT JOIN public.product_category c ON c.tenant_id = p.tenant_id AND c.id = p.category_id
        WHERE p.tenant_id = "#,
    );
    qb.push_bind(ctx.tenant);
    if only_active {
        qb.push(" AND p.active");
    }
    if let Some(cid) = ctx.uuid("categoryId") {
        qb.push(" AND p.category_id = ");
        qb.push_bind(cid);
        if let Some(n) = ctx.lookup_name("product_category", cid).await {
            ctx.add_filter("Categoria", n);
        }
    }
    if let Some(bid) = ctx.uuid("brandId") {
        qb.push(" AND p.brand_id = ");
        qb.push_bind(bid);
        if let Some(n) = ctx.lookup_name("brand", bid).await {
            ctx.add_filter("Marca", n);
        }
    }
    if let Some(k) = ctx.text("kind").map(ToOwned::to_owned) {
        qb.push(" AND p.kind = ");
        qb.push_bind(k.clone());
        ctx.add_filter("Tipo", enums::label("productKind", &k));
    }
    qb.push(" ORDER BY p.name, p.sku");

    #[derive(FromRow)]
    struct Row {
        sku: String,
        barcode: Option<String>,
        name: String,
        category: String,
        unit: String,
        sale_price: Decimal,
        promo_price: Option<Decimal>,
    }
    let list: Vec<Row> = qb.build_query_as().fetch_all(ctx.db).await?;
    let rows = list
        .into_iter()
        .map(|r| {
            ReportRow::new()
                .with("sku", r.sku)
                .with("barcode", r.barcode)
                .with("name", r.name)
                .with("category", r.category)
                .with("unit", r.unit)
                .with("salePrice", scale2(r.sale_price))
                .with("promoPrice", r.promo_price.map(scale2))
        })
        .collect();
    Ok(ReportData::new(def_columns("price-list"), rows))
}

// ---------------------------------------------------------------------------
// 2. Stock Position
// ---------------------------------------------------------------------------
async fn run_stock_position(ctx: &mut ReportContext<'_>) -> AppResult<ReportData> {
    let store = ctx.require_store_param()?;
    let only_pos = ctx.bool_val("onlyPositive").unwrap_or(false);
    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(
        r#"
        SELECT w.name AS warehouse, p.sku, p.name, COALESCE(c.name, '') AS category, u.code AS unit,
               b.quantity, b.reserved_quantity, (b.quantity - b.reserved_quantity) AS available, p.min_stock
        FROM public.stock_balance b
        JOIN public.warehouse w ON w.tenant_id = b.tenant_id AND w.id = b.warehouse_id
        JOIN public.product p ON p.tenant_id = b.tenant_id AND p.id = b.product_id
        JOIN public.unit u ON u.tenant_id = p.tenant_id AND u.id = p.unit_id
        LEFT JOIN public.product_category c ON c.tenant_id = p.tenant_id AND c.id = p.category_id
        WHERE b.tenant_id = "#,
    );
    qb.push_bind(ctx.tenant);
    push_store_filter(&mut qb, "w.store_id", store, ctx.store_scope());
    if let Some(wid) = ctx.uuid("warehouseId") {
        qb.push(" AND b.warehouse_id = ");
        qb.push_bind(wid);
        if let Some(n) = ctx.lookup_name("warehouse", wid).await {
            ctx.add_filter("Depósito", n);
        }
    }
    if let Some(cid) = ctx.uuid("categoryId") {
        qb.push(" AND p.category_id = ");
        qb.push_bind(cid);
    }
    if only_pos {
        qb.push(" AND b.quantity > 0");
    }
    qb.push(" ORDER BY w.name, p.name, p.sku");

    #[derive(FromRow)]
    struct Row {
        warehouse: String,
        sku: String,
        name: String,
        category: String,
        unit: String,
        quantity: Decimal,
        reserved_quantity: Decimal,
        available: Decimal,
        min_stock: Decimal,
    }
    let list: Vec<Row> = qb.build_query_as().fetch_all(ctx.db).await?;
    let rows = list
        .into_iter()
        .map(|r| {
            ReportRow::new()
                .with("group", r.warehouse)
                .with("sku", r.sku)
                .with("name", r.name)
                .with("category", r.category)
                .with("unit", r.unit)
                .with("quantity", r.quantity)
                .with("reserved", r.reserved_quantity)
                .with("available", r.available)
                .with("minStock", r.min_stock)
        })
        .collect();
    Ok(ReportData::new(def_columns("stock-position"), rows))
}

// ---------------------------------------------------------------------------
// 3. Stock Valuation
// ---------------------------------------------------------------------------
async fn run_stock_valuation(ctx: &mut ReportContext<'_>) -> AppResult<ReportData> {
    let store = ctx.require_store_param()?;
    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(
        r#"
        SELECT w.name AS warehouse, p.sku, p.name, u.code AS unit,
               b.quantity, b.average_cost, p.sale_price
        FROM public.stock_balance b
        JOIN public.warehouse w ON w.tenant_id = b.tenant_id AND w.id = b.warehouse_id
        JOIN public.product p ON p.tenant_id = b.tenant_id AND p.id = b.product_id
        JOIN public.unit u ON u.tenant_id = p.tenant_id AND u.id = p.unit_id
        WHERE b.tenant_id = "#,
    );
    qb.push_bind(ctx.tenant);
    qb.push(" AND b.quantity <> 0");
    push_store_filter(&mut qb, "w.store_id", store, ctx.store_scope());
    if let Some(wid) = ctx.uuid("warehouseId") {
        qb.push(" AND b.warehouse_id = ");
        qb.push_bind(wid);
    }
    if let Some(cid) = ctx.uuid("categoryId") {
        qb.push(" AND p.category_id = ");
        qb.push_bind(cid);
    }
    qb.push(" ORDER BY w.name, p.name, p.sku");

    #[derive(FromRow)]
    struct Row {
        warehouse: String,
        sku: String,
        name: String,
        unit: String,
        quantity: Decimal,
        average_cost: Decimal,
        sale_price: Decimal,
    }
    let list: Vec<Row> = qb.build_query_as().fetch_all(ctx.db).await?;
    let rows = list
        .into_iter()
        .map(|r| {
            let total_cost = scale2(r.quantity * r.average_cost);
            let total_sale = scale2(r.quantity * r.sale_price);
            ReportRow::new()
                .with("group", r.warehouse)
                .with("sku", r.sku)
                .with("name", r.name)
                .with("unit", r.unit)
                .with("quantity", r.quantity)
                .with("averageCost", scale2(r.average_cost))
                .with("totalCost", total_cost)
                .with("salePrice", scale2(r.sale_price))
                .with("totalSale", total_sale)
        })
        .collect();
    Ok(ReportData::new(def_columns("stock-valuation"), rows))
}

// ---------------------------------------------------------------------------
// 4. Stock Movements
// ---------------------------------------------------------------------------
async fn run_stock_movements(ctx: &mut ReportContext<'_>) -> AppResult<ReportData> {
    let store = ctx.require_store_param()?;
    let from = ctx.date("dateFrom").unwrap_or_else(today_brt);
    let to = ctx.date("dateTo").unwrap_or_else(today_brt);
    let can_cost = ctx.caller.can(VIEW_COST);

    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(
        r#"
        SELECT m.occurred_at, w.name AS warehouse, p.sku, p.name AS product,
               m.direction, m.reason, m.quantity, m.balance_after, m.total_cost
        FROM public.stock_movement m
        JOIN public.warehouse w ON w.tenant_id = m.tenant_id AND w.id = m.warehouse_id
        JOIN public.product p ON p.tenant_id = m.tenant_id AND p.id = m.product_id
        WHERE m.tenant_id = "#,
    );
    qb.push_bind(ctx.tenant);
    qb.push(" AND m.occurred_at >= ");
    qb.push_bind(start_of_day_brt(from));
    qb.push(" AND m.occurred_at < ");
    qb.push_bind(start_of_day_brt(to + Duration::days(1)));
    push_store_filter(&mut qb, "w.store_id", store, ctx.store_scope());
    if let Some(wid) = ctx.uuid("warehouseId") {
        qb.push(" AND m.warehouse_id = ");
        qb.push_bind(wid);
    }
    if let Some(pid) = ctx.uuid("productId") {
        qb.push(" AND m.product_id = ");
        qb.push_bind(pid);
    }
    if let Some(d) = ctx.text("direction").map(ToOwned::to_owned) {
        qb.push(" AND m.direction = ");
        qb.push_bind(d);
    }
    if let Some(r) = ctx.text("reason").map(ToOwned::to_owned) {
        qb.push(" AND m.reason = ");
        qb.push_bind(r);
    }
    qb.push(" ORDER BY m.occurred_at, m.id");

    #[derive(FromRow)]
    struct Row {
        occurred_at: DateTime<Utc>,
        warehouse: String,
        sku: String,
        product: String,
        direction: String,
        reason: String,
        quantity: Decimal,
        balance_after: Decimal,
        total_cost: Decimal,
    }
    let list: Vec<Row> = qb.build_query_as().fetch_all(ctx.db).await?;
    let rows = list
        .into_iter()
        .map(|r| {
            let mut row = ReportRow::new()
                .with("occurredAt", r.occurred_at)
                .with("warehouse", r.warehouse)
                .with("sku", r.sku)
                .with("product", r.product)
                .with(
                    "direction",
                    enums::label("stockMovementDirection", &r.direction).to_string(),
                )
                .with(
                    "reason",
                    enums::label("stockMovementReason", &r.reason).to_string(),
                )
                .with("quantity", r.quantity)
                .with("balanceAfter", r.balance_after);
            if can_cost {
                row.set("totalCost", scale2(r.total_cost));
            }
            row
        })
        .collect();
    let cols = if can_cost {
        def_columns("stock-movements")
    } else {
        without_cols(def_columns("stock-movements"), &["totalCost"])
    };
    Ok(ReportData::new(cols, rows))
}

// ---------------------------------------------------------------------------
// 5. Low Stock
// ---------------------------------------------------------------------------
async fn run_low_stock(ctx: &mut ReportContext<'_>) -> AppResult<ReportData> {
    let store = ctx.require_store_param()?;
    let wid = ctx.uuid("warehouseId");
    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(
        r#"
        SELECT p.sku, p.name, COALESCE(c.name, '') AS category, u.code AS unit,
               COALESCE(SUM(b.quantity - b.reserved_quantity), 0) AS available, p.min_stock
        FROM public.product p
        JOIN public.unit u ON u.tenant_id = p.tenant_id AND u.id = p.unit_id
        LEFT JOIN public.product_category c ON c.tenant_id = p.tenant_id AND c.id = p.category_id
        LEFT JOIN public.stock_balance b ON b.tenant_id = p.tenant_id AND b.product_id = p.id
        LEFT JOIN public.warehouse w ON w.tenant_id = b.tenant_id AND w.id = b.warehouse_id
        WHERE p.tenant_id = "#,
    );
    qb.push_bind(ctx.tenant);
    qb.push(" AND p.active AND p.controls_stock AND p.kind = 'product' AND p.min_stock > 0");
    if let Some(w) = wid {
        qb.push(" AND (b.warehouse_id = ");
        qb.push_bind(w);
        qb.push(" OR b.warehouse_id IS NULL)");
    } else if let Some(s) = store {
        qb.push(" AND (w.store_id = ");
        qb.push_bind(s);
        qb.push(" OR w.store_id IS NULL)");
    } else if let Some(scope) = ctx.store_scope() {
        if !scope.is_empty() {
            qb.push(" AND (w.store_id = ANY(");
            qb.push_bind(scope);
            qb.push(") OR w.store_id IS NULL)");
        }
    }
    if let Some(cid) = ctx.uuid("categoryId") {
        qb.push(" AND p.category_id = ");
        qb.push_bind(cid);
    }
    qb.push(" GROUP BY p.id, p.sku, p.name, c.name, u.code, p.min_stock HAVING COALESCE(SUM(b.quantity - b.reserved_quantity), 0) < p.min_stock ORDER BY (p.min_stock - COALESCE(SUM(b.quantity - b.reserved_quantity), 0)) DESC, p.name");

    #[derive(FromRow)]
    struct Row {
        sku: String,
        name: String,
        category: String,
        unit: String,
        available: Decimal,
        min_stock: Decimal,
    }
    let list: Vec<Row> = qb.build_query_as().fetch_all(ctx.db).await?;
    let rows = list
        .into_iter()
        .map(|r| {
            let shortage = (r.min_stock - r.available).max(Decimal::ZERO);
            ReportRow::new()
                .with("sku", r.sku)
                .with("name", r.name)
                .with("category", r.category)
                .with("unit", r.unit)
                .with("available", r.available)
                .with("minStock", r.min_stock)
                .with("shortage", shortage)
        })
        .collect();
    Ok(ReportData::new(def_columns("low-stock"), rows))
}

// ---------------------------------------------------------------------------
// 6. Inventory Count Sheet
// ---------------------------------------------------------------------------
async fn run_inventory_count_sheet(ctx: &mut ReportContext<'_>) -> AppResult<ReportData> {
    let wid = ctx
        .uuid("warehouseId")
        .ok_or_else(|| AppError::invalid("warehouseId", "Obrigatório."))?;
    let show_system = ctx.bool_val("showSystem").unwrap_or(true);

    if let Some(name) = ctx.lookup_name("warehouse", wid).await {
        ctx.add_filter("Depósito", name);
    }
    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(
        r#"
        SELECT COALESCE(p.location, '') AS location, p.sku, p.barcode, p.name, u.code AS unit,
               COALESCE(b.quantity, 0) AS system_quantity
        FROM public.product p
        JOIN public.unit u ON u.tenant_id = p.tenant_id AND u.id = p.unit_id
        LEFT JOIN public.stock_balance b
          ON b.tenant_id = p.tenant_id AND b.product_id = p.id AND b.warehouse_id = "#,
    );
    qb.push_bind(wid);
    qb.push(" WHERE p.tenant_id = ");
    qb.push_bind(ctx.tenant);
    qb.push(" AND p.active AND p.controls_stock AND p.kind = 'product'");
    if let Some(cid) = ctx.uuid("categoryId") {
        qb.push(" AND p.category_id = ");
        qb.push_bind(cid);
    }
    qb.push(" ORDER BY COALESCE(p.location, ''), p.name, p.sku");

    #[derive(FromRow)]
    struct Row {
        location: String,
        sku: String,
        barcode: Option<String>,
        name: String,
        unit: String,
        system_quantity: Decimal,
    }
    let list: Vec<Row> = qb.build_query_as().fetch_all(ctx.db).await?;
    let rows = list
        .into_iter()
        .map(|r| {
            let mut row = ReportRow::new()
                .with("location", r.location)
                .with("sku", r.sku)
                .with("barcode", r.barcode)
                .with("name", r.name)
                .with("unit", r.unit);
            if show_system {
                row.set("systemQuantity", r.system_quantity);
            }
            row.set("counted", "________");
            row
        })
        .collect();
    let cols = if show_system {
        def_columns("inventory-count-sheet")
    } else {
        without_cols(def_columns("inventory-count-sheet"), &["systemQuantity"])
    };
    Ok(ReportData::new(cols, rows))
}

// ---------------------------------------------------------------------------
// 7. ABC Curve
// ---------------------------------------------------------------------------
async fn run_abc_curve(ctx: &mut ReportContext<'_>) -> AppResult<ReportData> {
    let store = ctx.require_store_param()?;
    let from = ctx.date("dateFrom").unwrap_or_else(today_brt);
    let to = ctx.date("dateTo").unwrap_or_else(today_brt);
    let cut_a = ctx.decimal("cutA").unwrap_or(Decimal::from(80));
    let cut_b = ctx.decimal("cutB").unwrap_or(Decimal::from(95));

    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(
        r#"
        SELECT p.sku, p.name, SUM(i.quantity) AS quantity, SUM(i.total - i.apportioned_discount) AS revenue
        FROM public.sales_order o
        JOIN public.sales_order_item i ON i.tenant_id = o.tenant_id AND i.sales_order_id = o.id
        JOIN public.product p ON p.tenant_id = i.tenant_id AND p.id = i.product_id
        WHERE o.tenant_id = "#,
    );
    qb.push_bind(ctx.tenant);
    qb.push(" AND o.status = 'completed' AND o.completed_at >= ");
    qb.push_bind(start_of_day_brt(from));
    qb.push(" AND o.completed_at < ");
    qb.push_bind(start_of_day_brt(to + Duration::days(1)));
    push_store_filter(&mut qb, "o.store_id", store, ctx.store_scope());
    if !ctx.caller.can("sales.view_all") {
        qb.push(" AND o.seller_id = ");
        qb.push_bind(ctx.caller.user_id);
    }
    if let Some(cid) = ctx.uuid("categoryId") {
        qb.push(" AND p.category_id = ");
        qb.push_bind(cid);
    }
    qb.push(" GROUP BY p.id, p.sku, p.name ORDER BY 4 DESC, p.name");

    #[derive(FromRow)]
    struct Row {
        sku: String,
        name: String,
        quantity: Decimal,
        revenue: Decimal,
    }
    let list: Vec<Row> = qb.build_query_as().fetch_all(ctx.db).await?;
    let grand: Decimal = list.iter().map(|r| r.revenue).sum();
    let mut acc = Decimal::ZERO;
    let rows = list
        .into_iter()
        .map(|r| {
            let share = if grand > Decimal::ZERO {
                scale2(r.revenue * Decimal::from(100) / grand)
            } else {
                Decimal::ZERO
            };
            let prev = acc;
            acc = scale2(acc + share);
            let cls = if prev < cut_a {
                "A"
            } else if prev < cut_b {
                "B"
            } else {
                "C"
            };
            ReportRow::new()
                .with("class", cls)
                .with("sku", r.sku)
                .with("name", r.name)
                .with("quantity", r.quantity)
                .with("revenue", scale2(r.revenue))
                .with("share", share)
                .with("accumulated", acc.min(Decimal::from(100)))
        })
        .collect();
    Ok(ReportData::new(def_columns("abc-curve"), rows))
}

// ---------------------------------------------------------------------------
// 8. Sales Summary
// ---------------------------------------------------------------------------
async fn run_sales(ctx: &mut ReportContext<'_>) -> AppResult<ReportData> {
    let store = ctx.require_store_param()?;
    let from = ctx.date("dateFrom").unwrap_or_else(today_brt);
    let to = ctx.date("dateTo").unwrap_or_else(today_brt);
    let group_by = ctx.text("groupBy").unwrap_or("day").to_string();
    let can_cost = ctx.caller.can(VIEW_COST);

    if group_by == "payment_method" {
        let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(
            r#"
            SELECT pm.name AS label, COUNT(DISTINCT o.id) AS cnt,
                   SUM(p.amount) AS subtotal, 0::numeric AS discount,
                   SUM(p.amount) AS total
            FROM public.sales_order o
            JOIN public.sales_order_payment p ON p.tenant_id = o.tenant_id AND p.sales_order_id = o.id
            JOIN public.payment_method pm ON pm.tenant_id = p.tenant_id AND pm.id = p.payment_method_id
            WHERE o.tenant_id = "#,
        );
        qb.push_bind(ctx.tenant);
        qb.push(" AND o.status = 'completed' AND o.completed_at >= ");
        qb.push_bind(start_of_day_brt(from));
        qb.push(" AND o.completed_at < ");
        qb.push_bind(start_of_day_brt(to + Duration::days(1)));
        push_store_filter(&mut qb, "o.store_id", store, ctx.store_scope());
        if let Some(sid) = ctx.uuid("sellerId") {
            qb.push(" AND o.seller_id = ");
            qb.push_bind(sid);
        } else if !ctx.caller.can("sales.view_all") {
            qb.push(" AND o.seller_id = ");
            qb.push_bind(ctx.caller.user_id);
        }
        qb.push(" GROUP BY pm.id, pm.name ORDER BY 5 DESC");

        #[derive(FromRow)]
        struct Row {
            label: String,
            cnt: i64,
            subtotal: Decimal,
            discount: Decimal,
            total: Decimal,
        }
        let list: Vec<Row> = qb.build_query_as().fetch_all(ctx.db).await?;
        let rows = list
            .into_iter()
            .map(|r| {
                let avg = if r.cnt > 0 {
                    scale2(r.total / Decimal::from(r.cnt))
                } else {
                    Decimal::ZERO
                };
                ReportRow::new()
                    .with("label", r.label)
                    .with("count", r.cnt)
                    .with("subtotal", scale2(r.subtotal))
                    .with("discount", scale2(r.discount))
                    .with("total", scale2(r.total))
                    .with("averageTicket", avg)
            })
            .collect();
        return Ok(ReportData::new(
            without_cols(def_columns("sales"), &["cost", "margin"]),
            rows,
        ));
    }

    let (select_label, join_clause, group_clause, order_clause) = match group_by.as_str() {
        "store" => (
            "s.name",
            "JOIN public.store s ON s.tenant_id = o.tenant_id AND s.id = o.store_id",
            "s.id, s.name",
            "5 DESC",
        ),
        "seller" => (
            "COALESCE(u.name, 'Sem vendedor')",
            "LEFT JOIN public.custom_user u ON u.id = o.seller_id",
            "u.id, u.name",
            "5 DESC",
        ),
        "customer" => (
            "COALESCE(o.customer_name, 'Consumidor final')",
            "",
            "o.customer_id, o.customer_name",
            "5 DESC",
        ),
        _ => (
            "to_char(((o.completed_at AT TIME ZONE 'UTC') - INTERVAL '3 hours')::date, 'DD/MM/YYYY')",
            "",
            "((o.completed_at AT TIME ZONE 'UTC') - INTERVAL '3 hours')::date",
            "((o.completed_at AT TIME ZONE 'UTC') - INTERVAL '3 hours')::date",
        ),
    };

    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(format!(
        r#"
        SELECT {select_label} AS label, COUNT(*) AS cnt,
               COALESCE(SUM(o.subtotal), 0) AS subtotal,
               COALESCE(SUM(o.discount_amount), 0) AS discount,
               COALESCE(SUM(o.total), 0) AS total,
               COALESCE(SUM(o.total_cost), 0) AS cost
        FROM public.sales_order o
        {join_clause}
        WHERE o.tenant_id = "#
    ));
    qb.push_bind(ctx.tenant);
    qb.push(" AND o.status = 'completed' AND o.completed_at >= ");
    qb.push_bind(start_of_day_brt(from));
    qb.push(" AND o.completed_at < ");
    qb.push_bind(start_of_day_brt(to + Duration::days(1)));
    push_store_filter(&mut qb, "o.store_id", store, ctx.store_scope());
    if let Some(sid) = ctx.uuid("sellerId") {
        qb.push(" AND o.seller_id = ");
        qb.push_bind(sid);
    } else if !ctx.caller.can("sales.view_all") {
        qb.push(" AND o.seller_id = ");
        qb.push_bind(ctx.caller.user_id);
    }
    qb.push(format!(" GROUP BY {group_clause} ORDER BY {order_clause}"));

    #[derive(FromRow)]
    struct Row {
        label: String,
        cnt: i64,
        subtotal: Decimal,
        discount: Decimal,
        total: Decimal,
        cost: Decimal,
    }
    let list: Vec<Row> = qb.build_query_as().fetch_all(ctx.db).await?;
    let rows = list
        .into_iter()
        .map(|r| {
            let avg = if r.cnt > 0 {
                scale2(r.total / Decimal::from(r.cnt))
            } else {
                Decimal::ZERO
            };
            let mut row = ReportRow::new()
                .with("label", r.label)
                .with("count", r.cnt)
                .with("subtotal", scale2(r.subtotal))
                .with("discount", scale2(r.discount))
                .with("total", scale2(r.total))
                .with("averageTicket", avg);
            if can_cost {
                row.set("cost", scale2(r.cost));
                row.set("margin", scale2(r.total - r.cost));
            }
            row
        })
        .collect();
    let cols = if can_cost {
        def_columns("sales")
    } else {
        without_cols(def_columns("sales"), &["cost", "margin"])
    };
    Ok(ReportData::new(cols, rows))
}

// ---------------------------------------------------------------------------
// 9. Sales Orders
// ---------------------------------------------------------------------------
async fn run_sales_orders(ctx: &mut ReportContext<'_>) -> AppResult<ReportData> {
    let store = ctx.require_store_param()?;
    let from = ctx.date("dateFrom").unwrap_or_else(today_brt);
    let to = ctx.date("dateTo").unwrap_or_else(today_brt);
    let can_cost = ctx.caller.can(VIEW_COST);

    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(
        r#"
        SELECT o.code, o.issue_date, o.status, s.name AS store,
               COALESCE(o.customer_name, 'Consumidor final') AS customer,
               COALESCE(u.name, '') AS seller,
               o.discount_amount, o.total, o.total_cost
        FROM public.sales_order o
        JOIN public.store s ON s.tenant_id = o.tenant_id AND s.id = o.store_id
        LEFT JOIN public.custom_user u ON u.id = o.seller_id
        WHERE o.tenant_id = "#,
    );
    qb.push_bind(ctx.tenant);
    qb.push(" AND o.issue_date >= ");
    qb.push_bind(from);
    qb.push(" AND o.issue_date <= ");
    qb.push_bind(to);
    push_store_filter(&mut qb, "o.store_id", store, ctx.store_scope());
    if let Some(sid) = ctx.uuid("sellerId") {
        qb.push(" AND o.seller_id = ");
        qb.push_bind(sid);
    } else if !ctx.caller.can("sales.view_all") {
        qb.push(" AND o.seller_id = ");
        qb.push_bind(ctx.caller.user_id);
    }
    if let Some(cid) = ctx.uuid("customerId") {
        qb.push(" AND o.customer_id = ");
        qb.push_bind(cid);
    }
    if let Some(st) = ctx.text("status").map(ToOwned::to_owned) {
        qb.push(" AND o.status = ");
        qb.push_bind(st);
    }
    qb.push(" ORDER BY o.issue_date, o.number");

    #[derive(FromRow)]
    struct Row {
        code: String,
        issue_date: NaiveDate,
        status: String,
        store: String,
        customer: String,
        seller: String,
        discount_amount: Decimal,
        total: Decimal,
        total_cost: Decimal,
    }
    let list: Vec<Row> = qb.build_query_as().fetch_all(ctx.db).await?;
    let rows = list
        .into_iter()
        .map(|r| {
            let mut row = ReportRow::new()
                .with("code", r.code)
                .with("issueDate", r.issue_date)
                .with(
                    "status",
                    enums::label("salesOrderStatus", &r.status).to_string(),
                )
                .with("store", r.store)
                .with("customer", r.customer)
                .with("seller", r.seller)
                .with("discount", scale2(r.discount_amount))
                .with("total", scale2(r.total));
            if can_cost {
                row.set("cost", scale2(r.total_cost));
            }
            row
        })
        .collect();
    let cols = if can_cost {
        def_columns("sales-orders")
    } else {
        without_cols(def_columns("sales-orders"), &["cost"])
    };
    Ok(ReportData::new(cols, rows))
}

// ---------------------------------------------------------------------------
// 10. Commissions
// ---------------------------------------------------------------------------
async fn run_commissions(ctx: &mut ReportContext<'_>) -> AppResult<ReportData> {
    let store = ctx.require_store_param()?;
    let from = ctx.date("dateFrom").unwrap_or_else(today_brt);
    let to = ctx.date("dateTo").unwrap_or_else(today_brt);

    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(
        r#"
        SELECT COALESCE(u.name, 'Sem vendedor') AS seller, o.code, o.completed_at,
               COALESCE(o.customer_name, 'Consumidor final') AS customer,
               SUM(i.total - i.apportioned_discount) AS base_amount,
               SUM((i.total - i.apportioned_discount) * i.commission_percent / 100) AS commission
        FROM public.sales_order o
        JOIN public.sales_order_item i ON i.tenant_id = o.tenant_id AND i.sales_order_id = o.id
        LEFT JOIN public.custom_user u ON u.id = o.seller_id
        WHERE o.tenant_id = "#,
    );
    qb.push_bind(ctx.tenant);
    qb.push(" AND o.status = 'completed' AND o.completed_at >= ");
    qb.push_bind(start_of_day_brt(from));
    qb.push(" AND o.completed_at < ");
    qb.push_bind(start_of_day_brt(to + Duration::days(1)));
    push_store_filter(&mut qb, "o.store_id", store, ctx.store_scope());
    if let Some(sid) = ctx.uuid("sellerId") {
        qb.push(" AND o.seller_id = ");
        qb.push_bind(sid);
    } else if !ctx.caller.can("sales.view_all") {
        qb.push(" AND o.seller_id = ");
        qb.push_bind(ctx.caller.user_id);
    }
    qb.push(" GROUP BY u.id, u.name, o.id, o.code, o.completed_at, o.customer_name ORDER BY seller, o.completed_at");

    #[derive(FromRow)]
    struct Row {
        seller: String,
        code: String,
        completed_at: Option<DateTime<Utc>>,
        customer: String,
        base_amount: Decimal,
        commission: Decimal,
    }
    let list: Vec<Row> = qb.build_query_as().fetch_all(ctx.db).await?;
    let rows = list
        .into_iter()
        .map(|r| {
            let base = scale2(r.base_amount);
            let comm = scale2(r.commission);
            let rate = if base > Decimal::ZERO {
                scale2(comm * Decimal::from(100) / base)
            } else {
                Decimal::ZERO
            };
            ReportRow::new()
                .with("group", r.seller)
                .with("code", r.code)
                .with("completedAt", r.completed_at)
                .with("customer", r.customer)
                .with("baseAmount", base)
                .with("rate", rate)
                .with("commission", comm)
        })
        .collect();
    Ok(ReportData::new(def_columns("commissions"), rows))
}

// ---------------------------------------------------------------------------
// 11. Service Orders
// ---------------------------------------------------------------------------
async fn run_service_orders(ctx: &mut ReportContext<'_>) -> AppResult<ReportData> {
    let store = ctx.require_store_param()?;
    let from = ctx.date("dateFrom").unwrap_or_else(today_brt);
    let to = ctx.date("dateTo").unwrap_or_else(today_brt);

    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(
        r#"
        SELECT o.code, o.opened_at, o.status, o.priority,
               COALESCE(p.name, '') AS customer,
               COALESCE(u.name, '') AS technician,
               o.subtotal_products, o.subtotal_services, o.total
        FROM public.service_order o
        LEFT JOIN public.partner p ON p.tenant_id = o.tenant_id AND p.id = o.customer_id
        LEFT JOIN public.custom_user u ON u.id = o.technician_id
        WHERE o.tenant_id = "#,
    );
    qb.push_bind(ctx.tenant);
    qb.push(" AND o.opened_at >= ");
    qb.push_bind(start_of_day_brt(from));
    qb.push(" AND o.opened_at < ");
    qb.push_bind(start_of_day_brt(to + Duration::days(1)));
    push_store_filter(&mut qb, "o.store_id", store, ctx.store_scope());
    if let Some(tid) = ctx.uuid("technicianId") {
        qb.push(" AND o.technician_id = ");
        qb.push_bind(tid);
    } else if !ctx.caller.can("service_orders.view_all") {
        qb.push(" AND (o.technician_id = ");
        qb.push_bind(ctx.caller.user_id);
        qb.push(" OR o.attendant_id = ");
        qb.push_bind(ctx.caller.user_id);
        qb.push(")");
    }
    if let Some(st) = ctx.text("status").map(ToOwned::to_owned) {
        qb.push(" AND o.status = ");
        qb.push_bind(st);
    }
    qb.push(" ORDER BY o.opened_at, o.number");

    #[derive(FromRow)]
    struct Row {
        code: String,
        opened_at: DateTime<Utc>,
        status: String,
        priority: String,
        customer: String,
        technician: String,
        subtotal_products: Decimal,
        subtotal_services: Decimal,
        total: Decimal,
    }
    let list: Vec<Row> = qb.build_query_as().fetch_all(ctx.db).await?;
    let rows = list
        .into_iter()
        .map(|r| {
            ReportRow::new()
                .with("code", r.code)
                .with("openedAt", r.opened_at)
                .with(
                    "status",
                    enums::label("serviceOrderStatus", &r.status).to_string(),
                )
                .with(
                    "priority",
                    enums::label("serviceOrderPriority", &r.priority).to_string(),
                )
                .with("customer", r.customer)
                .with("technician", r.technician)
                .with("products", scale2(r.subtotal_products))
                .with("services", scale2(r.subtotal_services))
                .with("total", scale2(r.total))
        })
        .collect();
    Ok(ReportData::new(def_columns("service-orders"), rows))
}

// ---------------------------------------------------------------------------
// 12. Financial Titles
// ---------------------------------------------------------------------------
async fn run_financial_titles(ctx: &mut ReportContext<'_>) -> AppResult<ReportData> {
    let store = ctx.require_store_param()?;
    let from = ctx.date("dateFrom").unwrap_or_else(today_brt);
    let to = ctx.date("dateTo").unwrap_or_else(today_brt);

    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(
        r#"
        SELECT t.kind, t.code, i.number AS inst_num, t.installment_count,
               COALESCE(p.name, '') AS partner, COALESCE(c.name, '') AS category,
               i.due_date, i.status, i.amount, i.paid_amount
        FROM public.financial_title t
        JOIN public.financial_installment i ON i.tenant_id = t.tenant_id AND i.title_id = t.id
        LEFT JOIN public.partner p ON p.tenant_id = t.tenant_id AND p.id = t.partner_id
        LEFT JOIN public.financial_category c ON c.tenant_id = t.tenant_id AND c.id = t.category_id
        WHERE t.tenant_id = "#,
    );
    qb.push_bind(ctx.tenant);
    qb.push(" AND i.due_date >= ");
    qb.push_bind(from);
    qb.push(" AND i.due_date <= ");
    qb.push_bind(to);
    push_store_filter(&mut qb, "t.store_id", store, ctx.store_scope());
    if let Some(k) = ctx.text("kind").map(ToOwned::to_owned) {
        qb.push(" AND t.kind = ");
        qb.push_bind(k);
    }
    if let Some(st) = ctx.text("status").map(ToOwned::to_owned) {
        qb.push(" AND i.status = ");
        qb.push_bind(st);
    }
    if let Some(pid) = ctx.uuid("partnerId") {
        qb.push(" AND t.partner_id = ");
        qb.push_bind(pid);
    }
    if let Some(cid) = ctx.uuid("categoryId") {
        qb.push(" AND t.category_id = ");
        qb.push_bind(cid);
    }
    qb.push(" ORDER BY i.due_date, t.number, i.number");

    #[derive(FromRow)]
    struct Row {
        kind: String,
        code: String,
        inst_num: i16,
        installment_count: i16,
        partner: String,
        category: String,
        due_date: NaiveDate,
        status: String,
        amount: Decimal,
        paid_amount: Decimal,
    }
    let list: Vec<Row> = qb.build_query_as().fetch_all(ctx.db).await?;
    let rows = list
        .into_iter()
        .map(|r| {
            let open = if matches!(r.status.as_str(), "open" | "partial") {
                scale2((r.amount - r.paid_amount).max(Decimal::ZERO))
            } else {
                Decimal::ZERO
            };
            ReportRow::new()
                .with("kind", enums::label("titleKind", &r.kind).to_string())
                .with("code", r.code)
                .with("installment", format!("{}/{}", r.inst_num, r.installment_count))
                .with("partner", r.partner)
                .with("category", r.category)
                .with("dueDate", r.due_date)
                .with(
                    "status",
                    enums::label("installmentStatus", &r.status).to_string(),
                )
                .with("amount", scale2(r.amount))
                .with("paidAmount", scale2(r.paid_amount))
                .with("openAmount", open)
        })
        .collect();
    Ok(ReportData::new(def_columns("financial-titles"), rows))
}

// ---------------------------------------------------------------------------
// 13. Cash Flow
// ---------------------------------------------------------------------------
async fn run_cash_flow(ctx: &mut ReportContext<'_>) -> AppResult<ReportData> {
    let store = ctx.require_store_param()?;
    let account_id = ctx.uuid("accountId");
    let from = ctx.date("dateFrom").unwrap_or_else(today_brt);
    let to = ctx.date("dateTo").unwrap_or_else(today_brt);

    // Opening balance before `from`
    let mut bal_qb: QueryBuilder<Postgres> = QueryBuilder::new(
        "SELECT COALESCE(SUM(opening_balance), 0) FROM public.financial_account WHERE tenant_id = ",
    );
    bal_qb.push_bind(ctx.tenant);
    bal_qb.push(" AND active");
    if let Some(aid) = account_id {
        bal_qb.push(" AND id = ");
        bal_qb.push_bind(aid);
    } else if let Some(sid) = store {
        bal_qb.push(" AND (store_id = ");
        bal_qb.push_bind(sid);
        bal_qb.push(" OR store_id IS NULL)");
    } else if let Some(scope) = ctx.store_scope() {
        if !scope.is_empty() {
            bal_qb.push(" AND (store_id = ANY(");
            bal_qb.push_bind(scope);
            bal_qb.push(") OR store_id IS NULL)");
        }
    }
    let opening_accounts: Decimal = bal_qb.build_query_scalar().fetch_one(ctx.db).await?;

    let mut prior_qb: QueryBuilder<Postgres> = QueryBuilder::new(
        r#"
        SELECT COALESCE(SUM(CASE WHEN t.direction = 'credit' THEN t.amount ELSE -t.amount END), 0)
        FROM public.financial_transaction t
        JOIN public.financial_account a ON a.tenant_id = t.tenant_id AND a.id = t.account_id
        WHERE t.tenant_id = "#,
    );
    prior_qb.push_bind(ctx.tenant);
    prior_qb.push(" AND t.transaction_date < ");
    prior_qb.push_bind(from);
    if let Some(aid) = account_id {
        prior_qb.push(" AND t.account_id = ");
        prior_qb.push_bind(aid);
    } else if let Some(sid) = store {
        prior_qb.push(" AND (a.store_id = ");
        prior_qb.push_bind(sid);
        prior_qb.push(" OR a.store_id IS NULL)");
    }
    let prior_net: Decimal = prior_qb.build_query_scalar().fetch_one(ctx.db).await?;
    let mut running = scale2(opening_accounts + prior_net);

    // Realized daily
    let mut real_qb: QueryBuilder<Postgres> = QueryBuilder::new(
        r#"
        SELECT t.transaction_date,
               COALESCE(SUM(t.amount) FILTER (WHERE t.direction = 'credit'), 0),
               COALESCE(SUM(t.amount) FILTER (WHERE t.direction = 'debit'), 0)
        FROM public.financial_transaction t
        JOIN public.financial_account a ON a.tenant_id = t.tenant_id AND a.id = t.account_id
        WHERE t.tenant_id = "#,
    );
    real_qb.push_bind(ctx.tenant);
    real_qb.push(" AND t.transaction_date >= ");
    real_qb.push_bind(from);
    real_qb.push(" AND t.transaction_date <= ");
    real_qb.push_bind(to);
    if let Some(aid) = account_id {
        real_qb.push(" AND t.account_id = ");
        real_qb.push_bind(aid);
    } else if let Some(sid) = store {
        real_qb.push(" AND (a.store_id = ");
        real_qb.push_bind(sid);
        real_qb.push(" OR a.store_id IS NULL)");
    }
    real_qb.push(" GROUP BY t.transaction_date");
    let real_rows: Vec<(NaiveDate, Decimal, Decimal)> =
        real_qb.build_query_as().fetch_all(ctx.db).await?;
    let mut real_map: HashMap<NaiveDate, (Decimal, Decimal)> = HashMap::new();
    for (d, i, o) in real_rows {
        real_map.insert(d, (scale2(i), scale2(o)));
    }

    // Projected open installments
    let mut proj_qb: QueryBuilder<Postgres> = QueryBuilder::new(
        r#"
        SELECT i.due_date,
               COALESCE(SUM(i.amount - i.paid_amount) FILTER (WHERE t.kind = 'receivable'), 0),
               COALESCE(SUM(i.amount - i.paid_amount) FILTER (WHERE t.kind = 'payable'), 0)
        FROM public.financial_installment i
        JOIN public.financial_title t ON t.tenant_id = i.tenant_id AND t.id = i.title_id
        WHERE i.tenant_id = "#,
    );
    proj_qb.push_bind(ctx.tenant);
    proj_qb.push(" AND i.status IN ('open', 'partial') AND i.due_date >= ");
    proj_qb.push_bind(from);
    proj_qb.push(" AND i.due_date <= ");
    proj_qb.push_bind(to);
    push_store_filter(&mut proj_qb, "t.store_id", store, ctx.store_scope());
    proj_qb.push(" GROUP BY i.due_date");
    let proj_rows: Vec<(NaiveDate, Decimal, Decimal)> =
        proj_qb.build_query_as().fetch_all(ctx.db).await?;
    let mut proj_map: HashMap<NaiveDate, (Decimal, Decimal)> = HashMap::new();
    for (d, i, o) in proj_rows {
        proj_map.insert(d, (scale2(i), scale2(o)));
    }

    let mut rows = Vec::new();
    let mut day = from;
    while day <= to {
        let (r_in, r_out) = real_map
            .get(&day)
            .copied()
            .unwrap_or((Decimal::ZERO, Decimal::ZERO));
        let (p_in, p_out) = proj_map
            .get(&day)
            .copied()
            .unwrap_or((Decimal::ZERO, Decimal::ZERO));
        let net = scale2((r_in + p_in) - (r_out + p_out));
        running = scale2(running + net);
        rows.push(
            ReportRow::new()
                .with("date", day)
                .with("realizedIn", r_in)
                .with("realizedOut", r_out)
                .with("projectedIn", p_in)
                .with("projectedOut", p_out)
                .with("net", net)
                .with("balance", running),
        );
        day += Duration::days(1);
    }
    let mut data = ReportData::new(def_columns("cash-flow"), rows);
    data.notes.push(format!(
        "Saldo inicial em {}: {}",
        from.format("%d/%m/%Y"),
        crate::core::ids::format_brl(scale2(opening_accounts + prior_net))
    ));
    Ok(data)
}

// ---------------------------------------------------------------------------
// 14. DRE
// ---------------------------------------------------------------------------
async fn run_dre(ctx: &mut ReportContext<'_>) -> AppResult<ReportData> {
    let store = ctx.require_store_param()?;
    let cc = ctx.uuid("costCenterId");
    let from = ctx.date("dateFrom").unwrap_or_else(today_brt);
    let to = ctx.date("dateTo").unwrap_or_else(today_brt);
    let regime = ctx.text("regime").unwrap_or("cash");
    let _ = add_months; // keep import clean if needed

    #[derive(FromRow)]
    struct Row {
        kind: String,
        code: String,
        category: String,
        amount: Decimal,
    }

    let list: Vec<Row> = if regime == "accrual" {
        let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(
            r#"
            SELECT c.kind, c.code, c.name AS category,
                   COALESCE(SUM(CASE WHEN c.kind = 'revenue' THEN t.total_amount ELSE -t.total_amount END), 0) AS amount
            FROM public.financial_title t
            JOIN public.financial_category c ON c.tenant_id = t.tenant_id AND c.id = t.category_id
            WHERE t.tenant_id = "#,
        );
        qb.push_bind(ctx.tenant);
        qb.push(" AND t.status <> 'cancelled' AND t.issue_date >= ");
        qb.push_bind(from);
        qb.push(" AND t.issue_date <= ");
        qb.push_bind(to);
        push_store_filter(&mut qb, "t.store_id", store, ctx.store_scope());
        if let Some(c) = cc {
            qb.push(" AND t.cost_center_id = ");
            qb.push_bind(c);
        }
        qb.push(" GROUP BY c.id, c.kind, c.code, c.name ORDER BY c.kind DESC, c.code");
        qb.build_query_as().fetch_all(ctx.db).await?
    } else {
        let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(
            r#"
            SELECT c.kind, c.code, c.name AS category,
                   COALESCE(SUM(CASE WHEN t.direction = 'credit' THEN t.amount ELSE -t.amount END), 0) AS amount
            FROM public.financial_transaction t
            JOIN public.financial_category c ON c.tenant_id = t.tenant_id AND c.id = t.category_id
            LEFT JOIN public.financial_account a ON a.tenant_id = t.tenant_id AND a.id = t.account_id
            WHERE t.tenant_id = "#,
        );
        qb.push_bind(ctx.tenant);
        qb.push(" AND t.transaction_date >= ");
        qb.push_bind(from);
        qb.push(" AND t.transaction_date <= ");
        qb.push_bind(to);
        if let Some(sid) = store {
            qb.push(" AND (a.store_id = ");
            qb.push_bind(sid);
            qb.push(" OR a.store_id IS NULL)");
        }
        if let Some(c) = cc {
            qb.push(" AND t.cost_center_id = ");
            qb.push_bind(c);
        }
        qb.push(" GROUP BY c.id, c.kind, c.code, c.name ORDER BY c.kind DESC, c.code");
        qb.build_query_as().fetch_all(ctx.db).await?
    };

    let revenue_total: Decimal = list
        .iter()
        .filter(|r| r.kind == "revenue")
        .map(|r| r.amount)
        .sum();
    let result_total: Decimal = list.iter().map(|r| r.amount).sum();

    let rows = list
        .into_iter()
        .map(|r| {
            let share = if revenue_total > Decimal::ZERO {
                scale2(r.amount.abs() * Decimal::from(100) / revenue_total)
            } else {
                Decimal::ZERO
            };
            let grp = if r.kind == "revenue" {
                "Receitas"
            } else {
                "Despesas"
            };
            ReportRow::new()
                .with("group", grp)
                .with("code", r.code)
                .with("category", r.category)
                .with("amount", scale2(r.amount))
                .with("share", share)
        })
        .collect();

    let mut data = ReportData::new(def_columns("dre"), rows);
    data.notes.push(format!(
        "Resultado líquido do período: {}",
        crate::core::ids::format_brl(scale2(result_total))
    ));
    Ok(data)
}

// ---------------------------------------------------------------------------
// 15. Aging
// ---------------------------------------------------------------------------
async fn run_aging(ctx: &mut ReportContext<'_>) -> AppResult<ReportData> {
    let store = ctx.require_store_param()?;
    let kind = ctx.text("kind").unwrap_or("receivable").to_string();
    let today = today_brt();

    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(
        r#"
        SELECT COALESCE(p.name, '') AS partner, t.code, i.number AS inst_num, t.installment_count,
               i.due_date, (i.amount - i.paid_amount) AS open_amount
        FROM public.financial_installment i
        JOIN public.financial_title t ON t.tenant_id = i.tenant_id AND t.id = i.title_id
        LEFT JOIN public.partner p ON p.tenant_id = t.tenant_id AND p.id = t.partner_id
        WHERE i.tenant_id = "#,
    );
    qb.push_bind(ctx.tenant);
    qb.push(" AND t.kind = ");
    qb.push_bind(kind);
    qb.push(" AND i.status IN ('open', 'partial') AND i.due_date < ");
    qb.push_bind(today);
    push_store_filter(&mut qb, "t.store_id", store, ctx.store_scope());
    if let Some(pid) = ctx.uuid("partnerId") {
        qb.push(" AND t.partner_id = ");
        qb.push_bind(pid);
    }
    qb.push(" ORDER BY i.due_date ASC, t.number");

    #[derive(FromRow)]
    struct Row {
        partner: String,
        code: String,
        inst_num: i16,
        installment_count: i16,
        due_date: NaiveDate,
        open_amount: Decimal,
    }
    let list: Vec<Row> = qb.build_query_as().fetch_all(ctx.db).await?;
    let mut bucketed: Vec<(u8, &'static str, ReportRow)> = list
        .into_iter()
        .map(|r| {
            let days = (today - r.due_date).num_days();
            let (ord, label) = if days <= 30 {
                (1, "1 a 30 dias")
            } else if days <= 60 {
                (2, "31 a 60 dias")
            } else if days <= 90 {
                (3, "61 a 90 dias")
            } else {
                (4, "Acima de 90 dias")
            };
            let row = ReportRow::new()
                .with("group", label)
                .with("partner", r.partner)
                .with("code", r.code)
                .with("installment", format!("{}/{}", r.inst_num, r.installment_count))
                .with("dueDate", r.due_date)
                .with("daysOverdue", days)
                .with("openAmount", scale2(r.open_amount));
            (ord, label, row)
        })
        .collect();
    bucketed.sort_by_key(|(ord, _, _)| *ord);
    let rows = bucketed.into_iter().map(|(_, _, r)| r).collect();
    Ok(ReportData::new(def_columns("aging"), rows))
}

// ---------------------------------------------------------------------------
// 16. Cash Session
// ---------------------------------------------------------------------------
async fn run_cash_session(ctx: &mut ReportContext<'_>) -> AppResult<ReportData> {
    let session_id = ctx
        .uuid("sessionId")
        .ok_or_else(|| AppError::invalid("sessionId", "Obrigatório."))?;

    #[derive(FromRow)]
    struct SessionRow {
        id: Uuid,
        store_id: Uuid,
        operator_id: Uuid,
        status: String,
        opened_at: DateTime<Utc>,
        closed_at: Option<DateTime<Utc>>,
        opening_amount: Decimal,
        closing_amount_declared: Option<Decimal>,
        closing_amount_expected: Option<Decimal>,
        difference: Option<Decimal>,
        late_cash: Decimal,
        notes: Option<String>,
    }

    let sess: SessionRow = sqlx::query_as(
        r#"
        SELECT id, store_id, operator_id, status, opened_at, closed_at,
               opening_amount, closing_amount_declared, closing_amount_expected,
               difference, late_cash, notes
        FROM public.cash_session
        WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(ctx.tenant)
    .bind(session_id)
    .fetch_optional(ctx.db)
    .await?
    .ok_or_else(AppError::not_found)?;

    if !ctx.caller.allowed_store(sess.store_id)
        || (sess.operator_id != ctx.caller.user_id && !ctx.caller.can(CASH_READ_ALL))
    {
        return Err(AppError::not_found());
    }

    let mut rows = vec![
        ReportRow::new()
            .with("description", "Fundo de troco (abertura)")
            .with("kind", "Abertura")
            .with("amount", scale2(sess.opening_amount)),
    ];

    // Cash session transactions (supply / withdrawal / sales settlements)
    let tx_rows: Vec<(String, String, Decimal)> = sqlx::query_as(
        r#"
        SELECT description, origin,
               CASE WHEN direction = 'credit' THEN amount ELSE -amount END AS signed_amount
        FROM public.financial_transaction
        WHERE tenant_id = $1 AND cash_session_id = $2
        ORDER BY created_at, id
        "#,
    )
    .bind(ctx.tenant)
    .bind(sess.id)
    .fetch_all(ctx.db)
    .await?;

    for (desc, origin, amt) in tx_rows {
        rows.push(
            ReportRow::new()
                .with("description", desc)
                .with(
                    "kind",
                    enums::label("transactionOrigin", &origin).to_string(),
                )
                .with("amount", scale2(amt)),
        );
    }

    let mut data = ReportData::new(def_columns("cash-session"), rows);
    data.notes.push(format!("Status: {}", sess.status));
    data.notes.push(format!(
        "Aberto em: {}",
        sess.opened_at
            .with_timezone(&crate::core::ids::sao_paulo())
            .format("%d/%m/%Y %H:%M")
    ));
    if let Some(closed) = sess.closed_at {
        data.notes.push(format!(
            "Fechado em: {}",
            closed
                .with_timezone(&crate::core::ids::sao_paulo())
                .format("%d/%m/%Y %H:%M")
        ));
    }
    if let Some(exp) = sess.closing_amount_expected {
        data.notes.push(format!(
            "Esperado em dinheiro: {}",
            crate::core::ids::format_brl(scale2(exp))
        ));
    }
    if let Some(decl) = sess.closing_amount_declared {
        data.notes.push(format!(
            "Declarado em dinheiro: {}",
            crate::core::ids::format_brl(scale2(decl))
        ));
    }
    if let Some(diff) = sess.difference {
        data.notes.push(format!(
            "Diferença: {}",
            crate::core::ids::format_brl(scale2(diff))
        ));
    }
    if !sess.late_cash.is_zero() {
        data.notes.push(format!(
            "Vendas offline em dinheiro recebidas após fechamento: {}",
            crate::core::ids::format_brl(scale2(sess.late_cash))
        ));
    }
    if let Some(notes) = sess.notes {
        if !notes.trim().is_empty() {
            data.notes.push(format!("Observações: {}", notes.trim()));
        }
    }
    Ok(data)
}
