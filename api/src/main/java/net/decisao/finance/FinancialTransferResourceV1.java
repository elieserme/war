package net.decisao.finance;

import java.util.List;

import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import jakarta.inject.Inject;
import jakarta.ws.rs.Path;
import net.decisao.custom.CustomBaseResource;
import net.decisao.custom.CustomProblem;

/**
 * Transfers between accounts (04 §10): creating one posts the debit and the credit;
 * deleting it reverses both. A transfer is not changed: delete it and make another.
 */
@Path("/v1/financial-transfers")
@Tag(name = "Financial transfer (v1)", description = "Transfers between accounts")
public class FinancialTransferResourceV1 extends CustomBaseResource<FinancialTransfer> {

    @Inject
    Finance finance;

    public FinancialTransferResourceV1() {
        super(FinancialTransfer.class, "financial_transfers");
    }

    @Override
    protected List<String> searchFields() {
        return List.of("description");
    }

    @Override
    protected void validate(FinancialTransfer entity, FinancialTransfer existing) {
        if (existing != null) {
            throw CustomProblem.conflict("immutable", "Uma transferência não é alterada: exclua-a e faça outra.");
        }
        finance.requireAccount(entity.fromAccountId, "fromAccountId");
        finance.requireAccount(entity.toAccountId, "toAccountId");
        if (entity.fromAccountId.equals(entity.toAccountId)) {
            throw CustomProblem.validation("toAccountId", "O destino deve ser outra conta.");
        }
        if (entity.transferDate.isAfter(Finance.today())) {
            throw CustomProblem.validation("transferDate", "A data não pode ser futura.");
        }
    }

    @Override
    protected void afterCreate(FinancialTransfer entity) {
        String description = entity.description == null || entity.description.isBlank() ? "Transferência"
                : entity.description.trim();
        for (var side : List.of(new Object[] { entity.fromAccountId, FinancialTransaction.DEBIT },
                new Object[] { entity.toAccountId, FinancialTransaction.CREDIT })) {
            FinancialTransaction transaction = new FinancialTransaction();
            transaction.accountId = (java.util.UUID) side[0];
            transaction.direction = (String) side[1];
            transaction.amount = entity.amount;
            transaction.transactionDate = entity.transferDate;
            transaction.description = description;
            transaction.transferId = entity.id;
            transaction.kind = "transfer";
            finance.post(transaction);
        }
    }

    @Override
    protected void beforeDelete(FinancialTransfer existing) {
        em().createQuery("from FinancialTransaction where transferId = :id and kind = 'transfer'"
                + " and reversedAt is null order by id", FinancialTransaction.class)
                .setParameter("id", existing.id).getResultList()
                .forEach(transaction -> finance.reverse(transaction, null));
        em().flush();
    }
}
