package net.decisao.partner;

import java.math.BigDecimal;
import java.time.Instant;
import java.util.List;
import java.util.UUID;

import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import io.quarkus.runtime.annotations.RegisterForReflection;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.NotFoundException;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import jakarta.ws.rs.QueryParam;
import net.decisao.auth.Cnpj;
import net.decisao.custom.CustomBaseResource;
import net.decisao.custom.CustomDocuments;
import net.decisao.custom.CustomProblem;
import net.decisao.finance.Finance;
import net.decisao.payment.PaymentTerm;

@Path("/v1/partners")
@Tag(name = "Partner (v1)", description = "Customers and suppliers")
public class PartnerResourceV1 extends CustomBaseResource<Partner> {

    public PartnerResourceV1() {
        super(Partner.class, "partners");
    }

    @Override
    protected List<String> searchFields() {
        return List.of("name", "tradeName", "document", "email", "phone", "mobile");
    }

    @GET
    @Path("/lookup")
    @Operation(summary = "Lookup", description = "The partner of a CPF or CNPJ, with or without punctuation")
    public Partner lookup(@QueryParam("document") String document) {
        require(".read");
        String digits = CustomDocuments.digits(document);
        if (digits == null) {
            throw CustomProblem.validation("document", "Informe o documento.");
        }
        return em().createQuery("from Partner where document = :document", Partner.class)
                .setParameter("document", digits)
                .getResultStream().findFirst().map(this::presented).orElseThrow(NotFoundException::new);
    }

    @Override
    protected void validate(Partner entity, Partner existing) {
        if (!entity.isCustomer && !entity.isSupplier) {
            throw CustomProblem.validation("isCustomer", "O parceiro deve ser cliente, fornecedor ou ambos.");
        }
        if (entity.document != null) {
            boolean valid = "individual".equals(entity.personType)
                    ? CustomDocuments.isValidCpf(entity.document)
                    : Cnpj.isValid(entity.document);
            if (!valid) {
                throw CustomProblem.validation("document",
                        "individual".equals(entity.personType) ? "CPF inválido." : "CNPJ inválido.");
            }
        }
        if (entity.defaultPaymentTermId != null && em().find(PaymentTerm.class, entity.defaultPaymentTermId) == null) {
            throw CustomProblem.validation("defaultPaymentTermId", "Condição de pagamento não encontrada.");
        }
        // At most one default address
        if (entity.addresses.stream().filter(a -> a.isDefault).count() > 1) {
            throw CustomProblem.validation("addresses", "Só um endereço pode ser o padrão.");
        }
    }

    @RegisterForReflection
    public record Summary(UUID partnerId, BigDecimal totalSold, long salesCount, Instant lastSaleAt,
            BigDecimal totalPurchased, long receiptsCount, BigDecimal openReceivable, BigDecimal overdueReceivable,
            BigDecimal openPayable, long openServiceOrders) {
    }

    /**
     * What the company did with the partner (04 §5): completed sales, confirmed receipts,
     * what is still to receive and pay (and how much of it is overdue), and the service
     * orders not yet delivered.
     */
    @GET
    @Path("/{id}/summary")
    @Operation(summary = "Summary", description = "Sales, purchases, open titles and service orders of the partner")
    public Summary summary(@PathParam("id") UUID id) {
        require(".read");
        if (em().find(Partner.class, id) == null) {
            throw new NotFoundException();
        }
        Object[] sales = em().createQuery("select coalesce(sum(o.total), 0), count(o), max(o.completedAt)"
                + " from SalesOrder o where o.customerId = :id and o.status = 'completed'", Object[].class)
                .setParameter("id", id).getSingleResult();
        Object[] purchases = em().createQuery("select coalesce(sum(r.total), 0), count(r) from PurchaseReceipt r"
                + " where r.supplierId = :id and r.status = 'confirmed'", Object[].class)
                .setParameter("id", id).getSingleResult();
        Object[] titles = em().createQuery("select"
                + " coalesce(sum(case when t.kind = 'receivable' then i.amount - i.paidAmount else 0 end), 0),"
                + " coalesce(sum(case when t.kind = 'receivable' and i.dueDate < :today"
                + " then i.amount - i.paidAmount else 0 end), 0),"
                + " coalesce(sum(case when t.kind = 'payable' then i.amount - i.paidAmount else 0 end), 0)"
                + " from FinancialTitle t join t.installments i where t.partnerId = :id"
                + " and i.status in ('open', 'partial')", Object[].class)
                .setParameter("id", id).setParameter("today", Finance.today()).getSingleResult();
        long services = em().createQuery("select count(o) from ServiceOrder o where o.customerId = :id"
                + " and o.status not in ('delivered', 'cancelled')", Long.class)
                .setParameter("id", id).getSingleResult();
        return new Summary(id, money(sales[0]), (Long) sales[1], (Instant) sales[2], money(purchases[0]),
                (Long) purchases[1], money(titles[0]), money(titles[1]), money(titles[2]), services);
    }

    private static BigDecimal money(Object value) {
        return ((BigDecimal) value).setScale(2, java.math.RoundingMode.HALF_UP);
    }
}
