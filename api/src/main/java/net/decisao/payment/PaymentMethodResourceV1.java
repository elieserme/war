package net.decisao.payment;

import java.util.List;

import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import jakarta.ws.rs.Path;
import net.decisao.custom.CustomBaseResource;
import net.decisao.custom.CustomProblem;
import net.decisao.finance.FinancialAccount;

@Path("/v1/payment-methods")
@Tag(name = "Payment method (v1)", description = "Payment methods")
public class PaymentMethodResourceV1 extends CustomBaseResource<PaymentMethod> {

    public PaymentMethodResourceV1() {
        super(PaymentMethod.class, "payment_methods");
    }

    @Override
    protected List<String> searchFields() {
        return List.of("name");
    }

    @Override
    protected void validate(PaymentMethod entity, PaymentMethod existing) {
        if (entity.financialAccountId != null && em().find(FinancialAccount.class, entity.financialAccountId) == null) {
            throw CustomProblem.validation("financialAccountId", "Conta financeira não encontrada.");
        }
    }
}
