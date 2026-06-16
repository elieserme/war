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
import jakarta.validation.constraints.NotNull;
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
import net.decisao.model.Color;


@Path("/v1/color")
@Tag(name = "Color (v1)", description = "Color management endpoints")
@Consumes(MediaType.APPLICATION_JSON)
@Produces(MediaType.APPLICATION_JSON)  
@ApplicationScoped
public class ColorResourceV1 {

    record ColorRequest(@NotNull String name, @NotNull String rgb) {
    }

    @GET
    @Operation(summary = "Get all colors", description = "Returns colors in v1 format.")
    @RunOnVirtualThread
    // @RolesAllowed({ "ADMIN", "USER" })
    public List<Color> list() {
        return Color.listAll(Sort.by("name"));
    }

    @GET
    @Path("/{id}")  
    @RunOnVirtualThread
    // @RolesAllowed({ "ADMIN", "USER" })
    public Response get(@PathParam("id") UUID id) {
        Optional<Color> color = Color.findByIdOptional(id);
        return color.isPresent() ? Response.ok(color.get()).build()
                : Response.status(Response.Status.NOT_FOUND).build();
    }

    @POST
    @RunOnVirtualThread
    @Transactional
    // @RolesAllowed({ "ADMIN", "USER" })
    public Response add(ColorRequest colorRequest) {
        Color color = new Color();
        color.name = colorRequest.name;
        color.rgb = colorRequest.rgb;
        color.persistAndFlush();
        return Response.status(Response.Status.CREATED).entity(color).build();
    }

    @PUT
    @Path("/{id}")
    @RunOnVirtualThread
    @Transactional
    // @RolesAllowed({ "ADMIN", "USER" })
    public Response update(@PathParam("id") UUID id, ColorRequest colorRequest) {
        Optional<Color> optColor = Color.findByIdOptional(id);
        if (optColor.isPresent()) {
            optColor.get().name = colorRequest.name;
            optColor.get().rgb = colorRequest.rgb;
            optColor.get().persistAndFlush();
            return Response.ok(optColor.get()).build();
        } else {
            return Response.status(Response.Status.NOT_FOUND).build();
        }
    }

    @DELETE
    @Path("/{id}")
    @RunOnVirtualThread
    @Transactional
    // @RolesAllowed({ "ADMIN", "USER" })
    public Response delete(@PathParam("id") UUID id) {
        boolean deleted = Color.deleteById(id);
        if (deleted) {
            return Response.noContent().build();
        } else {
            return Response.status(Response.Status.NOT_FOUND).build();
        }
    }

}