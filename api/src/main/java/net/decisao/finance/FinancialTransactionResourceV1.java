package net.decisao.finance;

import java.math.BigDecimal;
import java.time.LocalDate;
import java.util.List;
import java.util.UUID;

import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import io.quarkus.narayana.jta.QuarkusTransaction;
import io.quarkus.runtime.annotations.RegisterForReflection;
import io.quarkus.security.Authenticated;
import io.quarkus.security.identity.SecurityIdentity;
import io.smallrye.common.annotation.RunOnVirtualThread;
import jakarta.inject.Inject;
import jakarta.persistence.EntityManager;
import jakarta.persistence.LockModeType;
import jakarta.validation.Valid;
import jakarta.validation.constraints.DecimalMin;
import jakarta.validation.constraints.Digits;
import jakarta.validation.constraints.NotBlank;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Pattern;
import jakarta.validation.constraints.Size;
import jakarta.ws.rs.Consumes;
import jakarta.ws.rs.DefaultValue;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.NotFoundException;
import jakarta.ws.rs.POST;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import jakarta.ws.rs.Produces;
import jakarta.ws.rs.QueryParam;
import jakarta.ws.rs.core.Context;
import jakarta.ws.rs.core.MediaType;
import jakarta.ws.rs.core.Response;
import jakarta.ws.rs.core.UriInfo;
import net.decisao.custom.CustomPages;
import net.decisao.custom.CustomPermissions;
import net.decisao.custom.CustomProblem;
import net.decisao.custom.CustomWhere;
import net.decisao.partner.Partner;

/**
 * The statements (04 §10): reads, entries of income or expense paid on the spot, and
 * reversals (a settlement reopens its installment).
 */
@Path("/v1/financial-transactions")
@Tag(name = "Financial transaction (v1)", description = "Entries of the accounts")
@Authenticated
@RunOnVirtualThread
@Consumes(MediaType.APPLICATION_JSON)
@Produces(MediaType.APPLICATION_JSON)
public class FinancialTransactionResourceV1 {

    @RegisterForReflection
    public record Entry(@NotNull UUID accountId, @NotNull @Pattern(regexp = "credit|debit") String direction,
            @NotNull @DecimalMin(value = "0", inclusive = false) @Digits(integer = 13, fraction = 2) BigDecimal amount,
            LocalDate transactionDate, @NotBlank @Size(max = 255) String description, @NotNull UUID categoryId,
            UUID costCenterId, UUID partnerId) {
    }

    @RegisterForReflection
    public record Reverse(@Size(max = 255) String description) {
    }

    @Inject
    EntityManager em;

    @Inject
    SecurityIdentity identity;

    @Inject
    Finance finance;

    @Context
    UriInfo uriInfo;

    @GET
    @Operation(summary = "List", description = "Entries, newest first")
    public Response list(@QueryParam("accountId") UUID accountId, @QueryParam("direction") String direction,
            @QueryParam("kind") String kind, @QueryParam("categoryId") UUID categoryId,
            @QueryParam("cashSessionId") UUID cashSessionId,
            @QueryParam("dateFrom") LocalDate dateFrom, @QueryParam("dateTo") LocalDate dateTo,
            @QueryParam("page") @DefaultValue("0") int page, @QueryParam("size") @DefaultValue("20") int size) {
        CustomPermissions.require(identity, "financial_transactions.read");
        CustomPages.check(page, size);
        var result = new CustomWhere()
                .and("t.accountId = :account", "account", accountId)
                .and("t.direction = :direction", "direction", direction)
                .and("t.kind = :kind", "kind", kind)
                .and("t.categoryId = :category", "category", categoryId)
                .and("t.cashSessionId = :session", "session", cashSessionId)
                .and("t.transactionDate >= :from", "from", dateFrom)
                .and("t.transactionDate <= :to", "to", dateTo)
                .page(em, "select t", " from FinancialTransaction t where 1 = 1",
                        "order by t.transactionDate desc, t.id desc", FinancialTransaction.class, page, size);
        return CustomPages.response(uriInfo, result.items(), page, size, result.total());
    }

    @GET
    @Path("/{id}")
    @Operation(summary = "Get", description = "An entry")
    public FinancialTransaction get(@PathParam("id") UUID id) {
        CustomPermissions.require(identity, "financial_transactions.read");
        FinancialTransaction transaction = em.find(FinancialTransaction.class, id);
        if (transaction == null) {
            throw new NotFoundException();
        }
        return transaction;
    }

    @POST
    @Operation(summary = "Create", description = "Income or expense paid on the spot")
    public Response create(@Valid @NotNull Entry entry) {
        CustomPermissions.require(identity, "financial_transactions.create");
        UUID id = QuarkusTransaction.requiringNew().call(() -> {
            finance.requireAccount(entry.accountId(), "accountId");
            finance.requireCategory(entry.categoryId(), "credit".equals(entry.direction()) ? "income" : "expense",
                    "categoryId");
            if (entry.costCenterId() != null && em.find(CostCenter.class, entry.costCenterId()) == null) {
                throw CustomProblem.validation("costCenterId", "Centro de custo não encontrado.");
            }
            if (entry.partnerId() != null && em.find(Partner.class, entry.partnerId()) == null) {
                throw CustomProblem.validation("partnerId", "Parceiro não encontrado.");
            }
            if (entry.transactionDate() != null && entry.transactionDate().isAfter(Finance.today())) {
                throw CustomProblem.validation("transactionDate", "A data não pode ser futura.");
            }
            FinancialTransaction transaction = new FinancialTransaction();
            transaction.accountId = entry.accountId();
            transaction.direction = entry.direction();
            transaction.amount = entry.amount();
            transaction.transactionDate = entry.transactionDate();
            transaction.description = entry.description().trim();
            transaction.categoryId = entry.categoryId();
            transaction.costCenterId = entry.costCenterId();
            transaction.partnerId = entry.partnerId();
            transaction.kind = "manual";
            finance.post(transaction);
            em.flush();
            return transaction.id;
        });
        return Response.created(uriInfo.getAbsolutePathBuilder().path(id.toString()).build()).entity(get(id)).build();
    }

    // Transfers are reversed by deleting them, and the cash session by its own actions
    @POST
    @Path("/{id}/reverse")
    @Operation(summary = "Reverse", description = "Reverse an entry")
    public FinancialTransaction reverse(@PathParam("id") UUID id, @Valid Reverse reverse) {
        CustomPermissions.require(identity, "financial_transactions.reverse");
        UUID reversal = QuarkusTransaction.requiringNew().call(() -> {
            FinancialTransaction original = em.find(FinancialTransaction.class, id, LockModeType.PESSIMISTIC_WRITE);
            if (original == null) {
                throw new NotFoundException();
            }
            if (List.of("transfer", "cash_opening", "cash_withdrawal", "cash_supply", "cash_closing_adjustment")
                    .contains(original.kind)) {
                throw CustomProblem.conflict("not_reversible", "transfer".equals(original.kind)
                        ? "Exclua a transferência para estorná-la."
                        : "Lançamentos do caixa não são estornados aqui.");
            }
            FinancialTransaction made = finance.reverse(original,
                    reverse == null || reverse.description() == null || reverse.description().isBlank() ? null
                            : reverse.description().trim());
            em.flush();
            return made.id;
        });
        return get(reversal);
    }
}
