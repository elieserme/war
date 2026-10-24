package net.decisao.product;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Set;
import java.util.UUID;

import org.eclipse.microprofile.jwt.JsonWebToken;
import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;
import org.jboss.resteasy.reactive.RestForm;
import org.jboss.resteasy.reactive.multipart.FileUpload;

import io.quarkus.narayana.jta.QuarkusTransaction;
import io.quarkus.runtime.annotations.RegisterForReflection;
import jakarta.inject.Inject;
import jakarta.persistence.criteria.CriteriaBuilder;
import jakarta.persistence.criteria.CriteriaQuery;
import jakarta.persistence.criteria.Predicate;
import jakarta.persistence.criteria.Root;
import jakarta.validation.Valid;
import jakarta.validation.constraints.NotNull;
import jakarta.validation.constraints.Pattern;
import jakarta.ws.rs.Consumes;
import jakarta.ws.rs.DELETE;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.NotFoundException;
import jakarta.ws.rs.POST;
import jakarta.ws.rs.PUT;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import jakarta.ws.rs.QueryParam;
import jakarta.ws.rs.core.MediaType;
import jakarta.ws.rs.core.MultivaluedMap;
import jakarta.ws.rs.core.Response;
import net.decisao.brand.Brand;
import net.decisao.category.Categories;
import net.decisao.category.ProductCategory;
import net.decisao.custom.CustomBaseResource;
import net.decisao.custom.CustomDocuments;
import net.decisao.custom.CustomImageEndpoints;
import net.decisao.custom.CustomPermissions;
import net.decisao.custom.CustomProblem;
import net.decisao.stock.StockBalance;
import net.decisao.stock.StockQueries;
import net.decisao.stock.Warehouse;
import net.decisao.storage.Images;
import net.decisao.unit.Unit;

@Path("/v1/products")
@Tag(name = "Product (v1)", description = "Products and services")
public class ProductResourceV1 extends CustomBaseResource<Product> {

    static final String VIEW_COST = "products.view_cost";

    @RegisterForReflection
    public record ImageOrder(@NotNull List<UUID> imageIds) {
    }

    // percent: price × (1 + value/100); fixed: price + value (value may be negative)
    @RegisterForReflection
    public record BulkPrice(List<UUID> productIds, UUID categoryId,
            @NotNull @Pattern(regexp = "percent|fixed") String mode, @NotNull BigDecimal value) {
    }

    @RegisterForReflection
    public record BulkPriceResult(int updated) {
    }

    @Inject
    Images images;

    @Inject
    StockQueries stockQueries;

    @Inject
    JsonWebToken jwt;

    public ProductResourceV1() {
        super(Product.class, "products");
    }

    @Override
    protected List<String> searchFields() {
        return List.of("name", "sku", "barcode");
    }

    // categoryId includes the subcategories; lowStock compares the stock (of storeId's warehouses) to minStock
    @Override
    protected Set<String> extraParams() {
        return Set.of("categoryId", "lowStock", "storeId");
    }

    @Override
    protected List<Predicate> extraPredicates(CriteriaBuilder cb, CriteriaQuery<?> query, Root<Product> root,
            MultivaluedMap<String, String> params) {
        List<Predicate> predicates = new ArrayList<>();
        UUID categoryId = uuidParam(params, "categoryId");
        if (categoryId != null) {
            predicates.add(root.get("categoryId").in(withSubcategories(categoryId)));
        }
        if ("true".equalsIgnoreCase(params.getFirst("lowStock"))) {
            UUID storeId = uuidParam(params, "storeId");
            var stock = query.subquery(BigDecimal.class);
            Root<StockBalance> balance = stock.from(StockBalance.class);
            List<Predicate> where = new ArrayList<>(List.of(cb.equal(balance.get("productId"), root.get("id"))));
            if (storeId != null) {
                var warehouses = query.subquery(UUID.class);
                Root<Warehouse> warehouse = warehouses.from(Warehouse.class);
                warehouses.select(warehouse.get("id")).where(cb.equal(warehouse.get("storeId"), storeId));
                where.add(balance.get("warehouseId").in(warehouses));
            }
            stock.select(cb.coalesce(cb.sum(balance.get("quantity")), BigDecimal.ZERO))
                    .where(where.toArray(Predicate[]::new));
            predicates.add(cb.isTrue(root.get("controlsStock")));
            predicates.add(cb.lessThan(stock, root.<BigDecimal>get("minStock")));
        }
        return predicates;
    }

    private static UUID uuidParam(MultivaluedMap<String, String> params, String name) {
        String value = params.getFirst(name);
        if (value == null || value.isBlank()) {
            return null;
        }
        try {
            return UUID.fromString(value);
        } catch (IllegalArgumentException e) {
            throw new jakarta.ws.rs.BadRequestException("Valor inválido no filtro '" + name + "'.");
        }
    }

    @GET
    @Path("/{id}/stock")
    @Operation(summary = "Stock", description = "Balance of the product in each warehouse")
    public List<StockQueries.BalanceView> stock(@PathParam("id") UUID id) {
        CustomPermissions.require(identity(), "stock.read");
        if (em().find(Product.class, id) == null) {
            throw new NotFoundException();
        }
        return stockQueries.balances(new StockQueries.BalanceFilter(null, null, id, null, null, false, false), 0,
                Integer.MAX_VALUE, can(VIEW_COST)).items();
    }

    @GET
    @Path("/{id}/movements")
    @Operation(summary = "Kardex", description = "Stock movements of the product, newest first")
    public Response movements(@PathParam("id") UUID id, @QueryParam("warehouseId") UUID warehouseId,
            @QueryParam("reason") String reason, @QueryParam("dateFrom") java.time.LocalDate dateFrom,
            @QueryParam("dateTo") java.time.LocalDate dateTo,
            @QueryParam("page") @jakarta.ws.rs.DefaultValue("0") int page,
            @QueryParam("size") @jakarta.ws.rs.DefaultValue("20") int size) {
        CustomPermissions.require(identity(), "stock.read");
        net.decisao.custom.CustomPages.check(page, size);
        if (em().find(Product.class, id) == null) {
            throw new NotFoundException();
        }
        var result = stockQueries.movements(new StockQueries.MovementFilter(id, warehouseId, reason, null, null,
                null, dateFrom, dateTo), page, size, can(VIEW_COST));
        return net.decisao.custom.CustomPages.response(uriInfo(), result.items(), page, size, result.total());
    }

    @Override
    protected void present(Product entity) {
        if (!can(VIEW_COST)) {
            entity.costPrice = null;
            entity.averageCost = null;
        }
    }

    @GET
    @Path("/lookup")
    @Operation(summary = "Lookup", description = "The product of a barcode or SKU (POS and scanner)")
    public Product lookup(@QueryParam("code") String code) {
        require(".read");
        if (code == null || code.isBlank()) {
            throw CustomProblem.validation("code", "Informe o código de barras ou o SKU.");
        }
        return em().createQuery("from Product where barcode = :barcode or sku = :sku order by barcode nulls last",
                Product.class)
                .setParameter("barcode", code.trim())
                .setParameter("sku", code.trim().toUpperCase(java.util.Locale.ROOT))
                .setMaxResults(1)
                .getResultStream().findFirst().map(this::presented).orElseThrow(NotFoundException::new);
    }

    @PUT
    @Path("/{id}/image")
    @Consumes(MediaType.MULTIPART_FORM_DATA)
    @Operation(summary = "Update image", description = "Set the main image of the product from the file field")
    public Product updateImage(@PathParam("id") UUID id, @RestForm("file") FileUpload file) {
        require(".update");
        CustomImageEndpoints.replace(em(), images, jwt.getClaim("tid"), "products", Product.class, id,
                CustomImageEndpoints.required(file), p -> p.imagePath, (p, key) -> p.imagePath = key);
        return get(id);
    }

    @DELETE
    @Path("/{id}/image")
    @Operation(summary = "Remove image", description = "Remove the main image of the product")
    public Response removeImage(@PathParam("id") UUID id) {
        require(".update");
        CustomImageEndpoints.replace(em(), images, jwt.getClaim("tid"), "products", Product.class, id,
                null, p -> p.imagePath, (p, key) -> p.imagePath = key);
        return Response.noContent().build();
    }

    @GET
    @Path("/{id}/images")
    @Operation(summary = "Gallery", description = "The gallery of the product, in order")
    public List<ProductImage> gallery(@PathParam("id") UUID id) {
        require(".read");
        if (em().find(Product.class, id) == null) {
            throw new NotFoundException();
        }
        return galleryOf(id);
    }

    @POST
    @Path("/{id}/images")
    @Consumes(MediaType.MULTIPART_FORM_DATA)
    @Operation(summary = "Add to gallery", description = "Add the image in the file field to the end of the gallery")
    public Response addImage(@PathParam("id") UUID id, @RestForm("file") FileUpload file,
            @RestForm("altText") String altText) {
        require(".update");
        if (em().find(Product.class, id) == null) {
            throw new NotFoundException();
        }
        ProductImage image = new ProductImage();
        images.replace(jwt.getClaim("tid") + "/products/" + id + "/gallery", CustomImageEndpoints.required(file),
                key -> {
                    image.productId = id;
                    image.path = key;
                    image.altText = altText == null || altText.isBlank() ? null : altText.trim();
                    Integer last = em().createQuery("select max(sortOrder) from ProductImage where productId = :id",
                            Integer.class).setParameter("id", id).getSingleResult();
                    image.sortOrder = last == null ? 0 : last + 1;
                    em().persist(image);
                    return null;
                });
        return Response.status(Response.Status.CREATED).entity(image).build();
    }

    @DELETE
    @Path("/{id}/images/{imageId}")
    @Operation(summary = "Remove from gallery", description = "Remove one image of the gallery")
    public Response removeImage(@PathParam("id") UUID id, @PathParam("imageId") UUID imageId) {
        require(".update");
        images.replace(null, null, ignored -> {
            ProductImage image = em().find(ProductImage.class, imageId);
            if (image == null || !id.equals(image.productId)) {
                throw new NotFoundException();
            }
            em().remove(image);
            return image.path;
        });
        return Response.noContent().build();
    }

    @PUT
    @Path("/{id}/images/order")
    @Operation(summary = "Order gallery", description = "Order the gallery by the given image ids (all of them)")
    public List<ProductImage> orderImages(@PathParam("id") UUID id, @Valid @NotNull ImageOrder order) {
        require(".update");
        QuarkusTransaction.requiringNew().run(() -> {
            List<ProductImage> gallery = galleryOf(id);
            Set<UUID> current = new HashSet<>(gallery.stream().map(i -> i.id).toList());
            if (!current.equals(new HashSet<>(order.imageIds())) || current.size() != order.imageIds().size()) {
                throw CustomProblem.validation("imageIds", "Informe todas as imagens da galeria, uma vez cada.");
            }
            for (ProductImage image : gallery) {
                image.sortOrder = order.imageIds().indexOf(image.id);
            }
        });
        return galleryOf(id);
    }

    @POST
    @Path("/bulk-price")
    @Operation(summary = "Bulk price", description = "Change the sale price of the given products or of a category")
    public BulkPriceResult bulkPrice(@Valid @NotNull BulkPrice request) {
        require(".update");
        boolean byIds = request.productIds() != null && !request.productIds().isEmpty();
        if (byIds == (request.categoryId() != null)) {
            throw CustomProblem.validation("productIds", "Informe productIds ou categoryId.");
        }
        int updated = QuarkusTransaction.requiringNew().call(() -> {
            List<Product> products = byIds
                    ? em().createQuery("from Product where id in :ids", Product.class)
                            .setParameter("ids", request.productIds()).getResultList()
                    : em().createQuery("from Product where categoryId in :ids", Product.class)
                            .setParameter("ids", withSubcategories(request.categoryId())).getResultList();
            for (Product product : products) {
                BigDecimal price = "percent".equals(request.mode())
                        ? product.salePrice.multiply(BigDecimal.ONE.add(request.value().movePointLeft(2)))
                        : product.salePrice.add(request.value());
                if (price.signum() < 0) {
                    throw CustomProblem.validation("value", "O preço de " + product.sku + " ficaria negativo.");
                }
                product.salePrice = price.setScale(2, RoundingMode.HALF_UP);
            }
            em().flush();
            return products.size();
        });
        return new BulkPriceResult(updated);
    }

    @Override
    protected void validate(Product entity, Product existing) {
        if (entity.barcode != null && !CustomDocuments.isValidGtin(entity.barcode)) {
            throw CustomProblem.validation("barcode", "Código de barras (GTIN) inválido.");
        }
        if (em().find(Unit.class, entity.unitId) == null) {
            throw CustomProblem.validation("unitId", "Unidade não encontrada.");
        }
        if (entity.categoryId != null && em().find(ProductCategory.class, entity.categoryId) == null) {
            throw CustomProblem.validation("categoryId", "Categoria não encontrada.");
        }
        if (entity.brandId != null && em().find(Brand.class, entity.brandId) == null) {
            throw CustomProblem.validation("brandId", "Marca não encontrada.");
        }
        if (entity.promoStartsAt != null && entity.promoEndsAt != null
                && !entity.promoEndsAt.isAfter(entity.promoStartsAt)) {
            throw CustomProblem.validation("promoEndsAt", "O fim da promoção deve ser depois do início.");
        }
        if (entity.maxStock != null && entity.maxStock.compareTo(entity.minStock) < 0) {
            throw CustomProblem.validation("maxStock", "O estoque máximo deve ser maior que o mínimo.");
        }
        if ("service".equals(entity.kind)) {
            entity.controlsStock = false;
        }
        // Kept by the stock and by its own endpoints; the cost only with products.view_cost
        entity.averageCost = existing == null ? BigDecimal.ZERO : existing.averageCost;
        entity.imagePath = existing == null ? entity.imagePath : existing.imagePath;
        if (!can(VIEW_COST) || entity.costPrice == null) {
            entity.costPrice = existing == null ? BigDecimal.ZERO : existing.costPrice;
        }
    }

    // The gallery goes with the product; its files stay for a restore (02 §9.5)
    @Override
    protected void beforeDelete(Product existing) {
        galleryOf(existing.id).forEach(em()::remove);
    }

    private List<ProductImage> galleryOf(UUID id) {
        return em().createQuery("from ProductImage where productId = :id order by sortOrder, id", ProductImage.class)
                .setParameter("id", id).getResultList();
    }

    private List<UUID> withSubcategories(UUID id) {
        return Categories.withSubcategories(em(), id);
    }
}
