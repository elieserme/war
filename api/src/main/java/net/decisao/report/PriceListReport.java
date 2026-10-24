package net.decisao.report;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;

import net.decisao.brand.Brand;
import net.decisao.category.Categories;
import net.decisao.category.ProductCategory;
import net.decisao.custom.CustomWhere;
import net.decisao.product.Product;
import net.decisao.sales.SalesTotals;
import net.decisao.store.Store;

/**
 * Price list (04 §12.2): the products by category with the price in force; with
 * withStock, what is available in the store; with withCost (products.view_cost), the
 * average cost and the margin over the price.
 */
final class PriceListReport extends Report {

    static final Set<String> COST = Set.of("cost", "margin");

    PriceListReport() {
        super("price-list", "Lista de preços", "Preços de venda e promocionais por categoria", "lista-de-precos",
                "products.read", false,
                List.of(Column.text("sku", "SKU"), Column.text("barcode", "Código de barras"),
                        Column.text("name", "Produto"), Column.text("unit", "Un."),
                        Column.of("salePrice", "Preço", MONEY), Column.of("promoPrice", "Promoção", MONEY),
                        Column.of("available", "Disponível", QUANTITY), Column.of("cost", "Custo médio", MONEY),
                        Column.of("margin", "Margem %", PERCENT)),
                Param.of("categoryId", "Categoria", P_UUID), Param.of("brandId", "Marca", P_UUID),
                Param.choice("kind", "Tipo", "all", "product", "service", "all"),
                Param.flag("activeOnly", "Somente ativos", true), Param.flag("withStock", "Com estoque", false),
                Param.of("storeId", "Loja (estoque)", P_UUID), Param.flag("withCost", "Com custo", false),
                Param.choice("orderBy", "Ordem", "name", "name", "sku", "category"));
    }

    @Override
    public boolean grouped() {
        return true;
    }

    @Override
    public String groupLabel() {
        return "Categoria";
    }

    @Override
    public Data query(Context context) {
        context.filter("Categoria", context.nameOf(ProductCategory.class, "categoryId", "name"));
        context.filter("Marca", context.nameOf(Brand.class, "brandId", "name"));
        String store = context.nameOf(Store.class, "storeId", "name");
        boolean withStock = context.flag("withStock");
        boolean withCost = context.flag("withCost") && context.can("products.view_cost");
        if (withStock) {
            context.filter("Estoque", store == null ? "todas as lojas" : store);
        }
        String kind = context.string("kind");
        if (!"all".equals(kind)) {
            context.filter("Tipo", "service".equals(kind) ? "serviços" : "produtos");
        }

        UUID category = context.uuid("categoryId");
        CustomWhere where = new CustomWhere()
                .and("p.categoryId in :categories", "categories",
                        category == null ? null : Categories.withSubcategories(context.em(), category))
                .and("p.brandId = :brand", "brand", context.uuid("brandId"))
                .and("p.kind = :kind", "kind", "all".equals(kind) ? null : kind)
                .and(context.flag("activeOnly"), "p.active = true");
        String order = switch (context.string("orderBy")) {
            case "sku" -> "p.sku";
            case "category" -> "p.name";
            default -> "p.name";
        };
        List<Object[]> products = where.query(context.em(), "select p, c.name, u.code from Product p"
                + " left join ProductCategory c on c.id = p.categoryId left join Unit u on u.id = p.unitId"
                + " where 1 = 1" + where + " order by c.name nulls last, " + order, Object[].class).getResultList();

        Map<UUID, BigDecimal> available = withStock ? available(context, context.uuid("storeId")) : Map.of();
        List<Map<String, Object>> rows = new ArrayList<>();
        for (Object[] each : products) {
            Product product = (Product) each[0];
            BigDecimal price = SalesTotals.currentPrice(product);
            Map<String, Object> row = row("group", each[1] == null ? "Sem categoria" : each[1], "sku", product.sku,
                    "barcode", product.barcode, "name", product.name, "unit", each[2], "salePrice",
                    product.salePrice, "promoPrice", price.equals(product.salePrice) ? null : price);
            if (withStock) {
                row.put("available", "service".equals(product.kind) ? null
                        : available.getOrDefault(product.id, BigDecimal.ZERO));
            }
            if (withCost) {
                row.put("cost", product.averageCost);
                row.put("margin", price.signum() == 0 ? null
                        : price.subtract(product.averageCost).multiply(BigDecimal.valueOf(100))
                                .divide(price, 2, RoundingMode.HALF_UP));
            }
            rows.add(row);
        }
        Set<String> hidden = new HashSet<>();
        if (!withStock) {
            hidden.add("available");
        }
        if (!withCost) {
            hidden.addAll(COST);
        }
        return new Data(without(hidden), rows);
    }

    // Physical less reserved, in the warehouses of the store (or all)
    static Map<UUID, BigDecimal> available(Context context, UUID storeId) {
        Map<UUID, BigDecimal> available = new HashMap<>();
        CustomWhere where = new CustomWhere().and("w.storeId = :store", "store", storeId);
        where.query(context.em(), "select b.productId, sum(b.quantity - b.reservedQuantity) from StockBalance b"
                + ", Warehouse w where w.id = b.warehouseId" + where + " group by b.productId", Object[].class)
                .getResultStream()
                .forEach(row -> available.put((UUID) row[0], (BigDecimal) row[1]));
        return available;
    }
}
