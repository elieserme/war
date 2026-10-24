package net.decisao.payment;

import java.math.BigDecimal;
import java.util.List;

import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import jakarta.ws.rs.Path;
import net.decisao.custom.CustomBaseResource;
import net.decisao.custom.CustomProblem;

@Path("/v1/payment-terms")
@Tag(name = "Payment term (v1)", description = "Payment terms")
public class PaymentTermResourceV1 extends CustomBaseResource<PaymentTerm> {

    private static final BigDecimal HUNDRED = new BigDecimal("100");

    public PaymentTermResourceV1() {
        super(PaymentTerm.class, "payment_terms");
    }

    @Override
    protected List<String> searchFields() {
        return List.of("name");
    }

    // Percents add to exactly 100 and days go up (04 §8)
    @Override
    protected void validate(PaymentTerm entity, PaymentTerm existing) {
        BigDecimal total = entity.installments.stream().map(i -> i.percent).reduce(BigDecimal.ZERO, BigDecimal::add);
        if (total.compareTo(HUNDRED) != 0) {
            throw CustomProblem.validation("installments", "A soma dos percentuais deve ser 100 (hoje " + total + ").");
        }
        for (int i = 1; i < entity.installments.size(); i++) {
            if (entity.installments.get(i).days <= entity.installments.get(i - 1).days) {
                throw CustomProblem.validation("installments[" + i + "].days",
                        "Os prazos devem ser crescentes.");
            }
        }
    }
}
