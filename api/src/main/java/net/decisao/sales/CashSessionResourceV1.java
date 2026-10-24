package net.decisao.sales;

import java.math.BigDecimal;
import java.time.Instant;
import java.util.ArrayList;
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
import jakarta.validation.constraints.NotNull;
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
import net.decisao.finance.Finance;
import net.decisao.finance.FinancialAccount;
import net.decisao.finance.FinancialTransaction;
import net.decisao.store.Store;

/**
 * Cash sessions (04 §8, §11.6): an operator opens one per store in a cash account; the
 * cash sales, withdrawals and supplies move it; closing compares the amount counted with
 * the expected one and posts the difference. Without cash_sessions.read_all an operator
 * only sees their own sessions.
 */
@Path("/v1/cash-sessions")
@Tag(name = "Cash session (v1)", description = "Opening and closing of the cash")
@Authenticated
@RunOnVirtualThread
@Consumes(MediaType.APPLICATION_JSON)
@Produces(MediaType.APPLICATION_JSON)
public class CashSessionResourceV1 {

    static final String READ_ALL = "cash_sessions.read_all";

    @RegisterForReflection
    public record Open(@NotNull UUID storeId, @NotNull UUID financialAccountId,
            @DecimalMin("0") @Digits(integer = 13, fraction = 2) BigDecimal openingAmount,
            // The opening amount comes from this account (a transfer into the cash)
            UUID fromAccountId) {
    }

    @RegisterForReflection
    public record Move(@NotNull @DecimalMin(value = "0", inclusive = false) @Digits(integer = 13, fraction = 2)
            BigDecimal amount, @Size(max = 255) String description) {
    }

    @RegisterForReflection
    public record Close(@NotNull @DecimalMin("0") @Digits(integer = 13, fraction = 2) BigDecimal closingAmountDeclared,
            @Size(max = 5000) String notes) {
    }

    @RegisterForReflection
    public record Summary(UUID id, String status, BigDecimal openingAmount, BigDecimal cashSales,
            BigDecimal supplies, BigDecimal withdrawals, BigDecimal expected, List<CashSession.MethodTotal> methods) {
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
    @Operation(summary = "List", description = "Sessions, newest first")
    public Response list(@QueryParam("storeId") UUID storeId, @QueryParam("status") String status,
            @QueryParam("operatorId") UUID operatorId,
            @QueryParam("page") @DefaultValue("0") int page, @QueryParam("size") @DefaultValue("20") int size) {
        CustomPages.check(page, size);
        UUID operator = identity.hasRole(READ_ALL) ? operatorId : CustomPermissions.userId(identity);
        var result = new CustomWhere()
                .and("s.storeId = :store", "store", storeId)
                .and("s.status = :status", "status", status)
                .and("s.operatorId = :operator", "operator", operator)
                .page(em, "select s", " from CashSession s where 1 = 1", "order by s.openedAt desc",
                        CashSession.class, page, size);
        return CustomPages.response(uriInfo, result.items(), page, size, result.total());
    }

    @GET
    @Path("/current")
    @Operation(summary = "Current", description = "The open session of the user in the store")
    public CashSession current(@QueryParam("storeId") UUID storeId) {
        if (storeId == null) {
            throw CustomProblem.validation("storeId", "Informe a loja.");
        }
        return em.createQuery("from CashSession where operatorId = :operator and storeId = :store and status = 'open'",
                CashSession.class).setParameter("operator", CustomPermissions.userId(identity))
                .setParameter("store", storeId).getResultStream().findFirst().orElseThrow(NotFoundException::new);
    }

    @GET
    @Path("/{id}")
    @Operation(summary = "Get", description = "A session")
    public CashSession get(@PathParam("id") UUID id) {
        CashSession session = em.find(CashSession.class, id);
        if (session == null || !identity.hasRole(READ_ALL)
                && !session.operatorId.equals(CustomPermissions.userId(identity))) {
            throw new NotFoundException();
        }
        return session;
    }

    @POST
    @Path("/open")
    @Operation(summary = "Open", description = "Open a session of the user in the store")
    public Response open(@Valid @NotNull Open open) {
        CustomPermissions.require(identity, "cash_sessions.open");
        UUID id = QuarkusTransaction.requiringNew().call(() -> {
            if (em.find(Store.class, open.storeId()) == null) {
                throw CustomProblem.validation("storeId", "Loja não encontrada.");
            }
            FinancialAccount account = finance.requireAccount(open.financialAccountId(), "financialAccountId");
            if (!"cash".equals(account.kind)) {
                throw CustomProblem.validation("financialAccountId", "Informe uma conta do tipo caixa.");
            }
            UUID operator = CustomPermissions.userId(identity);
            Long open_ = em.createQuery("select count(s) from CashSession s where s.operatorId = :operator"
                    + " and s.storeId = :store and s.status = 'open'", Long.class)
                    .setParameter("operator", operator).setParameter("store", open.storeId()).getSingleResult();
            if (open_ > 0) {
                throw CustomProblem.conflict("cash_session_open", "Você já tem um caixa aberto nesta loja.");
            }
            CashSession session = new CashSession();
            session.storeId = open.storeId();
            session.financialAccountId = account.id;
            session.operatorId = operator;
            session.openedAt = Instant.now();
            session.openingAmount = open.openingAmount() == null ? BigDecimal.ZERO : open.openingAmount();
            em.persist(session);
            if (open.fromAccountId() != null && session.openingAmount.signum() > 0) {
                finance.requireAccount(open.fromAccountId(), "fromAccountId");
                if (open.fromAccountId().equals(account.id)) {
                    throw CustomProblem.validation("fromAccountId", "A origem deve ser outra conta.");
                }
                post(session, open.fromAccountId(), FinancialTransaction.DEBIT, session.openingAmount, "cash_opening",
                        "Abertura de caixa");
                post(session, account.id, FinancialTransaction.CREDIT, session.openingAmount, "cash_opening",
                        "Abertura de caixa");
            }
            em.flush();
            return session.id;
        });
        return Response.created(uriInfo.getBaseUriBuilder().path("v1/cash-sessions").path(id.toString()).build())
                .entity(get(id)).build();
    }

    @POST
    @Path("/{id}/withdrawal")
    @Operation(summary = "Withdrawal", description = "Money taken out of the cash")
    public FinancialTransaction withdrawal(@PathParam("id") UUID id, @Valid @NotNull Move move) {
        return move(id, move, FinancialTransaction.DEBIT, "cash_withdrawal", "Sangria");
    }

    @POST
    @Path("/{id}/supply")
    @Operation(summary = "Supply", description = "Money put into the cash")
    public FinancialTransaction supply(@PathParam("id") UUID id, @Valid @NotNull Move move) {
        return move(id, move, FinancialTransaction.CREDIT, "cash_supply", "Suprimento");
    }

    private FinancialTransaction move(UUID id, Move move, String direction, String kind, String label) {
        CustomPermissions.require(identity, "cash_sessions.open");
        UUID transaction = QuarkusTransaction.requiringNew().call(() -> {
            CashSession session = lockOwnOpen(id);
            String description = move.description() == null || move.description().isBlank() ? label
                    : label + ": " + move.description().trim();
            FinancialTransaction made = post(session, session.financialAccountId, direction, move.amount(), kind,
                    description);
            em.flush();
            return made.id;
        });
        return em.find(FinancialTransaction.class, transaction);
    }

    @GET
    @Path("/{id}/summary")
    @Operation(summary = "Summary", description = "Totals by payment method and the cash expected")
    public Summary summary(@PathParam("id") UUID id) {
        CustomPermissions.require(identity, "cash_sessions.open");
        return summaryOf(em, get(id));
    }

    @POST
    @Path("/{id}/close")
    @Operation(summary = "Close", description = "Close with the amount counted; a difference is posted")
    public CashSession close(@PathParam("id") UUID id, @Valid @NotNull Close close) {
        CustomPermissions.require(identity, "cash_sessions.close");
        QuarkusTransaction.requiringNew().run(() -> {
            CashSession session = lockOwnOpen(id);
            Summary summary = summaryOf(em, session);
            session.closingAmountExpected = summary.expected();
            session.closingAmountDeclared = close.closingAmountDeclared();
            session.difference = close.closingAmountDeclared().subtract(summary.expected());
            session.closingSummary = summary.methods();
            session.notes = close.notes();
            if (session.difference.signum() != 0) {
                post(session, session.financialAccountId, session.difference.signum() > 0
                        ? FinancialTransaction.CREDIT
                        : FinancialTransaction.DEBIT, session.difference.abs(), "cash_closing_adjustment",
                        session.difference.signum() > 0 ? "Sobra de caixa" : "Falta de caixa");
            }
            session.status = "closed";
            session.closedAt = Instant.now();
            em.flush();
        });
        return get(id);
    }

    // The user's own open session, locked (the operator closes their cash; read_all may close any)
    private CashSession lockOwnOpen(UUID id) {
        CashSession session = em.find(CashSession.class, id, LockModeType.PESSIMISTIC_WRITE);
        if (session == null || !identity.hasRole(READ_ALL)
                && !session.operatorId.equals(CustomPermissions.userId(identity))) {
            throw new NotFoundException();
        }
        if (!"open".equals(session.status)) {
            throw CustomProblem.conflict("invalid_status", "O caixa já está fechado.");
        }
        return session;
    }

    private FinancialTransaction post(CashSession session, UUID account, String direction, BigDecimal amount,
            String kind, String description) {
        FinancialTransaction transaction = new FinancialTransaction();
        transaction.accountId = account;
        transaction.direction = direction;
        transaction.amount = amount;
        transaction.kind = kind;
        transaction.description = description;
        transaction.cashSessionId = session.id;
        return finance.post(transaction);
    }

    /**
     * expected = opening + cash sales + supplies − withdrawals (04 §11.6): the cash sales
     * are posted net of the change, and their reversals count against them.
     */
    public static Summary summaryOf(EntityManager em, CashSession session) {
        BigDecimal sales = BigDecimal.ZERO;
        BigDecimal supplies = BigDecimal.ZERO;
        BigDecimal withdrawals = BigDecimal.ZERO;
        for (FinancialTransaction each : em.createQuery("from FinancialTransaction where cashSessionId = :id"
                + " and accountId = :account and kind <> 'cash_opening'", FinancialTransaction.class)
                .setParameter("id", session.id).setParameter("account", session.financialAccountId).getResultList()) {
            switch (each.kind) {
                case "cash_supply" -> supplies = supplies.add(each.amount);
                case "cash_withdrawal" -> withdrawals = withdrawals.add(each.amount);
                case "settlement", "reversal" -> sales = sales.add(each.signed());
                default -> {
                }
            }
        }
        List<CashSession.MethodTotal> methods = new ArrayList<>();
        for (Object[] row : em.createQuery("select m.id, m.name, m.kind, sum(p.amount) from SalesOrder o"
                + " join o.payments p, PaymentMethod m where m.id = p.paymentMethodId and o.cashSessionId = :id"
                + " and o.status = 'completed' group by m.id, m.name, m.kind, m.sortOrder order by m.sortOrder",
                Object[].class).setParameter("id", session.id).getResultList()) {
            methods.add(new CashSession.MethodTotal((UUID) row[0], (String) row[1], (String) row[2],
                    (BigDecimal) row[3]));
        }
        BigDecimal expected = session.openingAmount.add(sales).add(supplies).subtract(withdrawals);
        return new Summary(session.id, session.status, session.openingAmount, sales, supplies, withdrawals, expected,
                methods);
    }
}
