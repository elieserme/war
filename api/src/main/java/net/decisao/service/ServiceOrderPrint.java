package net.decisao.service;

import io.quarkus.runtime.annotations.RegisterForReflection;
import jakarta.persistence.EntityManager;
import net.decisao.partner.Partner;
import net.decisao.sales.SalesPrint;

/**
 * The data of a printed service order (04 §9), for the entry and the delivery: company,
 * store, customer, the order with its equipments and items, and the total in words.
 */
final class ServiceOrderPrint {

    @RegisterForReflection
    public record Document(SalesPrint.Party company, SalesPrint.Party store, SalesPrint.Party customer,
            ServiceOrder order, String totalInWords) {
    }

    private ServiceOrderPrint() {
    }

    static Document of(EntityManager em, String companyId, ServiceOrder order) {
        Partner partner = em.find(Partner.class, order.customerId);
        SalesPrint.Party customer = partner == null ? null
                : new SalesPrint.Party(partner.name, partner.document, partner.email,
                        order.contactPhone != null ? order.contactPhone : partner.phone, null);
        return new Document(SalesPrint.company(em, companyId), SalesPrint.store(em, order.storeId), customer, order,
                SalesPrint.inWords(order.total));
    }
}
