package net.decisao.resource;

import java.util.List;
import java.util.Optional;
import java.util.UUID;

import org.eclipse.microprofile.openapi.annotations.Operation;
import org.eclipse.microprofile.openapi.annotations.tags.Tag;
import org.jboss.resteasy.reactive.RestQuery;

import io.quarkus.hibernate.orm.panache.PanacheQuery;
import io.quarkus.panache.common.Sort;
import io.smallrye.common.annotation.RunOnVirtualThread;
import jakarta.annotation.security.RolesAllowed;
import jakarta.enterprise.context.ApplicationScoped;
import jakarta.inject.Inject;
import jakarta.transaction.Transactional;
import jakarta.validation.constraints.NotNull;
import jakarta.ws.rs.Consumes;
import jakarta.ws.rs.DELETE;
import jakarta.ws.rs.DefaultValue;
import jakarta.ws.rs.GET;
import jakarta.ws.rs.POST;
import jakarta.ws.rs.PUT;
import jakarta.ws.rs.Path;
import jakarta.ws.rs.PathParam;
import jakarta.ws.rs.Produces;
import jakarta.ws.rs.core.MediaType;
import jakarta.ws.rs.core.Response;
import net.decisao.model.Color;
import com.fasterxml.jackson.core.type.TypeReference;
import com.fasterxml.jackson.databind.ObjectMapper;


@Path("/v1/color")
@Tag(name = "Color (v1)", description = "Color management endpoints")
@Consumes(MediaType.APPLICATION_JSON)
@Produces(MediaType.APPLICATION_JSON)  
@ApplicationScoped
public class ColorResourceV1 {

    private static final com.fasterxml.jackson.databind.ObjectMapper mapper = new com.fasterxml.jackson.databind.ObjectMapper();

    record ColorRequest(@NotNull String name, @NotNull String rgb) {
    }

    @GET
    @Operation(summary = "Get all colors", description = "Returns colors in v1 format.")
    @RunOnVirtualThread
    // @RolesAllowed({ "ADMIN", "USER" })
    public Response list(
            @RestQuery @DefaultValue("{}") String filter,
            @RestQuery @DefaultValue("[0,9]") String range,
            @RestQuery @DefaultValue("[\"name\",\"ASC\"]") String sort) {
        try {
            // Parse and validate range
            List<Integer> rangeValues = mapper.readValue(
                range, new TypeReference<List<Integer>>() {}
            );
            validateRange(rangeValues);
            int start = rangeValues.get(0);
            int end = rangeValues.get(1);
            
            // Parse and validate sort
            List<String> sortValues = mapper.readValue(
                sort, new TypeReference<List<String>>() {}
            );
            validateSort(sortValues);
            String sortField = sortValues.get(0);
            String sortDirection = sortValues.get(1).toUpperCase();
            
            // Build query with sort
            Sort sortOrder = "DESC".equals(sortDirection) 
                ? Sort.by(sortField).descending() 
                : Sort.by(sortField).ascending();
            
            List<Color> items = Color.findAll(sortOrder)
                .range(start, end)
                .list();
            
            long totalCount = Color.count();
            int endIndex = items.isEmpty() ? 0 : start + items.size() - 1;
            
            return Response.ok(items)
                    .header("Content-Range", "resources " + start + "-" + endIndex + "/" + totalCount)
                    .header("Access-Control-Expose-Headers", "Content-Range")
                    .build();
                    
        } catch (IllegalArgumentException e) {
            return Response.status(Response.Status.BAD_REQUEST)
                    .entity("Invalid parameters: " + e.getMessage())
                    .build();
        } catch (Exception e) {
            return Response.status(Response.Status.BAD_REQUEST)
                    .entity("Invalid range or sort format. Expected: range=[start,end], sort=[field,direction]")
                    .build();
        }
    }
    
    private void validateRange(List<Integer> rangeValues) {
        if (rangeValues == null || rangeValues.size() < 2) {
            throw new IllegalArgumentException("Range must contain [start, end]");
        }
        if (rangeValues.get(0) < 0 || rangeValues.get(1) < rangeValues.get(0)) {
            throw new IllegalArgumentException("Invalid range: start >= 0 and end >= start required");
        }
    }
    
    private void validateSort(List<String> sortValues) {
        if (sortValues == null || sortValues.size() < 2) {
            throw new IllegalArgumentException("Sort must contain [field, direction]");
        }
        String direction = sortValues.get(1).toUpperCase();
        if (!direction.equals("ASC") && !direction.equals("DESC")) {
            throw new IllegalArgumentException("Sort direction must be ASC or DESC");
        }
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