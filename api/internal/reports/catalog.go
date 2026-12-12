package reports

// The catalog of 04 §12.2, in its order (GET /v1/reports lists the ones the caller may emit).
//
// A new report is an entry of reportList and its Query:
//
//  1. the entry: ID (the path, /v1/reports/<id>), Title and Description (shown in the
//     catalog), FileName (of the CSV and the PDF), Access (the permission; WithCost to also
//     need products.view_cost), Columns (col for text; typed for Money, Quantity, Percent...,
//     which the CSV and the PDF format), Params (of, flag, choice: checked and parsed before
//     the query, 422 when wrong), Group to put the rows under headers with subtotals, and
//     Landscape for a wide PDF
//  2. the Query, func(c *Context) (*Data, error): read the params (c.uuid, c.flag,
//     c.stringOr...), describe each one given with c.filter (the PDF prints them on top),
//     build the SQL with c.newSQL, where $1 is the company and every company table is
//     filtered or joined by tenant_id, add the optional conditions with sql.and("x = ?",
//     value) (skipped when value is nil), run it with c.rows, and answer the rows (row(key,
//     value, ...), "group" for the group of a row) with the columns of the entry
//  3. a test in internal/e2e/reports_test.go: the three formats come from the same Data, so
//     testing the JSON covers the query, and the PDF and CSV need only a smoke check
//
// The dates and the day boundaries of the reports are those of São Paulo (saoPaulo).

import (
	"fmt"
	"sort"
	"strings"
	"time"

	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/sales"
	"decisao/internal/util"
)

const (
	salesViewAll = "sales.view_all"
	cashReadAll  = sales.ReadAll
	viewCost     = "products.view_cost"
)

var hundred = decimal.NewFromInt(100)

func zero2() decimal.Decimal { return decimal.New(0, -2) }

var catalog []*Report

// The reports refer to the catalog for their columns, so it is set once the package starts
func init() { catalog = reportList() }

func reportList() []*Report {
	return []*Report{
		{
			ID: "price-list", Title: "Lista de preços", Description: "Preços de venda e promocionais por categoria",
			FileName: "lista-de-precos", Access: Access{Permission: "products.read"},
			Columns: []Column{col("sku", "SKU"), col("barcode", "Código de barras"), col("name", "Produto"), col("unit", "Un."),
				typed("salePrice", "Preço", Money), typed("promoPrice", "Promoção", Money),
				typed("available", "Disponível", Quantity), typed("cost", "Custo médio", Money),
				typed("margin", "Margem %", Percent)},
			Params: []Param{of("categoryId", "Categoria", UUIDParam), of("brandId", "Marca", UUIDParam),
				choice("kind", "Tipo", "all", "product", "service", "all"), flag("activeOnly", "Somente ativos", true),
				flag("withStock", "Com estoque", false), of("storeId", "Loja (estoque)", UUIDParam),
				flag("withCost", "Com custo", false), choice("orderBy", "Ordem", "name", "name", "sku", "category")},
			Group: "Categoria", Query: priceList,
		},
		{
			ID: "stock-position", Title: "Posição de estoque", Description: "Físico, reservado e disponível por depósito",
			FileName: "posicao-de-estoque", Access: Access{Permission: "reports.stock"}, Landscape: true,
			Columns: []Column{col("sku", "SKU"), col("name", "Produto"), col("unit", "Un."), col("warehouse", "Depósito"),
				typed("quantity", "Físico", Quantity), typed("reserved", "Reservado", Quantity),
				typed("available", "Disponível", Quantity), typed("minStock", "Mínimo", Quantity),
				col("location", "Localização")},
			Params: []Param{of("warehouseId", "Depósito", UUIDParam), of("categoryId", "Categoria", UUIDParam),
				flag("nonZero", "Sem saldo zero", true), flag("belowMin", "Abaixo do mínimo", false)},
			Query: stockPosition,
		},
		{
			ID: "stock-valuation", Title: "Valorização do estoque", Description: "Estoque ao custo médio, por categoria",
			FileName: "valorizacao-do-estoque", Access: Access{Permission: "reports.stock", WithCost: true},
			Columns: []Column{col("sku", "SKU"), col("name", "Produto"), col("unit", "Un."),
				typed("quantity", "Quantidade", Quantity), typed("averageCost", "Custo médio", Money), money("total", "Total")},
			Params: []Param{of("warehouseId", "Depósito", UUIDParam), of("categoryId", "Categoria", UUIDParam)},
			Group:  "Categoria", Query: stockValuation,
		},
		{
			ID: "stock-movements", Title: "Movimentação de estoque (kardex)", Description: "Saldo inicial, movimentos e saldo final",
			FileName: "movimentacao-de-estoque", Access: Access{Permission: "reports.stock"}, Landscape: true,
			Columns: []Column{typed("occurredAt", "Data", DateTime), col("reason", "Motivo"), col("document", "Documento"),
				col("notes", "Observação"), typed("in", "Entrada", Quantity), typed("out", "Saída", Quantity),
				typed("balance", "Saldo", Quantity), typed("averageCost", "Custo médio", Money)},
			Params: []Param{of("productId", "Produto", UUIDParam), of("warehouseId", "Depósito", UUIDParam),
				need("dateFrom", "De", DateParam), need("dateTo", "Até", DateParam),
				enumerated("reason", "Motivo", false, "stockMovementReason")},
			Group: "Produto · depósito", Query: stockMovements,
		},
		{
			ID: "low-stock", Title: "Estoque baixo", Description: "Abaixo do mínimo, com sugestão de compra",
			FileName: "estoque-baixo", Access: Access{Permission: "reports.stock"},
			Columns: []Column{col("sku", "SKU"), col("name", "Produto"), col("unit", "Un."),
				typed("available", "Disponível", Quantity), typed("minStock", "Mínimo", Quantity),
				typed("maxStock", "Máximo", Quantity), typed("suggestion", "Comprar", Quantity)},
			Params: []Param{of("warehouseId", "Depósito", UUIDParam)},
			Query:  lowStock,
		},
		{
			ID: "inventory-count-sheet", Title: "Folha de contagem", Description: "Itens do inventário para a contagem manual",
			FileName: "folha-de-contagem", Access: Access{Permission: "stock.inventory"},
			Columns: []Column{col("sku", "SKU"), col("barcode", "Código de barras"), col("name", "Produto"), col("unit", "Un."),
				col("location", "Localização"), col("counted", "Contado")},
			Params: []Param{need("countId", "Inventário", UUIDParam)},
			Query:  countSheet,
		},
		{
			ID: "abc-curve", Title: "Curva ABC", Description: "Produtos por faturamento, quantidade ou margem, nas classes A, B e C",
			FileName: "curva-abc", Access: Access{Permission: "reports.sales"}, Landscape: true,
			Columns: []Column{typed("rank", "#", Integer), col("sku", "SKU"), col("name", "Produto"),
				summed("quantity", "Quantidade", Quantity), money("revenue", "Faturamento"), money("margin", "Margem"),
				typed("percent", "%", Percent), typed("cumulative", "% acumulado", Percent), col("abcClass", "Classe")},
			Params: []Param{need("dateFrom", "De", DateParam), need("dateTo", "Até", DateParam),
				choice("criterion", "Critério", "revenue", "revenue", "quantity", "margin"),
				of("storeId", "Loja", UUIDParam), of("categoryId", "Categoria", UUIDParam),
				number("thresholdA", "Limite A (%)", "80"), number("thresholdB", "Limite B (%)", "95"),
				flag("includeZero", "Incluir sem venda", false)},
			Query: abcCurve,
		},
		{
			ID: "sales", Title: "Vendas", Description: "Vendas concluídas agregadas por dia, produto, vendedor e outros",
			FileName: "vendas", Access: Access{Permission: "reports.sales"}, Landscape: true,
			Columns: []Column{col("label", "Descrição"), summed("count", "Vendas", Integer), typed("quantity", "Quantidade", Quantity),
				money("total", "Total"), money("cost", "Custo"), money("margin", "Margem"), typed("marginPercent", "Margem %", Percent)},
			Params: []Param{need("dateFrom", "De", DateParam), need("dateTo", "Até", DateParam),
				choice("groupBy", "Agrupar por", "day", "day", "product", "category", "seller", "customer", "payment_method"),
				of("storeId", "Loja", UUIDParam)},
			Query: salesReport,
		},
		{
			ID: "sales-orders", Title: "Vendas detalhadas", Description: "Cada venda com cliente, vendedor e pagamentos",
			FileName: "vendas-detalhadas", Access: Access{Permission: "reports.sales"}, Landscape: true,
			Columns: []Column{col("code", "Número"), typed("issueDate", "Data", DateType), col("customer", "Cliente"),
				col("seller", "Vendedor"), col("status", "Situação"), col("methods", "Pagamento"),
				money("discount", "Desconto"), money("total", "Total")},
			Params: []Param{need("dateFrom", "De", DateParam), need("dateTo", "Até", DateParam),
				enumerated("status", "Situação", false, "salesOrderStatus"), of("sellerId", "Vendedor", UUIDParam),
				of("customerId", "Cliente", UUIDParam), of("storeId", "Loja", UUIDParam)},
			Query: salesOrders,
		},
		{
			ID: "commissions", Title: "Comissões", Description: "Comissões de vendedores e técnicos no período",
			FileName: "comissoes", Access: Access{Permission: "reports.sales"},
			Columns: []Column{col("person", "Nome"), col("role", "Função"), summed("documents", "Documentos", Integer),
				money("base", "Base"), typed("percent", "% médio", Percent), money("commission", "Comissão")},
			Params: []Param{need("dateFrom", "De", DateParam), need("dateTo", "Até", DateParam),
				of("userId", "Vendedor ou técnico", UUIDParam)},
			Query: commissions,
		},
		{
			ID: "service-orders", Title: "Ordens de serviço", Description: "OS por situação, tempo médio e faturamento",
			FileName: "ordens-de-servico", Access: Access{Permission: "reports.sales"},
			Columns: []Column{col("status", "Situação"), summed("count", "Quantidade", Integer), money("total", "Valor")},
			Params: []Param{need("dateFrom", "De", DateParam), need("dateTo", "Até", DateParam),
				of("technicianId", "Técnico", UUIDParam)},
			Query: serviceOrders,
		},
		{
			ID: "financial-titles", Title: "Contas a pagar e receber", Description: "Parcelas por vencimento, com totais por situação",
			FileName: "contas", Access: Access{Permission: "reports.financial"}, Landscape: true,
			Columns: []Column{typed("dueDate", "Vencimento", DateType), col("partner", "Parceiro"), col("code", "Título"),
				col("document", "Documento"), col("description", "Descrição"), money("amount", "Valor"),
				money("paid", "Pago"), money("remaining", "Saldo")},
			Params: []Param{list("kind", "Tipo", true, "receivable", "payable"), need("dateFrom", "De", DateParam),
				need("dateTo", "Até", DateParam), list("status", "Situação", false, "open", "partial", "paid", "cancelled"),
				of("partnerId", "Parceiro", UUIDParam)},
			Group: "Situação", Query: financialTitles,
		},
		{
			ID: "cash-flow", Title: "Fluxo de caixa", Description: "Entradas, saídas e saldo por dia",
			FileName: "fluxo-de-caixa", Access: Access{Permission: "reports.financial"},
			Columns: []Column{typed("date", "Data", DateType), money("inflow", "Entradas"), money("outflow", "Saídas"),
				money("net", "Resultado"), typed("balance", "Saldo", Money)},
			Params: []Param{need("dateFrom", "De", DateParam), need("dateTo", "Até", DateParam),
				of("accountId", "Conta", UUIDParam), choice("mode", "Modo", "realized", "realized", "projected")},
			Query: cashFlow,
		},
		{
			ID: "dre", Title: "DRE simplificado", Description: "Demonstração do resultado por competência",
			FileName: "dre", Access: Access{Permission: "reports.financial"},
			Columns: []Column{col("line", "Conta"), typed("amount", "Valor", Money), typed("percent", "% da receita", Percent)},
			Params:  []Param{of("month", "Mês", MonthParam), of("dateFrom", "De", DateParam), of("dateTo", "Até", DateParam)},
			Query:   dre,
		},
		{
			ID: "aging", Title: "Vencidos por faixa", Description: "Saldo vencido por parceiro, por dias de atraso",
			FileName: "vencidos-por-faixa", Access: Access{Permission: "reports.financial"},
			Columns: []Column{col("partner", "Parceiro"), money("days30", "1–30 dias"), money("days60", "31–60 dias"),
				money("days90", "61–90 dias"), money("over90", "Mais de 90"), money("total", "Total")},
			Params: []Param{list("kind", "Tipo", true, "receivable", "payable")},
			Query:  aging,
		},
		{
			ID: "cash-session", Title: "Fechamento de caixa", Description: "Vendas por forma de pagamento e conferência do dinheiro",
			FileName: "fechamento-de-caixa", Access: Access{CashSession: true},
			Columns: []Column{col("method", "Forma de pagamento"), money("amount", "Valor")},
			Params:  []Param{need("sessionId", "Sessão de caixa", UUIDParam)},
			Query:   cashSession,
		},
	}
}

// All is the catalog
func All() []*Report { return catalog }

func columns(id string) []Column {
	for _, r := range catalog {
		if r.ID == id {
			return append([]Column(nil), r.Columns...)
		}
	}
	return nil
}

func label(name string, value *string) *string {
	if value == nil {
		return nil
	}
	l := util.Label(name, *value)
	return &l
}

func labelOf(name string, value any) any {
	if s, ok := value.(string); ok {
		return util.Label(name, s)
	}
	return nil
}

func shown(s string) *string { return &s }

// categories is the category of the parameter and its subcategories
func categories(c *Context) (any, error) {
	if id := c.uuid("categoryId"); id != nil {
		return c.withSubcategories(*id)
	}
	return nil, nil
}

// completedSales is completed in the period, in the store; without sales.view_all, only the
// user's own sales
func completedSales(c *Context, sql *Sql) {
	var seller *uuid.UUID
	if !c.can(salesViewAll) {
		id := c.userID()
		seller = &id
	}
	sql.and("o.completed_at >= ?", c.start()).and("o.completed_at < ?", c.end()).
		and("o.store_id = ?", c.uuid("storeId")).and("o.seller_id = ?", seller)
}

// priceList is the products by category with the price in force; with withStock, what is
// available in the store; with withCost (products.view_cost), the average cost and the
// margin over the price
func priceList(c *Context) (*Data, error) {
	category, err := c.nameOf("product_category", "categoryId")
	if err != nil {
		return nil, err
	}
	c.filter("Categoria", category)
	brand, err := c.nameOf("brand", "brandId")
	if err != nil {
		return nil, err
	}
	c.filter("Marca", brand)
	store, err := c.nameOf("store", "storeId")
	if err != nil {
		return nil, err
	}
	withStock := c.flag("withStock")
	withCost := c.flag("withCost") && c.can(viewCost)
	if withStock {
		if store == nil {
			store = shown("todas as lojas")
		}
		c.filter("Estoque", store)
	}
	kind := c.stringOr("kind", "all")
	var kindArg any
	if kind != "all" {
		kindArg = kind
		if kind == "service" {
			c.filter("Tipo", shown("serviços"))
		} else {
			c.filter("Tipo", shown("produtos"))
		}
	}
	sql := c.newSQL(`select c.name, p.sku, p.barcode, p.name, u.code, p.sale_price,
		case when p.promo_price is not null and (p.promo_starts_at is null or p.promo_starts_at <= now())
			and (p.promo_ends_at is null or p.promo_ends_at > now()) then p.promo_price else p.sale_price end,
		p.kind, p.average_cost, p.id
		from product p left join product_category c on c.tenant_id = p.tenant_id and c.id = p.category_id left join unit u on u.tenant_id = p.tenant_id and u.id = p.unit_id
		where p.tenant_id = $1`)
	cats, err := categories(c)
	if err != nil {
		return nil, err
	}
	sql.and("p.category_id = any(?)", cats).and("p.brand_id = ?", c.uuid("brandId")).and("p.kind = ?", kindArg).
		when(c.flag("activeOnly"), "p.active")
	order := "p.name"
	if c.stringOr("orderBy", "") == "sku" {
		order = "p.sku"
	}
	sql.push(fmt.Sprintf(` order by c.name is null, c.name collate "C", %s collate "C"`, order))
	found, err := c.rows(sql)
	if err != nil {
		return nil, err
	}
	stockOf := map[uuid.UUID]decimal.Decimal{}
	if withStock {
		if stockOf, err = available(c, c.uuid("storeId")); err != nil {
			return nil, err
		}
	}
	var rows []*Row
	for _, each := range found {
		sale, price := dec(each[5]), dec(each[6])
		var promo any
		if !price.Equal(sale) {
			promo = price
		}
		r := row("group", stringOr(each[0], "Sem categoria"), "sku", each[1], "barcode", each[2], "name", each[3],
			"unit", each[4], "salePrice", sale, "promoPrice", promo)
		if withStock {
			var value any
			if each[7] != "service" {
				id := uuidOf(each[9])
				value = decimal.Zero
				if id != nil {
					if v, ok := stockOf[*id]; ok {
						value = v
					}
				}
			}
			r.Set("available", value)
		}
		if withCost {
			cost, ok := Number(each[8])
			if ok {
				r.Set("cost", cost)
			} else {
				r.Set("cost", nil)
			}
			var margin any
			if !price.IsZero() {
				margin = price.Sub(cost).Mul(hundred).DivRound(price, 2)
			}
			r.Set("margin", margin)
		}
		rows = append(rows, r)
	}
	var hidden []string
	if !withStock {
		hidden = append(hidden, "available")
	}
	if !withCost {
		hidden = append(hidden, "cost", "margin")
	}
	return newData(without(columns("price-list"), hidden...), rows), nil
}

// available is physical less reserved, in the warehouses of the store (or all)
func available(c *Context, store *uuid.UUID) (map[uuid.UUID]decimal.Decimal, error) {
	sql := c.newSQL(`select b.product_id, sum(b.quantity - b.reserved_quantity) from stock_balance b
		join warehouse w on w.tenant_id = b.tenant_id and w.id = b.warehouse_id where b.tenant_id = $1`)
	sql.and("w.store_id = ?", store).push(" group by b.product_id")
	rows, err := c.rows(sql)
	if err != nil {
		return nil, err
	}
	out := map[uuid.UUID]decimal.Decimal{}
	for _, r := range rows {
		if id := uuidOf(r[0]); id != nil {
			out[*id] = dec(r[1])
		}
	}
	return out, nil
}

// stockPosition is by product and warehouse, the physical, reserved and available
// quantities against the minimum
func stockPosition(c *Context) (*Data, error) {
	warehouse, err := c.nameOf("warehouse", "warehouseId")
	if err != nil {
		return nil, err
	}
	c.filter("Depósito", warehouse)
	category, err := c.nameOf("product_category", "categoryId")
	if err != nil {
		return nil, err
	}
	c.filter("Categoria", category)
	if c.flag("belowMin") {
		c.filter("Situação", shown("abaixo do mínimo"))
	}
	sql := c.newSQL(`select p.sku, p.name, u.code, w.name, b.quantity, b.reserved_quantity, p.min_stock, p.location
		from stock_balance b join product p on p.tenant_id = b.tenant_id and p.id = b.product_id join warehouse w on w.tenant_id = b.tenant_id and w.id = b.warehouse_id
		left join unit u on u.tenant_id = p.tenant_id and u.id = p.unit_id where b.tenant_id = $1`)
	cats, err := categories(c)
	if err != nil {
		return nil, err
	}
	sql.and("b.warehouse_id = ?", c.uuid("warehouseId")).and("p.category_id = any(?)", cats).
		when(c.flag("nonZero"), "b.quantity <> 0").
		when(c.flag("belowMin"), "p.min_stock > 0 and b.quantity - b.reserved_quantity < p.min_stock").
		push(" order by p.name, w.name")
	found, err := c.rows(sql)
	if err != nil {
		return nil, err
	}
	var rows []*Row
	for _, each := range found {
		quantity, reserved := dec(each[4]), dec(each[5])
		rows = append(rows, row("sku", each[0], "name", each[1], "unit", each[2], "warehouse", each[3],
			"quantity", quantity, "reserved", reserved, "available", quantity.Sub(reserved), "minStock", each[6],
			"location", each[7]))
	}
	return newData(columns("stock-position"), rows), nil
}

// stockValuation is quantity × average cost by product, with subtotals by category and the
// total. Being all cost, it needs products.view_cost too
func stockValuation(c *Context) (*Data, error) {
	warehouse, err := c.nameOf("warehouse", "warehouseId")
	if err != nil {
		return nil, err
	}
	c.filter("Depósito", warehouse)
	category, err := c.nameOf("product_category", "categoryId")
	if err != nil {
		return nil, err
	}
	c.filter("Categoria", category)
	// The cost of each warehouse's balance, so a product in two warehouses has their mean
	sql := c.newSQL(`select c.name, p.sku, p.name, u.code, sum(b.quantity), sum(b.quantity * b.average_cost)
		from stock_balance b join product p on p.tenant_id = b.tenant_id and p.id = b.product_id
		left join product_category c on c.tenant_id = p.tenant_id and c.id = p.category_id left join unit u on u.tenant_id = p.tenant_id and u.id = p.unit_id
		where b.tenant_id = $1 and b.quantity > 0`)
	cats, err := categories(c)
	if err != nil {
		return nil, err
	}
	sql.and("b.warehouse_id = ?", c.uuid("warehouseId")).and("p.category_id = any(?)", cats).
		push(" group by c.name, p.id, p.sku, p.name, u.code order by c.name nulls last, p.name")
	found, err := c.rows(sql)
	if err != nil {
		return nil, err
	}
	var rows []*Row
	for _, each := range found {
		quantity := dec(each[4])
		total := dec(each[5]).Round(2)
		rows = append(rows, row("group", stringOr(each[0], "Sem categoria"), "sku", each[1], "name", each[2],
			"unit", each[3], "quantity", quantity, "averageCost", total.DivRound(quantity, 4), "total", total))
	}
	return newData(columns("stock-valuation"), rows), nil
}

// The table of each source type, for the code of its document
var documents = []string{"sales_order", "purchase_receipt", "service_order", "stock_transfer", "inventory_count"}

// stockMovements is the kardex: by product and warehouse, the balance before the period,
// each movement with its document and the balance after it, and the balance at the end
func stockMovements(c *Context) (*Data, error) {
	product, err := c.nameOf("product", "productId")
	if err != nil {
		return nil, err
	}
	c.filter("Produto", product)
	warehouse, err := c.nameOf("warehouse", "warehouseId")
	if err != nil {
		return nil, err
	}
	c.filter("Depósito", warehouse)
	c.filter("Motivo", label("stockMovementReason", c.string("reason")))
	cost := c.can(viewCost)
	// 0 product, 1 warehouse, 2 direction, 3 reason, 4 quantity, 5 balance, 6 cost,
	// 7 source type, 8 source, 9 notes, 10 at, 11-13 names
	sql := c.newSQL(`select m.product_id, m.warehouse_id, m.direction, m.reason, m.quantity, m.balance_after,
		m.average_cost_after, m.source_type, m.source_id, m.notes, m.occurred_at, p.sku, p.name, w.name
		from stock_movement m join product p on p.tenant_id = m.tenant_id and p.id = m.product_id join warehouse w on w.tenant_id = m.tenant_id and w.id = m.warehouse_id
		where m.tenant_id = $1`)
	sql.and("m.product_id = ?", c.uuid("productId")).and("m.warehouse_id = ?", c.uuid("warehouseId")).
		and("m.reason = ?", c.string("reason")).and("m.occurred_at >= ?", c.start()).
		and("m.occurred_at < ?", c.end()).push(" order by p.name, w.name, m.occurred_at, m.id")
	found, err := c.rows(sql)
	if err != nil {
		return nil, err
	}
	codes := map[string]string{}
	for _, table := range documents {
		seen := map[uuid.UUID]bool{}
		ids := []uuid.UUID{}
		for _, f := range found {
			if id := uuidOf(f[8]); f[7] == table && id != nil && !seen[*id] {
				seen[*id] = true
				ids = append(ids, *id)
			}
		}
		if len(ids) == 0 {
			continue
		}
		query := c.newSQL("select id, code from " + table + " where tenant_id = $1 and id = any(")
		query.value(ids).push(")")
		rows, err := c.rows(query)
		if err != nil {
			return nil, err
		}
		for _, r := range rows {
			if id, code := uuidOf(r[0]), r[1]; id != nil {
				if s, ok := code.(string); ok {
					codes[table+"/"+id.String()] = s
				}
			}
		}
	}
	before := c.newSQL(`select distinct on (product_id, warehouse_id) product_id, warehouse_id, balance_after
		from stock_movement where tenant_id = $1`)
	before.and("occurred_at < ?", c.start()).and("product_id = ?", c.uuid("productId")).
		and("warehouse_id = ?", c.uuid("warehouseId")).
		push(" order by product_id, warehouse_id, occurred_at desc, id desc")
	openingRows, err := c.rows(before)
	if err != nil {
		return nil, err
	}
	opening := map[string]decimal.Decimal{}
	for _, r := range openingRows {
		opening[CellText(r[0])+"/"+CellText(r[1])] = dec(r[2])
	}
	var rows []*Row
	var current *string
	var last *Row
	for _, each := range found {
		key := CellText(each[0]) + "/" + CellText(each[1])
		group := fmt.Sprintf("%s — %s · %s", CellText(each[11]), CellText(each[12]), CellText(each[13]))
		if current == nil || *current != group {
			rows = closing(rows, last)
			last = nil
			g := group
			current = &g
			balance, ok := opening[key]
			if !ok {
				balance = decimal.Zero
			}
			rows = append(rows, row("group", group, "reason", "Saldo inicial", "balance", balance))
		}
		input := each[2] == "in"
		var document any
		if code, ok := codes[CellText(each[7])+"/"+CellText(each[8])]; ok {
			document = code
		}
		var in, out any
		if input {
			in = each[4]
		} else {
			out = each[4]
		}
		r := row("group", group, "occurredAt", each[10], "reason", labelOf("stockMovementReason", each[3]),
			"document", document, "notes", each[9], "in", in, "out", out, "balance", each[5])
		if cost {
			r.Set("averageCost", each[6])
		}
		if last != nil {
			rows = append(rows, last)
		}
		last = r
	}
	rows = closing(rows, last)
	cols := columns("stock-movements")
	if !cost {
		cols = without(cols, "averageCost")
	}
	return newData(cols, rows), nil
}

// closing is the last movement of a group, then its final balance
func closing(rows []*Row, last *Row) []*Row {
	if last == nil {
		return rows
	}
	return append(rows, last, row("group", last.Get("group"), "reason", "Saldo final", "balance", last.Get("balance")))
}

// lowStock is the products whose available quantity is below the minimum, with the
// suggested purchase up to the maximum (or the minimum, without one)
func lowStock(c *Context) (*Data, error) {
	warehouse, err := c.nameOf("warehouse", "warehouseId")
	if err != nil {
		return nil, err
	}
	c.filter("Depósito", warehouse)
	// Products without a balance have nothing available
	sql := c.newSQL(`select p.sku, p.name, u.code, p.min_stock, p.max_stock, coalesce((select sum(b.quantity - b.reserved_quantity)
		from stock_balance b where b.tenant_id = $1 and b.product_id = p.id`)
	sql.and("b.warehouse_id = ?", c.uuid("warehouseId")).push(`), 0) from product p left join unit u on u.tenant_id = p.tenant_id and u.id = p.unit_id
		where p.tenant_id = $1 and p.active and p.controls_stock and p.kind = 'product' and p.min_stock > 0 order by p.name`)
	found, err := c.rows(sql)
	if err != nil {
		return nil, err
	}
	var rows []*Row
	for _, each := range found {
		min, avail := dec(each[3]), dec(each[5])
		if !avail.LessThan(min) {
			continue
		}
		target, ok := Number(each[4])
		if !ok {
			target = min
		}
		rows = append(rows, row("sku", each[0], "name", each[1], "unit", each[2], "available", avail, "minStock", min,
			"maxStock", each[4], "suggestion", decimal.Max(target.Sub(avail), decimal.Zero)))
	}
	return newData(columns("low-stock"), rows), nil
}

// countSheet is the items of an inventory with a blank space for the quantity counted by
// hand. The expected quantity is not printed, so the count is blind
func countSheet(c *Context) (*Data, error) {
	sql := c.newSQL(`select c.id, c.code, w.name from inventory_count c left join warehouse w on w.tenant_id = c.tenant_id and w.id = c.warehouse_id
		where c.tenant_id = $1 and c.id = `)
	sql.value(*c.uuid("countId"))
	found, err := c.rows(sql)
	if err != nil {
		return nil, err
	}
	if len(found) == 0 {
		return nil, core.NotFound()
	}
	count := found[0]
	if s, ok := str(count[1]); ok {
		c.filter("Inventário", &s)
	}
	if s, ok := str(count[2]); ok {
		c.filter("Depósito", &s)
	}
	items := c.newSQL(`select p.sku, p.barcode, p.name, u.code, p.location from inventory_count_item i
		join product p on p.tenant_id = i.tenant_id and p.id = i.product_id left join unit u on u.tenant_id = p.tenant_id and u.id = p.unit_id
		where i.tenant_id = $1 and i.inventory_count_id = `)
	items.value(count[0]).push(" order by p.location nulls last, p.name")
	list, err := c.rows(items)
	if err != nil {
		return nil, err
	}
	var rows []*Row
	for _, each := range list {
		rows = append(rows, row("sku", each[0], "barcode", each[1], "name", each[2], "unit", each[3],
			"location", each[4], "counted", "_______________"))
	}
	return newData(columns("inventory-count-sheet"), rows), nil
}

type sold struct {
	sku, name                 any
	quantity, revenue, margin decimal.Decimal
}

func (s sold) by(criterion string) decimal.Decimal {
	switch criterion {
	case "quantity":
		return s.quantity
	case "margin":
		return s.margin
	}
	return s.revenue
}

func share(part, whole decimal.Decimal) string {
	value := zero2()
	if !whole.IsZero() {
		value = part.Mul(hundred).DivRound(whole, 2)
	}
	return strings.ReplaceAll(value.StringFixed(2), ".", ",") + "%"
}

// abcCurve (04 §12.3): the products of the completed sales of the period by the criterion,
// each with its share and the accumulated one, classified A up to thresholdA, B up to
// thresholdB and C after. The last product takes the rounding so the accumulated closes at
// 100,00%
func abcCurve(c *Context) (*Data, error) {
	criterion := c.stringOr("criterion", "revenue")
	cost := c.can(viewCost)
	if criterion == "margin" && !cost {
		return nil, core.Forbidden("forbidden", "Permissão necessária: products.view_cost")
	}
	limitA, limitB := c.decimal("thresholdA"), c.decimal("thresholdB")
	if !limitA.IsPositive() || limitA.GreaterThan(limitB) || limitB.GreaterThan(hundred) {
		return nil, core.Invalid("thresholdB", "Use 0 < thresholdA ≤ thresholdB ≤ 100.")
	}
	switch criterion {
	case "quantity":
		c.filter("Critério", shown("quantidade"))
	case "margin":
		c.filter("Critério", shown("margem"))
	default:
		c.filter("Critério", shown("faturamento"))
	}
	store, err := c.nameOf("store", "storeId")
	if err != nil {
		return nil, err
	}
	c.filter("Loja", store)
	category, err := c.nameOf("product_category", "categoryId")
	if err != nil {
		return nil, err
	}
	c.filter("Categoria", category)
	c.filter("Classes", shown(fmt.Sprintf("A até %s%%, B até %s%%", limitA.String(), limitB.String())))
	cats, err := categories(c)
	if err != nil {
		return nil, err
	}
	sql := c.newSQL(`select p.id, p.sku, p.name, sum(i.quantity), sum(i.total - i.apportioned_discount),
		sum(i.total - i.apportioned_discount - i.quantity * i.unit_cost) from sales_order o
		join sales_order_item i on i.tenant_id = o.tenant_id and i.sales_order_id = o.id join product p on p.tenant_id = i.tenant_id and p.id = i.product_id
		where o.tenant_id = $1 and o.status = 'completed'`)
	if !c.caller.Can("sales.view_all") {
		sql.and("o.seller_id = ?", c.caller.UserID)
	}
	if scope := c.caller.StoreScope(); len(scope) > 0 {
		sql.and("o.store_id = any(?)", scope)
	}
	sql.and("o.store_id = ?", c.uuid("storeId")).and("p.category_id = any(?)", cats).
		and("o.completed_at >= ?", c.start()).and("o.completed_at < ?", c.end()).push(" group by p.id, p.sku, p.name")
	found, err := c.rows(sql)
	if err != nil {
		return nil, err
	}
	var products []sold
	seen := map[string]bool{}
	for _, each := range found {
		seen[CellText(each[0])] = true
		products = append(products, sold{each[1], each[2], dec(each[3]), dec(each[4]), dec(each[5]).Round(2)})
	}
	if c.flag("includeZero") {
		others := c.newSQL("select p.id, p.sku, p.name from product p where p.tenant_id = $1 and p.active")
		others.and("p.category_id = any(?)", cats)
		list, err := c.rows(others)
		if err != nil {
			return nil, err
		}
		for _, each := range list {
			if key := CellText(each[0]); !seen[key] {
				seen[key] = true
				products = append(products, sold{each[1], each[2], decimal.Zero, decimal.Zero, decimal.Zero})
			}
		}
	}
	sort.SliceStable(products, func(i, j int) bool {
		a, b := products[i], products[j]
		if cmp := b.by(criterion).Cmp(a.by(criterion)); cmp != 0 {
			return cmp < 0
		}
		if cmp := b.quantity.Cmp(a.quantity); cmp != 0 {
			return cmp < 0
		}
		return strings.ToLower(CellText(a.name)) < strings.ToLower(CellText(b.name))
	})
	total := decimal.Zero
	for _, s := range products {
		total = total.Add(s.by(criterion))
	}
	classes := []string{"A", "B", "C"}
	counts := map[string]int64{}
	values := map[string]decimal.Decimal{"A": decimal.Zero, "B": decimal.Zero, "C": decimal.Zero}
	// The last product with a value takes the rounding (the ones without sale stay at zero)
	last := max(len(products)-1, 0)
	for last > 0 && products[last].by(criterion).IsZero() {
		last--
	}
	cumulative := decimal.Zero
	var rows []*Row
	for i, each := range products {
		value := each.by(criterion)
		var percent decimal.Decimal
		switch {
		case total.IsZero() || i > last:
			percent = zero2()
		case i == last:
			percent = hundred.Round(2).Sub(cumulative)
		default:
			percent = value.Mul(hundred).DivRound(total, 2)
		}
		cumulative = cumulative.Add(percent)
		abc := "C"
		switch {
		case value.IsZero():
		case i == 0 || !cumulative.GreaterThan(limitA):
			abc = "A"
		case !cumulative.GreaterThan(limitB):
			abc = "B"
		}
		counts[abc]++
		values[abc] = values[abc].Add(value)
		r := row("rank", int64(i+1), "sku", each.sku, "name", each.name, "quantity", each.quantity,
			"revenue", each.revenue, "percent", percent, "cumulative", cumulative, "abcClass", abc)
		if cost {
			r.Set("margin", each.margin)
		}
		rows = append(rows, r)
	}
	var notes []string
	if len(products) > 0 {
		for _, abc := range classes {
			noun := "produtos"
			if counts[abc] == 1 {
				noun = "produto"
			}
			notes = append(notes, fmt.Sprintf("Classe %s: %d %s (%s dos itens, %s do valor)", abc, counts[abc], noun,
				share(decimal.NewFromInt(counts[abc]), decimal.NewFromInt(int64(len(products)))), share(values[abc], total)))
		}
	}
	cols := columns("abc-curve")
	if !cost {
		cols = without(cols, "margin")
	}
	return &Data{Columns: cols, Rows: rows, Notes: notes}, nil
}

type line struct {
	label    string
	day      time.Time
	count    int64
	quantity *decimal.Decimal
	total    decimal.Decimal
	cost     *decimal.Decimal
}

// salesReport is the completed sales of the period aggregated by day, product, category,
// seller, customer or payment method, with quantity, total, cost and margin. Without
// sales.view_all, only the user's own sales
func salesReport(c *Context) (*Data, error) {
	groupBy := c.stringOr("groupBy", "day")
	name, title := "dia", "Dia"
	switch groupBy {
	case "product":
		name, title = "produto", "Produto"
	case "category":
		name, title = "categoria", "Categoria"
	case "seller":
		name, title = "vendedor", "Vendedor"
	case "customer":
		name, title = "cliente", "Cliente"
	case "payment_method":
		name, title = "forma de pagamento", "Forma de pagamento"
	}
	c.filter("Agrupamento", &name)
	store, err := c.nameOf("store", "storeId")
	if err != nil {
		return nil, err
	}
	c.filter("Loja", store)
	cost := c.can(viewCost) && groupBy != "payment_method"
	var lines []*line
	switch groupBy {
	case "product", "category":
		key := "c.id, coalesce(c.name, 'Sem categoria')"
		if groupBy == "product" {
			key = "p.id, p.sku || ' — ' || p.name"
		}
		sql := c.newSQL("select " + key + `, count(distinct o.id), sum(i.quantity), sum(i.total - i.apportioned_discount),
			sum(i.quantity * i.unit_cost) from sales_order o join sales_order_item i on i.tenant_id = o.tenant_id and i.sales_order_id = o.id
			join product p on p.tenant_id = i.tenant_id and p.id = i.product_id left join product_category c on c.tenant_id = p.tenant_id and c.id = p.category_id
			where o.tenant_id = $1 and o.status = 'completed'`)
		completedSales(c, sql)
		sql.push(" group by " + key)
		found, err := c.rows(sql)
		if err != nil {
			return nil, err
		}
		for _, each := range found {
			quantity, spent := dec(each[3]), dec(each[5]).Round(2)
			lines = append(lines, &line{label: CellText(each[1]), count: integer(each[2]), quantity: &quantity,
				total: dec(each[4]), cost: &spent})
		}
	case "payment_method":
		sql := c.newSQL(`select m.id, m.name, count(distinct o.id), sum(pay.amount) from sales_order o
			join sales_order_payment pay on pay.tenant_id = o.tenant_id and pay.sales_order_id = o.id
			join payment_method m on m.tenant_id = pay.tenant_id and m.id = pay.payment_method_id
			where o.tenant_id = $1 and o.status = 'completed'`)
		completedSales(c, sql)
		sql.push(" group by m.id, m.name")
		found, err := c.rows(sql)
		if err != nil {
			return nil, err
		}
		for _, each := range found {
			lines = append(lines, &line{label: CellText(each[1]), count: integer(each[2]), total: dec(each[3])})
		}
	default:
		sql := c.newSQL(`select o.completed_at, o.seller_id, o.customer_name, o.total, o.total_cost
			from sales_order o where o.tenant_id = $1 and o.status = 'completed'`)
		completedSales(c, sql)
		found, err := c.rows(sql)
		if err != nil {
			return nil, err
		}
		index := map[string]*line{}
		for _, each := range found {
			at, _ := each[0].(time.Time)
			y, m, d := at.In(saoPaulo).Date()
			date := time.Date(y, m, d, 0, 0, 0, 0, time.UTC)
			var key string
			switch groupBy {
			case "seller":
				key = CellText(each[1])
			case "customer":
				key = CellText(each[2])
			default:
				key = core.FormatDate(date)
			}
			l, ok := index[key]
			if !ok {
				var text string
				switch groupBy {
				case "seller":
					text = "Sem vendedor"
					if id := uuidOf(each[1]); id != nil {
						name, err := c.userName(id)
						if err != nil {
							return nil, err
						}
						text = *name
					}
				case "customer":
					text = stringOr(each[2], "Consumidor final")
				default:
					text = day(date)
				}
				l = &line{label: text, day: date}
				index[key] = l
				lines = append(lines, l)
			}
			l.count++
			l.total = l.total.Add(dec(each[3]))
			spent := dec(each[4])
			if l.cost != nil {
				spent = l.cost.Add(spent)
			}
			l.cost = &spent
		}
	}
	if groupBy == "day" {
		sort.SliceStable(lines, func(i, j int) bool { return lines[i].day.Before(lines[j].day) })
	} else {
		sort.SliceStable(lines, func(i, j int) bool { return lines[i].total.GreaterThan(lines[j].total) })
	}
	var rows []*Row
	for _, l := range lines {
		r := row("label", l.label, "count", l.count, "quantity", l.quantity, "total", l.total)
		if cost && l.cost != nil {
			margin := l.total.Sub(*l.cost)
			r.Set("cost", *l.cost)
			r.Set("margin", margin)
			var percent any
			if !l.total.IsZero() {
				percent = margin.Mul(hundred).DivRound(l.total, 2)
			}
			r.Set("marginPercent", percent)
		}
		rows = append(rows, r)
	}
	cols := columns("sales")
	if !cost {
		cols = without(cols, "cost", "margin", "marginPercent")
	}
	cols[0] = col("label", title)
	return newData(cols, rows), nil
}

// salesOrders is each sale issued in the period with its customer, seller, payment
// methods, discount and total. Without sales.view_all, only the user's own sales
func salesOrders(c *Context) (*Data, error) {
	c.filter("Situação", label("salesOrderStatus", c.string("status")))
	seller, err := c.userName(c.uuid("sellerId"))
	if err != nil {
		return nil, err
	}
	c.filter("Vendedor", seller)
	customer, err := c.nameOf("partner", "customerId")
	if err != nil {
		return nil, err
	}
	c.filter("Cliente", customer)
	store, err := c.nameOf("store", "storeId")
	if err != nil {
		return nil, err
	}
	c.filter("Loja", store)
	sellerID := c.uuid("sellerId")
	if !c.can(salesViewAll) {
		id := c.userID()
		sellerID = &id
	}
	sql := c.newSQL(`select o.id, o.code, o.issue_date, o.customer_name, o.seller_id, o.status, o.discount_amount, o.total
		from sales_order o where o.tenant_id = $1`)
	sql.and("o.issue_date >= ?", c.date("dateFrom")).and("o.issue_date <= ?", c.date("dateTo")).
		and("o.status = ?", c.string("status")).and("o.seller_id = ?", sellerID).
		and("o.customer_id = ?", c.uuid("customerId")).and("o.store_id = ?", c.uuid("storeId")).
		push(" order by o.issue_date, o.number")
	orders, err := c.rows(sql)
	if err != nil {
		return nil, err
	}
	methods := map[uuid.UUID][]string{}
	if len(orders) > 0 {
		payments := c.newSQL(`select p.sales_order_id, m.name from sales_order_payment p join payment_method m
			on m.tenant_id = p.tenant_id and m.id = p.payment_method_id where p.tenant_id = $1 and p.sales_order_id = any(`)
		ids := []uuid.UUID{}
		for _, o := range orders {
			if id := uuidOf(o[0]); id != nil {
				ids = append(ids, *id)
			}
		}
		payments.value(ids).push(") order by m.sort_order")
		list, err := c.rows(payments)
		if err != nil {
			return nil, err
		}
		for _, r := range list {
			order, name := uuidOf(r[0]), r[1]
			text, ok := name.(string)
			if order == nil || !ok {
				continue
			}
			found := false
			for _, existing := range methods[*order] {
				found = found || existing == text
			}
			if !found {
				methods[*order] = append(methods[*order], text)
			}
		}
	}
	var rows []*Row
	for _, order := range orders {
		seller, err := c.userName(uuidOf(order[4]))
		if err != nil {
			return nil, err
		}
		var names string
		if id := uuidOf(order[0]); id != nil {
			names = strings.Join(methods[*id], ", ")
		}
		rows = append(rows, row("code", order[1], "issueDate", order[2], "customer", stringOr(order[3], "Consumidor final"),
			"seller", seller, "status", labelOf("salesOrderStatus", order[5]), "methods", names,
			"discount", order[6], "total", order[7]))
	}
	return newData(columns("sales-orders"), rows), nil
}

type earned struct {
	person, role     string
	documents        map[uuid.UUID]bool
	base, commission decimal.Decimal
}

func (e *earned) add(document *uuid.UUID, amount, percent decimal.Decimal) {
	if document != nil {
		e.documents[*document] = true
	}
	e.base = e.base.Add(amount)
	e.commission = e.commission.Add(amount.Mul(percent).DivRound(hundred, 6))
}

// commissions is, of the sellers, over the net items of their completed sales (the item's
// percentage, or the member's when the item has none); of the technicians, over the service
// items of the orders delivered, with the member's percentage. Without sales.view_all, only
// the user's own sales; without service_orders.view_all, only the user's own orders (API-15)
func commissions(c *Context) (*Data, error) {
	seller, technician := c.uuid("userId"), c.uuid("userId")
	if !c.can(salesViewAll) {
		id := c.userID()
		seller = &id
	}
	if !c.can("service_orders.view_all") {
		id := c.userID()
		technician = &id
	}
	name, err := c.userName(c.uuid("userId"))
	if err != nil {
		return nil, err
	}
	c.filter("Pessoa", name)
	members, err := c.rows(c.newSQL("select user_id, commission_percent from membership where tenant_id = $1"))
	if err != nil {
		return nil, err
	}
	percents := map[uuid.UUID]decimal.Decimal{}
	for _, r := range members {
		if id := uuidOf(r[0]); id != nil {
			percents[*id] = dec(r[1])
		}
	}
	var lines []*earned
	index := map[string]*earned{}
	of := func(role string, user uuid.UUID) (*earned, error) {
		key := role + "/" + user.String()
		if e, ok := index[key]; ok {
			return e, nil
		}
		name, err := c.userName(&user)
		if err != nil {
			return nil, err
		}
		e := &earned{person: *name, role: role, documents: map[uuid.UUID]bool{}}
		index[key] = e
		lines = append(lines, e)
		return e, nil
	}
	salesSQL := c.newSQL(`select o.seller_id, o.id, i.total - i.apportioned_discount, i.commission_percent
		from sales_order o join sales_order_item i on i.tenant_id = o.tenant_id and i.sales_order_id = o.id
		where o.tenant_id = $1 and o.status = 'completed' and o.seller_id is not null`)
	salesSQL.and("o.completed_at >= ?", c.start()).and("o.completed_at < ?", c.end()).and("o.seller_id = ?", seller)
	found, err := c.rows(salesSQL)
	if err != nil {
		return nil, err
	}
	for _, each := range found {
		seller := *uuidOf(each[0])
		percent, ok := Number(each[3])
		if !ok || !percent.IsPositive() {
			percent = percents[seller]
		}
		e, err := of("Vendedor", seller)
		if err != nil {
			return nil, err
		}
		e.add(uuidOf(each[1]), dec(each[2]), percent)
	}
	services := c.newSQL(`select coalesce(i.technician_id, o.technician_id), o.id, i.total from service_order o
		join service_order_item i on i.tenant_id = o.tenant_id and i.service_order_id = o.id where o.tenant_id = $1
		and o.status = 'delivered' and i.kind = 'service' and coalesce(i.technician_id, o.technician_id) is not null`)
	services.and("o.delivered_at >= ?", c.start()).and("o.delivered_at < ?", c.end()).
		and("coalesce(i.technician_id, o.technician_id) = ?", technician)
	if found, err = c.rows(services); err != nil {
		return nil, err
	}
	for _, each := range found {
		technician := *uuidOf(each[0])
		e, err := of("Técnico", technician)
		if err != nil {
			return nil, err
		}
		e.add(uuidOf(each[1]), dec(each[2]), percents[technician])
	}
	sort.SliceStable(lines, func(i, j int) bool {
		if lines[i].person != lines[j].person {
			return lines[i].person < lines[j].person
		}
		return lines[i].role < lines[j].role
	})
	var rows []*Row
	for _, l := range lines {
		commission := l.commission.Round(2)
		var percent any
		if !l.base.IsZero() {
			percent = commission.Mul(hundred).DivRound(l.base, 2)
		}
		rows = append(rows, row("person", l.person, "role", l.role, "documents", int64(len(l.documents)),
			"base", l.base, "percent", percent, "commission", commission))
	}
	return newData(columns("commissions"), rows), nil
}

func duration(seconds int64) string {
	hours := seconds / 3600
	if hours >= 24 {
		return fmt.Sprintf("%d d %d h", hours/24, hours%24)
	}
	return fmt.Sprintf("%d h %d min", hours, (seconds%3600)/60)
}

// serviceOrders is the orders opened in the period by status, with their totals; the mean
// time from opening to completion and the revenue of the delivered ones. Without
// service_orders.view_all, only the technician's own orders
func serviceOrders(c *Context) (*Data, error) {
	name, err := c.userName(c.uuid("technicianId"))
	if err != nil {
		return nil, err
	}
	c.filter("Técnico", name)
	technician := c.uuid("technicianId")
	if !c.can("service_orders.view_all") {
		id := c.userID()
		technician = &id
	}
	sql := c.newSQL("select o.status, o.total, o.opened_at, o.completed_at from service_order o where o.tenant_id = $1")
	sql.and("o.opened_at >= ?", c.start()).and("o.opened_at < ?", c.end()).and("o.technician_id = ?", technician)
	statuses := enumValues("serviceOrderStatus")
	counts := make([]int64, len(statuses))
	totals := make([]decimal.Decimal, len(statuses))
	var seconds, timed, delivered int64
	revenue := decimal.Zero
	found, err := c.rows(sql)
	if err != nil {
		return nil, err
	}
	for _, each := range found {
		status, _ := each[0].(string)
		total := dec(each[1])
		for i, s := range statuses {
			if s == status {
				counts[i]++
				totals[i] = totals[i].Add(total)
			}
		}
		opened, okOpened := each[2].(time.Time)
		completed, okCompleted := each[3].(time.Time)
		if okOpened && okCompleted {
			seconds += int64(completed.Sub(opened).Seconds())
			timed++
		}
		if status == "delivered" {
			revenue = revenue.Add(total)
			delivered++
		}
	}
	var rows []*Row
	for i, s := range statuses {
		if counts[i] > 0 {
			rows = append(rows, row("status", util.Label("serviceOrderStatus", s), "count", counts[i], "total", totals[i]))
		}
	}
	var notes []string
	if timed > 0 {
		noun := "OS concluídas"
		if timed == 1 {
			noun = "OS concluída"
		}
		notes = append(notes, fmt.Sprintf("Tempo médio de atendimento (abertura à conclusão): %s em %d %s",
			duration(seconds/timed), timed, noun))
	}
	notes = append(notes, fmt.Sprintf("Faturamento das entregues: %s em %d OS", brl(revenue), delivered))
	return &Data{Columns: columns("service-orders"), Rows: rows, Notes: notes}, nil
}

// financialTitles is the installments due in the period with partner, document, amount,
// paid and balance, grouped by status with their subtotals. The cancelled ones only when
// asked for
func financialTitles(c *Context) (*Data, error) {
	kind, status := c.string("kind"), c.string("status")
	c.filter("Tipo", label("financialTitleKind", kind))
	c.filter("Situação", label("financialInstallmentStatus", status))
	partner, err := c.nameOf("partner", "partnerId")
	if err != nil {
		return nil, err
	}
	c.filter("Parceiro", partner)
	sql := c.newSQL(`select i.status, i.due_date, p.name, t.code, i.installment_number, i.installments_count,
		t.document_number, t.description, i.amount, i.paid_amount from financial_title t
		join financial_installment i on i.tenant_id = t.tenant_id and i.title_id = t.id left join partner p on p.tenant_id = t.tenant_id and p.id = t.partner_id
		where t.tenant_id = $1`)
	sql.and("t.kind = ?", kind).and("i.due_date >= ?", c.date("dateFrom")).and("i.due_date <= ?", c.date("dateTo")).
		and("i.status = ?", status).when(status == nil, "i.status <> 'cancelled'").
		and("t.partner_id = ?", c.uuid("partnerId")).
		push(` order by case i.status when 'open' then 0 when 'partial' then 1 when 'paid' then 2 else 3 end,
			i.due_date, t.number, i.installment_number`)
	found, err := c.rows(sql)
	if err != nil {
		return nil, err
	}
	var rows []*Row
	for _, each := range found {
		amount, paid := dec(each[8]), dec(each[9])
		remaining := amount.Sub(paid)
		if each[0] == "cancelled" {
			remaining = zero2()
		}
		rows = append(rows, row("group", labelOf("financialInstallmentStatus", each[0]), "dueDate", each[1],
			"partner", each[2], "code", fmt.Sprintf("%s %s/%s", CellText(each[3]), CellText(each[4]), CellText(each[5])),
			"document", each[6], "description", each[7], "amount", amount, "paid", paid, "remaining", remaining))
	}
	return newData(columns("financial-titles"), rows), nil
}

func transactions(sql *Sql, account *uuid.UUID) {
	sql.and("t.account_id = ?", account).when(account == nil, "t.kind <> 'transfer'")
}

type flows struct{ in, out decimal.Decimal }

// cashFlow is money in and out by day and the accumulated balance from the balance before
// the period. realized takes the transactions; projected adds, from today on, the balances
// of the open installments by their due dates. Without an account, the transfers between
// accounts are left out (they cancel each other)
func cashFlow(c *Context) (*Data, error) {
	account := c.uuid("accountId")
	projected := c.stringOr("mode", "") == "projected"
	name, err := c.nameOf("financial_account", "accountId")
	if err != nil {
		return nil, err
	}
	c.filter("Conta", name)
	if projected {
		c.filter("Modo", shown("projetado"))
	} else {
		c.filter("Modo", shown("realizado"))
	}
	from, to := orToday(c.date("dateFrom")), orToday(c.date("dateTo"))
	accounts := c.newSQL("select coalesce(sum(a.opening_balance), 0) from financial_account a where a.tenant_id = $1")
	accounts.and("a.id = ?", account)
	value, err := c.scalar(accounts)
	if err != nil {
		return nil, err
	}
	opening := dec(value)
	before := c.newSQL(`select coalesce(sum(case when t.direction = 'credit' then t.amount else -t.amount end), 0)
		from financial_transaction t where t.tenant_id = $1`)
	transactions(before, account)
	before.and("t.transaction_date < ?", from)
	if value, err = c.scalar(before); err != nil {
		return nil, err
	}
	opening = opening.Add(dec(value))
	days := map[time.Time]*flows{}
	add := func(day time.Time, in, out decimal.Decimal) {
		f, ok := days[day]
		if !ok {
			f = &flows{zero2(), zero2()}
			days[day] = f
		}
		f.in = f.in.Add(in)
		f.out = f.out.Add(out)
	}
	period := c.newSQL(`select t.transaction_date, sum(case when t.direction = 'credit' then t.amount else 0 end),
		sum(case when t.direction = 'debit' then t.amount else 0 end) from financial_transaction t
		where t.tenant_id = $1`)
	transactions(period, account)
	period.and("t.transaction_date >= ?", from).and("t.transaction_date <= ?", to).push(" group by t.transaction_date")
	found, err := c.rows(period)
	if err != nil {
		return nil, err
	}
	for _, each := range found {
		if d, ok := dateOf(each[0]); ok {
			add(d, dec(each[1]), dec(each[2]))
		}
	}
	today := core.Today()
	if projected && !to.Before(today) {
		start := from
		if today.After(start) {
			start = today
		}
		open := c.newSQL(`select i.due_date, t.kind, sum(i.amount - i.paid_amount) from financial_title t
			join financial_installment i on i.tenant_id = t.tenant_id and i.title_id = t.id where t.tenant_id = $1
			and i.status in ('open', 'partial')`)
		open.and("i.due_date >= ?", start).and("i.due_date <= ?", to).push(" group by i.due_date, t.kind")
		list, err := c.rows(open)
		if err != nil {
			return nil, err
		}
		for _, each := range list {
			d, ok := dateOf(each[0])
			if !ok {
				continue
			}
			if each[1] == "receivable" {
				add(d, dec(each[2]), decimal.Zero)
			} else {
				add(d, decimal.Zero, dec(each[2]))
			}
		}
		c.filter("Previsto", shown("parcelas em aberto a partir de "+day(start)))
	}
	ordered := make([]time.Time, 0, len(days))
	for d := range days {
		ordered = append(ordered, d)
	}
	sort.Slice(ordered, func(i, j int) bool { return ordered[i].Before(ordered[j]) })
	balance := opening
	var rows []*Row
	for _, d := range ordered {
		f := days[d]
		net := f.in.Sub(f.out)
		balance = balance.Add(net)
		rows = append(rows, row("date", core.Date{Time: d}, "inflow", f.in, "outflow", f.out, "net", net, "balance", balance))
	}
	return &Data{Columns: columns("cash-flow"), Rows: rows,
		Notes: []string{"Saldo inicial: " + brl(opening), "Saldo final: " + brl(balance)}}, nil
}

// The groups in the order of the statement, with their label
var groups = [][2]string{
	{"gross_revenue", "Receita bruta"},
	{"deductions", "(−) Deduções"},
	{"cogs", "(−) Custo das mercadorias"},
	{"operating_expenses", "(−) Despesas operacionais"},
	{"financial_income", "(+) Receitas financeiras"},
	{"financial_expenses", "(−) Despesas financeiras"},
	{"other", "(±) Outras receitas e despesas"},
}

func percentOf(amount, gross decimal.Decimal) any {
	if gross.IsZero() {
		return nil
	}
	return amount.Mul(hundred).DivRound(gross, 2)
}

func dreLine(label string, amount, gross decimal.Decimal) *Row {
	return row("line", label, "amount", amount, "percent", percentOf(amount, gross))
}

// dre is the simplified income statement, by competence: the titles not cancelled whose
// competence (or issue) date is in the period, plus the transactions with a category that
// do not settle a title (manual ones, card fees), each by its category's dre_group.
// Expenses come negative; the percentages are over the gross revenue
func dre(c *Context) (*Data, error) {
	month := c.date("month")
	from, to := c.date("dateFrom"), c.date("dateTo")
	if month != nil {
		end := month.AddDate(0, 1, -1)
		from, to = month, &end
	}
	if from == nil || to == nil {
		return nil, core.Invalid("month", "Informe o mês ou o período (dateFrom e dateTo).")
	}
	if month != nil {
		c.filter("Mês", shown(month.Format("01/2006")))
	}
	categories, err := c.rows(c.newSQL(`select id, code, name, kind, dre_group from financial_category
		where tenant_id = $1 and parent_id is not null order by code`))
	if err != nil {
		return nil, err
	}
	// The amount of each category, positive in its own sense (income in, expense out)
	amounts := map[uuid.UUID]decimal.Decimal{}
	titles := c.newSQL(`select category_id, sum(total_amount) from financial_title where tenant_id = $1
		and status <> 'cancelled' and coalesce(competence_date, issue_date) between `)
	titles.value(*from).push(" and ").value(*to).push(" group by category_id")
	found, err := c.rows(titles)
	if err != nil {
		return nil, err
	}
	for _, each := range found {
		if id := uuidOf(each[0]); id != nil {
			amounts[*id] = amounts[*id].Add(dec(each[1]))
		}
	}
	moves := c.newSQL(`select t.category_id, c.kind, sum(case when t.direction = 'credit' then t.amount else -t.amount end)
		from financial_transaction t join financial_category c on c.tenant_id = t.tenant_id and c.id = t.category_id
		where t.tenant_id = $1 and t.kind <> 'settlement'
		and not exists (select 1 from financial_transaction r where r.tenant_id = t.tenant_id and r.id = t.reversal_of and r.kind = 'settlement')
		and t.transaction_date between `)
	moves.value(*from).push(" and ").value(*to).push(" group by t.category_id, c.kind")
	if found, err = c.rows(moves); err != nil {
		return nil, err
	}
	for _, each := range found {
		if id := uuidOf(each[0]); id != nil {
			signed := dec(each[2])
			if each[1] != "income" {
				signed = signed.Neg()
			}
			amounts[*id] = amounts[*id].Add(signed)
		}
	}
	totals := map[string]decimal.Decimal{}
	lines := map[string][]*Row{}
	for _, g := range groups {
		totals[g[0]] = zero2()
	}
	for _, category := range categories {
		id := uuidOf(category[0])
		if id == nil {
			continue
		}
		amount, ok := amounts[*id]
		if !ok || amount.IsZero() {
			continue
		}
		group := "other"
		for _, g := range groups {
			if category[4] == g[0] {
				group = g[0]
			}
		}
		value := amount
		if category[3] != "income" {
			value = amount.Neg()
		}
		totals[group] = totals[group].Add(value)
		lines[group] = append(lines[group], row("line", fmt.Sprintf("    %s %s", CellText(category[1]), CellText(category[2])),
			"amount", value))
	}
	gross := totals["gross_revenue"]
	var rows []*Row
	result := zero2()
	for _, g := range groups {
		group := g[0]
		rows = append(rows, dreLine(g[1], totals[group], gross))
		for _, each := range lines[group] {
			each.Set("percent", percentOf(dec(each.Get("amount")), gross))
			rows = append(rows, each)
		}
		result = result.Add(totals[group])
		switch group {
		case "deductions":
			rows = append(rows, dreLine("= Receita líquida", result, gross))
		case "cogs":
			rows = append(rows, dreLine("= Lucro bruto", result, gross))
		case "operating_expenses":
			rows = append(rows, dreLine("= Resultado operacional", result, gross))
		}
	}
	rows = append(rows, dreLine("= Resultado líquido", result, gross))
	return newData(columns("dre"), rows), nil
}

var ranges = []string{"days30", "days60", "days90", "over90"}

// aging is, by partner, the balance of the installments past due today in the ranges 1–30,
// 31–60, 61–90 and over 90 days
func aging(c *Context) (*Data, error) {
	kind := c.stringOr("kind", "receivable")
	today := core.Today()
	c.filter("Tipo", label("financialTitleKind", &kind))
	c.filter("Posição em", shown(day(today)))
	sql := c.newSQL(`select coalesce(p.name, 'Sem parceiro'), i.due_date, i.amount - i.paid_amount from financial_title t
		join financial_installment i on i.tenant_id = t.tenant_id and i.title_id = t.id left join partner p on p.tenant_id = t.tenant_id and p.id = t.partner_id
		where t.tenant_id = $1 and i.status in ('open', 'partial') and t.kind = `)
	sql.value(kind).push(" and i.due_date < ").value(today)
	found, err := c.rows(sql)
	if err != nil {
		return nil, err
	}
	var partners []*Row
	index := map[string]*Row{}
	for _, each := range found {
		due, ok := dateOf(each[1])
		if !ok {
			due = today
		}
		days := int(today.Sub(due).Hours() / 24)
		var bucket string
		switch {
		case days <= 30:
			bucket = "days30"
		case days <= 60:
			bucket = "days60"
		case days <= 90:
			bucket = "days90"
		default:
			bucket = "over90"
		}
		remaining := dec(each[2])
		name := CellText(each[0])
		r, ok := index[name]
		if !ok {
			r = row("partner", name, "total", zero2())
			for _, key := range ranges {
				r.Set(key, zero2())
			}
			index[name] = r
			partners = append(partners, r)
		}
		r.Set(bucket, dec(r.Get(bucket)).Add(remaining))
		r.Set("total", dec(r.Get("total")).Add(remaining))
	}
	sort.SliceStable(partners, func(i, j int) bool { return dec(partners[i].Get("total")).GreaterThan(dec(partners[j].Get("total"))) })
	return newData(columns("aging"), partners), nil
}

// cashSession is the sales of a session by payment method, and the opening, withdrawals,
// supplies, expected, declared and difference. The operator of the session, or whoever has
// cash_sessions.read_all
func cashSession(c *Context) (*Data, error) {
	id := *c.uuid("sessionId")
	session, err := core.Find(c.ctx, c.q, &sales.CashSession, id, false)
	if err != nil {
		return nil, err
	}
	if session != nil && !c.can(cashReadAll) {
		if operator, _ := session.UUIDOf("operatorId"); operator != c.userID() {
			session = nil
		}
	}
	if session == nil {
		return nil, core.NotFound()
	}
	summary, _, methods, err := sales.SummaryOf(c.ctx, c.q, session)
	if err != nil {
		return nil, err
	}
	operatorID, _ := session.UUIDOf("operatorId")
	operator, err := c.userName(&operatorID)
	if err != nil {
		return nil, err
	}
	c.filter("Operador", operator)
	c.filter("Aberto em", shown(CellText(session.Get("openedAt"))))
	closed := "em aberto"
	if at, ok := session.Get("closedAt").(time.Time); ok {
		closed = CellText(at)
	}
	c.filter("Fechado em", &closed)
	amount := func(key string) decimal.Decimal {
		v, _ := summary.Get(key)
		text, _ := v.(string)
		d, _ := decimal.NewFromString(text)
		return d
	}
	var rows []*Row
	for _, each := range methods {
		m := each.(*core.Object)
		name, _ := m.Get("name")
		value, _ := m.Get("amount")
		d, _ := decimal.NewFromString(value.(string))
		rows = append(rows, row("method", name, "amount", d))
	}
	notes := []string{
		"Abertura: " + brl(amount("openingAmount")),
		"Vendas em dinheiro: " + brl(amount("cashSales")),
		"Suprimentos: " + brl(amount("supplies")),
		"Sangrias: " + brl(amount("withdrawals")),
		"Esperado em dinheiro: " + brl(amount("expected")),
	}
	if declared, ok := session.Get("closingAmountDeclared").(decimal.Decimal); ok {
		notes = append(notes, "Declarado: "+brl(declared))
		difference, _ := session.Get("difference").(decimal.Decimal)
		notes = append(notes, "Diferença: "+brl(difference))
	}
	return &Data{Columns: columns("cash-session"), Rows: rows, Notes: notes}, nil
}
