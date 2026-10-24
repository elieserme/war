package net.decisao.category;

import java.util.List;
import java.util.UUID;

import org.eclipse.microprofile.jwt.JsonWebToken;
import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;
import org.jboss.resteasy.reactive.RestForm;
import org.jboss.resteasy.reactive.multipart.FileUpload;

import jakarta.inject.Inject;
import jakarta.ws.rs.Consumes;
import jakarta.ws.rs.DELETE;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.PUT;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import jakarta.ws.rs.core.MediaType;
import jakarta.ws.rs.core.Response;
import net.decisao.custom.CustomBaseResource;
import net.decisao.custom.CustomImageEndpoints;
import net.decisao.custom.CustomProblem;
import net.decisao.custom.CustomTree;
import net.decisao.storage.Images;

@Path("/v1/product-categories")
@Tag(name = "Product category (v1)", description = "Product categories")
public class ProductCategoryResourceV1 extends CustomBaseResource<ProductCategory> {

    // 03 §5: at most 3 levels
    static final int MAX_DEPTH = 3;

    @Inject
    Images images;

    @Inject
    JsonWebToken jwt;

    public ProductCategoryResourceV1() {
        super(ProductCategory.class, "categories");
    }

    @Override
    protected List<String> searchFields() {
        return List.of("name", "slug");
    }

    @GET
    @Path("/tree")
    @Operation(summary = "Tree", description = "Every category, as a tree ordered by sortOrder and name")
    public List<CustomTree.Node<ProductCategory>> tree() {
        require(".read");
        List<ProductCategory> all = em().createQuery("from ProductCategory order by sortOrder, name",
                ProductCategory.class).getResultList();
        return CustomTree.of(presented(all), c -> c.id, c -> c.parentId);
    }

    @PUT
    @Path("/{id}/image")
    @Consumes(MediaType.MULTIPART_FORM_DATA)
    @Operation(summary = "Update image", description = "Set the image of the category from the file field")
    public ProductCategory updateImage(@PathParam("id") UUID id, @RestForm("file") FileUpload file) {
        require(".update");
        CustomImageEndpoints.replace(em(), images, jwt.getClaim("tid"), "categories", ProductCategory.class, id,
                CustomImageEndpoints.required(file), c -> c.imagePath, (c, key) -> c.imagePath = key);
        return get(id);
    }

    @DELETE
    @Path("/{id}/image")
    @Operation(summary = "Remove image", description = "Remove the image of the category")
    public Response removeImage(@PathParam("id") UUID id) {
        require(".update");
        CustomImageEndpoints.replace(em(), images, jwt.getClaim("tid"), "categories", ProductCategory.class, id,
                null, c -> c.imagePath, (c, key) -> c.imagePath = key);
        return Response.noContent().build();
    }

    @Override
    protected void validate(ProductCategory entity, ProductCategory existing) {
        if (entity.slug == null || entity.slug.isBlank()) {
            entity.slug = ProductCategory.slugOf(entity.name);
        }
        // The image is changed only by its own endpoints
        entity.imagePath = existing == null ? entity.imagePath : existing.imagePath;
        if (entity.parentId == null) {
            return;
        }
        if (em().find(ProductCategory.class, entity.parentId) == null) {
            throw CustomProblem.validation("parentId", "Categoria pai não encontrada.");
        }
        // The levels below the category count too when it moves
        int below = entity.id == null ? 0 : height(entity.id) - 1;
        CustomTree.checkNoCycle(entity.id, entity.parentId, id -> {
            ProductCategory each = em().find(ProductCategory.class, id);
            return each == null ? null : each.parentId;
        }, MAX_DEPTH - below);
    }

    // Levels of the subtree of a category (1 = no children)
    private int height(UUID id) {
        List<UUID> children = em().createQuery("select id from ProductCategory where parentId = :id", UUID.class)
                .setParameter("id", id).getResultList();
        return 1 + children.stream().mapToInt(this::height).max().orElse(0);
    }
}
