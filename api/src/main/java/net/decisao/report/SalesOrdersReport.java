package net.decisao.report;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;

import net.decisao.custom.CustomWhere;
import net.decisao.partner.Partner;
import net.decisao.sales.SalesOrder;
import net.decisao.store.Store;
import net.decisao.util.CustomEnums;

/**
 * Detailed sales (04 §12.2): each sale issued in the period with its customer, seller,
 * payment methods, discount and total. Without sales.view_all, only the user's own sales.
 */
final class SalesOrdersReport extends Report {

    SalesOrdersReport() {
        super("sales-orders", "Vendas detalhadas", "Cada venda com cliente, vendedor e pagamentos",
                "vendas-detalhadas", "reports.sales", true,
                List.of(Column.text("code", "Número"), Column.of("issueDate", "Data", DATE),
                        Column.text("customer", "Cliente"), Column.text("seller", "Vendedor"),
                        Column.text("status", "Situação"), Column.text("methods", "Pagamento"),
                        Column.money("discount", "Desconto"), Column.money("total", "Total")),
                Param.required("dateFrom", "De", P_DATE), Param.required("dateTo", "Até", P_DATE),
                new Param("status", "Situação", P_ENUM, false, null, CustomEnums.ALL.get("salesOrderStatus").stream()
                        .map(CustomEnums.Option::value).toList()),
                Param.of("sellerId", "Vendedor", P_UUID), Param.of("customerId", "Cliente", P_UUID),
                Param.of("storeId", "Loja", P_UUID));
    }

    @Override
    public Data query(Context context) {
        Sales.Names names = new Sales.Names(context);
        context.filter("Situação", CustomEnums.label("salesOrderStatus", context.string("status")));
        context.filter("Vendedor", names.of(context.uuid("sellerId")));
        context.filter("Cliente", context.nameOf(Partner.class, "customerId", "name"));
        context.filter("Loja", context.nameOf(Store.class, "storeId", "name"));
        UUID seller = context.can(Sales.VIEW_ALL) ? context.uuid("sellerId") : context.userId();
        CustomWhere where = new CustomWhere()
                .and("o.issueDate >= :from", "from", context.date("dateFrom"))
                .and("o.issueDate <= :to", "to", context.date("dateTo"))
                .and("o.status = :status", "status", context.string("status"))
                .and("o.sellerId = :seller", "seller", seller)
                .and("o.customerId = :customer", "customer", context.uuid("customerId"))
                .and("o.storeId = :store", "store", context.uuid("storeId"));
        List<SalesOrder> orders = where.query(context.em(), "from SalesOrder o where 1 = 1" + where
                + " order by o.issueDate, o.number", SalesOrder.class).getResultList();
        Map<UUID, Set<String>> methods = new HashMap<>();
        if (!orders.isEmpty()) {
            context.em().createQuery("select o.id, m.name from SalesOrder o join o.payments p, PaymentMethod m"
                    + " where m.id = p.paymentMethodId and o.id in :ids order by m.sortOrder", Object[].class)
                    .setParameter("ids", orders.stream().map(order -> order.id).toList()).getResultList()
                    .forEach(row -> methods.computeIfAbsent((UUID) row[0], id -> new LinkedHashSet<>())
                            .add((String) row[1]));
        }
        List<Map<String, Object>> rows = new ArrayList<>();
        for (SalesOrder order : orders) {
            rows.add(row("code", order.code, "issueDate", order.issueDate, "customer",
                    order.customerName == null ? "Consumidor final" : order.customerName, "seller",
                    names.of(order.sellerId), "status", CustomEnums.label("salesOrderStatus", order.status),
                    "methods", String.join(", ", methods.getOrDefault(order.id, Set.of())), "discount",
                    order.discountAmount, "total", order.total));
        }
        return new Data(columns(), rows);
    }
}
