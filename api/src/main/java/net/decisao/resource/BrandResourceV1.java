package net.decisao.resource;

import java.util.List;
import java.util.Optional;
import java.util.UUID;

import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;

import io.quarkus.panache.common.Sort;
import io.smallrye.common.annotation.RunOnVirtualThread;
import jakarta.annotation.security.RolesAllowed;
import jakarta.enterprise.context.ApplicationScoped;
import jakarta.transaction.Transactional;
import jakarta.ws.rs.Consumes;
import jakarta.ws.rs.DELETE;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.POST;
import jakarta.ws.rs.PUT;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import jakarta.ws.rs.Produces;
import jakarta.ws.rs.core.MediaType;
import jakarta.ws.rs.core.Response;
import net.decisao.model.Brand;


@Path("/v1/brand")
@Tag(name = "Brand (v1)", description = "Brand management endpoints")
@Consumes(MediaType.APPLICATION_JSON)
@Produces(MediaType.APPLICATION_JSON)  
@ApplicationScoped
public class BrandResourceV1 {

    @GET
    @Operation(summary = "Get all brands", description = "Returns brands in v1 format.")
    @RunOnVirtualThread
    @RolesAllowed({ "ADMIN", "USER" })
    public List<Brand> list() {
        return Brand.listAll(Sort.by("name"));
    }

    @GET
    @Path("/{id}")  
    @RunOnVirtualThread
    @RolesAllowed({ "ADMIN", "USER" })
    public Response get(@PathParam("id") UUID id) {
        Optional<Brand> brand = Brand.findByIdOptional(id);
        return brand.isPresent() ? Response.ok(brand.get()).build()
                : Response.status(Response.Status.NOT_FOUND).build();
    }

    @POST
    @RunOnVirtualThread
    @Transactional
    @RolesAllowed({ "ADMIN", "USER" })
    public Response add(Brand brand) {
        brand.persistAndFlush();
        return Response.status(Response.Status.CREATED).entity(brand).build();
    }

    @PUT
    @Path("/{id}")
    @RunOnVirtualThread
    @Transactional
    @RolesAllowed({ "ADMIN", "USER" })
    public Response update(@PathParam("id") UUID id, Brand brand) {
        Optional<Brand> optBrand = Brand.findByIdOptional(id);
        if (optBrand.isPresent()) {
            optBrand.get().name = brand.name;
            optBrand.get().persistAndFlush();
            return Response.ok(optBrand.get()).build();
        } else {
            return Response.status(Response.Status.NOT_FOUND).build();
        }
    }

    @DELETE
    @Path("/{id}")
    @RunOnVirtualThread
    @Transactional
    @RolesAllowed({ "ADMIN", "USER" })
    public Response delete(@PathParam("id") UUID id) {
        boolean deleted = Brand.deleteById(id);
        if (deleted) {
            return Response.noContent().build();
        } else {
            return Response.status(Response.Status.NOT_FOUND).build();
        }
    }

}