package net.decisao.stock;

import java.math.BigDecimal;
import java.time.LocalDate;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.UUID;

import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import com.github.f4b6a3.uuid.UuidCreator;

import io.quarkus.narayana.jta.QuarkusTransaction;
import io.quarkus.runtime.annotations.RegisterForReflection;
import io.quarkus.security.Authenticated;
import io.quarkus.security.identity.SecurityIdentity;
import io.smallrye.common.annotation.RunOnVirtualThread;
import jakarta.inject.Inject;
import jakarta.persistence.EntityManager;
import jakarta.validation.Valid;
import jakarta.validation.constraints.DecimalMin;
import jakarta.validation.constraints.NotEmpty;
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
import net.decisao.category.Categories;
import net.decisao.custom.CustomPages;
import net.decisao.custom.CustomPermissions;
import net.decisao.custom.CustomProblem;
import net.decisao.product.Product;

/**
 * Balances, movements and manual adjustments of the stock (04 §6). Every change goes
 * through StockService.
 */
@Path("/v1/stock")
@Tag(name = "Stock (v1)", description = "Balances, movements and adjustments")
@Authenticated
@RunOnVirtualThread
@Consumes(MediaType.APPLICATION_JSON)
@Produces(MediaType.APPLICATION_JSON)
public class StockResourceV1 {

    static final String VIEW_COST = "products.view_cost";

    @RegisterForReflection
    public record AdjustmentItem(@NotNull UUID productId, @Pattern(regexp = "in|out") String direction,
            @DecimalMin(value = "0", inclusive = false) BigDecimal quantity,
            @DecimalMin("0") BigDecimal newQuantity, @DecimalMin("0") BigDecimal unitCost,
            @Size(max = 5000) String notes) {
    }

    @RegisterForReflection
    public record Adjustment(@NotNull UUID warehouseId,
            @NotNull @Pattern(regexp = "adjustment|loss|internal_use|initial") String reason,
            @NotEmpty @Size(max = 500) List<@Valid @NotNull AdjustmentItem> items) {
    }

    @RegisterForReflection
    public record AdjustmentResult(UUID id, List<StockQueries.MovementView> movements) {
    }

    @Inject
    EntityManager em;

    @Inject
    SecurityIdentity identity;

    @Inject
    StockService stock;

    @Inject
    StockQueries queries;

    @Context
    UriInfo uriInfo;

    @GET
    @Path("/balances")
    @Operation(summary = "Balances", description = "Balance of each product in each warehouse, by product name")
    public Response balances(@QueryParam("warehouseId") UUID warehouseId, @QueryParam("storeId") UUID storeId,
            @QueryParam("productId") UUID productId, @QueryParam("categoryId") UUID categoryId,
            @QueryParam("q") String q, @QueryParam("belowMin") boolean belowMin,
            @QueryParam("nonZero") boolean nonZero,
            @QueryParam("page") @DefaultValue("0") int page, @QueryParam("size") @DefaultValue("20") int size) {
        CustomPermissions.require(identity, "stock.read");
        CustomPages.check(page, size);
        var filter = new StockQueries.BalanceFilter(warehouseId, storeId, productId,
                categoryId == null ? null : Categories.withSubcategories(em, categoryId), q, belowMin, nonZero);
        var result = queries.balances(filter, page, size, identity.hasRole(VIEW_COST));
        return CustomPages.response(uriInfo, result.items(), page, size, result.total());
    }

    @GET
    @Path("/movements")
    @Operation(summary = "Movements", description = "Stock movements, newest first")
    public Response movements(@QueryParam("productId") UUID productId, @QueryParam("warehouseId") UUID warehouseId,
            @QueryParam("reason") String reason, @QueryParam("direction") String direction,
            @QueryParam("sourceType") String sourceType, @QueryParam("sourceId") UUID sourceId,
            @QueryParam("dateFrom") LocalDate dateFrom, @QueryParam("dateTo") LocalDate dateTo,
            @QueryParam("page") @DefaultValue("0") int page, @QueryParam("size") @DefaultValue("20") int size) {
        CustomPermissions.require(identity, "stock.read");
        CustomPages.check(page, size);
        var filter = new StockQueries.MovementFilter(productId, warehouseId, reason, direction, sourceType, sourceId,
                dateFrom, dateTo);
        var result = queries.movements(filter, page, size, identity.hasRole(VIEW_COST));
        return CustomPages.response(uriInfo, result.items(), page, size, result.total());
    }

    /**
     * Manual adjustment: newQuantity moves the difference to the current balance; otherwise
     * direction and quantity (loss and internal_use only go out, initial only in). The
     * movements share the id of the adjustment as sourceId (sourceType manual).
     */
    @POST
    @Path("/adjustments")
    @Operation(summary = "Adjust", description = "Manual entries and exits of the stock")
    public Response adjust(@Valid @NotNull Adjustment adjustment) {
        CustomPermissions.require(identity, "stock.adjust");
        UUID id = UuidCreator.getTimeOrderedEpoch();
        List<StockMovement> movements = QuarkusTransaction.requiringNew().call(() -> {
            stock.requireWarehouse(adjustment.warehouseId(), "warehouseId");
            List<Integer> order = new ArrayList<>();
            for (int i = 0; i < adjustment.items().size(); i++) {
                order.add(i);
            }
            order.sort(Comparator.comparing(i -> adjustment.items().get(i).productId()));
            List<StockMovement> made = new ArrayList<>();
            Map<String, List<String>> shortages = new LinkedHashMap<>();
            for (int i : order) {
                StockMovement movement = adjustOne(adjustment, adjustment.items().get(i), i, id, shortages);
                if (movement != null) {
                    made.add(movement);
                }
            }
            if (!shortages.isEmpty()) {
                throw new CustomProblem(409, "insufficient_stock", "Estoque insuficiente",
                        "Um ou mais itens não têm saldo disponível.", shortages);
            }
            em.flush();
            return made;
        });
        return Response.status(Response.Status.CREATED)
                .entity(new AdjustmentResult(id, views(movements.stream().map(m -> m.id).toList())))
                .build();
    }

    private StockMovement adjustOne(Adjustment adjustment, AdjustmentItem item, int index, UUID id,
            Map<String, List<String>> shortages) {
        String field = "items[" + index + "]";
        Product product = em.find(Product.class, item.productId());
        if (product == null) {
            throw CustomProblem.validation(field + ".productId", "Produto não encontrado.");
        }
        if (!product.controlsStock) {
            throw CustomProblem.validation(field + ".productId", product.sku + " não controla estoque.");
        }
        String direction = switch (adjustment.reason()) {
            case "loss", "internal_use" -> StockMovement.OUT;
            case "initial" -> StockMovement.IN;
            default -> item.direction();
        };
        if (item.direction() != null && !item.direction().equals(direction)) {
            throw CustomProblem.validation(field + ".direction", "Este motivo só permite " + direction + ".");
        }
        BigDecimal quantity = item.quantity();
        if (item.newQuantity() != null) {
            StockBalance balance = stock.lockBalance(product.id, adjustment.warehouseId());
            BigDecimal difference = item.newQuantity().subtract(balance.quantity);
            if (difference.signum() == 0) {
                return null;
            }
            String byDifference = difference.signum() > 0 ? StockMovement.IN : StockMovement.OUT;
            if (direction != null && !direction.equals(byDifference)) {
                throw CustomProblem.validation(field + ".newQuantity", "Este motivo só permite " + direction + ".");
            }
            direction = byDifference;
            quantity = difference.abs();
        } else if (direction == null || quantity == null) {
            throw CustomProblem.validation(field, "Informe newQuantity, ou direction e quantity.");
        }
        BigDecimal unitCost = item.unitCost();
        if (unitCost == null && StockMovement.IN.equals(direction)) {
            BigDecimal average = stock.lockBalance(product.id, adjustment.warehouseId()).averageCost;
            unitCost = average.signum() > 0 ? average : product.costPrice;
        }
        try {
            return stock.move(adjustment.warehouseId(), direction,
                    StockService.Source.of(adjustment.reason(), "manual", id),
                    List.of(new StockService.Line(product.id, quantity, unitCost, item.notes())), false).getFirst();
        } catch (CustomProblem e) {
            if (!"insufficient_stock".equals(e.code())) {
                throw e;
            }
            shortages.put(field, e.errors().values().iterator().next());
            return null;
        }
    }

    // Reverses a manual movement with the opposite one (reason reversal), once
    @POST
    @Path("/movements/{id}/reverse")
    @Operation(summary = "Reverse", description = "Reverse a manual movement")
    public StockQueries.MovementView reverse(@PathParam("id") UUID id) {
        CustomPermissions.require(identity, "stock.adjust");
        UUID reversal = QuarkusTransaction.requiringNew().call(() -> {
            StockMovement original = em.find(StockMovement.class, id);
            if (original == null) {
                throw new NotFoundException();
            }
            if (!"manual".equals(original.sourceType) || "reversal".equals(original.reason)) {
                throw CustomProblem.conflict("not_reversible",
                        "Só movimentos manuais podem ser estornados aqui; os de documentos saem com o documento.");
            }
            Long reversed = em.createQuery("select count(m) from StockMovement m where m.reversalOf = :id", Long.class)
                    .setParameter("id", id).getSingleResult();
            if (reversed > 0) {
                throw CustomProblem.conflict("already_reversed", "Este movimento já foi estornado.");
            }
            String direction = StockMovement.IN.equals(original.direction) ? StockMovement.OUT : StockMovement.IN;
            StockMovement movement = stock.move(original.warehouseId, direction,
                    new StockService.Source("reversal", "manual", original.sourceId, original.id),
                    List.of(new StockService.Line(original.productId, original.quantity, original.unitCost,
                            "Estorno")), false).getFirst();
            em.flush();
            return movement.id;
        });
        return views(List.of(reversal)).getFirst();
    }

    private List<StockQueries.MovementView> views(List<UUID> ids) {
        return queries.movements(ids, identity.hasRole(VIEW_COST));
    }
}
